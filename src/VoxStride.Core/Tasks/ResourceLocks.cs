namespace VoxStride.Core.Tasks;

/// <summary>
/// Reader/writer locks per resource for concurrently running task steps (U2): reads of the same resource overlap, a
/// write excludes all other access. Every acquisition takes its keys in one global (ordinal) order, so two steps can
/// never wait on each other in a cycle — no deadlocks by construction. Waiting writers block new readers, so a stream
/// of reads cannot starve a write.
/// </summary>
public sealed class ResourceLocks
{
    private sealed class Entry
    {
        public int Readers;
        public bool Writer;
        public int WritersWaiting;
        public readonly List<TaskCompletionSource> Waiters = [];
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Acquires every claim (in global order) and returns a handle that releases them all.</summary>
    public async Task<IAsyncDisposable> AcquireAsync(IEnumerable<ResourceClaim> claims, CancellationToken ct)
    {
        // one claim per key; a write wins over a read of the same key
        var ordered = claims.GroupBy(c => c.Key, StringComparer.Ordinal)
            .Select(g => g.Any(c => c.Access == ResourceAccess.Write) ? new ResourceClaim(g.Key, ResourceAccess.Write) : new ResourceClaim(g.Key, ResourceAccess.Read))
            .OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
        var held = new List<ResourceClaim>();
        try
        {
            foreach (var c in ordered) { await AcquireOneAsync(c, ct).ConfigureAwait(false); held.Add(c); }
        }
        catch
        {
            foreach (var c in held) Release(c);
            throw;
        }
        return new Handle(this, held);
    }

    private async Task AcquireOneAsync(ResourceClaim c, CancellationToken ct)
    {
        var countedAsWaitingWriter = false;
        try
        {
            while (true)
            {
                TaskCompletionSource wait;
                lock (_gate)
                {
                    if (!_entries.TryGetValue(c.Key, out var e)) _entries[c.Key] = e = new Entry();
                    if (c.Access == ResourceAccess.Read)
                    {
                        if (!e.Writer && e.WritersWaiting == 0) { e.Readers++; return; }
                    }
                    else
                    {
                        if (!e.Writer && e.Readers == 0)
                        {
                            if (countedAsWaitingWriter) { e.WritersWaiting--; countedAsWaitingWriter = false; }
                            e.Writer = true; return;
                        }
                        if (!countedAsWaitingWriter) { e.WritersWaiting++; countedAsWaitingWriter = true; }
                    }
                    wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    e.Waiters.Add(wait);
                }
                await wait.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        catch
        {
            if (countedAsWaitingWriter)
                lock (_gate) { if (_entries.TryGetValue(c.Key, out var e)) { e.WritersWaiting--; WakeAll(e); } }
            throw;
        }
    }

    private void Release(ResourceClaim c)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(c.Key, out var e)) return;
            if (c.Access == ResourceAccess.Write) e.Writer = false; else e.Readers--;
            WakeAll(e);
            if (!e.Writer && e.Readers == 0 && e.WritersWaiting == 0 && e.Waiters.Count == 0) _entries.Remove(c.Key);
        }
    }

    private static void WakeAll(Entry e)
    {
        foreach (var w in e.Waiters) w.TrySetResult();
        e.Waiters.Clear();
    }

    /// <summary>For tests and diagnostics: is anything held or awaited on this key?</summary>
    public bool IsIdle(string key) { lock (_gate) return !_entries.ContainsKey(key); }

    private sealed class Handle(ResourceLocks owner, List<ResourceClaim> held) : IAsyncDisposable
    {
        private int _done;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                for (var i = held.Count - 1; i >= 0; i--) owner.Release(held[i]);
            return ValueTask.CompletedTask;
        }
    }
}
