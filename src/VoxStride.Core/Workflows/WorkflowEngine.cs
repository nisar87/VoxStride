using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Voice;

namespace VoxStride.Core.Workflows;

/// <summary>What a dry run found: problems (none = it may be promoted or run), the plan in plain words, how many
/// confirmations the user should expect, and AI calls needed (always 0: replay is deterministic).</summary>
public sealed record DryRunReport(bool Ok, IReadOnlyList<string> Problems, IReadOnlyList<string> Plan, int ExpectedQuestions, int ModelCalls = 0);

/// <summary>
/// Validates, dry-runs and replays saved workflows. A replay is a background task like any other (accepted from the
/// user's words, under a grant minted from those words, through the task broker with its gate, careful mode, approvals,
/// desktop locks, journal and receipts) whose planner replays the reviewed steps instead of asking the AI. Each step's
/// arguments are resolved from the user's parameters and the fresh results of earlier steps in this same run, never from
/// stored data. A step that doesn't reach its expected verified status, a failed condition, a stale selector, a changed
/// tool contract, or a workflow disabled or deleted meanwhile stops the replay safely.
/// </summary>
public sealed class WorkflowEngine(WorkflowLibrary library, ToolRegistry registry, RunAuthority taskAuthority, Func<ToolBroker> broker)
{
    private readonly WorkflowLibrary _library = library;
    private readonly RunAuthority _taskAuthority = taskAuthority;
    private readonly Func<ToolBroker> _broker = broker;
    private static readonly HashSet<string> TrustedReads = new(StringComparer.Ordinal) { "system_get_free_space", "system_list_drives", "task_status" };
    private static readonly Regex RowToken = new(@"\{rows:(s[0-9]{1,2})\}", RegexOptions.Compiled);
    private readonly Dictionary<Guid, Dictionary<string, JsonNode?>> _outputs = [];
    private readonly Queue<Guid> _outputOrder = new();
    /// <summary>At most this many replays keep their step results for a resumed attempt.</summary>
    public const int MaxKeptRuns = 8;
    public int KeptRuns { get { lock (_outputs) return _outputs.Count; } }
    private long _replayedSteps;

    public WorkflowLibrary Library => _library;
    /// <summary>Steps replayed without any AI call since start (for the "model calls saved" measurement).</summary>
    public long ReplayedSteps => Interlocked.Read(ref _replayedSteps);
    /// <summary>AI calls made by replays: none, by construction (no provider is reachable from here).</summary>
    public int ModelCalls => 0;

    /// <summary>Null when every step's tool exists, is allowed in workflows and has the same contract as when it was learned.</summary>
    public string? Compatibility(WorkflowDefinition d)
    {
        foreach (var s in d.Steps)
        {
            if (WorkflowDeriver.Excluded(s.Tool)) return $"step {s.Id[1..]} uses {s.Tool}, which a workflow can't do";
            if (!registry.TryGet(s.Tool, out var t)) return $"step {s.Id[1..]} uses {s.Tool}, which isn't available any more";
            if (WorkflowIds.SchemaHash(t.Definition) != s.SchemaHash) return $"{s.Tool} (step {s.Id[1..]}) changed since this workflow was learned, so its steps need to be learned again";
        }
        return null;
    }

