using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Workflows;

namespace VoxStride.Core.Routing;

/// <summary>A local intent resolved to exactly one registered tool call (it still goes through the broker like any step).
/// <paramref name="AlsoAllows"/>: tools the user's words also authorize for what this call starts (a saved workflow's own
/// step tools, which its task grant is limited to, exactly as when the model calls workflow_run in a normal turn).</summary>
public sealed record LocalToolRecipe(string Tool, JsonObject Args, string Label, IReadOnlyList<string>? AlsoAllows = null) : DirectRecipe;

public sealed record LocalTaskInfo(Guid Id, string ShortId, string Goal, TaskState State, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool CanResume);
public sealed record LocalWorkflowInfo(string Id, string Name, IReadOnlyList<WorkflowParameter> Parameters, IReadOnlyList<string>? StepTools = null);

/// <summary>What local resolution reads (all read-only): tasks, runnable workflows, the clock and the file scope.</summary>
public interface ILocalRouteSources
{
    IReadOnlyList<LocalTaskInfo> Tasks();
    IReadOnlyList<LocalWorkflowInfo> RunnableWorkflows();
    DateTimeOffset Now { get; }
    /// <summary>A full path inside the file scope for what the user said: a known-folder path ("Documents/Archive", which
    /// may not exist yet: the tool checks it), or a bare name of a file or folder found in exactly one allowed folder's top
    /// level; else null.</summary>
    string? ResolvePath(string said);
}

/// <summary>The product's sources: <see cref="TaskService"/>, <see cref="WorkflowLibrary"/> (reviewed, enabled workflows only)
/// and <see cref="FileScope"/>.</summary>
/// <remarks>Tasks and workflows are asked for on each use (startup: the app builds its task system on first use).</remarks>
public sealed class CoreLocalRouteSources(Func<TaskService?> tasksOf, Func<WorkflowLibrary?> workflowsOf, FileScope? scope, TimeProvider time) : ILocalRouteSources
{
    public CoreLocalRouteSources(TaskService? tasks, WorkflowLibrary? workflows, FileScope? scope, TimeProvider time) : this(() => tasks, () => workflows, scope, time) { }

    public DateTimeOffset Now => time.GetUtcNow();

    public IReadOnlyList<LocalTaskInfo> Tasks() => tasksOf() is not { } tasks ? [] : tasks.All().Select(t => new LocalTaskInfo(t.Id, TaskToolServices.ShortId(t), t.Goal, t.State, t.CreatedAt, t.UpdatedAt,
        t.State == TaskState.Paused && tasks.CanResumeWithExistingGrant(t.Id))).ToList();

    public IReadOnlyList<LocalWorkflowInfo> RunnableWorkflows() => workflowsOf() is not { } workflows || workflows.Unavailable ? [] :
        workflows.All().Where(w => w.State == WorkflowState.Active && w.DryRunPassed).Select(w => new LocalWorkflowInfo(w.Id, w.Name, w.Parameters, w.Steps.Select(x => x.Tool).Distinct().ToList())).ToList();

    public string? ResolvePath(string said)
    {
        if (scope is null || said.Length is 0 or > 260) return null;
        if (scope.TryResolve(said, out var full, out _)) return full;
        // a bare name: the one top-level file with exactly that name in the allowed folders (never a search below them)
        if (said.IndexOfAny(['/', '\\', ':', '*', '?']) >= 0 || said.Contains("..", StringComparison.Ordinal)) return null;
        var hits = new List<string>();
        foreach (var root in scope.Roots)
        {
            var p = Path.Combine(root, said);
            if ((File.Exists(p) || Directory.Exists(p)) && scope.Policy().Check(p, out var canonical) == Policy.PathDecision.Allowed) hits.Add(canonical);
        }
        return hits.Count == 1 ? hits[0] : null;
    }
}

