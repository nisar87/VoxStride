using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Usage;
using VoxStride.Core.Ux;
using VoxStride.Core.Workflows;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U10: task center view-model (B46), event-driven sources, shared task controls, companion cues from verified
/// events and character switching (B47), BYOK guide (B48), accessibility rules, placement and the character gate.</summary>
public sealed class U10TaskUxTests : IDisposable
{
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vx-u10-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly TaskGrantIssuer _grants;
    private readonly TaskService _tasks;
    private readonly ActiveSteps _steps;
    private readonly List<Guid> _interrupted = [];
    private readonly List<string> _submitted = [];

    public U10TaskUxTests()
    {
        Directory.CreateDirectory(_dir);
        _grants = new TaskGrantIssuer(_time);
        _tasks = new TaskService(new InMemoryTaskStore(), _grants, _time);
        _steps = new ActiveSteps(_time);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private CommandEnvelope Said(string words) =>
        new(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], _time.GetUtcNow(), InputMode.Typed, null, null);

    private TaskRecord Queue(string words, int priority = 0)
    {
        var t = _tasks.Accept(Said(words), priority);
        _tasks.Authorize(t.Id, _grants.Issue(Said(words), t.Id, ["files_create_document"], [_dir], TimeSpan.FromHours(1)));
        return t;
    }

    private TaskCommands Commands() => new(_tasks, id => _interrupted.Add(id), _submitted.Add);
    private TaskCenterModel Center(PendingApprovals? approvals = null, UsageLedger? usage = null, WorkflowLibrary? library = null, Func<Guid, Guid?>? taskOfRun = null) =>
        new(_tasks, _steps, Commands(), approvals, usage, library, () => new BudgetLimits(100_000, 20_000), t => t is not ("files_list" or "document_read"), taskOfRun);

    private static StepReceipt R(string tool, ToolOutcome o, bool verified, bool mutates, string summary, string[]? changed = null, string? rollback = null) =>
        new("s" + Guid.NewGuid().ToString("N")[..4], tool, o, verified, summary, changed ?? [], rollback, DateTimeOffset.UtcNow, mutates);

    private TaskRecord Running(string goal, params StepReceipt[] receipts)
    {
        var t = Queue(goal);
        Assert.Equal(t.Id, _tasks.StartNext()!.Id);
        foreach (var r in receipts) _tasks.Checkpoint(t.Id, r);
        return _tasks.Get(t.Id)!;
    }