    /// <summary>The parameter values for a run: what the user gave, then defaults. Unknown names are refused.</summary>
    public static (Dictionary<string, string>? Values, string? Error) Bind(WorkflowDefinition d, IReadOnlyDictionary<string, string>? given)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in given ?? new Dictionary<string, string>())
        {
            if (d.Parameters.All(p => p.Name != k)) return (null, $"The workflow has no parameter called {k}.");
            if (v.Length > 400) return (null, $"The value for {k} is too long.");
            values[k] = v;
        }
        foreach (var p in d.Parameters)
            if (!values.ContainsKey(p.Name))
            {
                if (p.Default is { } def) values[p.Name] = def;
                else if (p.Required) return (null, $"I need a value for {p.Name} ({p.Description}).");
            }
        return (values, null);
    }

    /// <summary>
    /// The dry run shown at review (and repeated before every run): structure and contract checks, parameters (when given),
    /// schema validation of every step whose arguments are known in advance, and the plan with the confirmations to expect.
    /// It changes nothing. A fixture dry run (executing against test data) is done by the tests, not here.
    /// </summary>
    public DryRunReport DryRun(WorkflowDefinition d, IReadOnlyDictionary<string, string>? given = null)
    {
        var problems = WorkflowValidator.Validate(d, registry);
        if (Compatibility(d) is { } c) problems.Add("Out of date: " + c + ".");
        Dictionary<string, string>? values = null;
        if (given is not null)
        {
            var (v, err) = Bind(d, given);
            if (err is not null) problems.Add(err); else values = v;
        }
        var plan = new List<string>();
        var questions = 0;
        var untrustedRead = false;
        for (var i = 0; i < d.Steps.Count; i++)
        {
            var s = d.Steps[i];
            var asks = s.Mutates && (s.Risk >= RiskTier.Moderate || untrustedRead);
            if (asks) questions++;
            var uses = d.Parameters.Where(p => s.Args.ToJsonString().Contains($"\"$param\":\"{p.Name}\"", StringComparison.Ordinal)).Select(p => p.Name).ToList();
            plan.Add($"{i + 1}. {(s.Mutates ? "Change" : "Read")}: {s.Tool}" + (uses.Count > 0 ? $" (uses {string.Join(", ", uses)})" : "")
                     + (s.DependsOn.Count > 0 ? $"; uses results of step {string.Join(", ", s.DependsOn.Select(x => x[1..]))}" : "")
                     + (asks ? "; asks you first" : "") + (s.Rollback is { } rb ? $"; undo: {rb}" : ""));
            if (!s.Mutates && !TrustedReads.Contains(s.Tool)) untrustedRead = true;
            if (values is not null && registry.TryGet(s.Tool, out var tool) && !HasRuntimeBinding(s.Args))
            {
                var (args, err) = Resolve(s.Args, values, new Dictionary<string, JsonNode?>());
                if (err is not null) problems.Add($"Step {i + 1}: {err.Value.Message}");
                else foreach (var e in Json.SchemaValidator.Validate(args!, tool.Definition.ParametersSchema).Take(2)) problems.Add($"Step {i + 1}: {e}");
            }
        }
        return new DryRunReport(problems.Count == 0, problems, plan, questions);
    }

    private static bool HasRuntimeBinding(JsonNode? n) => n switch
    {
        JsonObject o when o.ContainsKey("$from") || o.ContainsKey("$pick") || o.ContainsKey("$table") || o.ContainsKey("$text") => true,
        JsonObject o => o.Any(kv => HasRuntimeBinding(kv.Value)),
        JsonArray a => a.Any(HasRuntimeBinding),
        _ => false,
    };

    public readonly record struct ResolveError(string Code, string Message);

    /// <summary>Concrete arguments for one step from its template, the parameter values and this run's earlier results.</summary>
    public static (JsonObject? Args, ResolveError? Error) Resolve(JsonObject template, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, JsonNode?> outputs)
    {
        ResolveError? error = null;
        JsonNode? R(JsonNode? n)
        {
            if (error is not null) return null;
            switch (n)
            {
                case JsonObject o when o["$param"] is JsonValue pv:
                    if (values.TryGetValue(pv.GetValue<string>(), out var val)) return JsonValue.Create(val);
                    error = new("missing_parameter", $"no value for {pv.GetValue<string>()}"); return null;
                case JsonObject o when o["$from"] is JsonValue fv:
                    if (Navigate(Out(fv.GetValue<string>()), o["path"]!.GetValue<string>()) is { } found) return found.DeepClone();
                    error = new("missing_result", $"step {fv.GetValue<string>()[1..]} didn't return what this step needs"); return null;
                case JsonObject o when o["$pick"] is JsonValue sv:
                {
                    var list = Navigate(Out(sv.GetValue<string>()), o["array"]!.GetValue<string>()) as JsonArray;
                    var match = (JsonObject)o["match"]!.DeepClone();
                    foreach (var (field, pn) in o["matchParams"] as JsonObject ?? [])
                    {
                        if (!values.TryGetValue(pn!.GetValue<string>(), out var chosen)) { error = new("missing_parameter", $"no value for {pn}"); return null; }
                        match[field] = chosen;                                // chosen by the user this run, never stored
                    }
                    var hits = list?.OfType<JsonObject>().Where(e => WorkflowDeriver.Matches(e, match)).ToList() ?? [];
                    if (hits.Count == 1 && hits[0][o["field"]!.GetValue<string>()] is { } picked) return picked.DeepClone();
                    error = new("stale_selector", hits.Count == 0
                        ? $"the item it worked on ({Describe(match)}) isn't there any more; the app or page may have changed"
                        : $"{hits.Count} items now match {Describe(match)}, so I can't tell which one to use");
                    return null;
                }
                case JsonObject o when o["$table"] is JsonValue tv:
                {
                    if (WorkflowDeriver.TableFrom(Out(tv.GetValue<string>())) is not { } table) { error = new("missing_result", $"step {tv.GetValue<string>()[1..]} didn't read a whole table"); return null; }
                    var rows = new JsonArray(table.Select(r => (JsonNode)new JsonArray(r.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray())).ToArray());
                    if (o["append"] is JsonArray ap) foreach (var r in ap) rows.Add(R(r));
                    return rows;
                }
                case JsonObject o when o["$text"] is JsonValue xv:
                {
                    var text = RowToken.Replace(xv.GetValue<string>(), m =>
                    {
                        var t = WorkflowDeriver.TableFrom(Out(m.Groups[1].Value));
                        if (t is null) { error = new("missing_result", "a table this step counts on wasn't read"); return m.Value; }
                        return t.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    });
                    return JsonValue.Create(text);
                }
                case JsonObject o:
                {
                    var r = new JsonObject();
                    foreach (var (k, v) in o) r[k] = R(v);
                    return r;
                }
                case JsonArray a:
                    return new JsonArray(a.Select(R).ToArray());
                default:
                    return n?.DeepClone();
            }
        }
        JsonNode? Out(string id) => outputs.TryGetValue(id, out var v) ? v : null;
        var result = (JsonObject?)R(template);
        return error is null ? (result, null) : (null, error);
    }

    private static string Describe(JsonObject match) => string.Join(", ", match.Select(kv => $"{kv.Key} '{kv.Value}'"));

    internal static JsonNode? Navigate(JsonNode? node, string path)
    {
        if (path.Length == 0) return node;
        foreach (var part in path.Split('.'))
        {
            node = node switch
            {
                JsonObject o => o[part],
                JsonArray a when int.TryParse(part, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null,
            };
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>For <see cref="TaskRunner.PlannerFor"/>: a task that replays a workflow gets the replay planner.</summary>
    public ITaskPlanner? PlannerFor(TaskRecord task) => task.Workflow is null ? null : new Replay(this, task);

    internal void Forget(Guid taskId) { lock (_outputs) _outputs.Remove(taskId); }

    private sealed class Replay(WorkflowEngine e, TaskRecord task) : IDeterministicTaskPlanner
    {
        public async Task<RunSummary> RunAsync(CommandEnvelope prompt, CancellationToken ct)
        {
            var (id, version) = Split(task.Workflow!);
            var d = e._library.Get(id);
            if (d is null) return Stop("That workflow was deleted, so nothing was run.");
            if (d.Version != version) return Stop($"\"{d.Name}\" was changed after you asked for it, so nothing was run. Ask me again to use the new version.");
            if (d.State != WorkflowState.Active) return Stop($"\"{d.Name}\" is {StateWords(d)}, so nothing was run.");
            if (e.Compatibility(d) is { } stale) { e._library.MarkStale(d.Id, stale); return Stop($"\"{d.Name}\" is out of date: {stale}. Nothing was run."); }
            var (values, err) = Bind(d, task.WorkflowArgs);
            if (err is not null) return Stop(err);

            // the same kind of authorization any task attempt gets; tools limited to the workflow's own
            var auth = e._taskAuthority.Mint(prompt, d.Steps.Select(s => s.Tool).Distinct(), TimeSpan.FromMinutes(30));
            Dictionary<string, JsonNode?> outputs;
            lock (e._outputs)
            {
                if (!e._outputs.TryGetValue(task.Id, out var o))
                {
                    // results kept for a resumed attempt: the newest few tasks only (failed or cancelled replays don't pile up)
                    while (e._outputs.Count >= MaxKeptRuns && e._outputOrder.TryDequeue(out var old)) e._outputs.Remove(old);
                    e._outputs[task.Id] = o = [];
                    e._outputOrder.Enqueue(task.Id);
                }
                outputs = o;
            }
            var done = task.Receipts.Where(r => r.Status is ExecutionStatus.Verified or ExecutionStatus.Completed).Select(r => r.StepId).ToHashSet(StringComparer.Ordinal);
            var unsure = task.Receipts.Where(r => r.Status is ExecutionStatus.Unverified or ExecutionStatus.PartiallyCompleted).Select(r => r.StepId).ToHashSet(StringComparer.Ordinal);
            var replayed = 0;
            try
            {
                for (var i = 0; i < d.Steps.Count; i++)
                {
                    var s = d.Steps[i];
                    ct.ThrowIfCancellationRequested();
                    // consent can be withdrawn at any time: disabled, deleted or edited workflows stop before the next step
                    var now = e._library.Get(d.Id);
                    if (now is null || now.State != WorkflowState.Active || now.Version != d.Version)
                        return Stop($"\"{d.Name}\" was {(now is null ? "deleted" : StateWords(now))} while it ran, so I stopped before step {i + 1}." + Done(replayed));
                    // an earlier attempt tried this change but couldn't confirm it: it may have happened. Never repeat it blindly.
                    if (s.Mutates && !done.Contains(StepIdOf(s)) && unsure.Contains(StepIdOf(s)))
                        return Stop($"Step {i + 1} ({s.Tool}) was attempted before but couldn't be verified, so it may already have happened. Please check it; I haven't repeated it." + Done(replayed));
                    if (s.Mutates && done.Contains(StepIdOf(s)))
                    {
                        // already verified in an earlier attempt: never repeated (its result is reused when still in memory)
                        if (!outputs.ContainsKey(s.Id) && d.Steps.Skip(i + 1).Any(x => x.DependsOn.Contains(s.Id)))
                            return Stop($"Step {i + 1} was already done, but VoxStride no longer has its result for the next steps. Check it, then run the workflow again." + Done(replayed));
                        continue;
                    }
                    var (args, rerr) = Resolve(s.Args, values!, outputs);
                    if (rerr is { } r)
                    {
                        if (r.Code == "stale_selector") e._library.MarkStale(d.Id, $"step {i + 1}: {r.Message}");
                        return Stop($"I stopped at step {i + 1} ({s.Tool}): {r.Message}." + (r.Code == "stale_selector" ? " The workflow needs to be reviewed again." : "") + Done(replayed));
                    }
                    var result = await e._broker().DispatchAsync(new ToolRequest(prompt.CommandId, StepIdOf(s), $"{task.Id:N}:{d.Ref}:{s.Id}", 1, s.Tool, args!), auth, ct);
                    var status = ExecutionStatuses.Classify(result, s.Mutates);
                    var expected = s.Expect == "verified" ? ExecutionStatus.Verified : ExecutionStatus.Completed;
                    if (status != expected)
                        return Stop($"Step {i + 1} ({s.Tool}): {ExecutionStatuses.Label(status)}{(result.Message is { Length: > 0 } m ? " — " + m : "")}. I stopped there." + Done(replayed));
                    foreach (var c in s.Conditions)
                        if (!JsonNode.DeepEquals(Navigate(result.ObservedState, c.Path), c.EqualsValue))
                            return Stop($"Step {i + 1} ({s.Tool}) didn't meet its condition ({c.Path} should be {c.EqualsValue?.ToJsonString()}), so I stopped." + Done(replayed));
                    outputs[s.Id] = result.ObservedState?.DeepClone();
                    replayed++;
                    Interlocked.Increment(ref e._replayedSteps);
                }
                e.Forget(task.Id);
                return new RunSummary(true, $"\"{d.Name}\" finished: {replayed} step(s) replayed and checked, without asking the AI.");
            }
            finally { e._taskAuthority.Revoke(auth.RunId); }
        }

        private static string Done(int n) => n == 0 ? " Nothing was changed by this run." : $" {n} earlier step(s) of this run were done and checked.";
        private static RunSummary Stop(string why) => new(false, why);
        private static string StateWords(WorkflowDefinition d) => d.State switch
        {
            WorkflowState.Candidate => "waiting for your review",
            WorkflowState.Disabled => "turned off",
            WorkflowState.Stale => "out of date" + (d.StaleReason is { } r ? $" ({r})" : ""),
            _ => "active",
        };
    }

    /// <summary>Receipt step id of a workflow step (so a later attempt knows what was already done).</summary>
    public static string StepIdOf(WorkflowStep s) => "wf:" + s.Id;

    private static (string Id, int Version) Split(string reference)
    {
        var at = reference.LastIndexOf('@');
        return at > 0 && int.TryParse(reference[(at + 1)..], out var v) ? (reference[..at], v) : (reference, 0);
    }
}