/// <summary>
/// U11-D: resolves the conversation's local intents to exactly one tool call each, or defers (precision first: a wrong
/// local action is worse than a model call). It adds no authority: the calls go through <see cref="ToolBroker"/> under the
/// turn's own authorization, with the same tools the model would call (task_status, task_control, workflow_run,
/// files_undo_organization, files_undo_document_edit). Pause and cancel only reduce work; resume acts only when the task's
/// existing grant is still valid (else the model turn gives a fresh OK); a workflow runs only if it is reviewed and enabled.
/// It also keeps the one open question of a workflow that still needs a value ("which file?"), answered by the next
/// committed turn without a model call.
/// </summary>
public sealed class LocalRoutes(ILocalRouteSources sources, UndoLedger? undo = null) : IRouteContext
{
    /// <summary>Finished tasks stay addressable ("the fourth task") this long after they finish.</summary>
    public static readonly TimeSpan RecentFinished = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan QuestionLifetime = TimeSpan.FromMinutes(3);
    private readonly Lock _gate = new();
    private Pending? _pending;
    private List<string>? _shown;                     // short ids in the order the user was last shown/told them

    private sealed record Pending(LocalWorkflowInfo Workflow, Dictionary<string, string> Values, List<WorkflowParameter> Remaining, DateTimeOffset Expires);

    public UndoLedger? Undo => undo;
    public bool HasOpenQuestion { get { lock (_gate) return _pending is not null; } }

    public IReadOnlyList<string> RunnableWorkflowNames() => sources.RunnableWorkflows().Select(w => w.Name).ToList();

    /// <summary>The task list the user was shown or told, in that order (task_status readout, or the task center). "The
    /// second task" counts in this list; before any list was shown this session, ordinals defer to the model.</summary>
    public void NoteShown(IEnumerable<string> shortIds) { lock (_gate) _shown = shortIds.ToList(); }

    /// <summary>Broker listener (conversation broker): a task list read out by task_status becomes the shown list.</summary>
    public void OnStepCompleted(RunAuthorization auth, ToolRequest request, ToolResult result, bool mutates)
    {
        if (request.ToolName != "task_status" || request.Arguments["taskId"] is not null || result.Outcome != ToolOutcome.Success) return;
        if (result.ObservedState?["tasks"] is JsonArray list)
            NoteShown(list.Select(x => x?["taskId"]?.GetValue<string>()).OfType<string>());
    }

    /// <summary>Turns parsed local intents into concrete calls, a local question, or a deferral to the model.
    /// <paramref name="natural"/>: a turn ended by a pause (not committed) never answers or drops an open question.</summary>
    public RouteDecision Refine(RouteDecision route, string transcript, bool natural = false)
    {
        if (!natural && Answer(transcript) is { } answered) return answered;
        if (route.Kind != RouteKind.Direct) return route;
        var outList = new List<DirectRecipe>();
        foreach (var r in route.Recipes)
        {
            switch (r)
            {
                case TaskStatusRecipe s:
                {
                    if (s.Ref.Kind == TaskRefKind.All) { outList.Add(new LocalToolRecipe("task_status", [], "status:all")); break; }
                    if (Task(s.Ref, _ => true) is not { } t) return RouteDecision.Cloud("task reference not unique");
                    outList.Add(new LocalToolRecipe("task_status", new JsonObject { ["taskId"] = t.ShortId }, "status:" + t.ShortId));
                    break;
                }
                case TaskControlRecipe c:
                {
                    Func<LocalTaskInfo, bool> eligible = c.Action switch
                    {
                        TaskControlAction.Pause => t => t.State is TaskState.Queued or TaskState.Running,
                        TaskControlAction.Resume => t => t.State is TaskState.Paused or TaskState.NeedsAttention,
                        _ => t => !TaskStates.IsTerminal(t.State),
                    };
                    if (c.Ref.Kind == TaskRefKind.All || Task(c.Ref, eligible) is not { } t) return RouteDecision.Cloud("task reference not unique");
                    // resume re-checks the grant: only a paused task whose grant is still valid resumes locally
                    if (c.Action == TaskControlAction.Resume && !t.CanResume) return RouteDecision.Cloud("resume needs a fresh OK in a normal turn");
                    var action = c.Action switch { TaskControlAction.Pause => "pause", TaskControlAction.Resume => "resume", _ => "cancel" };
                    outList.Add(new LocalToolRecipe("task_control", new JsonObject { ["taskId"] = t.ShortId, ["action"] = action }, action + ":" + t.ShortId));
                    break;
                }
                case WorkflowRunRecipe w:
                {
                    var d = Workflow(w, out var why);
                    if (d is null) return why is null ? RouteDecision.Cloud("workflow values not understood") : RouteDecision.Clarify(why);
                    outList.Add(d);
                    break;
                }
                case UndoRecipe u when undo is not null:
                {
                    // nothing changed this session (e.g. after a restart): no guess from an old journal entry (review 5)
                    if (undo.Resolve(u.Scope) is not { } step) return RouteDecision.Cloud("no single undoable change of that kind");
                    outList.Add(step);
                    break;
                }
                default: outList.Add(r); break;
            }
        }
        return new RouteDecision(RouteKind.Direct, outList, route.Reason);
    }

