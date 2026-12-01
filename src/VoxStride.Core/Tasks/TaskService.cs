using VoxStride.Contracts;

namespace VoxStride.Core.Tasks;

/// <summary>
/// Durable queue and lifecycle of delegated tasks (master plan U2, slice 1). It owns state transitions, checkpoints,
/// grants and restart recovery; planning and step execution are attached in the next slice and always run through
/// <c>ToolBroker</c>. Every change is persisted before it is announced. A task never replays an effect on its own: after a
/// restart, work that was running needs the user's fresh OK before it may write again.
/// </summary>
public sealed class TaskService
{
    private readonly ITaskStore _store;
    private readonly TaskGrantIssuer _grants;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<TaskRecord> _tasks;
    private readonly Dictionary<Guid, TaskGrant> _activeGrants = new();

    /// <summary>Raised after a change is durable. Progress notices are system messages, never treated as user speech.</summary>
    public event Action<TaskRecord>? Changed;

    /// <summary>
    /// Raised the moment a task is paused or cancelled in memory, BEFORE the change is written to disk (master plan section 8:
    /// the local stop signal must reach the scheduler within 250 ms p95; a durable save with a disk flush can take far longer
    /// on a busy Windows machine, CI run 46663593785). Only a stop signal: it can only reduce work, so it is safe before
    /// persistence (if the save fails, the task goes back to its previous state and its stopped attempt concludes as
    /// "stopped before it finished"). Handlers run under the service lock and must not block or call back into this
    /// service (TaskRunner.Interrupt only requests cancellation; the attempt unwinds on the thread pool).
    /// </summary>
    public event Action<Guid>? StopRequested;

    public TaskService(ITaskStore store, TaskGrantIssuer grants, TimeProvider time)
    {
        _store = store; _grants = grants; _time = time;
        _tasks = store.Load().ToList();
    }

    public IReadOnlyList<TaskRecord> All() { lock (_gate) return _tasks.ToList(); }
    public TaskRecord? Get(Guid id) { lock (_gate) return _tasks.FirstOrDefault(t => t.Id == id); }

    /// <summary>Accepts a goal in the user's own committed words. The acknowledgement may only be spoken after this
    /// returns (the task is durably queued).</summary>
    public TaskRecord Accept(CommandEnvelope userCommand, int priority = 0, string? successPredicate = null, string? workflow = null, IReadOnlyDictionary<string, string>? workflowArgs = null)
    {
        if (userCommand.TranscriptHash != Execution.RunAuthority.HashTranscript(userCommand.FinalizedTranscript))
            throw new InvalidOperationException("The goal must be the user's committed words.");
        var now = _time.GetUtcNow();
        var t = new TaskRecord(Guid.NewGuid(), userCommand.FinalizedTranscript, userCommand.TranscriptHash, TaskState.Queued,
            Math.Clamp(priority, -10, 10), now, now, [], "Waiting to start.", null, successPredicate, null, workflow,
            workflowArgs is null ? null : new Dictionary<string, string>(workflowArgs, StringComparer.Ordinal));
        Atomic(() => { _tasks.Add(t); return t; });
        Raise(t);
        return t;
    }

    /// <summary>Attaches a grant the user gave (from their own words) to a task, e.g. when it is accepted or after a restart.</summary>
    public void Authorize(Guid taskId, TaskGrant grant)
    {
        if (grant.TaskId != taskId) throw new ArgumentException("The grant is for another task.", nameof(grant));
        if (_grants.Check(grant, taskId, "", []) is not (GrantDecision.Allowed or GrantDecision.ToolNotGranted))
            throw new ArgumentException("That grant is not valid (expired, revoked, from an earlier session or not issued here).", nameof(grant));
        TaskGrant? old = null;
        var t = Atomic(() =>
        {
            var cur = Require(taskId);
            if (TaskStates.IsTerminal(cur.State)) throw new InvalidOperationException("The task has finished.");
            _activeGrants.TryGetValue(taskId, out old);
            _activeGrants[taskId] = grant;
            cur = Replace(cur with { GrantId = grant.GrantId, UpdatedAt = _time.GetUtcNow() });
            return cur.State == TaskState.NeedsAttention ? Move(cur, TaskState.Queued, "You said to continue.") : cur;
        });
        if (old is not null && old.GrantId != grant.GrantId) _grants.Revoke(old.GrantId);
        Raise(t);
    }

