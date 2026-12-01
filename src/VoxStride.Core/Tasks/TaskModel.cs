using System.Security.Cryptography;
using System.Text;
using VoxStride.Contracts;

namespace VoxStride.Core.Tasks;

/// <summary>Lifecycle of a delegated task (master plan U2). Terminal states never change again.</summary>
public enum TaskState { Queued, Running, Paused, NeedsAttention, Completed, Failed, Cancelled }

/// <summary>U11-D review 3: the ONE order in which tasks are shown and read out (task center, task_status readout) and in
/// which "the second task" is counted: unfinished first (running, then waiting for the user, then the rest), higher priority
/// first, oldest first; then finished ones, newest first.</summary>
public static class TaskOrdering
{
    public static IReadOnlyList<TaskRecord> ForUser(IEnumerable<TaskRecord> tasks)
    {
        var all = tasks.ToList();
        var open = all.Where(t => !TaskStates.IsTerminal(t.State)).OrderBy(t => t.State == TaskState.Running ? 0 : t.State == TaskState.NeedsAttention ? 1 : 2)
            .ThenByDescending(t => t.Priority).ThenBy(t => t.CreatedAt);
        var done = all.Where(t => TaskStates.IsTerminal(t.State)).OrderByDescending(t => t.UpdatedAt);
        return open.Concat(done).ToList();
    }
}

public static class TaskStates
{
    public static bool IsTerminal(TaskState s) => s is TaskState.Completed or TaskState.Failed or TaskState.Cancelled;

    /// <summary>The only allowed transitions. Anything else is a bug and is refused.</summary>
    public static bool CanMove(TaskState from, TaskState to) => (from, to) switch
    {
        (TaskState.Queued, TaskState.Running or TaskState.Paused or TaskState.NeedsAttention or TaskState.Cancelled) => true,
        (TaskState.Running, TaskState.Queued or TaskState.Paused or TaskState.NeedsAttention or TaskState.Completed or TaskState.Failed or TaskState.Cancelled) => true,
        (TaskState.Paused, TaskState.Queued or TaskState.NeedsAttention or TaskState.Cancelled) => true,
        (TaskState.NeedsAttention, TaskState.Queued or TaskState.Cancelled or TaskState.Failed) => true,
        _ => false,
    };
}

/// <summary>How a step touches a resource. Reads of the same resource may overlap; a write excludes everything else.</summary>
public enum ResourceAccess { Read, Write }

/// <summary>A resource a step needs: a folder ("file:C:\Users\me\Documents"), an app window ("app:excel"), or the
/// single foreground input ("ui:foreground", always exclusive because there is one keyboard and mouse).</summary>
public sealed record ResourceClaim(string Key, ResourceAccess Access)
{
    public const string ForegroundInput = "ui:foreground";
    public static ResourceClaim Folder(string path, ResourceAccess a) => new("file:" + Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant(), a);
    public static ResourceClaim App(string app, ResourceAccess a) => new("app:" + app.Trim().ToLowerInvariant(), a);
    public static ResourceClaim Foreground() => new(ForegroundInput, ResourceAccess.Write);
}

/// <summary>Evidence of one finished step, kept durably. A step without independent verification is never "verified".</summary>
public sealed record StepReceipt(
    string StepId,
    string Tool,
    ToolOutcome Outcome,
    bool Verified,
    string Summary,
    IReadOnlyList<string> ChangedResources,
    string? RollbackRef,
    DateTimeOffset At,
    bool Mutates = true)
{
    /// <summary>The shared status of this step (the same words the companion, history and journal use).</summary>
    public ExecutionStatus Status => ExecutionStatuses.Classify(Outcome, Verified, null, Mutates);
}

/// <summary>
/// Scoped permission for one delegated task (threat model S-05). Minted only by <see cref="TaskGrantIssuer"/> from the
/// user's own committed words (or a click in trusted UI) — never from model output, speech synthesis, chat, web pages,
/// memory or tool results. It names the tools and the resource roots the task may write to; it is not extended by later
/// conversation turns and is not revoked by them either (a new turn revokes the *turn* authorization, not this grant).
/// After a restart a grant is no longer valid for writes: the user must authorize again.
/// </summary>
public sealed record TaskGrant(
    Guid GrantId,
    Guid TaskId,
    string GoalTranscriptHash,
    string Source,
    IReadOnlySet<string> AllowedTools,
    IReadOnlyList<string> WriteRoots,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    Guid ProcessInstance);

public enum GrantDecision { Allowed, NoGrant, NotIssued, Expired, Revoked, FromEarlierSession, ToolNotGranted, OutsideWriteRoots }

/// <summary>The task as stored. Goal is the user's own words; Plan and receipts are evidence, never authority.</summary>
public sealed record TaskRecord(
    Guid Id,
    string Goal,
    string GoalTranscriptHash,
    TaskState State,
    int Priority,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<StepReceipt> Receipts,
    string? StatusNote = null,
    Guid? GrantId = null,
    string? SuccessPredicate = null,
    IReadOnlyList<string>? Instructions = null,
    string? Workflow = null,
    IReadOnlyDictionary<string, string>? WorkflowArgs = null)
{
    // U8: Workflow is "<workflow id>@<version>" when the task replays a saved, reviewed workflow (no AI planning); its
    // parameter values are WorkflowArgs. The grant and approvals are the same as for any task: a workflow carries none.

    /// <summary>Later instructions, each in the user's own committed words, in the order given.</summary>
    public IReadOnlyList<string> AllInstructions => Instructions ?? [];

    public static string Hash(string goal) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(goal))).ToLowerInvariant();

    /// <summary>Meaningful partial output: what was verifiably done so far (verified changes and completed reads).</summary>
    public IReadOnlyList<StepReceipt> VerifiedSoFar => Receipts.Where(r => r.Status is ExecutionStatus.Verified or ExecutionStatus.Completed or ExecutionStatus.PartiallyCompleted).ToList();
}
