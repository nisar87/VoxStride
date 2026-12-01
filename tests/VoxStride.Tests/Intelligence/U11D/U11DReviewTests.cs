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

/// <summary>Regression tests for the independent review of U11-D (c9cab32): equivalents of the reviewer's probe phrasings.</summary>
public sealed class U11DReviewTests
{
    private static readonly IntentRouter Router = new(new RouterEvalCatalog());

    private static LocalRoutes AskingForName(LocalRouteEvalContext ctx)
    {
        var routes = new LocalRoutes(ctx);
        var first = routes.Refine(Router.Route("run weekly report with sales.csv", routes), "run weekly report with sales.csv");
        Assert.Equal(RouteKind.Clarify, first.Kind);                                   // asks for output_name
        Assert.True(routes.HasOpenQuestion);
        return routes;
    }

    // ---------------- review 1: only a value-shaped reply answers an open workflow question

    [Theory]
    [InlineData("actually forget about the workflow")]
    [InlineData("wait a second")]
    [InlineData("hmm let me think")]
    [InlineData("never mind")]
    [InlineData("chhoro")]
    [InlineData("rehne do")]
    [InlineData("cancel it")]
    [InlineData("no, later")]
    public void Hesitation_or_forget_cancels_only_the_question(string reply)
    {
        var routes = AskingForName(new LocalRouteEvalContext());
        var d = routes.Refine(Router.Route(reply, routes), reply);
        Assert.Equal(RouteKind.Clarify, d.Kind);
        Assert.Contains("won't start", d.Question, StringComparison.Ordinal);
        Assert.False(routes.HasOpenQuestion);
    }

    [Theory]
    [InlineData("google.com")]
    [InlineData("open notepad and then tell me the weather")]
    [InlineData("please just use whatever you think is best for it")]
    [InlineData("what time is it")]
    public void Non_values_are_not_taken_as_the_answer(string reply)
    {
        var routes = AskingForName(new LocalRouteEvalContext());
        var d = routes.Refine(Router.Route(reply, routes), reply);
        Assert.False(d.Kind == RouteKind.Direct && d.Recipes.OfType<LocalToolRecipe>().Any(r => r.Tool == "workflow_run"), reply + " started the workflow");
        Assert.False(routes.HasOpenQuestion);
    }

    [Theory]
    [InlineData("summary 50", "summary 50")]
    [InlineData("'Q4 summary'", "Q4 summary")]
    [InlineData("weekly-final", "weekly-final")]
    public void Value_shaped_replies_fill_the_question(string reply, string value)
    {
        var routes = AskingForName(new LocalRouteEvalContext());
        var d = routes.Refine(Router.Route(reply, routes), reply);
        var run = Assert.IsType<LocalToolRecipe>(Assert.Single(d.Recipes));
        Assert.Equal("workflow_run", run.Tool);
        Assert.Contains((run.Args["parameters"] as JsonArray)!, p => p!["name"]!.GetValue<string>() == "output_name" && p["value"]!.GetValue<string>() == value);
    }

    [Fact]
    public void A_natural_pause_turn_keeps_the_question_and_its_values()
    {
        var routes = AskingForName(new LocalRouteEvalContext());
        var natural = routes.Refine(Router.Route("summary", routes), "summary", natural: true);
        Assert.NotEqual(RouteKind.Direct, natural.Kind);
        Assert.True(routes.HasOpenQuestion);                                           // not lost
        var committed = routes.Refine(Router.Route("summary", routes), "summary");
        var run = Assert.IsType<LocalToolRecipe>(Assert.Single(committed.Recipes));
        Assert.Contains("/eval/Documents/sales.csv", run.Args.ToJsonString(), StringComparison.Ordinal);   // the earlier value kept
    }

    // ---------------- review 2: a pronoun or "khatam" never cancels a task locally

    [Theory]
    [InlineData("stop it")]
    [InlineData("cancel it")]
    [InlineData("kill it")]
    [InlineData("isay khatam karo")]
    [InlineData("wo khatam kar do")]
    [InlineData("report wala kaam khatam karo")]
    [InlineData("ruko")]
    [InlineData("stop")]
    public void Pronoun_or_khatam_never_cancels_a_task(string text)
    {
        var ctx = new LocalRouteEvalContext();
        ctx.TaskList.RemoveAll(t => t.ShortId != "11111111");                           // only one unfinished task
        Assert.NotEqual(RouteKind.Direct, LocalRouteEval.Decide(Router, ctx, text).Kind);
    }

