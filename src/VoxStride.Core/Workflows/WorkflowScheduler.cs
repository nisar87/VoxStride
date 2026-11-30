using System.Text.Json.Serialization;
using VoxStride.Contracts;

namespace VoxStride.Core.Workflows;

/// <summary>
/// When a reminder recurs, in the user's own time zone: daily, on weekdays, weekly on chosen days, or monthly on a day
/// (the last day of shorter months). Local wall-clock time is kept across daylight-saving changes: a time skipped by the
/// spring change moves forward by the gap; a time that happens twice in autumn fires once, at the first.
/// </summary>
public sealed record RecurrenceRule(string Frequency, IReadOnlyList<DayOfWeek>? Days, int? DayOfMonth, TimeOnly At)
{
    public static readonly string[] Frequencies = ["daily", "weekdays", "weekly", "monthly"];

    public string? Problem() => Frequency switch
    {
        "daily" or "weekdays" => null,
        "weekly" => Days is { Count: > 0 } ? null : "Say which day(s) of the week.",
        "monthly" => DayOfMonth is >= 1 and <= 31 ? null : "Say which day of the month (1 to 31).",
        _ => "Use daily, weekdays, weekly or monthly.",
    };

    private bool OnDate(DateOnly d) => Frequency switch
    {
        "daily" => true,
        "weekdays" => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        "weekly" => Days!.Contains(d.DayOfWeek),
        "monthly" => d.Day == Math.Min(DayOfMonth!.Value, DateTime.DaysInMonth(d.Year, d.Month)),
        _ => false,
    };

    /// <summary>The first occurrence strictly after <paramref name="afterUtc"/>, as a UTC instant.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset afterUtc, TimeZoneInfo tz)
    {
        if (Problem() is { } p) throw new InvalidOperationException(p);
        var localNow = TimeZoneInfo.ConvertTime(afterUtc, tz);
        var day = DateOnly.FromDateTime(localNow.DateTime).AddDays(-1);
        for (var i = 0; i < 800; i++, day = day.AddDays(1))
        {
            if (!OnDate(day)) continue;
            var utc = ToUtc(day.ToDateTime(At), tz);
            if (utc > afterUtc) return utc;
        }
        throw new InvalidOperationException("No occurrence found.");
    }

    internal static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo tz)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(local))
        {
            // skipped by the spring change: move forward by the size of the gap (02:30 → 03:30 for a one-hour change)
            var probe = local;
            while (tz.IsInvalidTime(probe)) probe = probe.AddMinutes(15);
            var gap = tz.GetUtcOffset(probe) - tz.GetUtcOffset(local.AddHours(-6));
            local = local.Add(gap > TimeSpan.Zero ? gap : probe - local);
        }
        // happens twice in autumn: the first one (the larger offset is the earlier instant)
        var offset = tz.IsAmbiguousTime(local) ? tz.GetAmbiguousTimeOffsets(local).Max() : tz.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    public string Describe() => Frequency switch
    {
        "daily" => $"every day at {At:HH\\:mm}",
        "weekdays" => $"every weekday at {At:HH\\:mm}",
        "weekly" => $"every {string.Join(" and ", Days!.Select(d => d.ToString()))} at {At:HH\\:mm}",
        _ => $"on day {DayOfMonth} of every month at {At:HH\\:mm}",
    };
}

/// <summary>A reminder that came due (or was missed while VoxStride was off): shown to the user, never acted on.</summary>
public sealed record ScheduleNotice(string ScheduleId, string WorkflowId, string WorkflowName, DateTimeOffset DueUtc, int Missed, bool Mutates, string Text);

/// <summary>
/// Opt-in reminders for saved workflows (master plan U8). There are none until the user creates one in their own words.
/// A reminder only tells the user it's time and why (the schedule and when they asked for it); it never runs the
/// workflow, so nothing changes unattended — running it is a new request from the user, with the usual grant and
/// approvals. Each occurrence is announced at most once: the next due time is saved before the notice is raised, so a
/// crash cannot announce it twice and a restart never replays old ones; occurrences missed while the PC was off or asleep
/// are folded into one "missed" notice. One timer is armed for the earliest due reminder (none when there are none), so
/// idle cost is nil: no polling.
/// </summary>
public sealed class WorkflowScheduler : IDisposable
{
    private readonly WorkflowLibrary _library;
    private readonly TimeProvider _time;
    private readonly Func<string, TimeZoneInfo?> _zones;
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private bool _started;

    /// <summary>A reminder that is late by more than this counts as missed (the app was off, asleep or busy).</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>The timer is re-checked at least this often (clock changes, sleep).</summary>
    public TimeSpan MaxTimerWait { get; init; } = TimeSpan.FromHours(6);

    public event Action<ScheduleNotice>? Notice;

    /// <summary>When the single timer will fire next (null: no timer, nothing scheduled).</summary>
    public DateTimeOffset? ArmedFor { get; private set; }

