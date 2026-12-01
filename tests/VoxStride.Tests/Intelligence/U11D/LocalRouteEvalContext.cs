using VoxStride.Core.Routing;
using VoxStride.Core.Tasks;
using VoxStride.Core.Workflows;
using VoxStride.Tests.Intelligence.U11B;

namespace VoxStride.Tests.Intelligence.U11D;

/// <summary>
/// The fixed, synthetic context the U11-D router sets are labelled against (see the header of holdout-u11d.tsv): four
/// tasks T1..T4 in creation order, three runnable workflows (and two that aren't), the U11-B app catalog. Files named
/// with an extension "exist" in Documents.
/// </summary>
public sealed class LocalRouteEvalContext : ILocalRouteSources
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    public DateTimeOffset Now { get; set; } = T0;
    public List<LocalTaskInfo> TaskList { get; } =
    [
        new(Guid.Parse("11111111-0000-0000-0000-000000000001"), "11111111", "make the weekly sales report", TaskState.Running, T0.AddMinutes(-40), T0.AddMinutes(-1), false),
        new(Guid.Parse("22222222-0000-0000-0000-000000000002"), "22222222", "copy my photos to the backup folder", TaskState.Paused, T0.AddMinutes(-30), T0.AddMinutes(-2), true),
        new(Guid.Parse("33333333-0000-0000-0000-000000000003"), "33333333", "summarize the meeting notes", TaskState.Queued, T0.AddMinutes(-20), T0.AddMinutes(-20), false),
        new(Guid.Parse("44444444-0000-0000-0000-000000000004"), "44444444", "download the invoice pdf", TaskState.Completed, T0.AddMinutes(-10), T0.AddMinutes(-5), false),
    ];
    public List<LocalWorkflowInfo> Workflows { get; } =
    [
        new("wf-00000001", "Weekly report", [new("input_path", "path", "path for step 1"), new("output_name", "text", "name for step 2")]),
        new("wf-00000002", "Expense copy", [new("output_sources", "path", "sources for step 1"), new("output_destination", "path", "destination for step 1", true, "Documents")]),
        new("wf-00000003", "Photo backup", []),
    ];
    // not runnable (disabled / not reviewed): never offered to the router
    public static readonly string[] NotRunnable = ["Old invoices", "Draft budget"];

    public IReadOnlyList<LocalTaskInfo> Tasks() => TaskList;
    /// <summary>Has the user been shown the task list (readout or task center) this session? The sets assume yes; ordinals
    /// defer otherwise (review 3).</summary>
    public bool ListShown { get; set; } = true;
    /// <summary>The shared order (TaskOrdering.ForUser, all priorities 0 here): running, waiting, others oldest first; finished newest first.</summary>
    public IEnumerable<string> ShownOrder() =>
        TaskList.Where(t => !TaskStates.IsTerminal(t.State)).OrderBy(t => t.State == TaskState.Running ? 0 : t.State == TaskState.NeedsAttention ? 1 : 2).ThenBy(t => t.CreatedAt)
            .Concat(TaskList.Where(t => TaskStates.IsTerminal(t.State)).OrderByDescending(t => t.UpdatedAt).Take(1)).Select(t => t.ShortId);   // as task_status reads it out
    public IReadOnlyList<LocalWorkflowInfo> RunnableWorkflows() => Workflows;
    public string? ResolvePath(string said) =>
        System.Text.RegularExpressions.Regex.IsMatch(said, @"^[\w.\-]+\.[A-Za-z0-9]{1,8}$") ? "/eval/Documents/" + said
        : System.Text.RegularExpressions.Regex.IsMatch(said, @"^(Desktop|Documents|Downloads)/[\w\- ]+$") ? "/eval/" + said : null;

    public string Label(string shortId) => "T" + (TaskList.FindIndex(t => t.ShortId == shortId) + 1);
}

/// <summary>Scores a set with the conversation's router (context) plus local resolution, as RunCoordinator does.</summary>
public static class LocalRouteEval
{
    public static (RouteKind Kind, string Got, string Reason) Decide(IntentRouter router, LocalRouteEvalContext ctx, string text)
    {
        var routes = new LocalRoutes(ctx);              // fresh per phrase: no open question carries over
        if (ctx.ListShown) routes.NoteShown(ctx.ShownOrder());
        var d = router.Route(text, routes);
        var refined = routes.Refine(d, text);
        if (d.Kind == RouteKind.Direct && d.Recipes is [WorkflowRunRecipe w] && (refined.Kind == RouteKind.Direct || refined.Kind == RouteKind.Clarify && routes.HasOpenQuestion))
            return (RouteKind.Direct, Describe(w), refined.Reason);
        if (refined.Kind != RouteKind.Direct) return (refined.Kind, refined.Kind.ToString().ToLowerInvariant(), refined.Reason);
        return (RouteKind.Direct, string.Join(";", refined.Recipes.Select(r => r switch
        {
            LocalToolRecipe l when l.Label.StartsWith("status:all", StringComparison.Ordinal) => "status:all",
            LocalToolRecipe l when l.Label.Contains(':') && l.Tool.StartsWith("task_", StringComparison.Ordinal) => l.Label.Split(':')[0] + ":" + ctx.Label(l.Label.Split(':')[1]),
            LocalToolRecipe l => l.Label,
            UndoRecipe u => u.Scope == UndoScope.Last ? "undo" : "undo:" + u.Scope.ToString().ToLowerInvariant(),
            _ => RouterLanguageEval.Describe(r),
        })), refined.Reason);
    }

    public static string Describe(WorkflowRunRecipe w) =>
        "workflow:" + w.Name + (w.Slots.Count == 0 ? "" : "[" + string.Join(",", w.Slots.Select(s => s.Key + "=" + s.Value).Order(StringComparer.Ordinal)) + "]");
}
