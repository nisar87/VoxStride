namespace VoxStride.Core.Tasks;

/// <summary>
/// Locks for concurrently running task steps (U2).
/// <list type="bullet">
/// <item>Reads of the same resource overlap; a write excludes all other access.</item>
/// <item>Folders are hierarchical: a claim on a folder also takes an intention lock on every parent folder, so writing
/// "Documents" conflicts with anything inside it, reading "Documents" conflicts with writing "Documents\Sub", and writes
/// to two different subfolders still overlap.</item>
/// <item>Every acquisition takes its keys in one global (ordinal) order, so steps can never wait on each other in a
/// cycle: no deadlocks by construction.</item>
/// <item>Waiters are served first-come first-served and the lock is handed to the next waiter on release, so neither a
/// stream of readers nor a stream of writers can starve anyone.</item>
/// </list>
/// Not re-entrant: a step declares everything it needs in one <see cref="AcquireAsync"/> call and does not acquire again
/// while holding (a second call for a key it holds would wait for itself).
/// </summary>
public sealed class ResourceLocks
{
    internal enum Mode { IntentRead, IntentWrite, Read, Write }

    private static bool Compatible(Mode a, Mode b) => (a, b) switch
    {
        (Mode.Write, _) or (_, Mode.Write) => false,
        (Mode.Read, Mode.IntentWrite) or (Mode.IntentWrite, Mode.Read) => false,
        _ => true,   // IR/IR, IR/IW, IW/IW, IR/R, R/R
    };

    private sealed class Waiter(Mode mode)
    {
        public readonly Mode Mode = mode;
        public readonly TaskCompletionSource Granted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Entry
    {
        public readonly int[] Held = new int[4];
        public readonly LinkedList<Waiter> Queue = new();
        public bool CanGrant(Mode m) { for (var i = 0; i < 4; i++) if (Held[i] > 0 && !Compatible(m, (Mode)i)) return false; return true; }
        public bool Idle => Queue.Count == 0 && Held.All(h => h == 0);
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Acquires every claim (plus parent-folder intentions) in global order; the handle releases them all.</summary>
    public async Task<IAsyncDisposable> AcquireAsync(IEnumerable<ResourceClaim> claims, CancellationToken ct)
    {
        var plan = Expand(claims);
        var held = new List<(string key, Mode mode)>();
        try
        {
            foreach (var (key, mode) in plan) { await AcquireOneAsync(key, mode, ct).ConfigureAwait(false); held.Add((key, mode)); }
        }
        catch
        {
            foreach (var (k, m) in held) Release(k, m);
            throw;
        }
        return new Handle(this, held);
    }

    /// <summary>The keys and modes a set of claims needs, merged per key (strongest wins) and in global order.</summary>
    internal static List<(string key, Mode mode)> Expand(IEnumerable<ResourceClaim> claims)
    {
        var want = new Dictionary<string, HashSet<Mode>>(StringComparer.Ordinal);
        void Add(string k, Mode m) { if (!want.TryGetValue(k, out var s)) want[k] = s = []; s.Add(m); }
        foreach (var c in claims)
        {
            var mode = c.Access == ResourceAccess.Write ? Mode.Write : Mode.Read;
            Add(c.Key, mode);
            if (c.Key.StartsWith("file:", StringComparison.Ordinal))
                foreach (var parent in Parents(c.Key["file:".Length..]))
                    Add("file:" + parent, mode == Mode.Write ? Mode.IntentWrite : Mode.IntentRead);
        }
        return want.Select(kv => (kv.Key, Strongest(kv.Value))).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
    }

    private static Mode Strongest(HashSet<Mode> s) =>
        s.Contains(Mode.Write) || (s.Contains(Mode.Read) && s.Contains(Mode.IntentWrite)) ? Mode.Write
        : s.Contains(Mode.Read) ? Mode.Read : s.Contains(Mode.IntentWrite) ? Mode.IntentWrite : Mode.IntentRead;

    private static IEnumerable<string> Parents(string path)
    {
        var p = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(p)) { yield return p.TrimEnd('\\', '/'); var up = Path.GetDirectoryName(p); if (up == p) break; p = up; }
    }

    private async Task AcquireOneAsync(string key, Mode mode, CancellationToken ct)
    {
        Waiter w;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var e)) _entries[key] = e = new Entry();
            if (e.Queue.Count == 0 && e.CanGrant(mode)) { e.Held[(int)mode]++; return; }   // nobody waiting before us
            w = new Waiter(mode);
            e.Queue.AddLast(w);
        }
        try { await w.Granted.Task.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                var e = _entries[key];
                if (!w.Granted.Task.IsCompleted) { e.Queue.Remove(w); Pump(e); Cleanup(key, e); throw; }
            }
            Release(key, mode);   // it was handed to us just as we gave up: give it back
            throw;
        }
    }

    /// <summary>Hands the lock to waiters in arrival order for as long as the next one is compatible.</summary>
    private static void Pump(Entry e)
    {
        while (e.Queue.First is { } head && e.CanGrant(head.Value.Mode))
        {
            e.Queue.RemoveFirst();
            e.Held[(int)head.Value.Mode]++;
            head.Value.Granted.TrySetResult();
        }
    }

    private void Cleanup(string key, Entry e) { if (e.Idle) _entries.Remove(key); }

    private void Release(string key, Mode mode)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var e)) return;
            e.Held[(int)mode]--;
            Pump(e);
            Cleanup(key, e);
        }
    }

    /// <summary>For tests and diagnostics: is anything held or awaited on this key?</summary>
    public bool IsIdle(string key) { lock (_gate) return !_entries.ContainsKey(key); }

    /// <summary>For tests and diagnostics: is nothing held or awaited at all?</summary>
    public bool AllIdle { get { lock (_gate) return _entries.Count == 0; } }

    private sealed class Handle(ResourceLocks owner, List<(string key, Mode mode)> held) : IAsyncDisposable
    {
        private int _done;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                for (var i = held.Count - 1; i >= 0; i--) owner.Release(held[i].key, held[i].mode);
            return ValueTask.CompletedTask;
        }
    }
}