    // ---------------- tasks

    /// <summary>The tasks a reference can mean: unfinished ones and those finished in the last 30 minutes, in the order they
    /// were started ("the second task" is the second one you gave).</summary>
    public IReadOnlyList<LocalTaskInfo> Current()
    {
        var now = sources.Now;
        return sources.Tasks().Where(t => !TaskStates.IsTerminal(t.State) || now - t.UpdatedAt <= RecentFinished).OrderBy(t => t.CreatedAt).ToList();
    }

    internal LocalTaskInfo? Task(TaskRef r, Func<LocalTaskInfo, bool> eligibleForIt)
    {
        var cur = Current();
        switch (r.Kind)
        {
            case TaskRefKind.Ordinal:
            {
                // counted in the list the user was shown (task center / readout order), never in an order they never saw
                List<string>? shown;
                lock (_gate) shown = _shown;
                if (shown is null || r.Ordinal < 1 || r.Ordinal > shown.Count) return null;
                return sources.Tasks().FirstOrDefault(t => t.ShortId == shown[r.Ordinal - 1]);
            }
            case TaskRefKind.It:
                var it = cur.Where(eligibleForIt).ToList();
                return it.Count == 1 ? it[0] : null;
            case TaskRefKind.Name:
                var said = r.Words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2).ToList();
                if (said.Count == 0 || said.All(w => w.Length < 3)) return null;
                var hits = cur.Where(t => said.All(w => GoalWords(t.Goal).Any(g => Same(w, g)))).ToList();
                return hits.Count == 1 ? hits[0] : null;
            default:
                return null;
        }
    }

    private static IEnumerable<string> GoalWords(string goal) =>
        Regex.Split(CommandNormalizer.Canonicalize(goal), @"[^\p{L}\p{N}]+").Where(x => x.Length > 0);

    /// <summary>Same word allowing a plural ("photo"/"photos", "report"/"reports").</summary>
    private static bool Same(string a, string b) =>
        a == b || a + "s" == b || b + "s" == a || a + "es" == b || b + "es" == a;

    // ---------------- workflows

    private static readonly Regex SafeText = new(@"^[\p{L}\p{N}][\p{L}\p{N} _.()&'-]{0,99}$", RegexOptions.CultureInvariant);

    private LocalToolRecipe? Workflow(WorkflowRunRecipe w, out string? question)
    {
        question = null;
        var matches = sources.RunnableWorkflows().Where(x => IntentRouter.NameKey(x.Name) == IntentRouter.NameKey(w.Name)).ToList();
        if (matches.Count != 1) return null;
        var wf = matches[0];
        var missing = wf.Parameters.Where(p => p.Required && p.Default is null).ToList();
        var paths = missing.Where(p => p.Kind == "path").ToList();
        var texts = missing.Where(p => p.Kind != "path").ToList();
        var withs = w.Slots.Where(s => s.Key == "with").Select(s => s.Value).ToList();
        var calleds = w.Slots.Where(s => s.Key == "called").Select(s => s.Value).ToList();
        var froms = w.Slots.Where(s => s.Key == "from").Select(s => s.Value).ToList();
        var tos = w.Slots.Where(s => s.Key == "to").Select(s => s.Value).ToList();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (froms.Count + tos.Count > 0)
        {
            // labelled places ("from a.csv to Archive", "a.csv se Archive mein"): each label must name exactly one parameter
            // whose role it is; anything else goes to the model
            if (withs.Count > 0 || froms.Count > 1 || tos.Count > 1) return null;
            var src = paths.Where(p => Role(p.Name) == "from").ToList();
            var dst = paths.Where(p => Role(p.Name) == "to").ToList();
            if (froms.Count == 1) { if (src.Count != 1 || sources.ResolvePath(froms[0]) is not { } f) return null; values[src[0].Name] = f; }
            if (tos.Count == 1) { if (dst.Count != 1 || sources.ResolvePath(tos[0]) is not { } t) return null; values[dst[0].Name] = t; }
        }
        // never guess which value fills which parameter: unlabelled files ("with ...") only when there is exactly ONE file
        // parameter (several places with different roles need labels: review 4); names ("called ...") fill the text
        // parameters one to one; a kind with no value is asked for by name
        if (withs.Count > 0 && (withs.Count != 1 || paths.Count != 1) || calleds.Count > 0 && calleds.Count != texts.Count) return null;
        for (var i = 0; i < withs.Count; i++)
        {
            if (sources.ResolvePath(withs[i]) is not { } full) return null;
            values[paths[i].Name] = full;
        }
        for (var i = 0; i < calleds.Count; i++)
        {
            if (!SafeText.IsMatch(calleds[i])) return null;
            values[texts[i].Name] = calleds[i];
        }
        var remaining = missing.Where(p => !values.ContainsKey(p.Name)).ToList();
        if (remaining.Count == 0) { lock (_gate) _pending = null; return RunCall(wf, values); }
        lock (_gate) _pending = new Pending(wf, values, remaining, sources.Now + QuestionLifetime);
        question = Ask(wf, remaining[0]);
        return null;
    }

    /// <summary>The role of a place parameter from its learned name: where things come from, or where they go.</summary>
    private static string? Role(string name) =>
        Regex.IsMatch(name, @"(^|_)(sources?|input|from|path)(_|\d|$)") && !Regex.IsMatch(name, @"(^|_)(destination|target|to)(_|\d|$)") ? "from"
        : Regex.IsMatch(name, @"(^|_)(destination|target|to|parent)(_|\d|$)") ? "to" : null;

    private static LocalToolRecipe RunCall(LocalWorkflowInfo wf, Dictionary<string, string> values) =>
        new("workflow_run", new JsonObject
        {
            ["workflow"] = wf.Id,
            ["parameters"] = new JsonArray(values.Select(kv => (JsonNode)new JsonObject { ["name"] = kv.Key, ["value"] = kv.Value }).ToArray()),
        }, "workflow:" + wf.Name, wf.StepTools);

    private static string Ask(LocalWorkflowInfo wf, WorkflowParameter p) => p.Kind == "path"
        ? $"Which file or folder should \"{WorkflowServices.Show(wf.Name)}\" use ({p.Description})? Say or type it, for example report.csv or Documents/Archive."
        : $"What should \"{WorkflowServices.Show(wf.Name)}\" use for {p.Name.Replace('_', ' ')} ({p.Description})?";

    // review 1: hesitation, "forget it", "never mind" and the like cancel the open QUESTION only (nothing else is touched)
    private static readonly Regex CancelCue = new(@"\b(cancel|never ?mind|forget|leave it|chhoro|chhor do|chor do|choro|rehne do|rehnay do|mat karo|nahi|no|stop|wait|hold on|hmm+|hm+|umm*|uh+|let me think|actually|ruko|ruk jao|baad mein|later)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CommandStart = new(@"^(open|run|start|launch|close|organi[sz]e|tidy|sort|undo|pause|resume|cancel|stop|delete|remove|move|copy|rename|show|list|what|how|why|when|where|who|tell|check|kholo|chalao|band|batao|dikhao|hi|hello|hey|please|go|search|play|make|create|write|send)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NameValue = new(@"^[\p{L}\p{N}][\p{L}\p{N}_-]*( [\p{L}\p{N}][\p{L}\p{N}_-]*){0,4}$", RegexOptions.CultureInvariant);

    /// <summary>The next committed turn after a workflow question: a value-shaped reply fills it (no model call); hesitation or
    /// "forget it" cancels the question; anything else drops the question and is routed normally (usually to the model).</summary>
    private RouteDecision? Answer(string transcript)
    {
        Pending? p;
        lock (_gate) { p = _pending; _pending = null; }
        if (p is null) return null;
        if (sources.Now > p.Expires) return null;
        var raw = transcript.Trim().TrimEnd('.', '!', '?').Trim();
        var quoted = raw.Length >= 2 && (raw[0] == '"' && raw[^1] == '"' || raw[0] == '\'' && raw[^1] == '\'');
        var said = quoted ? raw[1..^1].Trim() : raw;
        if (!quoted && CancelCue.IsMatch(said)) return RouteDecision.Clarify($"Okay, I won't start \"{WorkflowServices.Show(p.Workflow.Name)}\".");
        var param = p.Remaining[0];
        if (param.Kind == "path")
        {
            // a file name ("report.csv") or a known-folder path ("Documents/Archive"); a web address is not a place here
            var url = Regex.IsMatch(said, @"^(https?://|www\.)|\.(com|org|net|pk|io)(/|$)", RegexOptions.IgnoreCase);
            var looksLikePath = !url && (Regex.IsMatch(said, @"^[^\s/\\:]+\.[A-Za-z0-9]{1,8}$") || Regex.IsMatch(said, @"^(Desktop|Documents|Downloads|Pictures|Music|Videos)([/\\][^/\\:*?""<>|]+)*$", RegexOptions.IgnoreCase));
            if (!looksLikePath) return null;                                     // not a file or folder: a new instruction
            if (sources.ResolvePath(said) is not { } full)
                return RouteDecision.Clarify($"I couldn't find exactly one file called {WorkflowServices.Show(said)} in your folders, so I didn't start \"{WorkflowServices.Show(p.Workflow.Name)}\". You can say the folder too, like Documents/{WorkflowServices.Show(said)}.");
            p.Values[param.Name] = full;
        }
        else
        {
            // a short name (1-5 plain words) or anything quoted; never a sentence, a command, a web address or filler
            var plain = NameValue.IsMatch(said) && !CommandStart.IsMatch(said)
                        && IntentRouter.LocalWords(IntentRouter.NormalizeText(CommandNormalizer.Canonicalize(said))) is { } words
                        && !words.Any(x => x is "please" or "ok" or "okay" or "yes" or "haan" or "ji" or "so" or "well" or "think" or "maybe" or "shayad");
            if (!(quoted && SafeText.IsMatch(said)) && !plain) return null;
            if (!SafeText.IsMatch(said)) return null;
            p.Values[param.Name] = said;
        }
        var rest = p.Remaining.Skip(1).ToList();
        if (rest.Count == 0) return new RouteDecision(RouteKind.Direct, [RunCall(p.Workflow, p.Values)], "workflow value given");
        lock (_gate) _pending = p with { Remaining = rest, Expires = sources.Now + QuestionLifetime };
        return RouteDecision.Clarify(Ask(p.Workflow, rest[0]));
    }
}