    /// <summary>May a step of this task run this tool and write these paths right now?</summary>
    public GrantDecision CheckWrite(Guid taskId, string tool, IEnumerable<string> writePaths)
    {
        lock (_gate)
        {
            // only a running task may write: a paused, waiting or finished task is refused even with a valid grant
            var t = _tasks.FirstOrDefault(x => x.Id == taskId);
            if (t is null || t.State != TaskState.Running || !_activeGrants.TryGetValue(taskId, out var g)) return GrantDecision.NoGrant;
            return _grants.Check(g, taskId, tool, writePaths);
        }
    }

    /// <summary>The highest-priority queued task (oldest first among equals), moved to Running.</summary>
    public TaskRecord? StartNext(Func<Guid, bool>? eligible = null)
    {
        var t = Atomic(() =>
        {
            // a task without a grant has nothing it may do: it stays queued until the user's words authorize it
            var next = _tasks.Where(x => x.State == TaskState.Queued && x.GrantId is not null && _activeGrants.ContainsKey(x.Id) && (eligible?.Invoke(x.Id) ?? true)).OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedAt).FirstOrDefault();
            return next is null ? null : Move(next, TaskState.Running, "Working on it.");
        });
        if (t is not null) Raise(t);
        return t;
    }

    /// <summary>Records a finished step durably (checkpoint) before anything is reported about it.</summary>
    public TaskRecord Checkpoint(Guid taskId, StepReceipt receipt)
    {
        var t = Atomic(() =>
        {
            var cur = Require(taskId);
            if (cur.State != TaskState.Running) throw new InvalidOperationException($"A step can't be recorded while the task is {cur.State}.");
            return Replace(cur with { Receipts = [.. cur.Receipts, receipt], UpdatedAt = _time.GetUtcNow() });
        });
        Raise(t);
        return t;
    }

    /// <summary>Adds an instruction in the user's own committed words; progress so far is kept.</summary>
    public TaskRecord AddInstruction(Guid taskId, CommandEnvelope userCommand)
    {
        if (userCommand.TranscriptHash != Execution.RunAuthority.HashTranscript(userCommand.FinalizedTranscript))
            throw new InvalidOperationException("An instruction must be the user's committed words.");
        var t = Atomic(() =>
        {
            var cur = Require(taskId);
            if (TaskStates.IsTerminal(cur.State)) throw new InvalidOperationException("The task has finished.");
            return Replace(cur with { Instructions = [.. cur.AllInstructions, userCommand.FinalizedTranscript], UpdatedAt = _time.GetUtcNow() });
        });
        Raise(t);
        return t;
    }

    public bool SetPriority(Guid taskId, int priority)
    {
        var t = Atomic(() => _tasks.FirstOrDefault(x => x.Id == taskId) is { } cur && !TaskStates.IsTerminal(cur.State)
            ? Replace(cur with { Priority = Math.Clamp(priority, -10, 10), UpdatedAt = _time.GetUtcNow() }) : null);
        if (t is null) return false;
        Raise(t);
        return true;
    }

    public bool Pause(Guid taskId, string why = "Paused.") => TryMove(taskId, TaskState.Paused, why);
    /// <summary>A running task goes back to the queue (new instruction); its receipts and grant are kept.</summary>
    public bool Requeue(Guid taskId, string why) => Get(taskId)?.State == TaskState.Running && TryMove(taskId, TaskState.Queued, why);
    public bool Cancel(Guid taskId, string why = "Cancelled.") => TryMove(taskId, TaskState.Cancelled, why);

    /// <summary>U11-D: would <see cref="Resume"/> re-queue this task with its existing grant (read-only check; changes nothing)?
    /// The local "resume it" route only acts when this is true; otherwise the user's words go to the normal turn, which
    /// can give a fresh OK.</summary>
    public bool CanResumeWithExistingGrant(Guid taskId)
    {
        lock (_gate)
        {
            var cur = _tasks.FirstOrDefault(x => x.Id == taskId);
            return cur is { State: TaskState.Paused } && _activeGrants.TryGetValue(taskId, out var g)
                && _grants.Check(g, taskId, "", []) is GrantDecision.Allowed or GrantDecision.ToolNotGranted;
        }
    }

    /// <summary>Resumes a paused task. Without a grant that is still valid it needs the user's OK first.</summary>
    public bool Resume(Guid taskId)
    {
        var t = Atomic(() =>
        {
            var cur = _tasks.FirstOrDefault(x => x.Id == taskId);
            if (cur is null || cur.State != TaskState.Paused) return null;
            _activeGrants.TryGetValue(taskId, out var g);
            var valid = g is not null && _grants.Check(g, taskId, "", []) is GrantDecision.Allowed or GrantDecision.ToolNotGranted;
            return valid ? Move(cur, TaskState.Queued, "Resumed.") : Move(cur, TaskState.NeedsAttention, "Needs your OK to continue.");
        });
        if (t is null) return false;
        Raise(t);
        return t.State == TaskState.Queued;
    }

    /// <summary>Completion needs evidence: at least one verified step. The planner cannot declare success on its own.</summary>
    public bool Complete(Guid taskId, string summary)
    {
        lock (_gate) if (_tasks.FirstOrDefault(x => x.Id == taskId) is not { } t || t.VerifiedSoFar.Count == 0) return false;
        return TryMove(taskId, TaskState.Completed, summary);
    }
    public bool Fail(Guid taskId, string why) => TryMove(taskId, TaskState.Failed, why);
    public bool NeedAttention(Guid taskId, string why) => TryMove(taskId, TaskState.NeedsAttention, why);

    /// <summary>
    /// After an app restart (or crash): nothing resumes on its own and nothing is replayed. Running work, and queued work
    /// that was already authorized, waits for the user's fresh OK; grants from the earlier session are void anyway.
    /// Returns the tasks that need attention so the user can be told once.
    /// </summary>
    public IReadOnlyList<TaskRecord> RecoverAfterRestart()
    {
        var changed = Atomic(() =>
        {
            var list = new List<TaskRecord>();
            foreach (var t in _tasks.ToList())
            {
                if (t.State == TaskState.Running || (t.State == TaskState.Queued && t.GrantId is not null))
                {
                    var done = t.VerifiedSoFar.Count;
                    list.Add(Move(t, TaskState.NeedsAttention, $"VoxStride restarted. {done} verified step(s) are kept; say continue to let me carry on."));
                }
            }
            _activeGrants.Clear();
            return list;
        });
        foreach (var t in changed) Raise(t);
        return changed;
    }

    /// <summary>One plain sentence for voice status, built only from stored evidence.</summary>
    public string Describe(Guid taskId)
    {
        var t = Get(taskId);
        if (t is null) return "I don't have that task.";
        int Count(params ExecutionStatus[] s) => t.Receipts.Count(r => s.Contains(r.Status));
        var state = t.State switch
        {
            TaskState.Queued => "waiting to start",
            TaskState.Running => "in progress",
            TaskState.Paused => "paused",
            TaskState.NeedsAttention => "waiting for you",
            TaskState.Completed => "done",
            TaskState.Failed => "stopped",
            _ => "cancelled",
        };
        var parts = new List<string>();
        if (Count(ExecutionStatus.Verified) is > 0 and var ok) parts.Add($"{ok} change(s) done and verified");
        if (Count(ExecutionStatus.Completed) is > 0 and var rd) parts.Add($"{rd} information step(s) completed");
        if (Count(ExecutionStatus.PartiallyCompleted) is > 0 and var pc) parts.Add($"{pc} partly done");
        if (Count(ExecutionStatus.Unverified) is > 0 and var uv) parts.Add($"{uv} attempted but not verified");
        if (Count(ExecutionStatus.Failed) is > 0 and var fl) parts.Add($"{fl} failed");
        if (Count(ExecutionStatus.Cancelled) is > 0 and var cn) parts.Add($"{cn} cancelled");
        var steps = parts.Count == 0 ? "no steps finished yet" : string.Join(", ", parts);
        // evidence only: counts from receipts and the state; free text from callers or models is not repeated here
        return $"\"{Short(t.Goal)}\" is {state}: {steps}." + (t.State == TaskState.NeedsAttention ? " It needs your OK to continue." : "");
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..57] + "…";

    private bool TryMove(Guid taskId, TaskState to, string note)
    {
        TaskGrant? dropped = null;
        var t = Atomic(() =>
        {
            var cur = _tasks.FirstOrDefault(x => x.Id == taskId);
            if (cur is null || !TaskStates.CanMove(cur.State, to)) return null;
            if (TaskStates.IsTerminal(to)) _activeGrants.Remove(taskId, out dropped);   // a finished task can never write again
            var moved = Move(cur, to, note);
            if (to is TaskState.Paused or TaskState.Cancelled) SignalStop(taskId);       // before the disk flush, not after it
            return moved;
        });
        if (t is null) return false;
        if (dropped is not null) _grants.Revoke(dropped.GrantId);                       // before anyone hears about it
        Raise(t);
        return true;
    }

    private void SignalStop(Guid taskId)
    {
        foreach (var h in StopRequested?.GetInvocationList() ?? [])
        {
            try { ((Action<Guid>)h)(taskId); }
            catch (Exception ex) { Log.Warn("tasks", "a stop listener failed", ex); }
        }
    }

    private TaskRecord Move(TaskRecord t, TaskState to, string note)
    {
        if (!TaskStates.CanMove(t.State, to)) throw new InvalidOperationException($"A task can't go from {t.State} to {to}.");
        return Replace(t with { State = to, UpdatedAt = _time.GetUtcNow(), StatusNote = note });
    }

    private TaskRecord Replace(TaskRecord t)
    {
        var i = _tasks.FindIndex(x => x.Id == t.Id);
        _tasks[i] = t;
        return t;
    }

    /// <summary>Notifies listeners; a failing listener is logged and never undoes or blocks the change.</summary>
    private void Raise(TaskRecord t)
    {
        foreach (var h in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action<TaskRecord>)h)(t); }
            catch (Exception ex) { Log.Warn("tasks", "a task listener failed", ex); }
        }
    }

    private TaskRecord Require(Guid id) => _tasks.FirstOrDefault(t => t.Id == id) ?? throw new KeyNotFoundException("No such task.");

    /// <summary>Memory keeps what disk keeps: every unfinished task and the newest finished ones.</summary>
    private void TrimFinished()
    {
        var finished = _tasks.Where(x => TaskStates.IsTerminal(x.State)).OrderByDescending(x => x.UpdatedAt).Skip(JsonFileTaskStore.KeepFinished).Select(x => x.Id).ToHashSet();
        if (finished.Count > 0) _tasks.RemoveAll(x => finished.Contains(x.Id));
    }

    /// <summary>Applies a change and saves it; if saving fails, memory goes back to what is on disk and the error surfaces.</summary>
    private T Atomic<T>(Func<T> change)
    {
        lock (_gate)
        {
            var tasks = _tasks.ToList();
            var grants = new Dictionary<Guid, TaskGrant>(_activeGrants);
            try
            {
                var r = change();
                TrimFinished();
                _store.Save(_tasks);
                return r;
            }
            catch
            {
                _tasks.Clear(); _tasks.AddRange(tasks);
                _activeGrants.Clear(); foreach (var kv in grants) _activeGrants[kv.Key] = kv.Value;
                throw;
            }
        }
    }
}
