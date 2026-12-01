using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Ux;
using VoxStride.Core.Voice;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Final-perf (main CI run 46663593785: Windows task Pause p95 571.9 ms against the section 8 target "local cancel signal
/// observed by scheduler/broker within 250 ms p95"). Root causes: (1) the stop signal reached the running attempt only
/// after the task file had been written and flushed to disk under the service lock, and (2) <c>Cancel()</c> ran the
/// attempt's whole unwinding inline on the caller (the task center's UI thread). These tests make both conditions
/// extreme and deterministic (a disk flush that does not finish until the test says so; an unwinding that blocks) instead
/// of relying on a slow runner: they fail on the old code and pass only when the signal is independent of both.
/// </summary>
public sealed class PauseSignalStressTests
{
    /// <summary>A task file whose save of a paused/cancelled task blocks, like a disk flush on a busy machine.</summary>
    private sealed class SlowFlushStore : ITaskStore
    {
        private readonly InMemoryTaskStore _inner = new();
        public volatile bool Slow;
        public readonly ManualResetEventSlim Release = new(false);
        public Func<bool>? SignalSeenAtFlush;
        public bool? SeenAtFlush;
        public IReadOnlyList<TaskRecord> Load() => _inner.Load();
        public void Save(IReadOnlyList<TaskRecord> tasks)
        {
            if (Slow && tasks.Any(t => t.State is TaskState.Paused or TaskState.Cancelled))
            {
                SeenAtFlush ??= SignalSeenAtFlush?.Invoke();
                Release.Wait(TimeSpan.FromSeconds(5));
            }
            _inner.Save(tasks);
        }
    }

    /// <summary>Stands in for the AI round: waits until cancelled; its unwinding then blocks until the test lets it go.</summary>
    private sealed class BlockingPlanner : ITaskPlanner
    {
        public readonly TaskCompletionSource<CancellationToken> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim UnwindRelease = new(false);
        public volatile int UnwindThread;
        public volatile bool UnwindTimedOut;
        public bool BlockUnwind;
        public async Task<RunSummary> RunAsync(CommandEnvelope prompt, CancellationToken ct)
        {
            Started.TrySetResult(ct);
            // a pending read completed by a cancellation registration (the shape of a streaming provider request): its
            // continuation runs wherever the token is cancelled
            var pending = new TaskCompletionSource();
            using var reg = ct.Register(() => pending.TrySetCanceled(ct));
            try { await pending.Task; }
            catch (OperationCanceledException)
            {
                UnwindThread = Environment.CurrentManagedThreadId;
                if (BlockUnwind && !UnwindRelease.Wait(TimeSpan.FromSeconds(3))) UnwindTimedOut = true;
                throw;
            }
            return new RunSummary(true, "done");
        }
    }

    private static (TaskService Tasks, TaskRunner Runner, TaskRecord Task) Start(ITaskStore store, ITaskPlanner planner, ManualTime time)
    {
        var grants = new TaskGrantIssuer(time);
        var tasks = new TaskService(store, grants, time);
        var runner = new TaskRunner(tasks, new RunAuthority(time) { Exclusive = false }, planner, time);
        const string words = "keep tidying my notes in the background";
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], time.GetUtcNow(), InputMode.Typed, null, null);
        var t = tasks.Accept(cmd);
        tasks.Authorize(t.Id, grants.Issue(cmd, t.Id, ["files_create_document"], [Path.GetTempPath()], TimeSpan.FromMinutes(10)));
        runner.Start();
        return (tasks, runner, t);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("cancel")]
    public async Task The_stop_signal_reaches_the_running_attempt_before_the_task_file_is_flushed(string action)
    {
        var time = new ManualTime();
        var store = new SlowFlushStore();
        var planner = new BlockingPlanner();
        var (tasks, runner, task) = Start(store, planner, time);
        await using var _ = runner;
        var ct = await planner.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        store.SignalSeenAtFlush = () => ct.IsCancellationRequested;
        store.Slow = true;
        var commands = new TaskCommands(tasks, runner.Interrupt);
        var press = Task.Run(() => action == "pause" ? commands.Pause(task.Id) : commands.Cancel(task.Id));
        // the attempt sees its stop while the disk flush is still in progress (it never finishes on its own within 5 s)
        await Task.WhenAny(Task.Delay(Timeout.Infinite, ct), Task.Delay(TimeSpan.FromSeconds(4)));
        var seenBeforeFlushEnded = ct.IsCancellationRequested;
        store.Release.Set();
        var r = await press.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(r.Ok, r.Message);
        Assert.True(store.SeenAtFlush == true, "the attempt's token was not cancelled when the task file was being flushed");
        Assert.True(seenBeforeFlushEnded, "the stop signal waited for the durable save");
        Assert.Equal(action == "pause" ? TaskState.Paused : TaskState.Cancelled, tasks.Get(task.Id)!.State);   // still durable and final
        for (var i = 0; i < 500 && runner.IsAttemptRunning(task.Id); i++) await Task.Delay(10);
        Assert.False(runner.IsAttemptRunning(task.Id));
        Assert.Equal(action == "pause" ? TaskState.Paused : TaskState.Cancelled, tasks.Get(task.Id)!.State);   // the stopped attempt did not overwrite it
    }

    [Fact]
    public async Task Pausing_never_runs_the_attempts_unwinding_on_the_callers_thread()
    {
        var time = new ManualTime();
        var planner = new BlockingPlanner { BlockUnwind = true };
        var (tasks, runner, task) = Start(new InMemoryTaskStore(), planner, time);
        await using var _ = runner;
        await planner.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var commands = new TaskCommands(tasks, runner.Interrupt);
        // a dedicated thread stands in for the UI thread that handles the Pause button
        TaskCommandResult? r = null; var callerThread = 0; var returnedWhileUnwinding = false;
        var ui = new Thread(() =>
        {
            callerThread = Environment.CurrentManagedThreadId;
            r = commands.Pause(task.Id);
            returnedWhileUnwinding = !planner.UnwindRelease.IsSet && !planner.UnwindTimedOut;
        });
        ui.Start();
        Assert.True(ui.Join(TimeSpan.FromSeconds(10)));
        planner.UnwindRelease.Set();
        Assert.True(r is { Ok: true }, r?.Message);
        Assert.True(returnedWhileUnwinding, "Pause waited for the attempt to unwind (cancellation callbacks ran inline on the caller)");
        for (var i = 0; i < 500 && runner.IsAttemptRunning(task.Id); i++) await Task.Delay(10);
        Assert.False(planner.UnwindTimedOut);
        Assert.NotEqual(callerThread, planner.UnwindThread);
        Assert.Equal(TaskState.Paused, tasks.Get(task.Id)!.State);
    }
}
