using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Voice;

namespace VoxStride.Core.Tasks;

/// <summary>Runs one attempt at a task: plans and executes tool steps through the task broker. The default implementation
/// is the existing RunCoordinator planner loop, constructed without speech so tasks never take the voice.</summary>
public interface ITaskPlanner
{
    Task<RunSummary> RunAsync(CommandEnvelope prompt, CancellationToken ct);
}

/// <summary>
/// Executes delegated tasks in the background (U2). Each attempt is a planner run under a task authority that is separate
/// from conversation turns, gated by the task's grant, with desktop locks shared with everything else. Every step is
/// checkpointed as a receipt as soon as it is journaled. Pausing or adding an instruction stops the current attempt at the
/// next step boundary; the next attempt starts from the goal, the user's instructions and the evidence so far, and is told
/// never to repeat a verified step or an unverified one without checking first. Nothing runs without a valid grant.
/// </summary>
public sealed class TaskRunner : IAsyncDisposable
{
    private readonly TaskService _tasks;
    private readonly RunAuthority _taskAuthority;
    private readonly ITaskPlanner _planner;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<Guid, Guid> _taskOfCommand = new();         // attempt command id -> task
    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cts, Task Run)> _running = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentDictionary<Guid, byte> _requeueAfterStop = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    /// <summary>At most this many tasks run at once (desktop locks still serialise conflicting steps).</summary>
    public int MaxConcurrent { get; init; } = 2;

    public TaskRunner(TaskService tasks, RunAuthority taskAuthority, ITaskPlanner planner, TimeProvider time)
    {
        if (taskAuthority.Exclusive) throw new ArgumentException("Tasks need their own non-exclusive authority.", nameof(taskAuthority));
        _tasks = tasks; _taskAuthority = taskAuthority; _planner = planner; _time = time;
        _tasks.Changed += _ => _wake.Release();
    }

    /// <summary>The gate for the task broker: a step may run only for a running task whose grant allows this tool and
    /// these paths. Model output cannot widen it.</summary>
    public (string Code, string Message)? Gate(RunAuthorization auth, string tool, JsonObject args, bool mutates, Func<string, JsonObject, IEnumerable<string>> writePaths)
    {
        if (_taskAuthority.CommandOf(auth.RunId) is not { } cmd || !_taskOfCommand.TryGetValue(cmd.CommandId, out var taskId))
            return ("task_unknown", "This step doesn't belong to a running task.");
        var d = _tasks.CheckWrite(taskId, tool, mutates ? writePaths(tool, args) : []);
        if (d == GrantDecision.ToolNotGranted && !mutates) return null;           // reads stay inside the grant's tools only when they change things
        return d == GrantDecision.Allowed ? null : ("task_grant_" + d.ToString().ToLowerInvariant(), Explain(d));
    }

    private static string Explain(GrantDecision d) => d switch
    {
        GrantDecision.ToolNotGranted => "That kind of action isn't part of what you asked this task to do.",
        GrantDecision.OutsideWriteRoots => "That's outside the folders you gave this task.",
        GrantDecision.Expired => "The task's permission has expired; say continue to renew it.",
        _ => "The task isn't allowed to change anything right now.",
    };

    /// <summary>Checkpoint: called for every step the task broker finishes.</summary>
    public void OnStepCompleted(RunAuthorization auth, ToolRequest request, ToolResult result, bool mutates)
    {
        if (_taskAuthority.CommandOf(auth.RunId) is not { } cmd || !_taskOfCommand.TryGetValue(cmd.CommandId, out var taskId)) return;
        if (_tasks.Get(taskId)?.State != TaskState.Running) return;
        var receipt = new StepReceipt(request.StepId, request.ToolName, result.Outcome, result.Verified,
            Trim(result.Message ?? result.ErrorCode ?? request.ToolName), result.ChangedResources, result.RollbackRef, _time.GetUtcNow(), mutates);
        try { _tasks.Checkpoint(taskId, receipt); }
        catch (Exception ex) { Log.Warn("tasks", "step checkpoint failed", ex); }
    }

    public void Start() => _loop ??= Task.Run(() => LoopAsync(_stop.Token));

    /// <summary>Applies a new instruction to a running task: stops the current attempt and starts again from the evidence.</summary>
    public void RestartWithInstruction(Guid taskId)
    {
        if (_tasks.Get(taskId)?.State != TaskState.Running) return;   // a queued or paused task picks it up when it next starts
        _requeueAfterStop[taskId] = 0;                                 // the attempt requeues itself once it has fully stopped
        Interrupt(taskId);
    }

    /// <summary>Signals the current attempt of a task to stop (pause, cancel, new instruction). Never waits: the voice
    /// conversation is not held up, and the task's state has already changed, so no new write can start.</summary>
    public void Interrupt(Guid taskId)
    {
        if (_running.TryGetValue(taskId, out var r)) try { r.Cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>For tests and shutdown: is an attempt of this task still running?</summary>
    public bool IsAttemptRunning(Guid taskId) => _running.ContainsKey(taskId);

    private async Task LoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            // a task whose previous attempt is still stopping is never started twice
            while (_running.Count < MaxConcurrent && _tasks.StartNext(id => !_running.ContainsKey(id)) is { } t)
            {
                var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                _running[t.Id] = (cts, Task.Run(() => AttemptAsync(t, cts.Token)));
            }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(5), stop); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task AttemptAsync(TaskRecord task, CancellationToken ct)
    {
        var verifiedBefore = task.VerifiedSoFar.Count;
        var prompt = Compose(task);
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), prompt, RunAuthority.HashTranscript(prompt), "en-US", [], _time.GetUtcNow(), InputMode.Typed, null, null);
        _taskOfCommand[cmd.CommandId] = task.Id;
        RunSummary? summary = null;
        try { summary = await _planner.RunAsync(cmd, ct); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("tasks", "task attempt threw", ex); }
        finally
        {
            _taskOfCommand.TryRemove(cmd.CommandId, out _);
            if (_running.TryRemove(task.Id, out var r)) r.Cts.Dispose();
            _wake.Release();
        }

        var now = _tasks.Get(task.Id);
        if (now is null || now.State != TaskState.Running) return;                 // paused or cancelled meanwhile
        if (_requeueAfterStop.TryRemove(task.Id, out _)) { _tasks.Requeue(task.Id, "Taking your new instruction into account."); return; }
        if (ct.IsCancellationRequested) { _tasks.NeedAttention(task.Id, "Stopped before it finished."); return; }
        var progressed = now.VerifiedSoFar.Count > verifiedBefore;
        var anyUnverified = now.Receipts.Skip(task.Receipts.Count).Any(x => x.Status == ExecutionStatus.Unverified);
        if (summary is { Success: true } && progressed && !anyUnverified)
        {
            if (!_tasks.Complete(task.Id, "Finished; every change was verified.")) _tasks.NeedAttention(task.Id, "Finished, but nothing was verified.");
        }
        else if (summary is null)
            _tasks.NeedAttention(task.Id, "The AI service didn't respond (offline, busy or rate-limited). Say continue to try again.");
        else if (anyUnverified)
            _tasks.NeedAttention(task.Id, "Some actions were attempted but their outcome could not be verified. Please check, then say continue.");
        else
            // never retried automatically: an attempt without verified progress stops safely and waits for the user
            _tasks.NeedAttention(task.Id, progressed ? "I couldn't finish this attempt; what's done so far is kept." : "I'm not making progress on this, so I've stopped. Tell me how you'd like to proceed.");
    }

    /// <summary>The attempt's instruction: the user's goal and later instructions (their words) plus the evidence so far.</summary>
    internal static string Compose(TaskRecord t)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Background task (the user is not waiting on this conversation; do not ask questions unless you must, keep going).");
        sb.AppendLine("Goal, in the user's words: " + t.Goal);
        foreach (var i in t.AllInstructions) sb.AppendLine("Later instruction from the user: " + i);
        var done = t.Receipts.Where(r => r.Status is ExecutionStatus.Verified or ExecutionStatus.Completed or ExecutionStatus.PartiallyCompleted).ToList();
        var unverified = t.Receipts.Where(r => r.Status == ExecutionStatus.Unverified).ToList();
        if (done.Count > 0) { sb.AppendLine("Already done and verified — never repeat these:"); foreach (var r in done.TakeLast(40)) sb.AppendLine($"- {r.Tool}: {r.Summary}"); }
        if (unverified.Count > 0) { sb.AppendLine("Attempted, outcome not verified — check the current state before doing any of these again:"); foreach (var r in unverified.TakeLast(20)) sb.AppendLine($"- {r.Tool}: {r.Summary}"); }
        sb.Append("Finish only when the goal is met and you have checked it.");
        return sb.ToString();
    }

    private static string Trim(string s) => s.Length <= 300 ? s : s[..297] + "…";

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        foreach (var r in _running.Values) r.Cts.Cancel();
        if (_loop is not null) try { await _loop.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { }
    }
}

/// <summary>The existing planner/tool loop as a task planner: a fresh RunCoordinator per attempt (it tracks one active
/// run per instance), built without speech so a background task never takes the voice.</summary>
public sealed class RunCoordinatorTaskPlanner(Func<VoxStride.Core.Agent.RunCoordinator> create) : ITaskPlanner
{
    public Task<RunSummary> RunAsync(CommandEnvelope prompt, CancellationToken ct) => create().RunAsync(prompt, ct);
}
