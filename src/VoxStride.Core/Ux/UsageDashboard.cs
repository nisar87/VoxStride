using System.Globalization;
using VoxStride.Core.Usage;
using VoxStride.Core.Workflows;

namespace VoxStride.Core.Ux;

public sealed record UsageLine(string Scope, string Provider, long Tokens, long EstimatedTokens, string Cost)
{
    public string Spoken => $"{Scope}, {Provider}: {Tokens:N0} tokens" + (EstimatedTokens > 0 ? $" ({EstimatedTokens:N0} estimated)" : "") + $", {Cost}.";
}

public sealed record UsageView(IReadOnlyList<UsageLine> Today, IReadOnlyList<UsageLine> Session, IReadOnlyList<UsageLine> LastRun, IReadOnlyList<UsageLine> ByTask, string LimitsText)
{
    public static readonly UsageView Empty = new([], [], [], [], "");
    public const string Disclaimer = "VoxStride counts the tokens providers report (or estimates them when they report nothing) and stops starting new requests at your limits. It can't cap your provider bill: set a spending limit on the provider's own website too.";
}

/// <summary>
/// The usage dashboard (U10) over the U9 ledger: today per provider (local day from midnight, the same day the budget uses), this session,
/// the most recent run and each background task. Cost is shown only where every record had a dated price; otherwise it
/// says "cost unknown" (tokens are still counted). Built on demand from <see cref="UsageLedger.Recorded"/> changes.
/// </summary>
public static class UsageDashboard
{
    public const string Unknown = "cost unknown (no price set)";

    public static UsageView Build(UsageLedger ledger, Func<string, string?> ownerTitle, BudgetLimits? limits)
    {
        var records = ledger.Records();
        var summaries = ledger.Summaries().Where(s => s.Records > 0).ToList();
        var providers = summaries.Select(s => s.Provider).Concat(records.Select(r => r.Provider)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var today = providers.Select(p => new UsageLine("Today", p, ledger.UsedToday(p), 0, UsageLedger.IsLocal(p) ? "free (runs on this PC)" : Unknown)).ToList();
        var session = summaries.Select(s => new UsageLine("Since VoxStride started", s.Provider, s.Total, s.EstimatedOnlyTokens, s.Records == 0 ? "nothing used" : UsageLedger.IsLocal(s.Provider) ? "free (runs on this PC)" : s.CostKnown ? Money(s.Cost, s.Currency) + " (estimate from a dated price)" : Unknown)).ToList();
        var lastRunId = records.Where(r => r.RunId is not null).OrderBy(r => r.At).LastOrDefault()?.RunId;
        var lastRun = lastRunId is null ? [] : Group(records.Where(r => r.RunId == lastRunId), "Most recent request");
        var byTask = records.Where(r => r.Owner is not null).GroupBy(r => r.Owner!)
            .SelectMany(g => Group(g, "Task: " + (ownerTitle(g.Key) ?? "other"))).ToList();
        var limitsText = limits is null ? "" :
            (limits.DailyTokens > 0 ? $"Daily limit: {limits.DailyTokens:N0} tokens per provider. " : "No daily limit set. ") +
            (limits.MaxTokensPerRun > 0 ? $"Each request or task attempt may use up to {limits.MaxTokensPerRun:N0} tokens. " : "") +
            (limits.MaxTokensPerOwner > 0 ? $"Each background task may use up to {limits.MaxTokensPerOwner:N0} tokens." : "");
        return new UsageView(today, session, lastRun, byTask, limitsText.Trim());
    }

    private static List<UsageLine> Group(IEnumerable<UsageRecord> records, string scope) =>
        records.GroupBy(r => r.Provider, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var list = g.ToList();
            var known = list.All(r => r.Cost is not null) && list.Select(r => r.Currency).Distinct().Count() == 1;
            var cost = UsageLedger.IsLocal(g.Key) ? "free (runs on this PC)" : known ? Money(list.Sum(r => r.Cost!.Value), list[0].Currency) + " (estimate from a dated price)" : Unknown;
            return new UsageLine(scope, g.Key, list.Sum(r => r.Total), list.Where(r => !r.Reported).Sum(r => r.Total), cost);
        }).ToList();

    private static string Money(decimal v, string currency) => v.ToString("0.####", CultureInfo.InvariantCulture) + " " + currency;
}

public enum WorkflowAction { Enable, Disable, Delete }

public sealed record WorkflowRow(string Id, string Name, int Version, WorkflowState State, string StateLabel, int StepCount, bool Changes, string Origin,
    IReadOnlyList<string> Steps, bool CanEnable, bool CanDisable)
{
    public string Spoken => $"Workflow {Name}, version {Version}. {StateLabel}. {StepCount} steps" + (Changes ? ", makes changes." : ", reads only.");
}

/// <summary>Workflow library rows for review (U8 library, U10 UI). Steps are shown as tool labels and whether they change
/// anything; argument templates stay out of the list. Enabling never skips the U8 review (a workflow that never passed
/// its dry run becomes a candidate again, which can't run until the user reviews it).</summary>
public static class WorkflowRows
{
    public static IReadOnlyList<WorkflowRow> Build(IReadOnlyList<WorkflowDefinition> all) =>
        all.OrderBy(w => w.State switch { WorkflowState.Active => 0, WorkflowState.Candidate => 1, WorkflowState.Stale => 2, _ => 3 }).ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(w => new WorkflowRow(w.Id, TaskCenterModel.Clean(w.Name, 80), w.Version, w.State, StateLabel(w), w.Steps.Count, w.Mutates, TaskCenterModel.Clean(w.Origin, 80),
                w.Steps.Select((s, i) => $"{i + 1}. {ToolLabels.Describe(s.Tool)}{(s.Mutates ? " (changes something)" : "")}").ToList(),
                w.State == WorkflowState.Disabled, w.State != WorkflowState.Disabled)).ToList();

    public static string StateLabel(WorkflowDefinition w) => w.State switch
    {
        WorkflowState.Active => "Ready to run",
        WorkflowState.Candidate => $"Not reviewed yet. Say \"review workflow {w.Name}\" so VoxStride can check it before it may run.",
        WorkflowState.Stale => "Needs a new review: " + TaskCenterModel.Clean(w.StaleReason ?? "a tool it uses changed.", 160),
        _ => "Turned off",
    };

    public static (bool Ok, string Message) Apply(WorkflowLibrary library, string id, WorkflowAction a)
    {
        if (library.Get(id) is not { } w) return (false, "That workflow no longer exists.");
        try
        {
            switch (a)
            {
                case WorkflowAction.Disable:
                    var d = library.Disable(id);
                    return (d.State == WorkflowState.Disabled, $"\"{w.Name}\" is off; its reminders stay quiet until you turn it on again.");
                case WorkflowAction.Enable:
                    var e = library.Enable(id);
                    return e.State == WorkflowState.Active
                        ? (true, $"\"{w.Name}\" is on again.")
                        : (true, $"\"{w.Name}\" is on, but it needs a review before it can run. Say \"review workflow {w.Name}\".");
                default:
                    library.Delete(id);
                    return (library.Get(id) is null, $"Deleted \"{w.Name}\" and its reminders.");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or KeyNotFoundException)
        {
            return (false, "The workflow library couldn't be changed just now: " + ex.Message);
        }
    }
}
