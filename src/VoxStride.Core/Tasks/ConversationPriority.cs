namespace VoxStride.Core.Tasks;

/// <summary>
/// The conversation goes first on the interactive desktop (U9; narrows the U2 known limit "a conversation command waits
/// at most 3 s for the desktop, then says it is busy").
/// <para>Only interactive resources count: the keyboard/mouse/focus (<c>ui:foreground</c>), the clipboard, the visible
/// browser page (<c>app:browser</c>) and app windows (<c>window:*</c>). A conversation step that claims one of them holds
/// an <see cref="Enter"/> lease from just before it asks for the locks until it has been executed and verified. While a
/// lease is held — and for <see cref="Grace"/> after the last one ends, or until the conversation says its turn is over
/// (<see cref="EndTurn"/>) — a background task step whose claims CONFLICT with the conversation's (same key, at least one
/// side writing) waits at its next step boundary, before it takes any lock. File, memory, task-list and private-reader
/// steps never take a lease and never wait.</para>
/// <para>Limit (honest): a task step that is already running is never interrupted, because its effect must finish and
/// be verified. If that one step holds the keyboard longer than the conversation's lock wait (3 s in the app), the
/// conversation step is still refused as busy; what priority guarantees is that the task cannot start ANOTHER
/// conflicting step in front of the conversation.</para>
/// Event-driven: no polling and no idle cost.
/// </summary>
public sealed class ConversationPriority
{
    private readonly Lock _gate = new();
    private readonly List<IReadOnlyList<ResourceClaim>> _active = [];
    private IReadOnlyList<ResourceClaim> _recent = [];            // claims of the conversation's last steps, for the grace period
    private long _lastExit = long.MinValue / 2;                   // Stopwatch timestamp (monotonic, independent of test clocks)
    private TaskCompletionSource _changed = New();
    private long _yields;
    private int _waiting;

    /// <summary>How long conflicting task steps keep yielding after the conversation's last desktop step (a turn often has
    /// several steps with a model round trip between them). Ended early by <see cref="EndTurn"/>.</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Number of task steps that waited for the conversation (diagnostics, tests).</summary>
    public long Yields => Interlocked.Read(ref _yields);
    /// <summary>Task steps waiting right now (tests use it as a deterministic signal).</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    /// <summary>Is a conversation step using (or about to use) the interactive desktop right now?</summary>
    public bool ConversationActive { get { lock (_gate) return _active.Count > 0; } }

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Does this claim touch the interactive desktop (what the conversation needs to stay responsive)?</summary>
    public static bool Interactive(ResourceClaim c) =>
        c.Key is ResourceClaim.ForegroundInput or DesktopResources.Clipboard or DesktopResources.Browser || c.Key.StartsWith("window:", StringComparison.Ordinal);

    private static bool Conflict(IEnumerable<ResourceClaim> a, IEnumerable<ResourceClaim> b) =>
        a.Where(Interactive).Any(x => b.Any(y => y.Key == x.Key && (x.Access == ResourceAccess.Write || y.Access == ResourceAccess.Write)));

    /// <summary>A conversation step needs these resources; dispose when it has finished (executed and verified). Returns
    /// null (no lease) when none of them is interactive.</summary>
    public IDisposable? Enter(IReadOnlyList<ResourceClaim> claims)
    {
        var interactive = claims.Where(Interactive).ToList();
        if (interactive.Count == 0) return null;
        lock (_gate) _active.Add(interactive);
        return new Lease(this, interactive);
    }

    private void Exit(IReadOnlyList<ResourceClaim> claims)
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            _active.Remove(claims);
            _recent = GraceLeft() <= TimeSpan.Zero ? claims : [.. _recent, .. claims];
            _lastExit = System.Diagnostics.Stopwatch.GetTimestamp();
            changed = _changed; _changed = New();
        }
        changed.TrySetResult();
    }

    /// <summary>The conversation's turn is over (reply finished): conflicting task steps need not wait out the grace.
    /// Steps still running keep their leases.</summary>
    public void EndTurn()
    {
        TaskCompletionSource changed;
        lock (_gate) { _recent = []; _lastExit = long.MinValue / 2; changed = _changed; _changed = New(); }
        changed.TrySetResult();
    }

    private TimeSpan GraceLeft()
    {
        if (_lastExit <= long.MinValue / 4) return TimeSpan.Zero;
        var since = System.Diagnostics.Stopwatch.GetElapsedTime(_lastExit);
        return since >= Grace ? TimeSpan.Zero : Grace - since;
    }

    /// <summary>Should a task step with these claims wait before starting?</summary>
    public bool ShouldYield(IReadOnlyList<ResourceClaim> taskClaims)
    {
        lock (_gate) return Blocking(taskClaims, out _, out _);
    }

    private bool Blocking(IReadOnlyList<ResourceClaim> taskClaims, out bool byActive, out TimeSpan graceLeft)
    {
        byActive = _active.Any(a => Conflict(a, taskClaims));
        graceLeft = GraceLeft();
        return byActive || graceLeft > TimeSpan.Zero && Conflict(_recent, taskClaims);
    }

    /// <summary>Waits (cancellably) until no conversation step with conflicting claims is active or within its grace.
    /// Returns true if it had to wait.</summary>
    public async Task<bool> WaitAsync(IReadOnlyList<ResourceClaim> taskClaims, CancellationToken ct)
    {
        var waited = false;
        try
        {
            while (true)
            {
                Task changed; bool byActive; TimeSpan left;
                lock (_gate)
                {
                    if (!Blocking(taskClaims, out byActive, out left)) break;
                    changed = _changed.Task;
                }
                if (!waited) { waited = true; Interlocked.Increment(ref _yields); Interlocked.Increment(ref _waiting); }
                if (byActive) await changed.WaitAsync(ct).ConfigureAwait(false);
                else await Task.WhenAny(changed, Task.Delay(left, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
        }
        finally { if (waited) Interlocked.Decrement(ref _waiting); }
        return waited;
    }

    private sealed class Lease(ConversationPriority owner, IReadOnlyList<ResourceClaim> claims) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) owner.Exit(claims); }
    }
}
