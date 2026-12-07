using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Workflows;

namespace VoxStride.Core.Routines;

/// <summary>
/// Keeps the user's routines and runs each one when it is due, in the user's own time zone (daylight-saving safe, via
/// <see cref="RecurrenceRule"/>). One timer is armed for the earliest due routine (none when there are none), so idle
/// cost is nil. Each occurrence runs at most once: the next due time is saved BEFORE the run starts, so a crash never
/// repeats it and a restart never replays old ones. A routine missed while the PC was off runs once when VoxStride
/// starts if it is less than <see cref="CatchUp"/> late, otherwise it is skipped (and says so). Nothing runs while
/// routines are paused as a whole or for a paused routine.
/// </summary>
public sealed class RoutineService : IDisposable
{
    private readonly IRoutineStore _store;
    private readonly TimeProvider _time;
    private readonly Func<TimeZoneInfo> _localZone;
    private readonly Func<RoutineRecord, CancellationToken, Task<RoutineRunResult>> _runner;
    private readonly Func<string, TimeZoneInfo?> _zones;
    private readonly object _gate = new();
    private readonly List<RoutineRecord> _items;
    private readonly HashSet<string> _running = [];
    private readonly CancellationTokenSource _stop = new();
    private ITimer? _timer;
    private bool _started;