/// <summary>
/// U11-D: the conversation's recent changes, in order, from the classic broker's completed steps (in memory only), so "undo
/// that" undoes exactly the last change and "undo the rename" the last rename. Only changes VoxStride can undo locally
/// (organize/move/rename manifests, in-place document edits with a backup) resolve; when the last change was something
/// else (a created file, a recycle, an earlier undo), "undo that" defers to the model instead of undoing an older change.
/// </summary>
public sealed class UndoLedger(TimeProvider time)
{
    public enum ChangeKind { Organize, Move, Rename, Edit, Undo, Other }
    public sealed record Change(ChangeKind Kind, string? Ref, string? Path, DateTimeOffset At, bool Undone = false, bool FromTask = false);
    public const int Capacity = 50;
    private readonly Lock _gate = new();
    private readonly List<Change> _changes = [];

    public bool IsEmpty { get { lock (_gate) return _changes.Count == 0; } }
    public IReadOnlyList<Change> Changes { get { lock (_gate) return _changes.ToList(); } }

    /// <summary>Broker listener: every completed step of the conversation (a change that surely did not happen is ignored).</summary>
    public void OnStepCompleted(RunAuthorization auth, ToolRequest request, ToolResult result, bool mutates) => Record(request, result, mutates, false);

    /// <summary>Task broker listener (review 5): background-task changes (workflow replays included) are recorded as
    /// task changes, so a conversation undo never reaches past a newer task change of the same kind (it defers instead).</summary>
    public void OnTaskStepCompleted(RunAuthorization auth, ToolRequest request, ToolResult result, bool mutates) => Record(request, result, mutates, true);

