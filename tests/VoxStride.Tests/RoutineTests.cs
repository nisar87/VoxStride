using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Voice;
using VoxStride.Core.Execution;
using VoxStride.Core.Routines;
using VoxStride.Core.Tasks;
using VoxStride.Core.Workflows;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Owner request 2026-12-08: "clean temporary files every day at 7 PM" is approved once, then runs by itself in the
/// user's own time zone; a missing time is asked for, never guessed; it can be paused or deleted.</summary>
public sealed class RoutineTests : IDisposable
{
    // 5 hours ahead of UTC all year (like Pakistan), independent of the machine running the tests
    private static readonly TimeZoneInfo Karachi = TimeZoneInfo.CreateCustomTimeZone("PKT-test", TimeSpan.FromHours(5), "PKT", "PKT");
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));   // 17:00 in Karachi
    private readonly InMemoryRoutineStore _store = new();
    private readonly List<string> _ran = [];
    private RoutineService Svc(Func<RoutineRecord, CancellationToken, Task<RoutineRunResult>>? runner = null) =>
        new(_store, _time, () => Karachi, runner ?? ((r, _) => { _ran.Add(r.Title); return Task.FromResult(new RoutineRunResult(true, "done")); }), id => id == Karachi.Id ? Karachi : null);

    private static RoutineRecord Make(RoutineService s, string title = "Clean temporary files", string time = "19:00", string kind = RoutineKinds.CleanupTemp, string words = "clean temporary files every day at 7PM") =>
        s.Create(title, kind, words, RunAuthority.HashTranscript(words), new RecurrenceRule("daily", null, null, TimeOnly.Parse(time)), null, null);

    public void Dispose() { }

    [Fact]
    public void Seven_PM_means_the_users_seven_PM_not_UTC()
    {
        var s = Svc();
        var r = Make(s);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.Zero), r.NextDueUtc);   // 19:00 at UTC+5 is 14:00 UTC, still today
        Assert.Equal(Karachi.Id, r.TimeZoneId);
    }

    [Fact]
    public async Task It_runs_once_when_due_then_again_the_next_day_without_asking()
    {
        var s = Svc(); Make(s);
        Assert.Empty(s.Tick());                                  // not due yet
        _time.Advance(TimeSpan.FromHours(2).Add(TimeSpan.FromMinutes(1)));
        await Task.WhenAll(s.Tick());
        Assert.Single(_ran);
        await Task.WhenAll(s.Tick());                            // the same occurrence never repeats
        Assert.Single(_ran);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero), s.All()[0].NextDueUtc);
        _time.Advance(TimeSpan.FromDays(1));
        await Task.WhenAll(s.Tick());
        Assert.Equal(2, _ran.Count);
        Assert.Equal("done", s.All()[0].LastResult);
    }

    [Fact]
    public async Task A_routine_missed_while_the_PC_was_off_runs_once_if_recent_and_is_skipped_if_old()
    {
        var s = Svc(); Make(s);
        _time.Advance(TimeSpan.FromHours(10));                   // started again 8 h after 7 PM
        await Task.WhenAll(s.Tick());
        Assert.Single(_ran);

        var s2 = new RoutineService(new InMemoryRoutineStore(), _time, () => Karachi, (r, _) => { _ran.Add("late"); return Task.FromResult(new RoutineRunResult(true, "x")); }, id => Karachi);
        Make(s2);
        _time.Advance(TimeSpan.FromDays(3));                     // off for days: no flood of old runs
        var skipped = new List<string>();
        s2.Finished += (_, res) => skipped.Add(res.Summary);
        await Task.WhenAll(s2.Tick());
        Assert.DoesNotContain("late", _ran);
        Assert.Contains(skipped, t => t.StartsWith("Skipped"));
    }

    [Fact]
    public async Task Paused_and_deleted_routines_never_run_and_resume_waits_for_the_next_time()
    {
        var s = Svc(); var r = Make(s);
        s.SetEnabled(r.Id, false);
        _time.Advance(TimeSpan.FromHours(3));
        await Task.WhenAll(s.Tick());
        Assert.Empty(_ran);
        var back = s.SetEnabled(r.Id, true)!;
        Assert.True(back.NextDueUtc > _time.GetUtcNow());         // nothing from the paused period is replayed
        Assert.True(s.Delete(r.Id));
        Assert.Empty(s.All());
    }

    [Fact]
    public async Task A_routine_whose_saved_words_were_changed_never_runs()
    {
        var s = Svc();
        var tampered = s.Create("Clean", RoutineKinds.CleanupTemp, "clean temp", "0000", new RecurrenceRule("daily", null, null, new TimeOnly(19, 0)), null, null);
        _time.Advance(TimeSpan.FromHours(3));
        await Task.WhenAll(s.Tick());
        Assert.Empty(_ran);
        Assert.Contains("changed", s.Find(tampered.Id)!.LastResult);
    }

    [Fact]
    public void Routines_are_found_by_short_id_or_title_only_when_unique()
    {
        var s = Svc(); var a = Make(s); Make(s, "Weekly report", "09:00", RoutineKinds.Task, "write the weekly report");
        Assert.Equal(a.Id, s.Find(a.ShortId)!.Id);
        Assert.Equal("Weekly report", s.Find("weekly")!.Title);
        Assert.Null(s.Find("e"));                                 // matches both titles
    }

    [Fact]
    public void Saved_routines_survive_a_restart_exactly()
    {
        var s = Svc(); var r = Make(s);
        var again = Svc();
        Assert.Equal(r with { }, again.All().Single());
    }

    // ---- the tool: what the user says becomes a routine only after one yes, and a missing time is asked for ----

    private sealed class Rig : IDisposable
    {
        public Harness H { get; } = new();
        public RoutineService Svc { get; }
        public RoutineManageTool Tool { get; }
        public RunAuthority Turns { get; }
        private sealed class NoPlanner : ITaskPlanner
        {
            public Task<RunSummary> RunAsync(CommandEnvelope prompt, CancellationToken ct) => throw new NotSupportedException();
        }
        public Rig(RoutineService svc, RunAuthority turns, TimeProvider time)
        {
            Svc = svc; Turns = turns;
            var grants = new TaskGrantIssuer(time);
            var taskService = new TaskService(new InMemoryTaskStore(), grants, time);
            var runner = new TaskRunner(taskService, new RunAuthority(time) { Exclusive = false }, new NoPlanner(), time);
            var tasks = new TaskToolServices(taskService, grants, runner, turns, () => [], _ => null) { Routines = new RoutineToolServices(svc, turns, () => []) };
            Tool = new RoutineManageTool(tasks);
        }
        public void Dispose() => H.Dispose();
    }

    private Rig NewRig() { var turns = new RunAuthority(_time); return new Rig(Svc(), turns, _time); }

    private static ToolContext Ctx(Rig rig, string words, out RunAuthority turns)
    {
        turns = rig.Turns;
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en", [], DateTimeOffset.UtcNow, InputMode.Live, null, null);
        var auth = turns.Mint(cmd, ["routine_manage", "files_list"], TimeSpan.FromMinutes(5));
        return new ToolContext(auth, rig.H.Journal, rig.H.Events, "s1", () => true);
    }

    [Fact]
    public async Task Without_a_time_the_tool_says_to_ask_for_it_and_creates_nothing()
    {
        using var rig = NewRig();
        var ctx = Ctx(rig, "clean temporary files every day", out _);
        var v = await rig.Tool.ValidateAsync(new JsonObject { ["action"] = "create", ["kind"] = "cleanup_temp", ["frequency"] = "daily" }, ctx, default);
        Assert.False(v.Ok);
        Assert.Equal("time_needed", v.ErrorCode);
        Assert.Empty(rig.Svc.All());
    }

    [Fact]
    public async Task With_a_time_creating_asks_once_showing_what_runs_and_when_and_then_it_exists()
    {
        using var rig = NewRig();
        var ctx = Ctx(rig, "clean temporary files everyday at 7PM", out _);
        var args = new JsonObject { ["action"] = "create", ["kind"] = "cleanup_temp", ["frequency"] = "daily", ["time"] = "19:00" };
        var v = await rig.Tool.ValidateAsync(args, ctx, default);
        Assert.True(v.Ok);
        var ask = v.ApprovalNeeded!;
        Assert.Equal("routines.create", ask.Operation);
        Assert.Contains(ask.Lines, l => l.Contains("every day at 19:00"));
        Assert.Contains(ask.Lines, l => l.Contains("permanently deletes temporary files older than 24 hours"));
        Assert.Contains(ask.Lines, l => l.Contains("without asking again"));
        Assert.Empty(rig.Svc.All());                              // nothing exists before the yes
        var r = await rig.Tool.ExecuteAsync(args, ctx, default);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Single(rig.Svc.All());
        Assert.Contains("every day at 19:00", r.Message);
    }

    private sealed class CountingClick : IUserApproval
    {
        public int Asked;
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) { Asked++; return Task.FromResult<Approval?>(null); }
    }

    [Theory] // audit F-06: with Full control on, one sentence could set up a daily permanent delete with no question, then or later
    [InlineData("cleanup_temp", "clean temporary files every day at 7 PM")]
    [InlineData("task", "sort my downloads every day at 7 PM")]
    public async Task With_full_control_on_creating_a_routine_is_still_asked(string kind, string words)
    {
        using var rig = NewRig();
        var ctx = Ctx(rig, words, out _);
        var args = new JsonObject { ["action"] = "create", ["kind"] = kind, ["frequency"] = "daily", ["time"] = "19:00" };
        var ask = (await rig.Tool.ValidateAsync(args, ctx, default)).ApprovalNeeded!;
        Assert.Equal("routines.create", ask.Operation);

        using var fc = new VoxStride.Core.Policy.FullControl(_time);
        fc.TurnOn(TimeSpan.FromHours(1), "test");
        Assert.False(fc.MayAutoApprove(ask, words, false, out var why));
        Assert.Equal(kind == "cleanup_temp" ? "permanent deletion" : "always asked", why);

        var click = new CountingClick();
        var approvals = new VoxStride.Core.Live.LiveApproval(click, _time) { FullControl = fc, WordsOf = _ => words };
        Assert.Null(await approvals.RequestAsync(ask, CancellationToken.None));
        Assert.Equal(1, click.Asked);                 // the question reached the user
        Assert.Empty(rig.Svc.All());                  // and nothing was created
    }

    [Fact]
    public async Task Pause_resume_list_and_delete_work_by_title_words()
    {
        using var rig = NewRig();
        var ctx = Ctx(rig, "pause my routine", out _);
        Make(rig.Svc);
        var paused = await rig.Tool.ExecuteAsync(new JsonObject { ["action"] = "pause", ["id"] = "temporary" }, ctx, default);
        Assert.True(paused.Verified);
        Assert.False(rig.Svc.All()[0].Enabled);
        var list = await rig.Tool.ExecuteAsync(new JsonObject { ["action"] = "list" }, ctx, default);
        Assert.Contains("(paused)", list.Message);
        var del = await rig.Tool.ExecuteAsync(new JsonObject { ["action"] = "delete" }, ctx, default);   // only one routine: no id needed
        Assert.True(del.Verified);
        Assert.Empty(rig.Svc.All());
    }

    [Fact]
    public async Task Nothing_is_created_or_changed_without_the_users_own_words()
    {
        using var rig = NewRig();
        var noWords = new ToolContext(rig.H.Mint("routine_manage"), rig.H.Journal, rig.H.Events, "s1", () => true);
        var v = await rig.Tool.ValidateAsync(new JsonObject { ["action"] = "create", ["kind"] = "cleanup_temp", ["time"] = "19:00" }, noWords, default);
        Assert.Equal("no_user_words", v.ErrorCode);
    }

    // ---- running the temp cleanup: through the broker, with the one approval the user gave ----

    [Fact]
    public async Task The_cleanup_runs_through_the_broker_removing_only_old_files_and_asks_nobody()
    {
        using var h = new Harness();
        var old = h.Temp.File("old.tmp", "x", DateTime.UtcNow.AddDays(-3));
        var fresh = h.Temp.File("fresh.tmp", "x", DateTime.UtcNow);
        var nobody = new AutoApprove { Approve = false };         // any question that isn't the approved routine would be declined
        var approvals = new RoutineApprovals(nobody, h.Time);
        var authority = new RunAuthority(h.Time) { Exclusive = false };
        var broker = new ToolBroker(h.Registry, authority, h.Journal, approvals, h.Rules, h.Events, h.Time);
        var runner = new RoutineRunner(broker, authority, approvals, (_, _, _) => Task.FromResult("n/a"), h.Time);
        var words = "clean temporary files every day at 7PM";
        var r = new RoutineRecord("abcd1234ef", "Clean temporary files", RoutineKinds.CleanupTemp, words, RunAuthority.HashTranscript(words),
            new RecurrenceRule("daily", null, null, new TimeOnly(19, 0)), "UTC", true, h.Time.GetUtcNow(), h.Time.GetUtcNow());
        var res = await runner.RunAsync(r, default);
        Assert.True(res.Ok, res.Summary);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));                          // newer than 24 h: kept
        Assert.Empty(nobody.Requests);                            // the user's approval at creation answered it
    }

    [Fact]
    public async Task The_standing_approval_covers_only_its_own_operation()
    {
        var nobody = new AutoApprove { Approve = false };
        var approvals = new RoutineApprovals(nobody, _time);
        var run = Guid.NewGuid();
        approvals.Allow(run, RoutineRunner.TempCleanupOperation, "abcd1234");
        var ok = await approvals.RequestAsync(new ApprovalRequest(run, "cleanup_apply_temp", RoutineRunner.TempCleanupOperation, "d", "t", [], RiskTier.Moderate), default);
        var other = await approvals.RequestAsync(new ApprovalRequest(run, "files_recycle", "files.recycle", "d", "t", [], RiskTier.Moderate), default);
        var afterUntrusted = await approvals.RequestAsync(new ApprovalRequest(run, "cleanup_apply_temp", RoutineRunner.TempCleanupOperation, "d", "t", [], RiskTier.Moderate, null, true), default);
        Assert.NotNull(ok);
        Assert.Null(other);                                       // asked the user, who said no
        Assert.Null(afterUntrusted);
        Assert.Equal(2, nobody.Requests.Count);
        approvals.Forget(run);
        Assert.Null(await approvals.RequestAsync(new ApprovalRequest(run, "cleanup_apply_temp", RoutineRunner.TempCleanupOperation, "d", "t", [], RiskTier.Moderate), default));
    }

    [Fact]
    public void Routines_are_never_available_inside_background_tasks()
    {
        Assert.True(TaskRunner.NeverInTasks("routine_manage"));
    }
}
