using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Routing;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Workflows;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// U8 test rig, wired the way AppHost wires the product: the real task engine (grant gate, careful mode, locks, journal,
/// receipts), the real RunCoordinator planner driven by a scripted AI that counts its calls, the step recorder on the task
/// broker, the workflow engine as the task runner's planner for workflow tasks, and the real document tools over a
/// temporary "Desktop". The scripted AI stands in for the model only.
/// </summary>
public sealed class WorkflowRig : IAsyncDisposable
{
    public Harness H { get; } = new();
    public FileScope Scope { get; }
    public RunAuthority TaskAuthority { get; }
    public TaskGrantIssuer Grants { get; }
    public TaskService Tasks { get; }
    public TaskRunner Runner { get; }
    public ToolBroker TaskBroker { get; }
    public WorkflowLibrary Library { get; }
    public WorkflowRecorder Recorder { get; }
    public WorkflowEngine Engine { get; }
    public WorkflowScheduler Scheduler { get; }
    public WorkflowServices Services { get; }
    public DemoItems Demo { get; } = new();
    private int _modelCalls;
    /// <summary>How many times the AI was asked for a next step (one per planner round).</summary>
    public int ModelCalls => Volatile.Read(ref _modelCalls);
    /// <summary>The scripted AI: round number → events.</summary>
    public Func<int, IEnumerable<ProviderEvent>> Script { get; set; } = _ => [new TextDeltaEvent("Done."), new CompletedEvent("end_turn")];

    public WorkflowRig(string? libraryPath = null, VoxStride.Core.Files.IKnownFolders? folders = null, ConversationPriority? priority = null)
    {
        Scope = new FileScope(folders ?? new FixedFolders(H.Desktop.Path));
        H.Registry.Add(new ReadDocumentTool(Scope)).Add(new CreateDocumentTool(Scope)).Add(new DemoListTool(Demo)).Add(new DemoMarkTool(Demo));
        TaskAuthority = new RunAuthority(H.Time) { Exclusive = false };
        Grants = new TaskGrantIssuer(H.Time);
        Tasks = new TaskService(new InMemoryTaskStore(), Grants, H.Time);
        TaskRunner? runner = null;
        TaskBroker = new ToolBroker(H.Registry, TaskAuthority, H.Journal, H.Approvals, H.Rules, H.Events, H.Time)
        {
            Locks = new ResourceLocks(),
            Gate = (a, t, args, m) => runner!.Gate(a, t, args, m, WritePaths),
            RequireConfirmation = (a, t, m) => runner!.RequiresConfirmation(a, t, m),
            ApprovalTitlePrefix = "Background task: ",
            Priority = priority, YieldToConversation = priority is not null,   // as AppHost's task broker (integration U7-U9)
        };
        Library = new WorkflowLibrary(libraryPath, H.Time);
        Recorder = new WorkflowRecorder(H.Time);
        Engine = new WorkflowEngine(Library, H.Registry, TaskAuthority, () => TaskBroker);
        var provider = new ScriptedProvider(r => { Interlocked.Increment(ref _modelCalls); return Script(r); });
        runner = new TaskRunner(Tasks, TaskAuthority,
            new RunCoordinatorTaskPlanner(() => new RunCoordinator(new IntentRouter(new FakeCatalog()), H.Registry, TaskBroker, TaskAuthority, new CountingSelector(provider), new EventHub(), null, null, new RunOptions { SpeakResults = false }, TimeProvider.System)),
            H.Time) { PlannerFor = Engine.PlannerFor };
        TaskBroker.Completed += runner.OnStepCompleted;
        TaskBroker.Completed += Recorder.Listener(runner.TaskIdOf);
        Runner = runner;
        Scheduler = new WorkflowScheduler(Library, H.Time, id => id == TestZones.Eastern.Id ? TestZones.Eastern : WorkflowScheduler.FindZone(id)) { };
        var taskTools = new TaskToolServices(Tasks, Grants, runner, H.Authority, () => Scope.Roots, f => Scope.TryResolve(f, out var p, out _) ? p : null);
        Services = new WorkflowServices(Library, Engine, Recorder, Scheduler, taskTools, H.Registry, Scope, H.Time, () => TestZones.Eastern.Id);
        H.Registry.Add(new DelegateTaskTool(taskTools)).Add(new TaskStatusTool(taskTools))
            .Add(new SaveWorkflowTool(Services)).Add(new ReviewWorkflowTool(Services)).Add(new RunWorkflowTool(Services))
            .Add(new ListWorkflowsTool(Services)).Add(new ManageWorkflowTool(Services)).Add(new ScheduleWorkflowTool(Services));
        Runner.Start();
    }

