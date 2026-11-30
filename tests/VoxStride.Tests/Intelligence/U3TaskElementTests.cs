using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U3 priority 1, end to end through the real task runner and task broker: once the runner isolates element
/// sessions, a background task may observe and operate a window in its own scope (careful mode: every change after the
/// observation waits for the user's confirmation), the conversation's observation of the same window is untouched, and
/// the attempt's observations are dropped when it ends. Without isolation the tools stay excluded.</summary>
public sealed class U3TaskElementTests : IAsyncDisposable
{
    private readonly Harness _h = new();
    private readonly RunAuthority _taskAuthority;
    private readonly TaskService _tasks;
    private readonly TaskRunner _runner;
    private readonly Planner _planner;
    private readonly ScopedFakeUi _ui = new();
    private readonly ElementScopes _scopes = new();
    private readonly UiSession _session;

    private sealed class Planner(RunAuthority taskAuthority, Func<ToolBroker> broker, ToolRegistry registry) : ITaskPlanner
    {
        public Func<IReadOnlyList<(string tool, JsonObject args)>> Script = () => [];
        public readonly ConcurrentQueue<(string tool, ToolResult result)> Results = new();
        public async Task<RunSummary> RunAsync(CommandEnvelope prompt, CancellationToken ct)
        {
            var auth = taskAuthority.Mint(prompt, registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(10));
            try
            {
                var i = 0;
                foreach (var (tool, args) in Script())
                {
                    var r = await broker().DispatchAsync(new ToolRequest(auth.RunId, "t" + i, $"{auth.RunId:N}-{i++}", 1, tool, (JsonObject)args.DeepClone()), auth, ct);
                    Results.Enqueue((tool, r));
                }
                return new RunSummary(true, "done");
            }
            finally { taskAuthority.Revoke(auth.RunId); }
        }
    }

    public U3TaskElementTests()
    {
        _taskAuthority = new RunAuthority(_h.Time) { Exclusive = false };
        var grants = new TaskGrantIssuer(_h.Time);
        _tasks = new TaskService(new InMemoryTaskStore(), grants, _h.Time);
        TaskRunner? runner = null;
        var taskBroker = new ToolBroker(_h.Registry, _taskAuthority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time)
        {
            Locks = new ResourceLocks(),
            Gate = (a, t, args, m) => runner!.Gate(a, t, args, m, (_, _) => []),
            RequireConfirmation = (a, t, m) => runner!.RequiresConfirmation(a, t, m),
            ApprovalTitlePrefix = "Background task: ",
        };
        _planner = new Planner(_taskAuthority, () => taskBroker, _h.Registry);
        runner = new TaskRunner(_tasks, _taskAuthority, _planner, _h.Time);
        taskBroker.Completed += runner.OnStepCompleted;
        _runner = runner;
        _session = new UiSession(_ui, time: _h.Time) { Scopes = _scopes };
        _runner.AttemptEnded += s => _session.EndScope(s);
        var services = new TaskToolServices(_tasks, grants, runner, _h.Authority, () => [Path.GetTempPath()], f => f);
        _h.Registry.Add(new ObserveUiTool(_session)).Add(new InvokeUiTool(_session)).Add(new DelegateTaskTool(services));
        _ui.Controls.AddRange([("button", "Save", ["invoke"]), ("edit", "Name", ["setvalue"])]);
    }

    public async ValueTask DisposeAsync() { await _runner.DisposeAsync(); _h.Dispose(); }

    private RunAuthorization Say(string words, params string[] tools)
    {
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], _h.Time.GetUtcNow(), InputMode.Live, null, null);
        return _h.Authority.Mint(cmd, tools, TimeSpan.FromMinutes(10));
    }

    private Task<ToolResult> Call(RunAuthorization turn, string tool, JsonObject args) =>
        _h.Broker.DispatchAsync(new ToolRequest(turn.RunId, "c-" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString("N"), 1, tool, args), turn, CancellationToken.None);

    private async Task<TaskRecord> Delegate(string words)
    {
        var r = await Call(Say(words, "task_delegate", "ui_observe", "ui_invoke"), "task_delegate", new JsonObject { ["title"] = "Press save" });
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(r, true));
        var id = _tasks.All().Single().Id;
        var end = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < end)
        {
            if (_tasks.Get(id) is { } t && t.State is not (TaskState.Running or TaskState.Queued) && !_runner.IsAttemptRunning(id)) return t;
            await Task.Delay(20);
        }
        throw new TimeoutException("task did not finish: " + _tasks.Get(id)?.State);
    }

    private JsonObject W(string? e = null) => e is null ? new JsonObject { ["windowId"] = _ui.Window.Id } : new JsonObject { ["windowId"] = _ui.Window.Id, ["elementId"] = e };

    [Fact]
    public async Task With_isolation_a_task_operates_a_window_in_its_own_scope_and_confirms_changes_after_reading_it()
    {
        _runner.IsolateElementSessions(_scopes, _h.Authority);
        // the conversation observed the window earlier: e1 = Save
        await Call(Say("look at the fixture", "ui_observe"), "ui_observe", W());
        _ui.Controls[0] = ("button", "Refresh", ["invoke"]);                    // the window changes before the task looks
        _planner.Script = () => [("ui_observe", W()), ("ui_invoke", W("e1"))];
        _runner.Start();
        var t = await Delegate("press refresh in the fixture app");

        var results = _planner.Results.ToList();
        Assert.Equal(ExecutionStatus.Completed, ExecutionStatuses.Classify(results[0].result, false));       // not excluded any more
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(results[1].result, true));
        var ask = Assert.Single(_h.Approvals.Requests);                                                    // careful mode: confirmed first
        Assert.Equal("task.confirm_after_untrusted", ask.Operation);
        Assert.StartsWith("Background task: ", ask.Title);
        var acted = Assert.Single(_ui.Acted);
        Assert.StartsWith("task:", acted);
        Assert.EndsWith("|invoke|Refresh", acted);                                                          // the task's own e1
        Assert.Equal(TaskState.Completed, t.State);

        // the conversation's observation survived the task's: its e1 is still Save
        Assert.Equal("Save", _session.FreshSnapshot(ElementScopes.Conversation, _ui.Window.Id)!.Elements[0].Name);
        // and the attempt's scope was dropped when it ended
        Assert.Contains(_ui.Released, s => s.StartsWith("task:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Declining_the_confirmation_leaves_the_window_untouched()
    {
        _runner.IsolateElementSessions(_scopes, _h.Authority);
        _h.Approvals.Approve = false;
        _planner.Script = () => [("ui_observe", W()), ("ui_invoke", W("e1"))];
        _runner.Start();
        await Delegate("press save in the fixture app");
        Assert.Equal("approval_declined", _planner.Results.ToList()[1].result.ErrorCode);
        Assert.Empty(_ui.Acted);
    }

    [Fact]
    public async Task Without_isolation_on_screen_element_tools_stay_out_of_tasks()
    {
        _planner.Script = () => [("ui_observe", W()), ("ui_invoke", W("e1"))];
        _runner.Start();
        await Delegate("press save in the fixture app");
        var results = _planner.Results.ToList();
        Assert.Equal("task_tool_excluded", results[0].result.ErrorCode);
        Assert.Contains(results[1].result.ErrorCode, new[] { "task_tool_excluded", "observe_first" });   // nothing observed, nothing pressed
        Assert.Empty(_ui.Acted);
    }
}
