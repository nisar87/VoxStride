namespace VoxStride.Core.Tasks;

/// <summary>
/// The conversation goes first on the desktop (U9, closes the U2 known limit "a conversation command waits at most 3 s
/// for the desktop, then says it is busy").
/// <para>A conversation step that needs desktop resources (keyboard, mouse, windows, browser, files) holds an
/// <see cref="Enter"/> lease from just before it asks for the locks until it has been executed and verified. While any
/// lease is held, and for <see cref="Grace"/> after the last one ends (so the next step of the same conversation turn
/// isn't overtaken), background task steps wait at their next step boundary — before they take any lock — instead of
/// starting. A task step that is already running is never interrupted (its effect must finish and be verified); the
/// conversation gets the desktop as soon as that one step releases it, because the task cannot queue another step in
/// front of it.</para>
/// Event-driven: no polling and no idle cost (one completed task source while nobody waits).
/// </summary>
public sealed class ConversationPriority
{
    private readonly Lock _gate = new();
    private int _active;
    private long _lastExit = long.MinValue / 2;   // Stopwatch timestamp (monotonic, independent of test clocks)
    private TaskCompletionSource _idle = Completed();
    private long _yields;

    /// <summary>How long tasks keep yielding after the conversation's last desktop step (a turn often has several).</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Number of task steps that waited for the conversation (diagnostics, tests).</summary>
    public long Yields => Interlocked.Read(ref _yields);

    /// <summary>Is a conversation step using (or about to use) the desktop right now?</summary>
    public bool ConversationActive { get { lock (_gate) return _active > 0; } }

    private static TimeSpan Since(long ts) => ts <= long.MinValue / 4 ? TimeSpan.MaxValue : System.Diagnostics.Stopwatch.GetElapsedTime(ts);

    private static TaskCompletionSource Completed()
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.SetResult();
        return t;
    }

    /// <summary>A conversation step needs the desktop; dispose when it has finished (executed and verified).</summary>
    public IDisposable Enter()
    {
        lock (_gate)
        {
            if (_active++ == 0) _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        return new Lease(this);
    }

    private void Exit()
    {
        TaskCompletionSource? done = null;
        lock (_gate)
        {
            if (--_active == 0) { _lastExit = System.Diagnostics.Stopwatch.GetTimestamp(); done = _idle; }
        }
        done?.TrySetResult();
    }

    /// <summary>Should a task step wait before starting?</summary>
    public bool ShouldYield
    {
        get { lock (_gate) return _active > 0 || Since(_lastExit) < Grace; }
    }

    /// <summary>Waits (cancellably) until the conversation has left the desktop and the grace period has passed.
    /// Returns true if it had to wait.</summary>
    public async Task<bool> WaitAsync(CancellationToken ct)
    {
        var waited = false;
        while (true)
        {
            Task idle; TimeSpan left;
            lock (_gate)
            {
                idle = _idle.Task;
                var since = Since(_lastExit);
                left = _active > 0 || since >= Grace ? TimeSpan.Zero : Grace - since;
                if (_active == 0 && left <= TimeSpan.Zero) break;
            }
            if (!waited) { waited = true; Interlocked.Increment(ref _yields); }
            if (!idle.IsCompleted) await idle.WaitAsync(ct).ConfigureAwait(false);
            else await Task.Delay(left, ct).ConfigureAwait(false);
        }
        return waited;
    }

    private sealed class Lease(ConversationPriority owner) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) owner.Exit(); }
    }
}
