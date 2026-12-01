using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Routing;
using VoxStride.Core.Tasks;
using VoxStride.Core.Workflows;
using VoxStride.Tests.Intelligence.U11A;
using VoxStride.Tests.Intelligence.U11B;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11D;

/// <summary>
/// U11-D end to end on the typed product stack (TypedRig = AppHost wiring, scripted provider, synthetic files): local task
/// status/control (F-9), saved workflows by name with values asked by voice turn, scoped undo, and the run status of a
/// read whose tool failed (O-2). "Model calls" are conversation requests to the provider (background task rounds excluded).
/// </summary>
public sealed class U11DLocalRouteTests
{
    private static JsonObject J(params (string K, JsonNode? V)[] kv) => TypedCatalog.J(kv);
    private static int ConversationCalls(TypedRig rig) => rig.Model.Instructions.Count(s => !s.Contains("Background task (", StringComparison.Ordinal));

    /// <summary>Two background tasks whose planner is held in its first model round (so they stay unfinished).</summary>
    private static async Task<(TypedRig Rig, TaskRecord First, TaskRecord Second, TaskCompletionSource Gate)> TwoTasksAsync()
    {
        var rig = new TypedRig();
        await rig.StartupAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task") await gate.Task.WaitAsync(ct); };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), _ => new Reply("Done."));
        rig.Model.OnContains("in the background", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", "Job"), ("folders", TypedCatalog.A("Documents")))) : new Reply("Started."));
        await rig.TypeAsync("make the weekly sales report in the background");
        await rig.TypeAsync("copy my holiday photos in the background");
        var all = rig.Tasks.All().OrderBy(t => t.CreatedAt).ToList();
        Assert.Equal(2, all.Count);
        return (rig, all[0], all[1], gate);
    }

    // ------------------------------------------------------------------ F-9 task status and control

    [Fact]
    public async Task Task_status_and_control_run_locally_without_a_model_call()
    {
        var (rig, first, second, gate) = await TwoTasksAsync();
        await using var _ = rig;
        var calls = ConversationCalls(rig);

        var status = await rig.TypeAsync("what are you working on");
        Assert.True(status.ClaimedSuccess, status.Reply);
        Assert.Contains(TaskToolServices.ShortId(first), status.Reply, StringComparison.Ordinal);
        Assert.Contains(TaskToolServices.ShortId(second), status.Reply, StringComparison.Ordinal);

        var paused = await rig.TypeAsync("pause the second task");
        Assert.True(paused.ClaimedSuccess, paused.Reply);
        Assert.Equal(TaskState.Paused, rig.Tasks.Get(second.Id)!.State);
        Assert.NotEqual(TaskState.Paused, rig.Tasks.Get(first.Id)!.State);           // the other task is untouched

        var resumed = await rig.TypeAsync("doosra kaam dobara shuru karo");
        Assert.True(resumed.ClaimedSuccess, resumed.Reply);
        Assert.True(rig.Tasks.Get(second.Id)!.State is TaskState.Queued or TaskState.Running, rig.Tasks.Get(second.Id)!.State.ToString());

        var one = await rig.TypeAsync("how is the sales report going");
        Assert.Contains("weekly sales report", one.Reply, StringComparison.Ordinal);

        var cancelled = await rig.TypeAsync("cancel task 2");
        Assert.True(cancelled.ClaimedSuccess, cancelled.Reply);
        Assert.Equal(TaskState.Cancelled, rig.Tasks.Get(second.Id)!.State);

        var urdu = await rig.TypeAsync("کیا چل رہا ہے");
        Assert.True(urdu.ClaimedSuccess, urdu.Reply);
        Assert.Equal(calls, ConversationCalls(rig));                                    // no provider round trip for any of these
        // the same authority as the voice function: every change went through the broker as task_control under the turn
        Assert.Equal(3, rig.Journal.Entries.Count(e => e.ToolName == "task_control" && e.Status == JournalStatus.Succeeded));
        gate.TrySetResult();
    }

    [Fact]
    public async Task Ambiguous_task_references_go_to_the_model_and_change_nothing()
    {
        var (rig, first, second, gate) = await TwoTasksAsync();
        await using var _ = rig;
        var states = (rig.Tasks.Get(first.Id)!.State, rig.Tasks.Get(second.Id)!.State);
        foreach (var text in new[] { "pause it", "cancel the task", "pause everything", "sab kaam roko", "cancel the fifth task", "pause the music" })
        {
            var calls = ConversationCalls(rig);
            await rig.TypeAsync(text);
            Assert.True(ConversationCalls(rig) == calls + 1, $"'{text}' should have gone to the model");
            Assert.Equal(states, (rig.Tasks.Get(first.Id)!.State, rig.Tasks.Get(second.Id)!.State));
        }
        gate.TrySetResult();
    }

    [Fact]
    public async Task Resume_rechecks_the_grant_and_defers_without_one()
    {
        var (rig, _, second, gate) = await TwoTasksAsync();
        await using var __ = rig;
        await rig.TypeAsync("what are you working on");                               // the list the ordinal counts in
        await rig.TypeAsync("pause task 2");
        Assert.Equal(TaskState.Paused, rig.Tasks.Get(second.Id)!.State);
        rig.Grants.Revoke(rig.Tasks.Get(second.Id)!.GrantId!.Value);                  // the grant is no longer valid
        var calls = ConversationCalls(rig);
        await rig.TypeAsync("resume task 2");
        Assert.Equal(calls + 1, ConversationCalls(rig));                               // a fresh OK needs a normal turn
        Assert.Equal(TaskState.Paused, rig.Tasks.Get(second.Id)!.State);               // nothing resumed locally
        gate.TrySetResult();
    }

    [Fact]
    public async Task Status_in_a_natural_pause_turn_is_local_but_control_asks_for_commit()
    {
        var (rig, _, second, gate) = await TwoTasksAsync();
        await using var __ = rig;
        await rig.TypeAsync("what are you working on");
        var natural = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "pause the second task", RunAuthority.HashTranscript("pause the second task"), "en-US", [], DateTimeOffset.UtcNow, InputMode.VoiceNatural, null, null);
        var r = await rig.Runs.RunAsync(natural, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Contains("execute", r.SpokenSummary, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(TaskState.Paused, rig.Tasks.Get(second.Id)!.State);
        gate.TrySetResult();
    }

    // ------------------------------------------------------------------ workflows by name

    private static WorkflowDefinition CopyWorkflow(TypedRig rig, string name)
    {
        var step = new VoxStride.Core.Workflows.RecordedStep("s1", "files_copy",
            J(("sources", TypedCatalog.A("Documents" + Path.DirectorySeparatorChar + "old.csv")), ("destination", "Documents" + Path.DirectorySeparatorChar + "Archive")),
            new JsonObject { ["copied"] = 1 }, ExecutionStatus.Verified, true, DateTimeOffset.UtcNow);
        var d = WorkflowDeriver.Derive(name, [step], rig.Registry, "test", rig.Time);
        Assert.True(d.Workflow is not null, d.Refusal);
        rig.Workflows.Add(d.Workflow!);
        var engine = new WorkflowEngine(rig.Workflows, rig.Registry, rig.TaskAuthority, () => rig.Broker);
        return rig.Workflows.Promote(d.Workflow!.Id, engine.DryRun(d.Workflow!));
    }

    [Fact]
    public async Task Workflow_question_is_dropped_when_the_user_says_something_else()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        CopyWorkflow(rig, "Archive copy");
        rig.Put("Documents/new.csv", "a,b\n1,2\n");
        var calls = ConversationCalls(rig);
        var q = await rig.TypeAsync("run my archive copy");
        Assert.Contains("Which file or folder", q.Reply, StringComparison.Ordinal);
        await rig.TypeAsync("open notepad");                                           // a new instruction, not an answer
        Assert.Contains("Notepad", rig.Apps.Launched);
        Assert.Equal(calls, ConversationCalls(rig));
        await rig.TypeAsync("new.csv");                                                // the question is gone: no workflow starts
        Assert.Empty(rig.Tasks.All());
        Assert.Equal(calls + 1, ConversationCalls(rig));
    }

    [Fact]
    public async Task Disabled_or_unreviewed_workflows_never_run_locally()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        var w = CopyWorkflow(rig, "Archive copy");
        rig.Workflows.Disable(w.Id);
        var calls = ConversationCalls(rig);
        await rig.TypeAsync("run my archive copy with new.csv");
        Assert.Equal(calls + 1, ConversationCalls(rig));
        Assert.Empty(rig.Tasks.All());
    }

