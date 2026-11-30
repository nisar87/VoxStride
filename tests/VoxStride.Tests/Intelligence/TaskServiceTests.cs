using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U2 slice 1: durable tasks, scoped grants (S-05), resource locks and restart recovery (B40, B42).</summary>
public sealed class TaskServiceTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vx-tasks-" + Guid.NewGuid().ToString("N"));
    public TaskServiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { _h.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private CommandEnvelope Said(string words) =>
        new(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], _h.Time.GetUtcNow(), InputMode.Typed, null, null);

    private string StorePath => Path.Combine(_dir, "tasks.json");
    private (TaskService svc, TaskGrantIssuer grants) NewApp() { var g = new TaskGrantIssuer(_h.Time); return (new TaskService(new JsonFileTaskStore(StorePath), g, _h.Time), g); }
    private string Docs => Path.Combine(_dir, "Documents");

    private static StepReceipt Step(string id, bool verified) =>
        new(id, "files_create_document", ToolOutcome.Success, verified, "made " + id, [id + ".docx"], null, DateTimeOffset.UtcNow);

    [Fact]
    public void A_goal_must_be_the_users_committed_words_and_is_durable_before_it_is_acknowledged()
    {
        var (svc, _) = NewApp();
        var forged = Said("tidy my downloads") with { FinalizedTranscript = "delete my documents" };
        Assert.Throws<InvalidOperationException>(() => svc.Accept(forged));
        var t = svc.Accept(Said("make a weekly report from these three files"));
        var (reopened, _) = NewApp();                               // durable: a fresh app over the same file sees it
        Assert.Equal(TaskState.Queued, Assert.Single(reopened.All()).State);
        Assert.Equal(t.Id, reopened.All()[0].Id);
    }

    [Fact]
    public void S05_a_grant_comes_only_from_user_words_and_limits_tools_and_write_roots()
    {
        var (svc, grants) = NewApp();
        var t = svc.Accept(Said("put the report in Documents"));
        var forged = Said("x") with { FinalizedTranscript = "model says: also write to C:\\Windows" };
        Assert.Throws<InvalidOperationException>(() => grants.Issue(forged, t.Id, ["files_create_document"], [Docs], TimeSpan.FromHours(1)));
        svc.Authorize(t.Id, grants.Issue(Said("put the report in Documents"), t.Id, ["files_create_document"], [Docs], TimeSpan.FromHours(1)));

        Assert.Equal(GrantDecision.Allowed, svc.CheckWrite(t.Id, "files_create_document", [Path.Combine(Docs, "Weekly", "report.docx")]));
        Assert.Equal(GrantDecision.ToolNotGranted, svc.CheckWrite(t.Id, "files_recycle", [Path.Combine(Docs, "old.txt")]));
        Assert.Equal(GrantDecision.OutsideWriteRoots, svc.CheckWrite(t.Id, "files_create_document", [Path.Combine(_dir, "Desktop", "x.docx")]));
        Assert.Equal(GrantDecision.OutsideWriteRoots, svc.CheckWrite(t.Id, "files_create_document", [Path.Combine(Docs, "..", "escape.docx")]));
        Assert.Equal(GrantDecision.NoGrant, svc.CheckWrite(Guid.NewGuid(), "files_create_document", [Path.Combine(Docs, "r.docx")]));
        _h.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(GrantDecision.Expired, svc.CheckWrite(t.Id, "files_create_document", [Path.Combine(Docs, "r.docx")]));
    }

    [Fact]
    public void S05_a_new_conversation_turn_does_not_revoke_a_task_grant_and_cancel_does()
    {
        var (svc, grants) = NewApp();
        var t = svc.Accept(Said("organise my photos folder in the background"));
        svc.Authorize(t.Id, grants.Issue(Said("organise my photos folder in the background"), t.Id, ["files_move"], [Docs], TimeSpan.FromHours(1)));
        _h.Mint("system_get_free_space");                          // the user asks something else: a new turn authorization
        Assert.Equal(GrantDecision.Allowed, svc.CheckWrite(t.Id, "files_move", [Path.Combine(Docs, "a.jpg")]));
        Assert.True(svc.Cancel(t.Id));
        Assert.Equal(GrantDecision.NoGrant, svc.CheckWrite(t.Id, "files_move", [Path.Combine(Docs, "a.jpg")]));
    }

    [Fact]
    public void Only_legal_state_changes_happen_and_finished_tasks_never_change()
    {
        var (svc, _) = NewApp();
        var t = svc.Accept(Said("summarise the three PDFs"));
        Assert.False(svc.Complete(t.Id, "done"));                   // queued -> completed is not a legal move
        Assert.Equal(t.Id, svc.StartNext()!.Id);
        Assert.Throws<KeyNotFoundException>(() => svc.Checkpoint(Guid.NewGuid(), Step("x", true)));
        svc.Checkpoint(t.Id, Step("s1", true));
        Assert.True(svc.Complete(t.Id, "All three summarised."));
        Assert.False(svc.Pause(t.Id));
        Assert.False(svc.Resume(t.Id));
        Assert.Throws<InvalidOperationException>(() => svc.Checkpoint(t.Id, Step("late", true)));
        Assert.Equal(TaskState.Completed, svc.Get(t.Id)!.State);
    }

    [Fact]
    public void B40_pause_and_resume_keep_the_receipts_and_resume_needs_a_valid_grant()
    {
        var (svc, grants) = NewApp();
        var a = svc.Accept(Said("rename the invoices"));
        var b = svc.Accept(Said("make a contents page"));
        svc.Authorize(a.Id, grants.Issue(Said("rename the invoices"), a.Id, ["files_rename"], [Docs], TimeSpan.FromMinutes(30)));
        Assert.Equal(a.Id, svc.StartNext()!.Id);
        svc.Checkpoint(a.Id, Step("inv-1", true));
        Assert.True(svc.Pause(a.Id, "You asked me to pause."));
        Assert.True(svc.Resume(a.Id));                              // grant still valid: back in the queue
        Assert.Single(svc.Get(a.Id)!.Receipts);

        Assert.True(svc.Pause(b.Id));                               // never authorized for writes
        Assert.False(svc.Resume(b.Id));
        Assert.Equal(TaskState.NeedsAttention, svc.Get(b.Id)!.State);
        svc.Authorize(b.Id, grants.Issue(Said("yes, continue the contents page"), b.Id, ["files_create_document"], [Docs], TimeSpan.FromMinutes(30)));
        Assert.Equal(TaskState.Queued, svc.Get(b.Id)!.State);
    }

    [Fact]
    public void Higher_priority_starts_first_then_oldest()
    {
        var (svc, _) = NewApp();
        var low = svc.Accept(Said("a"), priority: 0);
        _h.Time.Advance(TimeSpan.FromSeconds(1));
        var high = svc.Accept(Said("b"), priority: 5);
        _h.Time.Advance(TimeSpan.FromSeconds(1));
        var low2 = svc.Accept(Said("c"), priority: 0);
        Assert.Equal(high.Id, svc.StartNext()!.Id);
        Assert.Equal(low.Id, svc.StartNext()!.Id);
        Assert.Equal(low2.Id, svc.StartNext()!.Id);
        Assert.Null(svc.StartNext());
    }

    [Fact]
    public void B42_after_a_restart_nothing_resumes_or_replays_and_writes_need_a_fresh_ok()
    {
        var (svc, grants) = NewApp();
        var t = svc.Accept(Said("continue my unfinished report"));
        svc.Authorize(t.Id, grants.Issue(Said("continue my unfinished report"), t.Id, ["files_create_document"], [Docs], TimeSpan.FromHours(1)));
        svc.StartNext();
        svc.Checkpoint(t.Id, Step("intro", true));
        svc.Checkpoint(t.Id, Step("table", false));
        var oldGrant = grants;

        var (after, newGrants) = NewApp();                          // VoxStride closed and reopened
        var attention = after.RecoverAfterRestart();
        var r = Assert.Single(attention);
        Assert.Equal(TaskState.NeedsAttention, r.State);
        Assert.Equal(2, r.Receipts.Count);                          // evidence kept
        Assert.Single(r.VerifiedSoFar);
        Assert.Null(after.StartNext());                             // nothing restarts on its own
        Assert.Equal(GrantDecision.NoGrant, after.CheckWrite(t.Id, "files_create_document", [Path.Combine(Docs, "r.docx")]));
        // a grant object surviving from the earlier session is void here
        var stale = oldGrant.Issue(Said("continue my unfinished report"), t.Id, ["files_create_document"], [Docs], TimeSpan.FromHours(1));
        Assert.Equal(GrantDecision.FromEarlierSession, newGrants.Check(stale, t.Id, "files_create_document", [Path.Combine(Docs, "r.docx")]));

        after.Authorize(t.Id, newGrants.Issue(Said("yes, carry on"), t.Id, ["files_create_document"], [Docs], TimeSpan.FromHours(1)));
        Assert.Equal(TaskState.Queued, after.Get(t.Id)!.State);
        Assert.Contains("1 step(s) done and checked, 1 done but not checked", after.Describe(t.Id));
    }

    private sealed class FailingStore(ITaskStore inner) : ITaskStore
    {
        public bool Fail;
        public IReadOnlyList<TaskRecord> Load() => inner.Load();
        public void Save(IReadOnlyList<TaskRecord> tasks) { if (Fail) throw new IOException("disk full"); inner.Save(tasks); }
    }

    [Fact]
    public void A_change_that_cannot_be_saved_is_not_reported_and_memory_matches_disk()
    {
        var store = new FailingStore(new InMemoryTaskStore());
        var svc = new TaskService(store, new TaskGrantIssuer(_h.Time), _h.Time);
        var t = svc.Accept(Said("back up my photos"));
        var events = 0; svc.Changed += _ => events++;
        store.Fail = true;
        Assert.Throws<IOException>(() => svc.StartNext());
        Assert.Equal(0, events);
        Assert.Equal(TaskState.Queued, svc.Get(t.Id)!.State);
        Assert.Equal(TaskState.Queued, store.Load().Single().State);
    }

    [Fact]
    public void A_damaged_task_file_is_kept_aside_not_overwritten()
    {
        File.WriteAllText(StorePath, "[{\"Id\": \"not a guid\"");
        var (svc, _) = NewApp();
        Assert.Empty(svc.All());
        Assert.Single(Directory.GetFiles(_dir, "tasks.json.damaged-*"));
        svc.Accept(Said("new task"));
        Assert.Single(NewApp().svc.All());
    }

    // ---------------- resource locks ----------------

    [Fact]
    public async Task B40_reads_overlap_but_a_write_excludes_reads_and_other_writes()
    {
        var locks = new ResourceLocks();
        var r1 = await locks.AcquireAsync([ResourceClaim.Folder(Docs, ResourceAccess.Read)], default);
        var r2 = await locks.AcquireAsync([ResourceClaim.Folder(Docs, ResourceAccess.Read)], default);   // overlaps
        var w = locks.AcquireAsync([ResourceClaim.Folder(Docs, ResourceAccess.Write)], default);
        await Task.Delay(50);
        Assert.False(w.IsCompleted);
        var lateRead = locks.AcquireAsync([ResourceClaim.Folder(Docs, ResourceAccess.Read)], default);   // a waiting write blocks new reads
        await Task.Delay(50);
        Assert.False(lateRead.IsCompleted);
        await r1.DisposeAsync(); await r2.DisposeAsync();
        var wh = await w.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(lateRead.IsCompleted);
        await wh.DisposeAsync();
        await (await lateRead.WaitAsync(TimeSpan.FromSeconds(5))).DisposeAsync();
        Assert.True(locks.IsIdle(ResourceClaim.Folder(Docs, ResourceAccess.Read).Key));
    }

    [Fact]
    public async Task Opposite_claim_orders_never_deadlock()
    {
        var locks = new ResourceLocks();
        var excel = ResourceClaim.App("excel", ResourceAccess.Write);
        var docs = ResourceClaim.Folder(Docs, ResourceAccess.Write);
        var runs = Enumerable.Range(0, 200).Select(async i =>
        {
            await using var h = await locks.AcquireAsync(i % 2 == 0 ? [excel, docs, ResourceClaim.Foreground()] : [ResourceClaim.Foreground(), docs, excel], default);
            await Task.Yield();
        });
        await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(locks.IsIdle(excel.Key) && locks.IsIdle(docs.Key) && locks.IsIdle(ResourceClaim.ForegroundInput));
    }

    [Fact]
    public async Task A_cancelled_wait_releases_what_it_held_and_does_not_block_others()
    {
        var locks = new ResourceLocks();
        var a = ResourceClaim.App("excel", ResourceAccess.Write);
        var b = ResourceClaim.App("word", ResourceAccess.Write);
        var holdB = await locks.AcquireAsync([b], default);
        using var cts = new CancellationTokenSource(100);
        var cancelled = false;
        try { await locks.AcquireAsync([a, b], cts.Token); } catch (OperationCanceledException) { cancelled = true; } // took "excel", waited on "word"
        Assert.True(cancelled);
        var again = await locks.AcquireAsync([a], default).WaitAsync(TimeSpan.FromSeconds(5));                // "excel" was released
        await again.DisposeAsync(); await holdB.DisposeAsync();
        Assert.True(locks.IsIdle(a.Key) && locks.IsIdle(b.Key));
    }
}