    public TimeSpan CatchUp { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan MaxTimerWait { get; init; } = TimeSpan.FromHours(6);
    public const int MaxRoutines = 30;

    /// <summary>A run finished (or was skipped): shown to the user as a short notice.</summary>
    public event Action<RoutineRecord, RoutineRunResult>? Finished;
    public event Action? Changed;

    public RoutineService(IRoutineStore store, TimeProvider time, Func<TimeZoneInfo> localZone,
        Func<RoutineRecord, CancellationToken, Task<RoutineRunResult>> runner, Func<string, TimeZoneInfo?>? zones = null)
    {
        _store = store; _time = time; _localZone = localZone; _runner = runner;
        _zones = zones ?? WorkflowScheduler.FindZone;
        _items = store.Load().ToList();
    }

    public TimeZoneInfo LocalZone => _localZone();
    public IReadOnlyList<RoutineRecord> All() { lock (_gate) return _items.ToList(); }

    /// <summary>A routine by its short id (first characters) or by words of its title, only when exactly one matches.</summary>
    public RoutineRecord? Find(string idOrTitle)
    {
        var s = (idOrTitle ?? "").Trim();
        if (s.Length == 0) return null;
        lock (_gate)
        {
            var byId = _items.Where(r => s.Length >= 4 && r.Id.StartsWith(s, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byId.Count == 1) return byId[0];
            var byTitle = _items.Where(r => r.Title.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
            return byTitle.Count == 1 ? byTitle[0] : null;
        }
    }

    public RoutineRecord Create(string title, string kind, string goal, string goalHash, RecurrenceRule rule, IReadOnlyList<string>? tools, IReadOnlyList<string>? folders)
    {
        if (rule.Problem() is { } p) throw new ArgumentException(p);
        if (!RoutineKinds.All.Contains(kind)) throw new ArgumentException("Unknown routine kind.");
        var tz = LocalZone;
        var now = _time.GetUtcNow();
        RoutineRecord r;
        lock (_gate)
        {
            if (_items.Count >= MaxRoutines) throw new InvalidOperationException($"You already have {MaxRoutines} routines; delete one first.");
            r = new RoutineRecord(Guid.NewGuid().ToString("N"), title, kind, goal, goalHash, rule, tz.Id, true, now, rule.NextAfter(now, tz), null, null, tools, folders);
            _items.Add(r);
            Persist();
        }
        Arm();
        Changed?.Invoke();
        return r;
    }

    public RoutineRecord? SetEnabled(string id, bool enabled)
    {
        RoutineRecord? updated = null;
        lock (_gate)
        {
            var i = _items.FindIndex(r => r.Id == id);
            if (i < 0) return null;
            var cur = _items[i];
            updated = enabled && !cur.Enabled ? cur with { Enabled = true, NextDueUtc = cur.Rule.NextAfter(_time.GetUtcNow(), Zone(cur)) } : cur with { Enabled = enabled };
            _items[i] = updated;
            Persist();
        }
        Arm();
        Changed?.Invoke();
        return updated;
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (_items.RemoveAll(r => r.Id == id) == 0) return false;
            Persist();
        }
        Arm();
        Changed?.Invoke();
        return true;
    }

    /// <summary>"Run it now" (the user asked): runs once without changing the schedule.</summary>
    public async Task<RoutineRunResult?> RunNowAsync(string id, CancellationToken ct)
    {
        RoutineRecord? r;
        lock (_gate)
        {
            r = _items.FirstOrDefault(x => x.Id == id);
            if (r is null) return null;
            if (!_running.Add(r.Id)) return new RoutineRunResult(false, "It's already running.");
        }
        try { return await RunAsync(r, ct).ConfigureAwait(false); }
        finally { lock (_gate) _running.Remove(r.Id); }
    }

    public void Start()
    {
        _started = true;
        Tick();
    }

    private TimeZoneInfo Zone(RoutineRecord r) => _zones(r.TimeZoneId) ?? LocalZone;

    /// <summary>Starts every enabled routine that is due. Returns the runs started (for tests); each runs in the background.</summary>
    public IReadOnlyList<Task> Tick()
    {
        var runs = new List<Task>();
        var skipped = new List<(RoutineRecord, RoutineRunResult)>();
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            for (var i = 0; i < _items.Count; i++)
            {
                var r = _items[i];
                if (!r.Enabled || r.NextDueUtc > now) continue;
                var late = now - r.NextDueUtc;
                // the next occurrence is saved first: this one can never run twice
                var next = r.Rule.NextAfter(now, Zone(r));
                var due = r with { NextDueUtc = next, LastRunUtc = now };
                if (late > CatchUp)
                {
                    due = due with { LastRunUtc = r.LastRunUtc, LastResult = $"Skipped: VoxStride wasn't running at the scheduled time ({r.NextDueUtc.ToLocalTime():ddd d MMM HH:mm})." };
                    _items[i] = due;
                    skipped.Add((due, new RoutineRunResult(false, due.LastResult!)));
                    continue;
                }
                _items[i] = due;
                if (!_running.Add(r.Id)) continue;
                var toRun = r;
                runs.Add(Task.Run(async () =>
                {
                    try { await RunAsync(toRun, _stop.Token).ConfigureAwait(false); }
                    finally { lock (_gate) _running.Remove(toRun.Id); }
                }));
            }
            try { Persist(); }
            catch (IOException ex) { Log.Warn("routines", "couldn't save routine times; not running them this time", ex); runs.Clear(); }
        }
        foreach (var (r, res) in skipped) Raise(r, res);
        Arm();
        return runs;
    }

    private async Task<RoutineRunResult> RunAsync(RoutineRecord r, CancellationToken ct)
    {
        RoutineRunResult result;
        try
        {
            if (RunAuthority.HashTranscript(r.Goal) != r.GoalHash) result = new RoutineRunResult(false, "The saved routine was changed outside VoxStride, so I didn't run it.");
            else result = await _runner(r, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { result = new RoutineRunResult(false, "Stopped before it finished."); }
        catch (Exception ex)
        {
            Log.Warn("routines", $"routine {r.ShortId} failed", ex);
            result = new RoutineRunResult(false, "It couldn't run: " + ex.GetType().Name);
        }
        RoutineRecord? now = null;
        lock (_gate)
        {
            var i = _items.FindIndex(x => x.Id == r.Id);
            if (i >= 0)
            {
                _items[i] = _items[i] with { LastRunUtc = _time.GetUtcNow(), LastResult = result.Summary };
                now = _items[i];
                try { Persist(); } catch (IOException ex) { Log.Warn("routines", "couldn't save the result of a routine", ex); }
            }
        }
        Log.Info("routines", $"routine {r.ShortId} ({r.Kind}) ok={result.Ok}: {Log.Text(result.Summary, 200)}");
        Raise(now ?? r, result);
        Changed?.Invoke();
        return result;
    }

    private void Raise(RoutineRecord r, RoutineRunResult res)
    {
        try { Finished?.Invoke(r, res); } catch (Exception ex) { Log.Warn("routines", "a routine listener failed", ex); }
    }

    private void Persist() => _store.Save(_items);

    private void Arm()
    {
        lock (_gate)
        {
            _timer?.Dispose(); _timer = null;
            if (!_started || _stop.IsCancellationRequested) return;
            var next = _items.Where(r => r.Enabled).Select(r => (DateTimeOffset?)r.NextDueUtc).Min();
            if (next is null) return;
            var wait = next.Value - _time.GetUtcNow();
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > MaxTimerWait) wait = MaxTimerWait;
            _timer = _time.CreateTimer(_ => { try { Tick(); } catch (Exception ex) { Log.Warn("routines", "routine check failed", ex); } }, null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate) { _started = false; _timer?.Dispose(); _timer = null; }
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
    }
}