    [Fact]
    public void Workflow_names_that_are_also_apps_or_lack_a_run_verb_defer()
    {
        var router = new IntentRouter(new RouterEvalCatalog());
        var ctx = new LocalRouteEvalContext();
        ctx.Workflows.Add(new LocalWorkflowInfo("wf-0000000a", "Notepad", []));
        Assert.Equal(RouteKind.Direct, router.Route("run notepad", new LocalRoutes(ctx)).Kind);
        Assert.IsType<LaunchAppRecipe>(router.Route("run notepad", new LocalRoutes(ctx)).Recipes.Single());
        Assert.NotEqual(RouteKind.Direct, LocalRouteEval.Decide(router, ctx, "photo backup").Kind);
        Assert.NotEqual(RouteKind.Direct, LocalRouteEval.Decide(router, ctx, "start photo backup").Kind);   // "start" needs "workflow"
        Assert.Equal("workflow:Photo backup", LocalRouteEval.Decide(router, ctx, "start the photo backup workflow").Got);
        // two values for one file parameter, or a name for a workflow without a name parameter: never guessed
        Assert.NotEqual(RouteKind.Direct, LocalRouteEval.Decide(router, ctx, "run weekly report with a.csv with b.csv").Kind);
        Assert.NotEqual(RouteKind.Direct, LocalRouteEval.Decide(router, ctx, "run photo backup called x").Kind);
    }

