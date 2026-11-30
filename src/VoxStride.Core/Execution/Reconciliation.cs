using VoxStride.Contracts;

namespace VoxStride.Core.Execution;

/// <summary>What startup found in the journal: effects whose outcome was never recorded.</summary>
public sealed record ReconciliationReport(int Count, IReadOnlyList<string> Tools, string Message);

/// <summary>
/// After a restart, every mutating step whose last journal status is still Intent (the process stopped between the
/// intent and the outcome; S-04) is reported once and recorded as Reconciled. Nothing is ever replayed; the idempotency
/// key stays in the journal, so a repeated request for the same step is refused as a duplicate.
/// Not included: Unknown outcomes (stop, timeout, unconfirmed verification): the user was told when they happened;
/// tools whose effects are file moves, which the move manifest's own recovery reports; read-only tools; entries older
/// than <paramref name="maxAge"/> (default 30 days).
/// </summary>
public static class Reconciliation
{
    /// <summary>Tools whose effects are recorded move-by-move in the move manifest (reported by move recovery).</summary>
    public static readonly IReadOnlySet<string> MoveManifestTools = new HashSet<string>(StringComparer.Ordinal)
        { "desktop_apply_organization", "files_undo_organization", "files_move", "files_rename" };

    public static async Task<ReconciliationReport> ReconcileAfterRestartAsync(IExecutionJournal journal, TimeProvider time, Func<string, bool> mutates,
        CancellationToken ct, TimeSpan? maxAge = null)
    {
        var cutoff = time.GetUtcNow() - (maxAge ?? TimeSpan.FromDays(30));
        var open = (await journal.GetUnresolvedAsync(ct))
            .Where(e => e.Status == JournalStatus.Intent && e.At >= cutoff && mutates(e.ToolName) && !MoveManifestTools.Contains(e.ToolName))
            .ToList();
        if (open.Count == 0) return new ReconciliationReport(0, [], "");
        foreach (var e in open)
            await journal.RecordAsync(e with { EntryId = Guid.NewGuid(), Status = JournalStatus.Reconciled, Detail = "interrupted; reported after restart; not repeated", At = time.GetUtcNow() }, ct);
        var tools = open.Select(e => e.ToolName).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToList();
        var byTool = string.Join(", ", open.GroupBy(e => e.ToolName).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key.Replace('_', ' ')} ({g.Count()})"));
        var msg = $"{open.Count} action{(open.Count == 1 ? "" : "s")} from an interrupted session could not be confirmed: {byTool}. They were not repeated. See History.";
        return new ReconciliationReport(open.Count, tools, msg);
    }
}
