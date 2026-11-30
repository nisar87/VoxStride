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

    public TaskService(ITaskStore store, TaskGrantIssuer grants, TimeProvider time)
    {
        _store = store; _grants = grants; _time = time;
        _tasks = store.Load().ToList();
    }

    public IReadOnlyList<TaskRecord> All() { lock (_gate) return _tasks.ToList(); }
    public TaskRecord? Get(Guid id) { lock (_gate) return _tasks.FirstOrDefault(t => t.Id == id); }

    /// <summary>Accepts a goal in the user's own committed words. The acknowledgement may only be spoken after this
    /// returns (the task is durably queued).</summary>
    public TaskRecord Accept(CommandEnvelope userCommand, int priority = 0, string? successPredicate = null)
    {
        if (userCommand.TranscriptHash != Execution.RunAuthority.HashTranscript(userCommand.FinalizedTranscript))
            throw new InvalidOperationException("The goal must be the user's committed words.");
        var now = _time.GetUtcNow();
        var t = new TaskRecord(Guid.NewGuid(), userCommand.FinalizedTranscript, userCommand.TranscriptHash, TaskState.Queued,
            Math.Clamp(priority, -10, 10), now, now, [], "Waiting to start.", null, successPredicate);
        Atomic(() => { _tasks.Add(t); return t; });
        Changed?.Invoke(t);
        return t;
    }

    /// <summary>Attaches a grant the user gave (from their own words) to a task, e.g. when it is accepted or after a restart.</summary>
    public void Authorize(Guid taskId, TaskGrant grant)
    {
        if (grant.TaskId != taskId) throw new ArgumentException("The grant is for another task.", nameof(grant));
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
        Changed?.Invoke(t);
    }

    /// <summary>May a step of this task run this tool and write these paths right now?</summary>
    public GrantDecision CheckWrite(Guid taskId, string tool, IEnumerable<string> writePaths)
    {
        TaskGrant? g;
        lock (_gate) _activeGrants.TryGetValue(taskId, out g);
        return _grants.Check(g, taskId, tool, writePaths);
    }

    /// <summary>The highest-priority queued task (oldest first among equals), moved to Running.</summary>
    public TaskRecord? StartNext()
    {
        var t = Atomic(() =>
        {
            var next = _tasks.Where(x => x.State == TaskState.Queued).OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedAt).FirstOrDefault();
            return next is null ? null : Move(next, TaskState.Running, "Working on it.");
        });
        if (t is not null) Changed?.Invoke(t);
        return t;
    }

    /// <summary>Records a finished step durably (checkpoint) before anything is reported about it.</summary>
    public TaskRecord Checkpoint(Guid taskId, StepReceipt receipt)
    {
        var t = Atomic(() =>
        {
            var cur = Require(taskId);
            if (cur.State != TaskState.Running) throw new InvalidOperationException($"A step can't be recorded while the task is {cur.State}.");
            return Replace(cur with { Receipts = [.. cur.Receipts, receipt], UpdatedAt = _time.GetUtcNow(), StatusNote = receipt.Summary });
        });
        Changed?.Invoke(t);
        return t;
    }

    public bool Pause(Guid taskId, string why = "Paused.") => TryMove(taskId, TaskState.Paused, why);
    public bool Cancel(Guid taskId, string why = "Cancelled.")
    {
        var ok = TryMove(taskId, TaskState.Cancelled, why);
        if (ok) { TaskGrant? g; lock (_gate) _activeGrants.Remove(taskId, out g); if (g is not null) _grants.Revoke(g.GrantId); }
        return ok;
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
            return valid ? Move(cur, TaskState.Queued, "Resumed.")
                         : Replace(cur with { State = TaskState.NeedsAttention, UpdatedAt = _time.GetUtcNow(), StatusNote = "Needs your OK to continue." });
        });
        if (t is null) return false;
        Changed?.Invoke(t);
        return t.State == TaskState.Queued;
    }

    public bool Complete(Guid taskId, string summary) => TryMove(taskId, TaskState.Completed, summary);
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
                    list.Add(Replace(t with
                    {
                        State = TaskState.NeedsAttention, UpdatedAt = _time.GetUtcNow(),
                        StatusNote = $"VoxStride restarted. {done} verified step(s) are kept; say continue to let me carry on.",
                    }));
                }
            }
            _activeGrants.Clear();
            return list;
        });
        foreach (var t in changed) Changed?.Invoke(t);
        return changed;
    }

    /// <summary>One plain sentence for voice status, built only from stored evidence.</summary>
    public string Describe(Guid taskId)
    {
        var t = Get(taskId);
        if (t is null) return "I don't have that task.";
        var verified = t.VerifiedSoFar.Count;
        var unconfirmed = t.Receipts.Count(r => !r.Verified && r.Outcome is ToolOutcome.Success or ToolOutcome.Partial);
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
        var steps = verified == 0 && unconfirmed == 0 ? "no steps finished yet"
            : $"{verified} step(s) done and checked" + (unconfirmed > 0 ? $", {unconfirmed} done but not checked" : "");
        return $"\"{Short(t.Goal)}\" is {state}: {steps}." + (t.StatusNote is { Length: > 0 } n ? " " + n : "");
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..57] + "…";

    private bool TryMove(Guid taskId, TaskState to, string note)
    {
        var t = Atomic(() =>
        {
            var cur = _tasks.FirstOrDefault(x => x.Id == taskId);
            return cur is null || !TaskStates.CanMove(cur.State, to) ? null : Move(cur, to, note);
        });
        if (t is null) return false;
        Changed?.Invoke(t);
        return true;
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

    private TaskRecord Require(Guid id) => _tasks.FirstOrDefault(t => t.Id == id) ?? throw new KeyNotFoundException("No such task.");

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