    [Fact]
    public void Task_intents_need_the_conversation_context()
    {
        // background task planners route without a context: no task control, no workflows from inside a task
        var router = new IntentRouter(new RouterEvalCatalog());
        Assert.Equal(RouteKind.Cloud, router.Route("pause the second task").Kind);
        Assert.Equal(RouteKind.Cloud, router.Route("what are you working on").Kind);
        Assert.Equal(RouteKind.Cloud, router.Route("undo the rename").Kind);
        Assert.IsType<UndoRecipe>(router.Route("undo that").Recipes.Single());         // the legacy undo is unchanged
    }

    [Fact]
    public void Ordinals_count_only_current_tasks()
    {
        var ctx = new LocalRouteEvalContext();
        // the readout lists unfinished tasks and the newest finished one: a task finished hours ago is not counted
        ctx.TaskList.Insert(0, new LocalTaskInfo(Guid.NewGuid(), "00000000", "clean the old logs", TaskState.Completed, LocalRouteEvalContext.T0.AddHours(-5), LocalRouteEvalContext.T0.AddHours(-4), false));
        var router = new IntentRouter(new RouterEvalCatalog());
        Assert.Equal("pause:T2", LocalRouteEval.Decide(router, ctx, "pause the first task").Got);   // T2 in this list = the eval's T1
        Assert.Equal("cancel:T4", LocalRouteEval.Decide(router, ctx, "cancel the third task").Got);
        Assert.Equal(RouteKind.Cloud, LocalRouteEval.Decide(router, ctx, "cancel the fifth task").Kind);
    }

    // ------------------------------------------------------------------ scoped undo

    [Fact]
    public async Task Undo_resolves_to_the_named_kind_of_change_and_never_to_an_older_one()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Put("Desktop/a.pdf", "%PDF-1.4 x");
        rig.Put("Desktop/b.jpg", "jpg");
        rig.Put("Documents/notes.txt", "n");
        rig.Model.OnContains("rename my notes", t => t.Round == 0 ? new CallTools("files_rename", J(("path", "Documents" + Path.DirectorySeparatorChar + "notes.txt"), ("newName", "notes-old.txt"))) : new Reply("Renamed."));
        rig.Model.OnContains("write a memo", t => t.Round == 0 ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", "memo"), ("format", "txt"), ("text", "hi"), ("open", false))) : new Reply("Written."));

        await rig.TypeAsync("organize my desktop");
        Assert.False(File.Exists(Path.Combine(rig.Desk_, "a.pdf")));
        await rig.TypeAsync("rename my notes to notes-old");
        Assert.True(File.Exists(Path.Combine(rig.Docs, "notes-old.txt")));

        var calls = ConversationCalls(rig);
        var u = await rig.TypeAsync("undo the desktop organizing");                    // the older change, named: only it
        Assert.True(u.ClaimedSuccess, u.Reply);
        Assert.True(File.Exists(Path.Combine(rig.Desk_, "a.pdf")));
        Assert.True(File.Exists(Path.Combine(rig.Docs, "notes-old.txt")));              // the rename stays
        Assert.Equal(calls, ConversationCalls(rig));

        var r = await rig.TypeAsync("undo the rename");
        Assert.True(r.ClaimedSuccess, r.Reply);
        Assert.True(File.Exists(Path.Combine(rig.Docs, "notes.txt")));

        // the last change can't be undone locally (a created file): "undo that" goes to the model, nothing older is undone
        await rig.TypeAsync("organize my desktop");
        await rig.TypeAsync("write a memo");
        calls = ConversationCalls(rig);
        await rig.TypeAsync("wapas karo");
        Assert.Equal(calls + 1, ConversationCalls(rig));
        Assert.False(File.Exists(Path.Combine(rig.Desk_, "a.pdf")));                   // the organization was NOT undone
    }