    private static int Listeners(object target, string eventName)
    {
        var f = target.GetType().GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic);
        return (f?.GetValue(target) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    // ---------------- B46: receipts, evidence, outcomes ----------------

    [Fact]
    public void B46_history_shows_human_receipts_with_evidence_and_never_raw_read_content()
    {
        var t = Running("make the weekly report from the sales folder",
            R("document_read", ToolOutcome.Success, false, false, "Quarterly salary of Ahmed is 900000 PKR (private text from the file)"),
            R("files_create_document", ToolOutcome.Success, true, true, "Created report.docx in Documents.", [Path.Combine(_dir, "report.docx")], "rb-1"),
            R("files_move", ToolOutcome.Unknown, false, true, "Moved 2 files.", [Path.Combine(_dir, "a.txt")]),
            R("files_rename", ToolOutcome.Failure, false, true, "The file is in use."));
        using var center = Center();
        var h = center.History(t.Id);
        Assert.Equal(4, h.Count);
        Assert.Equal("Renaming a file", h[0].Step);                                     // newest first, plain words
        Assert.Equal(ExecutionStatus.Failed, h[0].Status);
        Assert.Equal(ExecutionStatus.Unverified, h[1].Status);
        Assert.StartsWith(TaskCenterModel.UnconfirmedPrefix, h[1].Summary);             // never reads as "done"
        Assert.DoesNotContain(ExecutionStatuses.UnverifiedText, h[1].Summary);         // not repeated under the label
        Assert.Equal(ExecutionStatuses.UnverifiedText, h[1].StatusLabel);
        Assert.False(h[1].CanUndo);
        Assert.Equal("Done and verified", h[2].StatusLabel);
        Assert.True(h[2].Evidence.SequenceEqual([Path.Combine(_dir, "report.docx")]));     // evidence path
        Assert.True(h[2].CanUndo);
        var read = h[3];
        Assert.Equal(ExecutionStatus.Completed, read.Status);
        Assert.DoesNotContain("900000", read.Summary);                                  // no raw private content from reads
        Assert.DoesNotContain("Ahmed", read.Spoken);
        Assert.All(h, r => Assert.DoesNotContain("\n", r.Summary));
    }

    [Theory]
    [InlineData("completed-verified")]
    [InlineData("completed-info")]
    [InlineData("needs-partial")]
    [InlineData("needs-unverified")]
    [InlineData("failed-none")]
    [InlineData("cancelled-none")]
    [InlineData("cancelled-partial")]
    public void Task_outcomes_use_the_shared_vocabulary_from_evidence_only(string c)
    {
        var ok = R("files_create_document", ToolOutcome.Success, true, true, "made");
        var read = R("files_list", ToolOutcome.Success, false, false, "listed");
        var unk = R("files_move", ToolOutcome.Unknown, false, true, "moved?");
        TaskRecord t;
        switch (c)
        {
            case "completed-verified": t = Running("a", ok); _tasks.Complete(t.Id, "done"); Assert.Equal(ExecutionStatus.Verified, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
            case "completed-info": t = Running("b", read); _tasks.Complete(t.Id, "done"); Assert.Equal(ExecutionStatus.Completed, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
            case "needs-partial": t = Running("c", ok); _tasks.NeedAttention(t.Id, "stuck"); Assert.Equal(ExecutionStatus.PartiallyCompleted, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
            case "needs-unverified": t = Running("d", ok, unk); _tasks.NeedAttention(t.Id, "check"); Assert.Equal(ExecutionStatus.Unverified, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
            case "failed-none": t = Running("e"); _tasks.Fail(t.Id, "no"); Assert.Equal(ExecutionStatus.Failed, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
            case "cancelled-none": t = Queue("f"); _tasks.Cancel(t.Id); Assert.Equal(ExecutionStatus.Cancelled, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
            default: t = Running("g", ok); _tasks.Cancel(t.Id); Assert.Equal(ExecutionStatus.PartiallyCompleted, TaskCenterModel.Outcome(_tasks.Get(t.Id)!)); break;
        }
        Assert.Null(TaskCenterModel.Outcome(Queue("fresh " + c)));   // nothing yet: no result shown, no fake progress
    }

    [Fact]
    public void Rows_list_open_work_first_with_current_step_and_what_it_acts_on_from_real_step_events()
    {
        var low = Queue("low priority job", -2);
        var high = Queue("urgent job", 5);
        var running = _tasks.StartNext()!;
        Assert.Equal(high.Id, running.Id);
        using var center = Center();
        Assert.Null(center.Task(high.Id)!.CurrentStep);                                // running but no step executing: not "working on X"
        _steps.Begin(high.Id, "s1", "ui_type_text", [ResourceClaim.Foreground(), new ResourceClaim(DesktopResources.Clipboard, ResourceAccess.Write), new ResourceClaim("window:w1", ResourceAccess.Write)]);
        var row = center.Tasks()[0];
        Assert.Equal(high.Id, row.Id);
        Assert.Equal("Working in an app window", row.CurrentStep);
        Assert.Equal("keyboard and mouse, the clipboard, an app window", row.ActingOn);
        Assert.Equal("Working", row.StateLabel);
        Assert.True(row.Actions.SequenceEqual([TaskAction.Pause, TaskAction.Cancel, TaskAction.PriorityUp, TaskAction.PriorityDown]));
        _steps.End(high.Id, "s1", "ui_type_text");
        Assert.Null(center.Task(high.Id)!.CurrentStep);
        Assert.Equal(low.Id, center.Tasks()[1].Id);
        Assert.Contains("urgent job", center.Tasks()[0].Spoken);
    }

    // ---------------- buttons = the voice path, no new authority ----------------

    [Fact]
    public void Buttons_pause_cancel_and_reprioritize_through_the_same_commands_as_voice()
    {
        var a = Queue("first");
        var b = Queue("second");
        _tasks.StartNext();
        using var center = Center();
        var r = center.Do(a.Id, TaskAction.Pause);
        Assert.True(r.Ok && r.Verified, r.Message);
        Assert.Equal(TaskState.Paused, _tasks.Get(a.Id)!.State);
        Assert.True(_interrupted.SequenceEqual([a.Id]));                                  // the running attempt is stopped at a step boundary
        for (var i = 0; i < 15; i++) center.Do(b.Id, TaskAction.PriorityUp);
        Assert.Equal(10, _tasks.Get(b.Id)!.Priority);                                   // clamped like task_control
        Assert.True(center.Do(a.Id, TaskAction.Resume).Ok);                             // grant still valid: back in the queue
        Assert.Equal(TaskState.Queued, _tasks.Get(a.Id)!.State);
        Assert.True(center.Do(b.Id, TaskAction.Cancel).Ok);
        Assert.Equal(TaskState.Cancelled, _tasks.Get(b.Id)!.State);
        Assert.False(center.Do(b.Id, TaskAction.Cancel).Ok);                            // finished: refused
        Assert.Empty(_submitted);
    }

    [Fact]
    public void Continue_and_run_again_never_mint_permission_they_ask_through_the_conversation()
    {
        var t = Queue("tidy the reports folder");
        _tasks.StartNext();
        _tasks.RecoverAfterRestart();                                                  // grants are void after a restart
        var before = _tasks.Get(t.Id)!;
        Assert.Equal(TaskState.NeedsAttention, before.State);
        using var center = Center();
        Assert.True(center.Task(t.Id)!.Actions.SequenceEqual([TaskAction.Continue, TaskAction.Cancel]));
        var r = center.Do(t.Id, TaskAction.Continue);
        Assert.True(r.Ok);
        Assert.False(r.Verified);                                                       // nothing happened yet; never claimed as done
        Assert.True(_submitted.SequenceEqual([TaskCommands.ContinueWords(before)]));
        var after = _tasks.Get(t.Id)!;
        Assert.Equal(TaskState.NeedsAttention, after.State);                            // unchanged until the user's turn authorizes it
        Assert.Equal(before.GrantId, after.GrantId);
        Assert.Equal(GrantDecision.NoGrant, _tasks.CheckWrite(t.Id, "files_create_document", [Path.Combine(_dir, "x.docx")]));
        Assert.False(center.Do(t.Id, TaskAction.RunAgain).Ok);                          // not finished yet

        // a paused task whose grant is gone: Resume refuses and says how to give the OK
        var p = Queue("second job");
        _tasks.Pause(p.Id);
        _grants.Revoke(_tasks.Get(p.Id)!.GrantId!.Value);
        var res = center.Do(p.Id, TaskAction.Resume);
        Assert.False(res.Ok);
        Assert.Equal("needs_user_words", res.Code);
        Assert.Equal(TaskState.NeedsAttention, _tasks.Get(p.Id)!.State);

        _tasks.Cancel(t.Id);
        Assert.True(center.Do(t.Id, TaskAction.RunAgain).Ok);
        Assert.Equal("Start this again as a background task: tidy the reports folder", _submitted[^1]);
    }

    // ---------------- event-driven, no leaks ----------------

    [Fact]
    public async Task The_task_center_is_event_driven_and_dispose_removes_every_listener()
    {
        var inner = new GateApproval();
        var approvals = new PendingApprovals(inner, _time);
        var ledger = new UsageLedger(_time, () => new BudgetLimits(0, 0));
        var library = new WorkflowLibrary(Path.Combine(_dir, "wf.json"), _time);
        var baseline = (Listeners(_tasks, "Changed"), _steps.ListenerCount, approvals.ListenerCount, Listeners(ledger, "Recorded"), Listeners(library, "Changed"));
        var seen = new List<TaskCenterArea>();
        var center = Center(approvals, ledger, library);
        center.Changed += a => seen.Add(a);

        var t = Queue("job");
        Assert.Contains(TaskCenterArea.Tasks, seen);
        seen.Clear();
        _steps.Begin(t.Id, "s1", "files_list", []);
        Assert.True(seen.SequenceEqual([TaskCenterArea.Tasks]));
        seen.Clear();
        var waiting = approvals.RequestAsync(new ApprovalRequest(Guid.NewGuid(), "files_recycle", "files.recycle", "d", "Recycle 2 files?", ["a.txt", "b.txt"], RiskTier.High), CancellationToken.None);
        Assert.True(seen.Single().HasFlag(TaskCenterArea.Approvals));
        inner.Release(null);
        await waiting;
        seen.Clear();
        ledger.RecordReported("classic", "Claude", "m", 10, 5, UsageModality.Text);
        Assert.True(seen.SequenceEqual([TaskCenterArea.Usage]));
        seen.Clear();
        library.SetSettings(new WorkflowSettings(true));
        Assert.True(seen.SequenceEqual([TaskCenterArea.Workflows]));

        center.Dispose();
        seen.Clear();
        Queue("after dispose");
        _steps.End(t.Id, "s1", "files_list");
        Assert.Empty(seen);
        Assert.Equal(baseline, (Listeners(_tasks, "Changed"), _steps.ListenerCount, approvals.ListenerCount, Listeners(ledger, "Recorded"), Listeners(library, "Changed")));
    }

    private sealed class GateApproval : IUserApproval
    {
        private TaskCompletionSource<Approval?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ApprovalRequest? Last { get; private set; }
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) { Last = request; return _tcs.Task; }
        public void Release(Approval? a) { var t = _tcs; _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously); t.SetResult(a); }
    }

    [Fact]
    public async Task Pending_approvals_show_why_and_exact_targets_and_pass_the_decision_through_unchanged()
    {
        var inner = new GateApproval();
        var pending = new PendingApprovals(inner, _time);
        var lines = Enumerable.Range(1, 25).Select(i => $"C:\\Users\\me\\Documents\\file{i}.txt\u0007").ToList();
        var req = new ApprovalRequest(Guid.NewGuid(), "files_recycle", "files.recycle", "digest-1", "Background task: Move 25 files to the Recycle Bin?", lines, RiskTier.High);
        var call = pending.RequestAsync(req, CancellationToken.None);
        var p = Assert.Single(pending.All());
        Assert.True(p.FromBackgroundTask);
        Assert.StartsWith("A background task you started wants to do this.", p.Why);
        Assert.Contains("can't easily be undone", p.Why);
        Assert.Equal(PendingApprovals.MaxTargets + 1, p.Targets.Count);
        Assert.Equal("C:\\Users\\me\\Documents\\file1.txt", p.Targets[0]);              // control characters removed
        Assert.Contains("5 more", p.Targets[^1]);
        var sameRequest = ReferenceEquals(req, inner.Last);
        Assert.True(sameRequest);                                                   // the request reaches the trusted UI unchanged
        var approval = new Approval(Guid.NewGuid(), req.RunId, "digest-1", "files.recycle", DateTimeOffset.UtcNow.AddMinutes(1), "ui-click");
        inner.Release(approval);
        var passed = await call;
        var sameApproval = ReferenceEquals(approval, passed);
        Assert.True(sameApproval);                                              // never altered or synthesized
        Assert.Empty(pending.All());
        var declined = pending.RequestAsync(req, CancellationToken.None);
        inner.Release(null);
        Assert.Null(await declined);
        Assert.Empty(pending.All());
        Assert.Contains("read content from the screen", PendingApprovals.Why(req with { Operation = "task.confirm_after_untrusted", Title = "x" }));
    }

    // ---------------- step events from the real broker ----------------

    private sealed class ProbeTool : ToolBase
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ToolDefinition Definition { get; } = new("ui_probe_u10", "Probe.", Schema.Object(), RiskTier.LowReversible, true);
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Go.Task.WaitAsync(ct);
            return ToolResult.Ok(new JsonObject(), "done", true);
        }
    }

    [Fact]
    public async Task Working_is_shown_only_while_the_broker_really_executes_a_step()
    {
        using var h = new Harness();
        var probe = new ProbeTool();
        h.Registry.Add(probe);
        var broker = new ToolBroker(h.Registry, h.Authority, h.Journal, h.Approvals, h.Rules, h.Events, h.Time) { Locks = new ResourceLocks() };
        var taskId = Guid.NewGuid();
        broker.Started += (a, r, claims) => _steps.Begin(taskId, r.StepId, r.ToolName, claims);
        broker.Completed += (a, r, _, _) => _steps.End(taskId, r.StepId, r.ToolName);
        var auth = h.Mint("ui_probe_u10");

        // a step refused before execution never shows as working
        var refused = await broker.DispatchAsync(new ToolRequest(Guid.Empty, "s0", "k0", 1, "system_get_free_space", []), auth, CancellationToken.None);
        Assert.Equal(ToolOutcome.Failure, refused.Outcome);
        Assert.False(_steps.AnyRunning);

        var run = broker.DispatchAsync(new ToolRequest(Guid.Empty, "s1", "k1", 1, "ui_probe_u10", []), auth, CancellationToken.None);
        await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var s = Assert.Single(_steps.All());
        Assert.Equal("Working in an app window", s.Label);
        Assert.Equal("keyboard and mouse", s.ActingOn);                                  // an unknown changing tool takes the strictest claim
        var cue = CompanionCues.Background(_steps.All(), [], [], _time.GetUtcNow());
        Assert.Equal(BackgroundCueKind.Working, cue.Kind);
        probe.Go.SetResult();
        await run;
        Assert.False(_steps.AnyRunning);
        Assert.Equal(BackgroundCueKind.None, CompanionCues.Background(_steps.All(), [], [], _time.GetUtcNow()).Kind);
    }

    // ---------------- companion cues ----------------

    [Fact]
    public void Companion_cues_come_from_verified_events_only_and_thinking_is_never_endless()
    {
        var t = Running("prepare the invoice");
        var since = _time.GetUtcNow();
        Assert.Equal(BackgroundCueKind.None, CompanionCues.Background(_steps.All(), [], _tasks.All(), since).Kind);   // running, nothing executing
        var p = PendingApprovals.Describe(new ApprovalRequest(Guid.NewGuid(), "files_recycle", "op", "d", "Background task: Recycle?", ["a"], RiskTier.High), _time.GetUtcNow());
        var waiting = CompanionCues.Background([], [p], _tasks.All(), since, _ => t.Id, showTitles: true);
        Assert.Equal(BackgroundCueKind.AwaitingApproval, waiting.Kind);
        Assert.Contains("prepare the invoice", waiting.Text);
        var neutral = CompanionCues.Background([], [p], _tasks.All(), since, _ => t.Id);   // default: no titles on the always-on-top window
        Assert.Equal("A background task needs your OK", neutral.Text);
        _time.Advance(TimeSpan.FromSeconds(1));
        _tasks.Checkpoint(t.Id, R("files_create_document", ToolOutcome.Success, true, true, "made"));
        _tasks.NeedAttention(t.Id, "stuck");
        Assert.Equal(BackgroundCueKind.Partial, CompanionCues.Background([], [], _tasks.All(), since).Kind);
        Assert.Equal(BackgroundCueKind.None, CompanionCues.Background([], [], _tasks.All(), _time.GetUtcNow()).Kind); // dismissed: older news isn't repeated
        var f = Running("other");
        _time.Advance(TimeSpan.FromSeconds(1));
        _tasks.Checkpoint(f.Id, R("files_move", ToolOutcome.Unknown, false, true, "?"));
        _tasks.Fail(f.Id, "broken");
        var bad = CompanionCues.Background([], [], _tasks.All(), since);
        Assert.Contains(ExecutionStatuses.UnverifiedText, bad.Text);

        Assert.False(CompanionCues.ThinkingIsStale(since, since + TimeSpan.FromSeconds(10)));
        Assert.True(CompanionCues.ThinkingIsStale(since, since + TimeSpan.FromSeconds(16)));
        Assert.True(CompanionCues.ReduceMotion(false, windowsAnimationsOn: false));     // Windows setting respected (read-only)
        Assert.True(CompanionCues.ReduceMotion(true, true));
        Assert.False(CompanionCues.ReduceMotion(false, true));
    }

    private sealed class FakeView : ICompanionCueView
    {
        public List<BackgroundCue> Shown { get; } = [];
        public void ShowBackground(BackgroundCue cue) => Shown.Add(cue);
    }

    [Fact]
    public void B47_switching_character_while_a_task_runs_keeps_task_state_and_voice_and_leaks_no_handlers()
    {
        var approvals = new PendingApprovals(new AutoApprove(), _time);
        var t = Running("compile the monthly summary", R("files_create_document", ToolOutcome.Success, true, true, "made"));
        _steps.Begin(t.Id, "s2", "files_create_document", [new ResourceClaim(DesktopResources.UserFiles, ResourceAccess.Write)]);
        var baseline = (Listeners(_tasks, "Changed"), _steps.ListenerCount, approvals.ListenerCount);
        using var presenter = new CompanionPresenter(_tasks, _steps, approvals, _time, a => a());
        Assert.Equal((baseline.Item1 + 1, baseline.Item2 + 1, baseline.Item3 + 1), (Listeners(_tasks, "Changed"), _steps.ListenerCount, approvals.ListenerCount));
        var snapshot = JsonSerializer.Serialize(_tasks.Get(t.Id));
        int voiceRestarts = 0, greetings = 0;
        var weak = new List<WeakReference>();
        void Switch(int i)
        {
            var plan = CharacterSwitchPolicy.Plan(liveOn: true, presenter.BackgroundWorkActive, conversationBusy: false);
            Assert.True(plan.ApplyLookNow);
            if (plan.RestartVoiceNow) voiceRestarts++;
            if (plan.Greet) greetings++;
            var v = new FakeView();
            presenter.Attach(v);                                                      // the new character's view; nothing resubscribes
            if (i < 49) weak.Add(new WeakReference(v));
        }
        for (var i = 0; i < 50; i++) Switch(i);
        Assert.Equal(0, voiceRestarts);                                               // no extra voice session while the task runs
        Assert.Equal(0, greetings);
        Assert.Equal(snapshot, JsonSerializer.Serialize(_tasks.Get(t.Id)));          // task state untouched
        Assert.Equal((baseline.Item1 + 1, baseline.Item2 + 1, baseline.Item3 + 1), (Listeners(_tasks, "Changed"), _steps.ListenerCount, approvals.ListenerCount));
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.All(weak, w => Assert.False(w.IsAlive));                                // detached views are not held
        Assert.Equal(BackgroundCueKind.Working, presenter.Current.Kind);

        _steps.End(t.Id, "s2", "files_create_document");
        _tasks.Complete(t.Id, "done");
        Assert.False(presenter.BackgroundWorkActive);
        var idle = CharacterSwitchPolicy.Plan(true, presenter.BackgroundWorkActive, false);
        Assert.True(idle.RestartVoiceNow && idle.Greet);                               // the usual hello only when nothing runs
        Assert.True(CharacterSwitchPolicy.Plan(true, false, conversationBusy: true).VoiceDeferred);
        Assert.False(CharacterSwitchPolicy.Plan(false, true, true).RestartVoiceNow);
        presenter.Dispose();
        Assert.Equal(baseline, (Listeners(_tasks, "Changed"), _steps.ListenerCount, approvals.ListenerCount));
    }

    [Fact]
    public void Review_fix_4_dismiss_clears_a_stopped_task_cue_until_something_new_happens()
    {
        var views = new FakeView();
        using var presenter = new CompanionPresenter(_tasks, _steps, null, _time, a => a());
        presenter.Attach(views);
        var t = Running("job one", R("files_create_document", ToolOutcome.Success, true, true, "made"));
        _time.Advance(TimeSpan.FromSeconds(1));
        _tasks.NeedAttention(t.Id, "stuck");
        Assert.Equal(BackgroundCueKind.Partial, presenter.Current.Kind);
        Assert.Equal("A background task needs you (part done)", presenter.Current.Text);
        _time.Advance(TimeSpan.FromSeconds(1));
        presenter.Dismiss();
        Assert.Equal(BackgroundCueKind.None, presenter.Current.Kind);
        Assert.Equal(BackgroundCueKind.None, views.Shown[^1].Kind);
        _time.Advance(TimeSpan.FromSeconds(1));
        var u = Running("job two");
        _tasks.Fail(u.Id, "broken");
        Assert.Equal(BackgroundCueKind.Error, presenter.Current.Kind);                  // new news shows again
    }

    [Fact]
    public async Task Review_fix_7_presenter_updates_from_many_threads_end_on_the_latest_cue()
    {
        var view = new FakeView();
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var presenter = new CompanionPresenter(_tasks, _steps, null, _time, posted.Enqueue);
        presenter.Attach(view);
        var t = Running("parallel job");
        foreach (var a in posted) a();
        posted.Clear();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            for (var k = 0; k < 200; k++) { _steps.Begin(t.Id, $"s{i}-{k}", "files_list", []); _steps.End(t.Id, $"s{i}-{k}", "files_list"); }
        })));
        foreach (var a in posted.Reverse()) a();                                       // the UI runs posts out of order (oldest last)
        Assert.Equal(BackgroundCueKind.None, presenter.Current.Kind);
        Assert.Equal(presenter.Current, view.Shown[^1]);                               // only the newest cue was applied last
    }

    [Fact]
    public void Review_fix_5_6_notes_hide_model_text_and_run_again_words_are_previewed_exactly()
    {
        var t = Running("summarise the salary sheet");
        _tasks.NeedAttention(t.Id, "The workflow stopped: cell B2 said 'Ahmed 900000'.");
        using var center = Center();
        var row = center.Task(t.Id)!;
        Assert.DoesNotContain("900000", row.Note);
        Assert.Contains("needs you", row.Note);
        var fixedNote = Running("other");
        _tasks.NeedAttention(fixedNote.Id, "I couldn't finish this attempt; what's done so far is kept.");
        Assert.Equal("I couldn't finish this attempt; what's done so far is kept.", center.Task(fixedNote.Id)!.Note);
        _tasks.Cancel(t.Id);
        Assert.Equal("Start this again as a background task: summarise the salary sheet", center.WordsFor(t.Id, TaskAction.RunAgain));
        var view = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "TaskCenterView.xaml.cs"));
        Assert.Contains("_model.WordsFor(id, a)", view);                                  // shown in the confirmation before sending
    }

    // ---------------- usage and workflows ----------------

    [Fact]
    public void Usage_dashboard_shows_today_session_last_run_and_tasks_with_unknown_cost_without_a_price()
    {
        var prices = new PriceTable();
        prices.Set(new PriceEntry("OpenAI", "gpt-test", 1m, 2m, "USD", "fixture", new DateOnly(2026, 11, 30)));
        var ledger = new UsageLedger(_time, () => new BudgetLimits(0, 0), prices);
        var t = Queue("summarize the inbox");
        var owner = "task:" + t.Id.ToString("N");
        ledger.RecordReported("classic", "Claude", "claude-x", 1000, 500, UsageModality.Text);
        using (var res = ledger.TryReserve("OpenAI", "gpt-test", Guid.NewGuid(), owner, 100, out _)) res!.Commit(1_000_000, 0, 100, "task");
        ledger.RecordReported("classic", "Ollama", "qwen3:8b", 50, 50, UsageModality.Text);
        using var center = Center(usage: ledger);
        var u = center.Usage();
        Assert.Contains(u.Session, l => l.Provider == "Claude" && l.Cost == UsageDashboard.Unknown && l.Tokens == 1500);
        Assert.Contains(u.Session, l => l.Provider == "OpenAI" && l.Cost.StartsWith("1 USD", StringComparison.Ordinal));
        Assert.Contains(u.Session, l => l.Provider == "Ollama" && l.Cost.StartsWith("free", StringComparison.Ordinal));
        Assert.Contains(u.Today, l => l.Provider == "Claude" && l.Tokens == 1500 && l.Cost == UsageDashboard.Unknown);
        var task = Assert.Single(u.ByTask);
        Assert.Equal("Task: summarize the inbox", task.Scope);
        Assert.Equal(1_000_000, task.Tokens);
        Assert.Contains(100_000.ToString("N0"), u.LimitsText);
        Assert.Contains("can't cap your provider bill", UsageView.Disclaimer);
    }

    [Fact]
    public void Workflow_library_review_enable_disable_delete_never_skips_review_or_shows_templates()
    {
        var library = new WorkflowLibrary(Path.Combine(_dir, "wf.json"), _time);
        var step = new WorkflowStep("s1", "files_create_document", new JsonObject { ["path"] = "C:\\secret\\salary.docx" }, true, RiskTier.LowReversible, "created", "h", [], [], null);
        var wf = library.Add(new WorkflowDefinition("wf1", "Weekly report", 1, WorkflowState.Candidate, _time.GetUtcNow(), _time.GetUtcNow(), "learned", [], [step]));
        using var center = Center(library: library);
        var row = Assert.Single(center.Workflows());
        Assert.Contains("Not reviewed yet", row.StateLabel);
        Assert.True(row.Steps.SequenceEqual(["1. Creating a document (changes something)"]));
        Assert.DoesNotContain("salary", JsonSerializer.Serialize(row));
        Assert.True(center.Workflow(wf.Id, WorkflowAction.Disable).Ok);
        Assert.Equal(WorkflowState.Disabled, library.Get(wf.Id)!.State);
        var en = center.Workflow(wf.Id, WorkflowAction.Enable);
        Assert.True(en.Ok);
        Assert.Contains("needs a review", en.Message);
        Assert.Equal(WorkflowState.Candidate, library.Get(wf.Id)!.State);              // enabling never makes an unreviewed workflow runnable
        Assert.True(center.Workflow(wf.Id, WorkflowAction.Delete).Ok);
        Assert.Null(library.Get(wf.Id));
        Assert.False(center.Workflow(wf.Id, WorkflowAction.Delete).Ok);
    }

    // ---------------- B48 BYOK guide ----------------

    [Fact]
    public void B48_provider_guide_uses_official_https_links_explains_storage_billing_and_failures()
    {
        var hosts = new Dictionary<ProviderKind, string[]>
        {
            [ProviderKind.Gemini] = ["aistudio.google.com", "ai.google.dev"],
            [ProviderKind.OpenAI] = ["platform.openai.com", "developers.openai.com"],
            [ProviderKind.Claude] = ["platform.claude.com"],
            [ProviderKind.Ollama] = ["ollama.com"],
        };
        Assert.Equal(4, ProviderGuide.All.Count);
        foreach (var g in ProviderGuide.All)
        {
            foreach (var url in new[] { g.KeyUrl, g.BillingUrl, g.LimitsUrl, g.UsageUrl, g.DocsUrl }.Where(u => u.Length > 0))
            {
                var uri = new Uri(url);
                Assert.Equal("https", uri.Scheme);
                Assert.Contains(uri.Host, hosts[g.Kind]);
            }
            Assert.NotEmpty(g.Steps);
            foreach (var e in Enum.GetValues<ProviderErrorKind>()) Assert.False(string.IsNullOrWhiteSpace(ProviderGuide.Explain(g.Kind, e)));
        }
        Assert.Contains("Windows Credential Manager", ProviderGuide.KeyStorage);
        Assert.Contains("never written to VoxStride's settings file, logs or diagnostics", ProviderGuide.KeyStorage);
        Assert.Contains("Never paste your key into a chat", ProviderGuide.NeverShare);
        Assert.Contains("can't cap your bill", ProviderGuide.BudgetExplained);
        Assert.Contains("without any AI", ProviderGuide.LocalFallback);
        var all = string.Join("\n", ProviderGuide.All.SelectMany(g => g.Steps.Append(g.BillingNote).Append(g.WhatItDoes))) + ProviderGuide.WhatIsAKey + ProviderGuide.KeyStorage;
        var keyLike = System.Text.RegularExpressions.Regex.Matches(all, @"(sk-ant-|sk-proj-|AIza[0-9A-Za-z_-]{10})").Count;
        Assert.Equal(0, keyLike);           // no embedded or example key
        Assert.Contains("no shared key", ProviderGuide.WhatIsAKey);
    }

    // ---------------- accessibility, DPI and placement ----------------

    [Fact]
    public void Accessibility_rules_catch_unnamed_type_named_unfocusable_and_unreachable_controls()
    {
        var els = new[]
        {
            new A11yElement("ok", "button", "Pause", true, true, true, true),
            new A11yElement("noname", "button", "", true, true, true, true),
            new A11yElement("type", "listitem", "VoxStride.Core.Ux.TaskRow", true, true, true, true),
            new A11yElement("record", "listitem", "TaskRow { Id = 1, Title = x }", true, true, true, true),
            new A11yElement("nofocus", "checkbox", "Keep on top", true, false, true, true),
            new A11yElement("hidden", "button", "", true, false, true, false),          // collapsed: not checked
            new A11yElement("disabled", "button", "", true, false, false, true),
            new A11yElement("text", "text", "", false, false, true, true),
            new A11yElement("unreached", "button", "Cancel", true, true, true, true),
        };
        var f = AccessibilityAudit.Check(els, new HashSet<string> { "ok", "noname", "type", "record" });
        Assert.Equal("name-missing:noname|name-is-type:type|name-is-type:record|not-keyboard-focusable:nofocus|not-tab-reachable:unreached", string.Join("|", f.Select(x => x.Rule + ":" + x.Path)));
        var uia = AccessibilityAudit.CheckUia([
            new UiElement("e1", "button", "", null, null, true, false, ["invoke", "focus"], 1, 1, 10, 10, 2),
            new UiElement("e2", "button", "Run", null, null, true, false, ["invoke", "focus"], 1, 1, 10, 10, 2),
            new UiElement("e3", "scrollbar", "", null, null, true, false, ["scroll"], 1, 1, 10, 10, 2),
            new UiElement("e4", "button", "Close", "Close", null, true, false, ["invoke"], 1, 1, 10, 10, 2)]);   // title-bar chrome
        Assert.Equal("name-missing", Assert.Single(uia).Rule);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void Control_center_minimum_size_fits_a_1080p_screen_at_100_150_and_200_percent(double scale)
    {
        Assert.True(AccessibilityAudit.FitsAtScale(720, 480, 1920, 1080, scale).Fits);   // MainWindow MinWidth/MinHeight (U10)
        Assert.True(AccessibilityAudit.FitsAtScale(560, 480, 1920, 1080, scale).Fits);   // setup wizard
        if (scale >= 2.0) Assert.False(AccessibilityAudit.FitsAtScale(860, 560, 1920, 1080, scale).Fits); // the old minimum didn't fit at 200 %
    }

    [Fact]
    public void Companion_placement_survives_unplugged_monitors_and_can_move_to_the_next_screen()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        var right = new ScreenRect(1920, 0, 1280, 984);
        Assert.Equal((2800.0, 400.0), WindowPlacement.Place(2800, 400, 360, 560, [primary, right], primary));     // still on the second monitor
        Assert.Equal((1548.0, 480.0), WindowPlacement.Place(2800, 400, 360, 560, [primary], primary));            // that monitor was unplugged
        Assert.Equal((1560.0, 480.0), WindowPlacement.Place(1800, 700, 360, 560, [primary], primary));            // half off-screen: pulled inside
        Assert.Equal((1548.0, 480.0), WindowPlacement.Place(double.NaN, 0, 360, 560, [primary], primary));
        Assert.Equal((2828.0, 424.0), WindowPlacement.NextMonitor(new ScreenRect(100, 100, 360, 560), [primary, right]));
        Assert.Equal((1548.0, 480.0), WindowPlacement.NextMonitor(new ScreenRect(2000, 100, 360, 560), [primary, right]));
        Assert.Null(WindowPlacement.NextMonitor(new ScreenRect(0, 0, 360, 560), [primary]));
    }

    // ---------------- character gate ----------------

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public void Character_gate_nova_master_is_unmodified_and_profile_statuses_match_the_art_on_disk()
    {
        var root = Benchmark.RepoRoot;
        const string novaApproved = "95b5761804c7f820369c1ca86a89b1629750c9234ebeeb9911f06b46fb5b851c";
        var nova = Path.Combine(root, "art", "characters", "nova", "master", "nova_master_neutral.png");
        Assert.Equal(novaApproved, Sha(nova));
        Assert.StartsWith(novaApproved, File.ReadAllText(Path.Combine(root, "art", "characters", "nova", "master", "SHA256SUMS.txt")).Trim());
        var expected = new Dictionary<string, string> { ["zara"] = "approved", ["sage"] = "approved", ["ayaan"] = "received_candidate", ["kai"] = "received_candidate", ["rehan"] = "replacement_requested" };
        foreach (var (id, status) in expected)
        {
            var profile = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "tools", "AvatarArt", "characters", id + ".json")))!.AsObject();
            Assert.Equal(status, (string?)profile["status"]);
            var master = Path.Combine(root, "art", "characters", id, "master", id + "_master_neutral.png");
            Assert.True(File.Exists(master), id);
            if (status == "approved") Assert.Equal((string?)profile["approvedMasterSha256"], Sha(master));
            else Assert.Null(profile["approvedMasterSha256"]);                          // a candidate is never recorded as approved
        }
    }
}
