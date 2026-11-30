using VoxStride.Contracts;
using VoxStride.Core.Tasks;

namespace VoxStride.Core.Ux;

/// <summary>A background-task step that is executing right now (between the broker's journal intent and its result).</summary>
public sealed record ActiveStep(Guid TaskId, string StepId, string Tool, IReadOnlyList<ResourceClaim> Claims, DateTimeOffset StartedAt)
{
    public string Label => ToolLabels.Describe(Tool);
    public string ActingOn => ToolLabels.Resources(Claims);
}

/// <summary>
/// Which background-task steps are actually running (U10). Fed only by the task broker's real step events
/// (<c>ToolBroker.Started</c> / <c>Completed</c>), so "working" in the task center and on the companion is never shown
/// for planning, waiting or a provider that is thinking. Event-driven; holds at most one entry per task.
/// </summary>
public sealed class ActiveSteps(TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ActiveStep> _byTask = [];

    /// <summary>Raised after a step starts or ends (on the thread that ran the step; UIs must marshal).</summary>
    public event Action? Changed;

    /// <summary>For leak tests: how many listeners are attached.</summary>
    public int ListenerCount => Changed?.GetInvocationList().Length ?? 0;

    public void Begin(Guid taskId, string stepId, string tool, IReadOnlyList<ResourceClaim> claims)
    {
        lock (_gate) _byTask[taskId] = new ActiveStep(taskId, stepId, tool, claims.ToList(), time.GetUtcNow());
        Raise();
    }

    /// <summary>Ends the step if it is the one running for that task (a blocked step that never started is a no-op).</summary>
    public void End(Guid taskId, string stepId, string tool)
    {
        lock (_gate)
        {
            if (!_byTask.TryGetValue(taskId, out var s) || s.StepId != stepId || s.Tool != tool) return;
            _byTask.Remove(taskId);
        }
        Raise();
    }

    /// <summary>Forgets a task's step when the task stops running (a step that ended by an exception never reports back).</summary>
    public void Clear(Guid taskId)
    {
        bool removed;
        lock (_gate) removed = _byTask.Remove(taskId);
        if (removed) Raise();
    }

    public ActiveStep? Of(Guid taskId) { lock (_gate) return _byTask.GetValueOrDefault(taskId); }
    public IReadOnlyList<ActiveStep> All() { lock (_gate) return _byTask.Values.OrderBy(s => s.StartedAt).ToList(); }
    public bool AnyRunning { get { lock (_gate) return _byTask.Count > 0; } }

    private void Raise()
    {
        foreach (var h in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action)h)(); }
            catch (Exception ex) { Log.Warn("ux", "an active-step listener failed", ex); }
        }
    }
}

/// <summary>An approval VoxStride is waiting for, as the task center shows it: why it is needed and the exact targets.</summary>
public sealed record PendingApproval(Guid Id, Guid RunId, string Tool, string Title, IReadOnlyList<string> Targets, RiskTier Risk, string Why, bool FromBackgroundTask, DateTimeOffset Since)
{
    public string Spoken => $"{Title} {Why}" + (Targets.Count == 0 ? "" : " Targets: " + string.Join(", ", Targets.Take(5)) + (Targets.Count > 5 ? $" and {Targets.Count - 5} more." : "."));
}

/// <summary>
/// Pass-through approval decorator that only records what is waiting (U10). It never answers, widens or changes a request:
/// the inner approval (trusted window, spoken yes or click) decides, and the entry is removed whatever the outcome.
/// </summary>
public sealed class PendingApprovals(IUserApproval inner, TimeProvider time) : IUserApproval
{
    public const int MaxTargets = 20;
    private readonly Lock _gate = new();
    private readonly List<PendingApproval> _items = [];

    public event Action? Changed;
    public int ListenerCount => Changed?.GetInvocationList().Length ?? 0;

    public IReadOnlyList<PendingApproval> All() { lock (_gate) return _items.ToList(); }

    public async Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct)
    {
        var p = Describe(request, time.GetUtcNow());
        lock (_gate) _items.Add(p);
        Raise();
        try { return await inner.RequestAsync(request, ct).ConfigureAwait(false); }
        finally
        {
            lock (_gate) _items.RemoveAll(x => x.Id == p.Id);
            Raise();
        }
    }

    public const string BackgroundPrefix = "Background task: ";

    /// <summary>Builds the shown entry: fixed explanation by operation/risk, targets cleaned and bounded.</summary>
    public static PendingApproval Describe(ApprovalRequest r, DateTimeOffset now)
    {
        var background = r.Title.StartsWith(BackgroundPrefix, StringComparison.Ordinal);
        var targets = r.Lines.Take(MaxTargets).Select(l => CleanLine(l)).Where(l => l.Length > 0).ToList();
        if (r.Lines.Count > MaxTargets) targets.Add($"… and {r.Lines.Count - MaxTargets} more (shown in full in the approval window)");
        return new PendingApproval(Guid.NewGuid(), r.RunId, r.ToolName, CleanLine(r.Title, 200), targets, r.Risk, Why(r), background, now);
    }

    /// <summary>Why the permission is needed, in fixed words (never model or page text).</summary>
    public static string Why(ApprovalRequest r)
    {
        var who = r.Title.StartsWith(BackgroundPrefix, StringComparison.Ordinal) ? "A background task you started wants to do this. " : "";
        var why = r.Operation switch
        {
            "task.confirm_after_untrusted" => "It read content from the screen, a web page or a file just before, so every change after that is confirmed first.",
            _ when r.Risk >= RiskTier.High => "It has a high impact and can't easily be undone (for example deleting, sending, paying or submitting).",
            _ when r.Risk == RiskTier.Moderate => "It changes files or settings on your PC; the exact list is below.",
            _ => "VoxStride asks before this kind of change.",
        };
        return who + why;
    }

    private static string CleanLine(string s, int max = 260)
    {
        var t = string.Join(' ', new string(s.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }

    private void Raise()
    {
        foreach (var h in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action)h)(); }
            catch (Exception ex) { Log.Warn("ux", "an approval listener failed", ex); }
        }
    }
}