    [Fact]
    public void Ledger_maps_edits_and_skips_failed_or_uncertain_changes()
    {
        var ledger = new UndoLedger(TimeProvider.System);
        var auth = new RunAuthority(TimeProvider.System).Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "x", RunAuthority.HashTranscript("x"), "en", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null), ["files_edit_workbook"], TimeSpan.FromMinutes(1));
        ToolRequest Req(string tool, JsonObject? a = null) => new(Guid.NewGuid(), "s1", Guid.NewGuid().ToString(), 1, tool, a ?? []);
        ledger.OnStepCompleted(auth, Req("files_edit_workbook"), new ToolResult(ToolOutcome.Success, new JsonObject { ["undoAvailable"] = true }, null, "ok", true, false, ["/u/Documents/b.xlsx"], "e-0123456789ab", TimeSpan.Zero), true);
        var edit = ledger.Resolve(UndoScope.Last);
        Assert.Equal("files_undo_document_edit", edit!.Tool);
        Assert.Equal("/u/Documents/b.xlsx", edit.Args["path"]!.GetValue<string>());
        // a declined or failed change did nothing: it isn't "that"
        ledger.OnStepCompleted(auth, Req("files_move"), ToolResult.Fail("approval_declined", "declined"), true);
        Assert.Equal("files_undo_document_edit", ledger.Resolve(UndoScope.Last)!.Tool);
        // a change whose outcome is unknown may have happened: "undo that" must not skip over it to an older change
        ledger.OnStepCompleted(auth, Req("files_move"), new ToolResult(ToolOutcome.Unknown, null, "cancelled", "?", false, false, [], "m-0123456789ab", TimeSpan.Zero), true);
        Assert.Null(ledger.Resolve(UndoScope.Last));
        Assert.Null(ledger.Resolve(UndoScope.Move));
        Assert.Equal("files_undo_document_edit", ledger.Resolve(UndoScope.Edit)!.Tool);
        // after the edit is undone, "undo the edit" has nothing left
        ledger.OnStepCompleted(auth, Req("files_undo_document_edit", new JsonObject { ["path"] = "/u/Documents/b.xlsx", ["editId"] = "e-0123456789ab" }), ToolResult.Ok(new JsonObject(), "ok", true), true);
        Assert.Null(ledger.Resolve(UndoScope.Edit));
    }

    // ------------------------------------------------------------------ O-2

    [Fact]
    public async Task A_read_whose_tool_failed_is_not_a_success()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Put("Documents/real.csv", "a,b\n1,2\n");
        rig.Model.OnContains("read the missing", t => t.Round == 0 ? new CallTools("files_read_document", J(("path", "Documents" + Path.DirectorySeparatorChar + "missing.csv"))) : new Reply("All done!"));
        rig.Model.OnContains("read the real", t => t.Round == 0 ? new CallTools("files_read_document", J(("path", "Documents" + Path.DirectorySeparatorChar + "missing.csv")))
            : t.Round == 1 ? new CallTools("files_read_document", J(("path", "Documents" + Path.DirectorySeparatorChar + "real.csv"))) : new Reply("Here it is."));
        rig.Model.OnContains("read both", t => t.Round == 0 ? new CallTools([("files_read_document", J(("path", "Documents" + Path.DirectorySeparatorChar + "real.csv"))), ("files_list", J(("path", "Documents" + Path.DirectorySeparatorChar + "nope")))]) : new Reply("Done."));

        var failed = await rig.TypeAsync("read the missing file");
        Assert.False(failed.ClaimedSuccess, failed.Reply);
        Assert.Equal(ExecutionStatus.Failed, rig.Runs.LastStatus);
        Assert.Contains(rig.History.Runs, h => !h.Success && h.Command.FinalizedTranscript == "read the missing file");
        Assert.Contains(rig.Journal.Entries, e => e.ToolName == "files_read_document" && e.Status == JournalStatus.Failed);

        var retried = await rig.TypeAsync("read the real file");                       // a failed read the model retried successfully
        Assert.True(retried.ClaimedSuccess, retried.Reply);
        Assert.Equal(ExecutionStatus.Completed, rig.Runs.LastStatus);

        var partly = await rig.TypeAsync("read both things");
        Assert.False(partly.ClaimedSuccess, partly.Reply);
        Assert.Equal(ExecutionStatus.PartiallyCompleted, rig.Runs.LastStatus);
    }

    [Fact]
    public async Task A_task_with_a_failed_read_is_not_completed_green()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Put("Documents/real.csv", "a,b\n1,2\n");
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t => t.Round == 0
            ? new CallTools([("files_read_document", J(("path", "Documents" + Path.DirectorySeparatorChar + "real.csv"))), ("files_list", J(("path", "Documents" + Path.DirectorySeparatorChar + "nope")))])
            : new Reply("Finished."));
        rig.Model.OnContains("in the background", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", "Read"), ("folders", TypedCatalog.A("Documents")))) : new Reply("Started."));
        await rig.TypeAsync("read my files in the background");
        await TypedCatalog.Until(() => rig.Tasks.All().Any(t => TaskStates.IsTerminal(t.State) || t.State == TaskState.NeedsAttention), 15000);
        var task = rig.Tasks.All().Single();
        Assert.NotEqual(TaskState.Completed, task.State);
        Assert.Equal(ExecutionStatus.PartiallyCompleted, VoxStride.Core.Ux.TaskCenterModel.Outcome(task));
    }
}