    private void Record(ToolRequest request, ToolResult result, bool mutates, bool fromTask)
    {
        if (!mutates || result.Outcome == ToolOutcome.Failure) return;   // refused, declined or failed before any effect
        var unknown = result.Outcome == ToolOutcome.Unknown;
        var kind = request.ToolName switch
        {
            "desktop_apply_organization" => ChangeKind.Organize,
            "files_move" => ChangeKind.Move,
            "files_rename" => ChangeKind.Rename,
            "files_edit_workbook" when result.RollbackRef is { } e && e.StartsWith("e-", StringComparison.Ordinal) && result.ObservedState?["undoAvailable"]?.GetValue<bool>() == true => ChangeKind.Edit,
            "files_undo_organization" or "files_undo_document_edit" => ChangeKind.Undo,
            _ => ChangeKind.Other,
        };
        if (unknown && kind != ChangeKind.Undo) kind = ChangeKind.Other;           // may or may not have happened: never undone blindly
        if (kind is ChangeKind.Organize or ChangeKind.Move or ChangeKind.Rename && result.RollbackRef is null) kind = ChangeKind.Other;
        lock (_gate)
        {
            if (kind == ChangeKind.Undo)
            {
                var target = request.ToolName == "files_undo_organization"
                    ? request.Arguments["manifestId"]?.GetValue<string>() is { } m ? _changes.FindLastIndex(c => c.Ref == m && !c.Undone) : _changes.FindLastIndex(c => c.Kind is ChangeKind.Organize or ChangeKind.Move or ChangeKind.Rename && !c.Undone)
                    : request.Arguments["editId"]?.GetValue<string>() is { } e2 ? _changes.FindLastIndex(c => c.Ref == e2 && !c.Undone) : _changes.FindLastIndex(c => c.Kind == ChangeKind.Edit && !c.Undone);
                if (target >= 0 && !unknown) _changes[target] = _changes[target] with { Undone = true };
            }
            _changes.Add(new Change(kind, result.RollbackRef, result.ChangedResources.FirstOrDefault(), time.GetUtcNow(), false, fromTask));
            if (_changes.Count > Capacity) _changes.RemoveAt(0);
        }
    }