    [Fact]
    public async Task Cancel_it_with_an_open_question_cancels_only_the_question()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task") await gate.Task.WaitAsync(ct); };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), _ => new Reply("Done."));
        rig.Model.OnContains("in the background", t => t.Round == 0 ? new CallTools("task_delegate", TypedCatalog.J(("title", "Job"), ("folders", TypedCatalog.A("Documents")))) : new Reply("Started."));
        await rig.TypeAsync("make the weekly sales report in the background");
        var task = rig.Tasks.All().Single();
        var step = new RecordedStep("s1", "files_copy", TypedCatalog.J(("sources", TypedCatalog.A("Documents" + Path.DirectorySeparatorChar + "x.csv")), ("destination", "Documents" + Path.DirectorySeparatorChar + "Archive")),
            new JsonObject(), ExecutionStatus.Verified, true, DateTimeOffset.UtcNow);
        var wf = WorkflowDeriver.Derive("Archive copy", [step], rig.Registry, "test", rig.Time).Workflow!;
        rig.Workflows.Add(wf);
        rig.Workflows.Promote(wf.Id, new WorkflowEngine(rig.Workflows, rig.Registry, rig.TaskAuthority, () => rig.Broker).DryRun(wf));
        var q = await rig.TypeAsync("run my archive copy");
        Assert.Contains("Which file or folder", q.Reply, StringComparison.Ordinal);
        var c = await rig.TypeAsync("cancel it");
        Assert.Contains("won't start", c.Reply, StringComparison.Ordinal);
        Assert.NotEqual(TaskState.Cancelled, rig.Tasks.Get(task.Id)!.State);           // the running task is untouched
        gate.TrySetResult();
    }

    // ---------------- review 3: ordinals count in the order the user was shown

    [Fact]
    public void Ordinals_follow_the_shown_order_and_defer_before_any_list()
    {
        var ctx = new LocalRouteEvalContext();
        ctx.TaskList.Clear();
        var t0 = LocalRouteEvalContext.T0;
        ctx.TaskList.Add(new(Guid.NewGuid(), "aaaaaaaa", "copy the photos", TaskState.Queued, t0.AddMinutes(-30), t0.AddMinutes(-30), false));    // created first
        ctx.TaskList.Add(new(Guid.NewGuid(), "bbbbbbbb", "make the report", TaskState.Running, t0.AddMinutes(-10), t0.AddMinutes(-1), false));    // shown first (running)
        Assert.Equal("pause:T2", LocalRouteEval.Decide(Router, ctx, "pause the first task").Got);
        Assert.Equal("cancel:T1", LocalRouteEval.Decide(Router, ctx, "cancel the second task").Got);
        ctx.ListShown = false;
        Assert.Equal(RouteKind.Cloud, LocalRouteEval.Decide(Router, ctx, "pause the first task").Kind);
        Assert.Equal(RouteKind.Cloud, LocalRouteEval.Decide(Router, ctx, "doosra kaam roko").Kind);
        Assert.Equal("pause:T2", LocalRouteEval.Decide(Router, ctx, "pause the report task").Got);   // names still work
    }

    [Fact]
    public void Task_center_and_readout_use_the_same_order()
    {
        var store = new InMemoryTaskStoreForReview();
        var svc = new TaskService(store, new TaskGrantIssuer(TimeProvider.System), TimeProvider.System);
        CommandEnvelope W(string s) => new(Guid.NewGuid(), Guid.NewGuid(), s, RunAuthority.HashTranscript(s), "en", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null);
        var a = svc.Accept(W("first one"));
        var b = svc.Accept(W("second one"), priority: 5);
        var ordered = TaskOrdering.ForUser(svc.All()).Select(t => t.Id).ToList();
        Assert.True(ordered.SequenceEqual([b.Id, a.Id]));                               // priority before age, as the task center shows
        var center = new VoxStride.Core.Ux.TaskCenterModel(svc, new VoxStride.Core.Ux.ActiveSteps(TimeProvider.System), new VoxStride.Core.Ux.TaskCommands(svc, _ => { }));
        Assert.True(ordered.SequenceEqual(center.Tasks().Select(r => r.Id)));
    }

    private sealed class InMemoryTaskStoreForReview : ITaskStore
    {
        private List<TaskRecord> _t = [];
        public IReadOnlyList<TaskRecord> Load() => _t;
        public void Save(IReadOnlyList<TaskRecord> tasks) => _t = tasks.ToList();
    }

    // ---------------- review 4: several places need labels

    private static LocalRouteEvalContext TwoPlaces()
    {
        var ctx = new LocalRouteEvalContext();
        ctx.Workflows.Add(new LocalWorkflowInfo("wf-0000000b", "Archive copy", [new("output_sources", "path", "sources for step 1"), new("output_destination", "path", "destination for step 1")]));
        return ctx;
    }

    [Theory]
    [InlineData("run archive copy with a.csv")]
    [InlineData("run archive copy with a.csv with Documents/Archive")]
    public void Unlabelled_places_defer(string text) =>
        Assert.Equal(RouteKind.Cloud, LocalRouteEval.Decide(Router, TwoPlaces(), text).Kind);

    [Fact]
    public void One_labelled_place_fills_its_role_and_the_other_is_asked_by_name()
    {
        var routes = new LocalRoutes(TwoPlaces());
        var d = routes.Refine(Router.Route("run archive copy from a.csv", routes), "run archive copy from a.csv");
        Assert.Equal(RouteKind.Clarify, d.Kind);
        Assert.Contains("destination", d.Question, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("run archive copy from a.csv to Documents/Archive")]
    [InlineData("run the archive copy workflow source a.csv destination Documents/Archive")]
    [InlineData("archive copy a.csv se Documents/Archive mein chalao")]
    public void Labelled_places_fill_their_own_parameters(string text)
    {
        var ctx = TwoPlaces();
        var routes = new LocalRoutes(ctx);
        var d = routes.Refine(Router.Route(text, routes), text);
        var run = Assert.IsType<LocalToolRecipe>(Assert.Single(d.Recipes));
        var ps = (run.Args["parameters"] as JsonArray)!.ToDictionary(p => p!["name"]!.GetValue<string>(), p => p!["value"]!.GetValue<string>());
        Assert.Equal("/eval/Documents/a.csv", ps["output_sources"]);
        Assert.Equal("/eval/Documents/Archive", ps["output_destination"]);
    }

    // ---------------- review 5: no undo guess without this session's history; newer task changes are not skipped

    [Fact]
    public async Task Undo_with_an_empty_history_defers()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        var before = rig.Model.Instructions.Count;
        await rig.TypeAsync("undo that");
        Assert.Equal(before + 1, rig.Model.Instructions.Count);
        Assert.DoesNotContain(rig.Journal.Entries, e => e.ToolName == "files_undo_organization");
    }

    [Fact]
    public void A_newer_task_change_is_never_skipped()
    {
        var ledger = new UndoLedger(TimeProvider.System);
        var auth = new RunAuthority(TimeProvider.System).Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "x", RunAuthority.HashTranscript("x"), "en", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null), ["files_move"], TimeSpan.FromMinutes(1));
        ToolRequest Req(string tool) => new(Guid.NewGuid(), "s1", Guid.NewGuid().ToString(), 1, tool, []);
        ToolResult Moved(string m) => new(ToolOutcome.Success, null, null, "ok", true, false, ["/u/x"], m, TimeSpan.Zero);
        ledger.OnStepCompleted(auth, Req("files_move"), Moved("m-000000000001"), true);
        Assert.Equal("m-000000000001", ledger.Resolve(UndoScope.Move)!.Args["manifestId"]!.GetValue<string>());
        ledger.OnTaskStepCompleted(auth, Req("files_move"), Moved("m-000000000002"), true);
        Assert.Null(ledger.Resolve(UndoScope.Move));
        Assert.Null(ledger.Resolve(UndoScope.Last));
    }

    // ---------------- review 7: place keys are whole words

    [Theory]
    [InlineData("destination", true)]
    [InlineData("sources", true)]
    [InlineData("parentFolder", true)]
    [InlineData("path", true)]
    [InlineData("direction", false)]
    [InlineData("resource", false)]
    [InlineData("profile", false)]
    public void Place_keys_are_whole_words(string key, bool place) => Assert.Equal(place, WorkflowDeriver.IsPathKey(key));
}