    /// <summary>Paths a step would write, resolved inside the scope (exactly as AppHost.TaskWritePaths).</summary>
    private IEnumerable<string> WritePaths(string tool, JsonObject args) => Scope.PathsIn(tool, args);

    /// <summary>The user says or types something: a committed conversation turn.</summary>
    public RunAuthorization Say(string words)
    {
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], H.Time.GetUtcNow(), InputMode.Live, null, null);
        return H.Authority.Mint(cmd, H.Registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(10));
    }

    public Task<ToolResult> Call(RunAuthorization turn, string tool, JsonObject args) =>
        H.Broker.DispatchAsync(new ToolRequest(turn.RunId, "c-" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString("N"), 1, tool, args), turn, CancellationToken.None);

    public Guid TaskIdOf(ToolResult r) => Tasks.All().Single(t => t.Id.ToString("N").StartsWith(r.ObservedState!["taskId"]!.GetValue<string>(), StringComparison.Ordinal)).Id;

    public async Task<TaskRecord> Until(Guid id, Func<TaskRecord, bool> cond, int seconds = 20)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (Tasks.Get(id) is { } t && cond(t)) return t; await Task.Delay(20); }
        var x = Tasks.Get(id);
        throw new TimeoutException($"task never matched: {x?.State} note={x?.StatusNote} receipts=[{string.Join(", ", x?.Receipts.Select(r => r.Tool + ":" + r.Status) ?? [])}]");
    }

    public Task<TaskRecord> Finished(Guid id) => Until(id, t => TaskStates.IsTerminal(t.State) || t.State == TaskState.NeedsAttention);

    public static JsonArray Params(params (string Name, string Value)[] ps) =>
        new(ps.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["value"] = p.Value }).ToArray());

    public async ValueTask DisposeAsync()
    {
        Scheduler.Dispose();
        await Runner.DisposeAsync();
        H.Dispose();
    }
}

/// <summary>A tiny fake app: a list of items with stable roles/labels and per-session ids, and a verified "mark" action.</summary>
public sealed class DemoItems
{
    public List<(string Role, string Label)> Items { get; } = [("button", "Save"), ("button", "Cancel")];
    public int Session { get; set; } = 1;
    public HashSet<string> Marked { get; } = [];
    public TaskCompletionSource? HoldList { get; set; }
    public string IdOf(int i) => $"i{Session}{i}";
}

public sealed class DemoListTool(DemoItems d) : ToolBase
{
    public override ToolDefinition Definition { get; } = new("demo_list_items", "List items of the demo app", Schema.Object(), RiskTier.Read, false);
    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (d.HoldList is { } hold) await hold.Task.WaitAsync(ct);
        var arr = new JsonArray(d.Items.Select((x, i) => (JsonNode)new JsonObject { ["id"] = d.IdOf(i), ["role"] = x.Role, ["label"] = x.Label }).ToArray());
        return ToolResult.Ok(new JsonObject { ["items"] = arr }, "listed", true);
    }
}

public sealed class DemoMarkTool(DemoItems d) : ToolBase
{
    public override ToolDefinition Definition { get; } = new("demo_mark_item", "Mark an item of the demo app", Schema.Object(("itemId", Schema.Str("id", "^i[0-9]+$", 12), true)), RiskTier.LowReversible, true);
    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
        ValueTask.FromResult(Enumerable.Range(0, d.Items.Count).Any(i => d.IdOf(i) == Str(args, "itemId")) ? ToolValidation.Valid() : ToolValidation.Invalid("no_such_item", "That item isn't there."));
    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var i = Enumerable.Range(0, d.Items.Count).First(i => d.IdOf(i) == Str(args, "itemId"));
        d.Marked.Add(d.Items[i].Label);
        return ValueTask.FromResult(ToolResult.Ok(null, "marked", false, [d.Items[i].Label]));
    }
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult r, ToolContext ctx, CancellationToken ct) =>
        ValueTask.FromResult(new ToolVerification(r.ChangedResources.All(d.Marked.Contains), ToolOutcome.Success));
}

/// <summary>A fixed time zone with US-style daylight saving (UTC-5, UTC-4 from the second Sunday of March 02:00 to the
/// first Sunday of November 02:00), built in code so tests don't depend on the machine's time zone database.</summary>
public static class TestZones
{
    public static readonly TimeZoneInfo Eastern = TimeZoneInfo.CreateCustomTimeZone("Test/Eastern", TimeSpan.FromHours(-5), "Test Eastern", "Test Standard", "Test Daylight",
    [
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday)),
    ]);
}
