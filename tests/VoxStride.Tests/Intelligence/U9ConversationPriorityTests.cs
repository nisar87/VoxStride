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
    private sealed class DeskTool(string name, ConcurrentQueue<string> order, bool mutates = true) : ToolBase
    {
        public Func<Task>? Hold { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ToolDefinition Definition { get; } = new(name, "test tool", Schema.Object(), mutates ? RiskTier.LowReversible : RiskTier.Read, mutates);
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            order.Enqueue(name + ":start");
            Started.TrySetResult();
            if (Hold is { } h) await h();
            order.Enqueue(name + ":end");
            return ToolResult.Ok(new JsonObject(), "Done.", true);
        }
    }

    private readonly ConcurrentQueue<string> _order = new();
    private readonly ToolRegistry _reg = new();
    private readonly DeskTool _a, _b, _t1, _t2, _files, _research;
    private readonly ResourceLocks _locks = new();
    private readonly RunAuthority _convAuth = new(TimeProvider.System);
    private readonly RunAuthority _taskAuth = new(TimeProvider.System) { Exclusive = false };

    public U9ConversationPriorityTests()
    {
        _a = new("conv_a", _order); _b = new("conv_b", _order); _t1 = new("task_one", _order); _t2 = new("task_two", _order);
        _files = new("files_list", _order, mutates: false); _research = new("web_research", _order, mutates: false);
        _reg.Add(_a).Add(_b).Add(_t1).Add(_t2).Add(_files).Add(_research);
    }

    /// <summary>The test tools type (keyboard, exclusive); the real file and research tools keep their real claims.</summary>
    private static IReadOnlyList<ResourceClaim> Claims(string tool, JsonObject args, bool mutates) =>
        tool is "files_list" or "web_research" ? DesktopResources.ClaimsFor(tool, args, mutates) : [new ResourceClaim(ResourceClaim.ForegroundInput, ResourceAccess.Write)];

    private (ToolBroker Conv, ToolBroker Task) Brokers(ConversationPriority? priority, int convLockWaitMs = 5000) => (
        new ToolBroker(_reg, _convAuth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System)
            { Locks = _locks, LockWaitTimeout = TimeSpan.FromMilliseconds(convLockWaitMs), ClaimsFor = Claims, Priority = priority },
        new ToolBroker(_reg, _taskAuth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System)
            { Locks = _locks, ClaimsFor = Claims, Priority = priority, YieldToConversation = true });

    private static RunAuthorization Mint(RunAuthority a, string text = "type it")
    {
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], DateTimeOffset.UtcNow, InputMode.Live, null, null);
        return a.Mint(cmd, ["conv_a", "conv_b", "task_one", "task_two", "files_list", "web_research"], TimeSpan.FromMinutes(5));
    }

    private static Task<ToolResult> Run(ToolBroker b, RunAuthorization auth, string tool, CancellationToken ct = default) =>
        b.DispatchAsync(new ToolRequest(Guid.Empty, tool, Guid.NewGuid().ToString(), 1, tool, []), auth, ct);

    private static async Task Until(Func<bool> c) { for (var i = 0; i < 1000 && !c(); i++) await Task.Delay(10); Assert.True(c(), "condition not reached"); }

    /// <summary>A two-step conversation turn (step, model round trip, step): the task may not slip a keyboard step in
    /// between. Grace is long (60 s), so scheduler delays can't end it; the turn's end releases the task instead.</summary>
    [Fact]
    public async Task ATaskStepWaitsBetweenTwoStepsOfTheSameConversationTurn()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(60) };
        var (conv, task) = Brokers(prio);
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");

        Assert.Equal(ToolOutcome.Success, (await Run(conv, c, "conv_a")).Outcome);
        var taskStep = Run(task, t, "task_one");                    // the task's next step boundary, right after the conversation's step
        await Until(() => prio.Waiting == 1);                       // deterministic: the task step is yielding
        Assert.False(_t1.Started.Task.IsCompleted);
        var b = await Run(conv, c, "conv_b").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ToolOutcome.Success, b.Outcome);               // not "desktop_busy"
        Assert.False(_t1.Started.Task.IsCompleted);                 // still inside the grace: still waiting
        prio.EndTurn();                                             // the conversation's reply is done
        Assert.Equal(ToolOutcome.Success, (await taskStep.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
        Assert.Equal("conv_a:start conv_a:end conv_b:start conv_b:end task_one:start task_one:end", string.Join(" ", _order));
        Assert.Equal(1, prio.Yields);
    }

    /// <summary>The old behaviour (no priority) fails this: the task grabs the keyboard between the conversation's steps.</summary>
    [Fact]
    public async Task WithoutPriorityTheConversationWasRefusedAsBusy()
    {
        var (conv, task) = Brokers(null, convLockWaitMs: 300);
        var taskGate = new TaskCompletionSource();
        _t1.Hold = () => taskGate.Task;
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");
        await Run(conv, c, "conv_a");
        var taskStep = Run(task, t, "task_one");
        await _t1.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var b = await Run(conv, c, "conv_b");
        Assert.Equal("desktop_busy", b.ErrorCode);
        taskGate.SetResult();
        await taskStep;
    }

    /// <summary>Honest limit (review 2): priority never interrupts a running task step, so if that one step holds the
    /// keyboard longer than the conversation's lock wait, the conversation is still refused as busy (nothing done).</summary>
    [Fact]
    public async Task ATaskStepAlreadyHoldingTheKeyboardLongerThanTheWaitStillMakesTheConversationBusy()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(60) };
        var (conv, task) = Brokers(prio, convLockWaitMs: 300);
        var gate = new TaskCompletionSource();
        _t1.Hold = () => gate.Task;
        var t = Mint(_taskAuth, "background goal");
        var step = Run(task, t, "task_one");
        await _t1.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var r = await Run(conv, Mint(_convAuth), "conv_a");
        Assert.Equal("desktop_busy", r.ErrorCode);
        Assert.DoesNotContain("conv_a:start", _order);
        gate.SetResult();
        Assert.Equal(ToolOutcome.Success, (await step).Outcome);
    }

    [Fact]
    public async Task ARunningTaskStepFinishesThenTheWaitingConversationGoesBeforeTheTasksNextStep()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(60) };
        var (conv, task) = Brokers(prio);
        var gate = new TaskCompletionSource();
        _t1.Hold = () => gate.Task;
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");
        var step1 = Run(task, t, "task_one");
        await _t1.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var convStep = Run(conv, c, "conv_a");                      // waits for the keyboard (task step 1 holds it)
        await Until(() => prio.ConversationActive);
        var step2 = Run(task, t, "task_two");                       // the task's next step boundary: must yield
        await Until(() => prio.Waiting == 1);
        gate.SetResult();                                           // step 1 is never interrupted; it finishes
        Assert.Equal(ToolOutcome.Success, (await convStep.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
        Assert.False(_t2.Started.Task.IsCompleted);                 // grace: the conversation may need the keyboard again
        prio.EndTurn();
        await Task.WhenAll(step1, step2).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("task_one:start task_one:end conv_a:start conv_a:end task_two:start task_two:end", string.Join(" ", _order));
    }

    [Fact]
    public async Task AYieldingTaskStepCanBeCancelledAndDoesNothing()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(60) };
        var (conv, task) = Brokers(prio);
        var c = Mint(_convAuth); var t = Mint(_taskAuth, "background goal");
        await Run(conv, c, "conv_a");
        using var cts = new CancellationTokenSource();
        var step = Run(task, t, "task_one", cts.Token);
        await Until(() => prio.Waiting == 1);
        cts.Cancel();
        var r = await step.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", r.ErrorCode);
        Assert.False(_t1.Started.Task.IsCompleted);
        Assert.True(_locks.AllIdle);
        Assert.Equal(0, prio.Waiting);
    }

    /// <summary>Review 3: only conflicting interactive claims count. A conversation file read takes no lease, and a task's
    /// private-reader research never waits for a conversation keyboard step either.</summary>
    [Fact]
    public async Task NonConflictingStepsNeverWait()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.FromSeconds(60) };
        var (conv, task) = Brokers(prio);
        Assert.Equal(ToolOutcome.Success, (await Run(conv, Mint(_convAuth), "files_list")).Outcome);   // files:user read: no lease
        Assert.False(prio.ConversationActive);
        Assert.Equal(ToolOutcome.Success, (await Run(task, Mint(_taskAuth, "g"), "task_one").WaitAsync(TimeSpan.FromSeconds(5))).Outcome); // even a keyboard step
        Assert.Equal(0, prio.Yields);

        Assert.Equal(ToolOutcome.Success, (await Run(conv, Mint(_convAuth), "conv_a")).Outcome);       // keyboard: lease + grace
        Assert.Equal(ToolOutcome.Success, (await Run(task, Mint(_taskAuth, "g"), "web_research").WaitAsync(TimeSpan.FromSeconds(5))).Outcome); // web:reader: no conflict
        Assert.Equal(0, prio.Yields);
        Assert.True(prio.ShouldYield([ResourceClaim.Foreground()]));                                   // but a keyboard step would wait
        Assert.False(prio.ShouldYield([new ResourceClaim(DesktopResources.UserFiles, ResourceAccess.Write)]));
    }

    [Fact]
    public async Task StepTimingsSplitYieldLockWaitExecuteAndOverhead()
    {
        var prio = new ConversationPriority { Grace = TimeSpan.Zero };
        var (_, task) = Brokers(prio);
        var timings = new List<StepTiming>();
        task.Timed += (_, _, t) => timings.Add(t);
        var lease = prio.Enter([ResourceClaim.Foreground()]);       // a conversation step is using the keyboard
        var step = Run(task, Mint(_taskAuth, "g"), "task_one");
        await Until(() => prio.Waiting == 1);
        var held = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(100);
        var minYield = held.Elapsed.TotalMilliseconds;               // the step was already waiting before this interval began
        lease!.Dispose();
        await step.WaitAsync(TimeSpan.FromSeconds(5));
        var t = Assert.Single(timings);
        Assert.True(t.YieldMs >= minYield, $"yield {t.YieldMs} < {minYield}");
        Assert.True(t.TotalMs >= t.YieldMs + t.ExecuteMs + t.VerifyMs && t.OverheadMs >= 0);
    }
}
