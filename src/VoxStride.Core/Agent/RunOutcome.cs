using VoxStride.Contracts;

namespace VoxStride.Core.Agent;

/// <summary>
/// U11-D (U11-C finding O-2): one run's overall result in the shared <see cref="ExecutionStatus"/> vocabulary, from its
/// steps only. A read whose tool failed counts as a failure unless a later call of the same tool succeeded (the model
/// retried); changes keep the existing rule (a change must be verified). Declined or cancelled steps are Cancelled.
/// </summary>
public static class RunOutcome
{
    private static bool Declined(StepRecord s) => s.ErrorCode is "approval_declined" or "cancelled";

    /// <summary>Failed reads with no later successful call of the same tool.</summary>
    public static IReadOnlyList<StepRecord> UnrecoveredFailedReads(IReadOnlyList<StepRecord> steps, Func<string, bool> mutates) =>
        steps.Select((s, i) => (s, i))
            .Where(x => !mutates(x.s.Tool) && x.s.Outcome == ToolOutcome.Failure && !Declined(x.s)
                        && !steps.Skip(x.i + 1).Any(l => l.Tool == x.s.Tool && l.Outcome == ToolOutcome.Success))
            .Select(x => x.s).ToList();

    /// <param name="replaced">Steps that don't count (U11-C review F-8: a call to an unknown tool that the model replaced with
    /// a later successful real step).</param>
    public static ExecutionStatus Of(IReadOnlyList<StepRecord> steps, Func<string, bool> mutates, bool success, Func<StepRecord, bool>? replaced = null)
    {
        if (replaced is not null) steps = steps.Where(s => !replaced(s)).ToList();
        var statuses = steps.Select(s => (s, st: ExecutionStatuses.Classify(s.Outcome, s.Verified, s.ErrorCode, mutates(s.Tool)))).ToList();
        if (statuses.Any(x => x.st == ExecutionStatus.Unverified)) return ExecutionStatus.Unverified;
        var failedReads = UnrecoveredFailedReads(steps, mutates).Count;
        var failedChanges = statuses.Count(x => mutates(x.s.Tool) && x.st == ExecutionStatus.Failed);
        var good = statuses.Count(x => x.st is ExecutionStatus.Verified or ExecutionStatus.Completed or ExecutionStatus.PartiallyCompleted);
        var partial = statuses.Any(x => x.st == ExecutionStatus.PartiallyCompleted);
        if (failedReads + failedChanges > 0) return good > 0 ? ExecutionStatus.PartiallyCompleted : ExecutionStatus.Failed;
        if (statuses.Count > 0 && statuses.All(x => x.st == ExecutionStatus.Cancelled)) return ExecutionStatus.Cancelled;
        if (partial || statuses.Any(x => x.st == ExecutionStatus.Cancelled) && good > 0) return ExecutionStatus.PartiallyCompleted;
        if (!success) return good > 0 ? ExecutionStatus.PartiallyCompleted : ExecutionStatus.Failed;
        return statuses.Any(x => x.st == ExecutionStatus.Verified) ? ExecutionStatus.Verified : ExecutionStatus.Completed;
    }
}
