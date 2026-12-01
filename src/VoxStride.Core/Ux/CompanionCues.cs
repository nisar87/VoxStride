using VoxStride.Core.Tasks;

namespace VoxStride.Core.Ux;

/// <summary>What background work the companion shows next to its conversation state (U10).</summary>
public enum BackgroundCueKind { None, Working, AwaitingApproval, Partial, Error }

/// <summary>A quiet status line for background work. Never spoken, never a gesture: the companion only changes its status
/// text and light, so it doesn't distract while the user works (the existing quiet rules for speech stay unchanged).</summary>
public sealed record BackgroundCue(BackgroundCueKind Kind, string Text, Guid? TaskId = null)
{
    public static readonly BackgroundCue None = new(BackgroundCueKind.None, "");
}

/// <summary>
/// Companion states from verified events only (U10): "working" only while a task step is actually executing
/// (<see cref="ActiveSteps"/>), "awaiting approval" only while an approval is really pending, partial/error only from a
/// task's recorded outcome. Thinking is never shown endlessly: after <see cref="ThinkingLimit"/> without a real event the
/// animated "thinking" stops and a plain "still waiting" status is shown instead.
/// </summary>
public static class CompanionCues
{
    public static readonly TimeSpan ThinkingLimit = TimeSpan.FromSeconds(15);

    /// <summary>The cue text. The companion is always on top and may be visible in screen shares or a stream, so task
    /// titles (the user's own words) are shown only when <paramref name="showTitles"/> is on; otherwise neutral words.</summary>
    public static BackgroundCue Background(IReadOnlyList<ActiveStep> running, IReadOnlyList<PendingApproval> pending, IReadOnlyList<TaskRecord> tasks, DateTimeOffset since, Func<Guid, Guid?>? taskOfRun = null, bool showTitles = false)
    {
        string TitleOf(Guid id) => !showTitles ? "A background task" : tasks.FirstOrDefault(t => t.Id == id) is { } t ? $"\"{TaskCenterModel.Clean(t.Goal, 50)}\"" : "A background task";
        if (pending.Count > 0)
        {
            var p = pending[0];
            var tid = taskOfRun?.Invoke(p.RunId);
            return new BackgroundCue(BackgroundCueKind.AwaitingApproval, tid is { } id ? $"{TitleOf(id)} needs your OK" : "Waiting for your OK", tid);
        }
        if (running.Count > 0)
        {
            var s = running[0];
            var more = running.Count > 1 ? $" (+{running.Count - 1} more)" : "";
            return new BackgroundCue(BackgroundCueKind.Working, showTitles ? $"Background: {s.Label}{more}" : $"Background task working{more}", s.TaskId);
        }
        // the newest task that stopped since the cue was last cleared
        var stopped = tasks.Where(t => t.UpdatedAt > since && t.State is TaskState.NeedsAttention or TaskState.Failed).OrderByDescending(t => t.UpdatedAt).FirstOrDefault();
        if (stopped is not null)
        {
            var outcome = TaskCenterModel.Outcome(stopped);
            var kind = stopped.State == TaskState.Failed && outcome is not Contracts.ExecutionStatus.PartiallyCompleted ? BackgroundCueKind.Error : BackgroundCueKind.Partial;
            var text = outcome == Contracts.ExecutionStatus.Unverified ? $"{TitleOf(stopped.Id)}: {Contracts.ExecutionStatuses.UnverifiedText}"
                : kind == BackgroundCueKind.Error ? $"{TitleOf(stopped.Id)} stopped" : $"{TitleOf(stopped.Id)} needs you (part done)";
            return new BackgroundCue(kind, text, stopped.Id);
        }
        return BackgroundCue.None;
    }

    /// <summary>True when "thinking" has gone on without any real event for too long: stop animating it.</summary>
    public static bool ThinkingIsStale(DateTimeOffset lastRealEvent, DateTimeOffset now) => now - lastRealEvent > ThinkingLimit;

    /// <summary>Reduced motion is on when the user chose it OR Windows' "Show animations" is off (read-only: VoxStride
    /// never changes the Windows setting).</summary>
    public static bool ReduceMotion(bool userSetting, bool windowsAnimationsOn) => userSetting || !windowsAnimationsOn;
}

/// <summary>What switching character does right now (B47).</summary>
public sealed record CharacterSwitchPlan(bool ApplyLookNow, bool RestartVoiceNow, bool Greet, bool VoiceDeferred, string? Note);

