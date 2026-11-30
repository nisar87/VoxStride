using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Workflows;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U8 reminders: recurrence in the user's time zone across daylight-saving changes, at most one notice per
/// occurrence (also across restarts), missed occurrences folded into one, pause/delete/disable respected, nothing run,
/// and no timer at all when nothing is scheduled.</summary>
public sealed class U8ScheduleTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));   // Monday 2 March 2026, 07:00 local
    private string LibPath => Path.Combine(_dir.Path, "workflows.json");
    private static readonly TimeZoneInfo Tz = TestZones.Eastern;
    public void Dispose() => _dir.Dispose();

    private static RecurrenceRule Weekly(DayOfWeek d, int h, int m = 0) => new("weekly", [d], null, new TimeOnly(h, m));
    private static DateTimeOffset Utc(int y, int mo, int d, int h, int mi = 0) => new(y, mo, d, h, mi, 0, TimeSpan.Zero);

    private (WorkflowLibrary Lib, WorkflowScheduler Sched, WorkflowDefinition W, List<ScheduleNotice> Notices) Make(bool mutates = true)
    {
        var lib = new WorkflowLibrary(LibPath, _time);
        var now = _time.GetUtcNow();
        var w = lib.All().FirstOrDefault() ?? lib.Add(new WorkflowDefinition("wf-00000001", "Weekly report", 1, WorkflowState.Active, now, now, "test", [],
            [new WorkflowStep("s1", "files_create_document", [], mutates, RiskTier.LowReversible, mutates ? "verified" : "completed", "h", [], [], null)], DryRunPassed: true));
        var s = new WorkflowScheduler(lib, _time, id => id == Tz.Id ? Tz : null);
        var notices = new List<ScheduleNotice>();
        s.Notice += notices.Add;
        return (lib, s, w, notices);
    }

    [Fact]
    public void Weekly_occurrences_keep_local_time_across_daylight_saving()
    {
        var r = Weekly(DayOfWeek.Friday, 9);
        var first = r.NextAfter(_time.GetUtcNow(), Tz);
        Assert.Equal(Utc(2026, 3, 6, 14), first);                                // EST: 09:00 = 14:00 UTC
        Assert.Equal(Utc(2026, 3, 13, 13), r.NextAfter(first, Tz));              // EDT from 8 March: 09:00 = 13:00 UTC
        Assert.Equal(Utc(2026, 11, 6, 14), r.NextAfter(Utc(2026, 11, 1, 0), Tz)); // back to EST
    }

    [Fact]
    public void Skipped_and_repeated_local_times_fire_exactly_once()
    {
        var gap = new RecurrenceRule("daily", null, null, new TimeOnly(2, 30));
        Assert.Equal(Utc(2026, 3, 7, 7, 30), gap.NextAfter(Utc(2026, 3, 7, 0), Tz));
        Assert.Equal(Utc(2026, 3, 8, 7, 30), gap.NextAfter(Utc(2026, 3, 7, 8), Tz)); // 02:30 doesn't exist on 8 March: 03:30 EDT
        Assert.Equal(Utc(2026, 3, 9, 6, 30), gap.NextAfter(Utc(2026, 3, 8, 8), Tz));

        var twice = new RecurrenceRule("daily", null, null, new TimeOnly(1, 30));
        var a = twice.NextAfter(Utc(2026, 11, 1, 0), Tz);
        Assert.Equal(Utc(2026, 11, 1, 5, 30), a);                                // the first 01:30 (EDT)
        Assert.Equal(Utc(2026, 11, 2, 6, 30), twice.NextAfter(a, Tz));           // not again at 06:30 UTC the same night
    }

    [Fact]
    public void Monthly_on_the_31st_uses_the_last_day_of_short_months_and_weekdays_skip_weekends()
    {
        var m = new RecurrenceRule("monthly", null, 31, new TimeOnly(9, 0));
        Assert.Equal(Utc(2026, 3, 31, 13), m.NextAfter(Utc(2026, 3, 2, 0), Tz));
        Assert.Equal(Utc(2026, 4, 30, 13), m.NextAfter(Utc(2026, 3, 31, 14), Tz));
        Assert.Equal(Utc(2027, 2, 28, 14), m.NextAfter(Utc(2027, 2, 1, 0), Tz));
        var wd = new RecurrenceRule("weekdays", null, null, new TimeOnly(9, 0));
        Assert.Equal(Utc(2026, 3, 9, 13), wd.NextAfter(Utc(2026, 3, 6, 15), Tz)); // Friday after 09:00 → Monday
        Assert.NotNull(new RecurrenceRule("weekly", [], null, new TimeOnly(9, 0)).Problem());
        Assert.NotNull(new RecurrenceRule("hourly", null, null, new TimeOnly(9, 0)).Problem());
    }

    [Fact]
    public void Each_occurrence_is_announced_once_even_after_a_restart_and_missed_ones_are_folded()
    {
        var (lib, sched, w, notices) = Make();
        sched.Create(w, Weekly(DayOfWeek.Friday, 9), Tz.Id, "turn-hash");
        sched.Start();
        Assert.Empty(notices);
        _time.Advance(Utc(2026, 3, 6, 14, 1) - _time.GetUtcNow());              // Friday 09:01
        Assert.Single(sched.Tick());
        Assert.Empty(sched.Tick());                                              // a second check announces nothing
        Assert.Equal(0, notices[0].Missed);
        Assert.Contains("won't run it on my own", notices[0].Text);
        Assert.Contains("every Friday at 09:00", notices[0].Text);

        // VoxStride restarts the same minute: the saved next time means no repeat
        sched.Dispose();
        var (_, again, _, n2) = Make();
        again.Start();
        Assert.Empty(n2);

        // the PC is off for three Fridays: one "missed" notice, not three
        _time.Advance(TimeSpan.FromDays(21));
        var late = again.Tick();
        var one = Assert.Single(late);
        Assert.Equal(3, one.Missed);
        Assert.Contains("You missed 3 reminders", one.Text);
        Assert.Contains("Fri 27 Mar 09:00, your time", one.Text);                // the user's local time, not UTC
        Assert.Empty(again.Tick());
        Assert.True(new WorkflowLibrary(LibPath, _time).Schedules().Single().NextDueUtc > _time.GetUtcNow());
        again.Dispose();
    }

    [Fact]
    public void Paused_deleted_or_disabled_reminders_stay_quiet_and_resuming_skips_missed_times()
    {
        var (lib, sched, w, notices) = Make();
        var sc = sched.Create(w, Weekly(DayOfWeek.Friday, 9), Tz.Id, "h");
        sched.SetEnabled(sc.Id, false);
        _time.Advance(TimeSpan.FromDays(10));
        Assert.Empty(sched.Tick());
        sched.SetEnabled(sc.Id, true);
        Assert.True(lib.Schedules().Single().NextDueUtc > _time.GetUtcNow());     // no burst of old reminders
        Assert.Empty(sched.Tick());

        lib.Disable(w.Id);                                                       // consent withdrawn on the workflow
        _time.Advance(TimeSpan.FromDays(7));
        Assert.Empty(sched.Tick());
        lib.Enable(w.Id);
        lib.SetSettings(new WorkflowSettings(SchedulesPaused: true));
        _time.Advance(TimeSpan.FromDays(7));
        Assert.Empty(sched.Tick());
        lib.SetSettings(new WorkflowSettings());
        lib.RemoveSchedule(sc.Id);
        _time.Advance(TimeSpan.FromDays(7));
        Assert.Empty(sched.Tick());
        Assert.Empty(notices);
    }

    [Fact]
    public void One_timer_for_the_earliest_reminder_and_none_when_nothing_is_scheduled()
    {
        var (lib, sched, w, _) = Make();
        sched.Start();
        Assert.Null(sched.ArmedFor);                                             // opt-in: nothing scheduled, no timer
        var sc = sched.Create(w, new RecurrenceRule("daily", null, null, new TimeOnly(9, 0)), Tz.Id, "h");
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromHours(2), sched.ArmedFor);   // 07:00 local now → 09:00
        sched.SetEnabled(sc.Id, false);
        Assert.Null(sched.ArmedFor);
        sched.SetEnabled(sc.Id, true);
        _time.Advance(TimeSpan.FromHours(3));
        sched.Tick();
        Assert.Equal(_time.GetUtcNow() + sched.MaxTimerWait, sched.ArmedFor);   // next is ~21 h away: capped re-check
        sched.Dispose();
        Assert.Null(sched.ArmedFor);
    }

    [Fact]
    public async Task A_reminder_never_runs_anything_and_is_created_only_from_the_users_words()
    {
        await using var rig = new WorkflowRig();
        var now = rig.H.Time.GetUtcNow();
        rig.Library.Add(new WorkflowDefinition("wf-00000002", "Mark save", 1, WorkflowState.Active, now, now, "test", [],
            [new WorkflowStep("s1", "demo_list_items", [], false, RiskTier.Read, "completed", "h", [], [], null)], DryRunPassed: true));
        var r = await rig.Call(rig.Say("every Friday at 9 remind me to run mark save"), "workflow_schedule", new JsonObject
        {
            ["action"] = "create", ["workflow"] = "Mark save", ["frequency"] = "weekly", ["days"] = new JsonArray("Friday"), ["time"] = "09:00",
        });
        Assert.True(r.Verified, r.Message);
        Assert.Contains("costs no AI calls", r.Message);
        var sc = Assert.Single(rig.Library.Schedules());
        Assert.Equal(VoxStride.Core.Execution.RunAuthority.HashTranscript("every Friday at 9 remind me to run mark save"), sc.CreatedFromTurnHash);
        var notices = new List<ScheduleNotice>();
        rig.Scheduler.Notice += notices.Add;
        rig.H.Time.Advance(sc.NextDueUtc - rig.H.Time.GetUtcNow() + TimeSpan.FromMinutes(1));
        rig.Scheduler.Tick();
        Assert.Single(notices);
        Assert.Contains("only reads information", notices[0].Text);
        Assert.Empty(rig.Tasks.All());                                          // nothing started
        Assert.Empty(rig.Demo.Marked);
        var bad = await rig.Call(rig.Say("remind me"), "workflow_schedule", new JsonObject { ["action"] = "create", ["workflow"] = "Mark save", ["frequency"] = "weekly", ["time"] = "09:00" });
        Assert.Equal("invalid_schedule", bad.ErrorCode);
        var paused = await rig.Call(rig.Say("pause that reminder"), "workflow_schedule", new JsonObject { ["action"] = "pause", ["scheduleId"] = sc.Id });
        Assert.True(paused.Verified);
        var deleted = await rig.Call(rig.Say("delete that reminder"), "workflow_schedule", new JsonObject { ["action"] = "delete", ["scheduleId"] = sc.Id });
        Assert.True(deleted.Verified);
        Assert.Empty(rig.Library.Schedules());
    }
}
