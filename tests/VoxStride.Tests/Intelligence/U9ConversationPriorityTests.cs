using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// U9 (closes U2 known limit): background task steps yield to the conversation at step boundaries. Two brokers share one
/// set of desktop locks, as in the app: the conversation's (3 s lock wait in the app, shorter here) and the task's.
/// </summary>
public sealed class U9ConversationPriorityTests
{
    private sealed class DeskTool(string name, ConcurrentQueue<string> order) : ToolBase
    {
        public Func<Task>? Hold { get; set; }
        public override ToolDefinition Definition { get; } = new(name, "uses the keyboard", Schema.Object(), RiskTier.LowReversible, true);
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            order.Enqueue(name + ":start");
            if (Hold is { } h) await h();
            order.Enqueue(name + ":end");
            return ToolResult.Ok(new JsonObject(), "Typed.", true);
        }
    }

    private readonly ConcurrentQueue<string> _order = new();
    private readonly ToolRegistry _reg = new();
    private readonly DeskTool _a, _b, _t1, _t2;
    private readonly ResourceLocks _locks = new();
    private readonly RunAuthority _convAuth = new(TimeProvider.System);
    private readonly RunAuthority _taskAuth = new(TimeProvider.System) { Exclusive = false };

    public U9ConversationPriorityTests()
    {
        _a = new("conv_a", _order); _b = new("conv_b", _order); _t1 = new("task_one", _order); _t2 = new("task_two", _order);
        _reg.Add(_a).Add(_b).Add(_t1).Add(_t2);
    }

    private static IReadOnlyList<ResourceClaim> Keyboard(string tool, JsonObject args, bool mutates) => [new ResourceClaim(ResourceClaim.ForegroundInput, ResourceAccess.Write)];

    private (ToolBroker Conv, ToolBroker Task) Brokers(ConversationPriority? priority) => (
        new ToolBroker(_reg, _convAuth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System)
            { Locks = _locks, LockWaitTimeout = TimeSpan.FromMilliseconds(800), ClaimsFor = Keyboard, Priority = priority },
        new ToolBroker(_reg, _taskAuth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System)
            { Locks = _locks, ClaimsFor = Keyboard, Priority = priority, YieldToConversation = true });

    private static RunAuthorization Mint(RunAuthority a, string text = "type it")
    {
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], DateTimeOffset.UtcNow, InputMode.Live, null, null);
        return a.Mint(cmd, ["conv_a", "conv_b", "task_one", "task_two"], TimeSpan.FromMinutes(5));
    }

    private static Task<ToolResult> Run(ToolBroker b, RunAuthorization auth, string tool, CancellationToken ct = default) =>
        b.DispatchAsync(new ToolRequest(Guid.Empty, tool, Guid.NewGuid().ToString(), 1, tool, []), auth, ct);

    /// <summary>A two-step conversation turn (step, model round trip, step): the task may not slip a long step in between.</summary>
    [Fact]
    public async Task ATaskStepWaitsBetweenTwoStepsOfTheSameConversationTurn()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(1.5) };
        var (conv, task) = Brokers(prio);
        var taskGate = new TaskCompletionSource();
        _t1.Hold = () => taskGate.Task;                             // a long task step (e.g. typing a page)
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");

        Assert.Equal(ToolOutcome.Success, (await Run(conv, c, "conv_a")).Outcome);
        var taskStep = Run(task, t, "task_one");                    // the task's next step boundary, right after the conversation's step
        await Task.Delay(150);                                      // the model's round trip between the two conversation steps
        Assert.DoesNotContain("task_one:start", _order);            // yielded: nothing of the task step has started
        var b = await Run(conv, c, "conv_b").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ToolOutcome.Success, b.Outcome);               // not "desktop_busy"
        taskGate.SetResult();
        Assert.Equal(ToolOutcome.Success, (await taskStep.WaitAsync(TimeSpan.FromSeconds(15))).Outcome); // then the task goes on
        Assert.Equal("conv_a:start conv_a:end conv_b:start conv_b:end task_one:start task_one:end", string.Join(" ", _order));
        Assert.Equal(1, prio.Yields);
    }

    /// <summary>The old behaviour (no priority) fails this: the task grabs the desktop between the conversation's steps.</summary>
    [Fact]
    public async Task WithoutPriorityTheConversationWasRefusedAsBusy()
    {
        var (conv, task) = Brokers(null);
        var taskGate = new TaskCompletionSource();
        _t1.Hold = () => taskGate.Task;
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");
        await Run(conv, c, "conv_a");
        var taskStep = Run(task, t, "task_one");
        await Task.Delay(150);
        var b = await Run(conv, c, "conv_b");
        Assert.Equal("desktop_busy", b.ErrorCode);
        taskGate.SetResult();
        await taskStep;
    }

    [Fact]
    public async Task ARunningTaskStepFinishesThenTheWaitingConversationGoesBeforeTheTasksNextStep()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromMilliseconds(200) };
        var (conv, task) = Brokers(prio);
        var gate = new TaskCompletionSource();
        _t1.Hold = () => gate.Task;
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");
        var step1 = Run(task, t, "task_one");
        while (!_order.Contains("task_one:start")) await Task.Delay(10);
        var convStep = Run(conv, c, "conv_a");                      // waits for the keyboard (task step 1 holds it)
        await Task.Delay(50);
        Assert.True(prio.ConversationActive);
        var step2 = Run(task, t, "task_two");                       // the task's next step boundary: must yield
        await Task.Delay(50);
        gate.SetResult();                                           // step 1 is never interrupted; it finishes
        Assert.Equal(ToolOutcome.Success, (await convStep.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
        await Task.WhenAll(step1, step2).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("task_one:start task_one:end conv_a:start conv_a:end task_two:start task_two:end", string.Join(" ", _order));
    }

    [Fact]
    public async Task AYieldingTaskStepCanBeCancelledAndDoesNothing()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(30) };
        var (conv, task) = Brokers(prio);
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");
        await Run(conv, c, "conv_a");
        using var cts = new CancellationTokenSource();
        var step = Run(task, t, "task_one", cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        var r = await step.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", r.ErrorCode);
        Assert.DoesNotContain("task_one:start", _order);
        Assert.True(_locks.AllIdle);
    }

    [Fact]
    public async Task TaskStepsWithoutDesktopClaimsNeverWait()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(30) };
        var conv = new ToolBroker(_reg, _convAuth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System)
            { Locks = _locks, ClaimsFor = Keyboard, Priority = prio };
        var task = new ToolBroker(_reg, _taskAuth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System)
            { Locks = _locks, ClaimsFor = (_, _, _) => [], Priority = prio, YieldToConversation = true };
        await Run(conv, Mint(_convAuth), "conv_a");
        var r = await Run(task, Mint(_taskAuth, "g"), "task_one").WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Equal(0, prio.Yields);
    }

    [Fact]
    public async Task StepTimingsSplitYieldLockWaitExecuteAndOverhead()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromMilliseconds(300) };
        var (conv, task) = Brokers(prio);
        var timings = new List<StepTiming>();
        task.Timed += (_, _, t) => timings.Add(t);
        _t1.Hold = () => Task.Delay(50);
        await Run(conv, Mint(_convAuth), "conv_a");
        await Run(task, Mint(_taskAuth, "g"), "task_one");
        var t = Assert.Single(timings);
        Assert.True(t.YieldMs >= 150, $"yield {t.YieldMs}");           // waited out (most of) the grace period
        Assert.True(t.ExecuteMs >= 40, $"execute {t.ExecuteMs}");
        Assert.True(t.OverheadMs >= 0 && t.TotalMs >= t.YieldMs + t.ExecuteMs);
    }
}