public static class CharacterSwitchPolicy
{
    public const string DeferredNote = "The new character is on now. Its own voice starts with the next conversation, so the running work and this conversation aren't interrupted.";

    /// <summary>
    /// The look always changes at once (no task or voice call). With a live conversation the new voice needs a new
    /// session; that restart (and the hello) happen only when nothing is running and nobody is mid-sentence. Otherwise
    /// the voice change waits for the next session: the task, its state and the voice pipeline continue untouched.
    /// </summary>
    public static CharacterSwitchPlan Plan(bool liveOn, bool backgroundWorkActive, bool conversationBusy)
    {
        if (!liveOn) return new(true, false, false, false, null);
        if (backgroundWorkActive || conversationBusy) return new(true, false, false, true, DeferredNote);
        return new(true, true, true, false, null);
    }
}

/// <summary>The companion window side of the presenter (implemented by the WPF window; a fake in tests).</summary>
public interface ICompanionCueView
{
    void ShowBackground(BackgroundCue cue);
}

/// <summary>
/// Subscribes ONCE to the background sources and pushes cues to whichever view is attached. Switching character (or
/// renderer) only changes what is drawn; it never resubscribes, restarts a task or calls the voice service, so nothing
/// leaks and nothing is repeated (B47). <paramref name="post"/> marshals to the UI thread.
/// </summary>
public sealed class CompanionPresenter : IDisposable
{
    private readonly TaskService _tasks;
    private readonly ActiveSteps _steps;
    private readonly PendingApprovals? _approvals;
    private readonly TimeProvider _time;
    private readonly Action<Action> _post;
    private readonly Func<Guid, Guid?>? _taskOfRun;
    private readonly Func<bool> _showTitles;
    private readonly Lock _gate = new();
    private long _seq;
    private readonly Action<TaskRecord> _onTask;
    private readonly Action _onChange;
    private ICompanionCueView? _view;
    private DateTimeOffset _since;
    private bool _disposed;

    public BackgroundCue Current { get; private set; } = BackgroundCue.None;

    public CompanionPresenter(TaskService tasks, ActiveSteps steps, PendingApprovals? approvals, TimeProvider time, Action<Action> post, Func<Guid, Guid?>? taskOfRun = null, Func<bool>? showTitles = null)
    {
        _tasks = tasks; _steps = steps; _approvals = approvals; _time = time; _post = post; _taskOfRun = taskOfRun; _showTitles = showTitles ?? (() => false);
        _since = time.GetUtcNow();
        _onTask = _ => Update();
        _onChange = Update;
        _tasks.Changed += _onTask;
        _steps.Changed += _onChange;
        if (_approvals is not null) _approvals.Changed += _onChange;
        Update();                                                       // work already running when the companion appears
    }

    /// <summary>Shows cues on this view (null detaches). The previous view is simply dropped.</summary>
    public void Attach(ICompanionCueView? view)
    {
        _view = view;
        if (view is not null) _post(() => { if (_view == view) view.ShowBackground(Current); });
    }

    /// <summary>The user has seen a partial/error cue (opened Tasks, clicked the cue, or spoke to VoxStride again):
    /// clear it until something new happens. Running work and pending approvals are still shown.</summary>
    public void Dismiss() { lock (_gate) _since = _time.GetUtcNow(); Update(); }

    /// <summary>Re-evaluates (for example after the "show task titles" setting changed).</summary>
    public void Refresh() => Update();

    public bool BackgroundWorkActive => _steps.AnyRunning || _tasks.All().Any(t => t.State == TaskState.Running) || (_approvals?.All().Count ?? 0) > 0;

    /// <summary>Thread-safe: events arrive from task threads. The cue is computed and numbered under a lock, and the UI
    /// applies only the newest one, so a slower older update can never overwrite a newer cue.</summary>
    private void Update()
    {
        if (_disposed) return;
        BackgroundCue cue; long seq;
        lock (_gate)
        {
            cue = CompanionCues.Background(_steps.All(), _approvals?.All() ?? [], _tasks.All(), _since, _taskOfRun, _showTitles());
            if (cue == Current) return;
            Current = cue;
            seq = ++_seq;
        }
        var view = _view;
        if (view is not null) _post(() => { if (!_disposed && _view == view && seq == Interlocked.Read(ref _seq)) view.ShowBackground(cue); });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tasks.Changed -= _onTask;
        _steps.Changed -= _onChange;
        if (_approvals is not null) _approvals.Changed -= _onChange;
        _view = null;
    }
}