    public WorkflowScheduler(WorkflowLibrary library, TimeProvider time, Func<string, TimeZoneInfo?>? zones = null)
    {
        _library = library; _time = time;
        _zones = zones ?? FindZone;
        _library.Changed += () => { if (_started) Arm(); };
    }

    public static TimeZoneInfo? FindZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    private TimeZoneInfo Zone(WorkflowSchedule s) => _zones(s.TimeZoneId) ?? TimeZoneInfo.Local;

    /// <summary>Creates a reminder (from the user's words: the caller passes the hash of the turn that asked).</summary>
    public WorkflowSchedule Create(WorkflowDefinition w, RecurrenceRule rule, string timeZoneId, string turnHash)
    {
        if (rule.Problem() is { } p) throw new ArgumentException(p);
        var tz = _zones(timeZoneId) ?? throw new ArgumentException("Unknown time zone.");
        var now = _time.GetUtcNow();
        var s = new WorkflowSchedule(WorkflowIds.New("sc-"), w.Id, rule, timeZoneId, true, now, turnHash, rule.NextAfter(now, tz));
        return _library.AddSchedule(s);
    }

    public WorkflowSchedule SetEnabled(string id, bool enabled) =>
        _library.UpdateSchedule(id, s => enabled && !s.Enabled ? s with { Enabled = true, NextDueUtc = s.Rule.NextAfter(_time.GetUtcNow(), Zone(s)) } : s with { Enabled = enabled });

    /// <summary>Starts the single timer (and announces reminders missed while VoxStride was off, once).</summary>
    public void Start()
    {
        _started = true;
        Tick();
    }

    /// <summary>
    /// Announces every enabled reminder that is due now, once, then re-arms the timer. Persisting the next due time comes
    /// first; if that fails, nothing is announced (better a missing reminder than a repeated or phantom one).
    /// </summary>
    public IReadOnlyList<ScheduleNotice> Tick()
    {
        var notices = new List<ScheduleNotice>();
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!_library.Settings.SchedulesPaused)
                foreach (var s in _library.Schedules().Where(x => x.Enabled && x.NextDueUtc <= now))
                {
                    if (s.LastFiredUtc is { } last && s.NextDueUtc <= last) continue;              // already announced
                    var w = _library.Get(s.WorkflowId);
                    var tz = Zone(s);
                    var missed = 0;
                    var due = s.NextDueUtc;
                    for (var t = due; t <= now && missed < 1000; t = s.Rule.NextAfter(t, tz)) { missed++; due = t; }
                    var next = s.Rule.NextAfter(now, tz);
                    try { _library.UpdateSchedule(s.Id, x => x with { NextDueUtc = next, LastFiredUtc = due }); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyNotFoundException) { Log.Warn("schedules", "couldn't save a reminder's next time; not announcing it", ex); continue; }
                    if (w is null || w.State == WorkflowState.Disabled) continue;                  // consent withdrawn: silent
                    var late = now - due > Grace;
                    notices.Add(new ScheduleNotice(s.Id, w.Id, w.Name, due, late ? missed : 0, w.Mutates, Text(s, w, TimeZoneInfo.ConvertTime(due, tz), late, missed)));
                }
            Arm();
        }
        foreach (var n in notices)
            try { Notice?.Invoke(n); } catch (Exception ex) { Log.Warn("schedules", "a reminder listener failed", ex); }
        return notices;
    }

    private static string Text(WorkflowSchedule s, WorkflowDefinition w, DateTimeOffset localDue, bool late, int missed)
    {
        var what = late ? (missed > 1 ? $"You missed {missed} reminders" : "You missed a reminder") + $" to run \"{w.Name}\" (last one {localDue:ddd d MMM HH:mm}, your time)."
                        : $"It's time to run \"{w.Name}\".";
        var how = w.State != WorkflowState.Active ? " It needs your review before it can run."
                : w.Mutates ? " I won't run it on my own because it changes things: say \"run " + w.Name + "\" when you're ready."
                : " It only reads information; say \"run " + w.Name + "\" if you want it now.";
        return what + how + $" (You asked for this reminder {s.Rule.Describe()} on {s.CreatedAt:yyyy-MM-dd}; say \"pause\" or \"delete\" that reminder to stop it.)";
    }

    /// <summary>One timer for the earliest due reminder, or none at all.</summary>
    private void Arm()
    {
        lock (_gate)
        {
            _timer?.Dispose(); _timer = null; ArmedFor = null;
            if (!_started || _library.Settings.SchedulesPaused) return;
            var next = _library.Schedules().Where(s => s.Enabled).Select(s => (DateTimeOffset?)s.NextDueUtc).Min();
            if (next is null) return;
            var now = _time.GetUtcNow();
            var wait = next.Value - now;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > MaxTimerWait) wait = MaxTimerWait;
            ArmedFor = now + wait;
            _timer = _time.CreateTimer(_ => { try { Tick(); } catch (Exception ex) { Log.Warn("schedules", "reminder check failed", ex); } }, null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose() { lock (_gate) { _started = false; _timer?.Dispose(); _timer = null; ArmedFor = null; } }
}