    /// <summary>The one undo for a scope, or null (nothing of that kind, or the last change can't be undone locally).</summary>
    public LocalToolRecipe? Resolve(UndoScope scope)
    {
        Change? c;
        lock (_gate)
        {
            c = scope switch
            {
                UndoScope.Last => _changes.LastOrDefault(),
                UndoScope.Organize => _changes.LastOrDefault(x => x.Kind == ChangeKind.Organize),
                UndoScope.Move => _changes.LastOrDefault(x => x.Kind == ChangeKind.Move),
                UndoScope.Rename => _changes.LastOrDefault(x => x.Kind == ChangeKind.Rename),
                _ => _changes.LastOrDefault(x => x.Kind == ChangeKind.Edit),
            };
        }
        if (c is null || c.Undone || c.FromTask) return null;             // a task's change is undone from the task center, not by "undo that"
        return c.Kind switch
        {
            ChangeKind.Organize or ChangeKind.Move or ChangeKind.Rename => new LocalToolRecipe("files_undo_organization", new JsonObject { ["manifestId"] = c.Ref }, "undo:" + c.Kind.ToString().ToLowerInvariant()),
            ChangeKind.Edit when c.Path is not null => new LocalToolRecipe("files_undo_document_edit", new JsonObject { ["path"] = c.Path, ["editId"] = c.Ref }, "undo:edit"),
            _ => null,
        };
    }
}
