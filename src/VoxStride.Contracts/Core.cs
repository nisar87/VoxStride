using System.Text.Json.Nodes;

namespace VoxStride.Contracts;

/// <summary>Local risk classification. Model-supplied risk labels are advisory only; this is authoritative.</summary>
public enum RiskTier { Read = 0, LowReversible = 1, Moderate = 2, High = 3, Prohibited = 4 }

public enum ToolOutcome { Success, Partial, Failure, Unknown }

/// <summary>
/// The one vocabulary every surface uses to report what happened (companion, task manager, journal, history, AI tool
/// results). Nothing that changes the computer is ever reported as done unless its outcome was verified.
/// </summary>
public enum ExecutionStatus
{
    /// <summary>A change was made and independently confirmed (read back, re-listed, navigated).</summary>
    Verified,
    /// <summary>A read-only step returned its result (nothing on the computer was changed).</summary>
    Completed,
    /// <summary>Part of a batch was done and that part was confirmed; the rest was not done.</summary>
    PartiallyCompleted,
    /// <summary>The action was attempted but its outcome could not be confirmed. Never "done".</summary>
    Unverified,
    Failed,
    Cancelled,
}

public static class ExecutionStatuses
{
    public const string UnverifiedText = "Action attempted; outcome could not be verified.";

    public static ExecutionStatus Classify(ToolOutcome outcome, bool verified, string? errorCode, bool mutates) => outcome switch
    {
        ToolOutcome.Unknown => ExecutionStatus.Unverified,           // e.g. cancelled mid-effect: it may have partly happened
        ToolOutcome.Failure when errorCode is "cancelled" or "approval_declined" => ExecutionStatus.Cancelled,   // stopped before any effect
        ToolOutcome.Failure => ExecutionStatus.Failed,
        ToolOutcome.Success when !mutates => ExecutionStatus.Completed,
        ToolOutcome.Success => verified ? ExecutionStatus.Verified : ExecutionStatus.Unverified,
        _ /* Partial */ => verified ? ExecutionStatus.PartiallyCompleted : ExecutionStatus.Unverified,
    };

    public static ExecutionStatus Classify(ToolResult r, bool mutates) => Classify(r.Outcome, r.Verified, r.ErrorCode, mutates);

    /// <summary>Short label for cards, lists and history.</summary>
    public static string Label(ExecutionStatus s) => s switch
    {
        ExecutionStatus.Verified => "Done and verified",
        ExecutionStatus.Completed => "Completed",
        ExecutionStatus.PartiallyCompleted => "Partly done; the completed part was verified",
        ExecutionStatus.Unverified => UnverifiedText,
        ExecutionStatus.Failed => "Failed",
        _ => "Cancelled",
    };

    /// <summary>Machine-readable name for AI tool results and logs.</summary>
    public static string Code(ExecutionStatus s) => s switch
    {
        ExecutionStatus.Verified => "verified",
        ExecutionStatus.Completed => "completed",
        ExecutionStatus.PartiallyCompleted => "partially_completed",
        ExecutionStatus.Unverified => "unverified",
        ExecutionStatus.Failed => "failed",
        _ => "cancelled",
    };

    /// <summary>History mark.</summary>
    public static string Mark(ExecutionStatus s) => s switch
    {
        ExecutionStatus.Verified or ExecutionStatus.Completed => "✓",
        ExecutionStatus.PartiallyCompleted => "◐",
        ExecutionStatus.Unverified => "?",
        ExecutionStatus.Failed => "✗",
        _ => "⊘",
    };
}

/// <summary>How a command was committed. <c>VoiceNatural</c> = ended by a pause in opt-in natural mode: read-only/answer only.</summary>
public enum InputMode { Voice, Typed, PushToTalk, VoiceNatural, Live }

/// <summary>User-visible lifecycle states (spec §14.2).</summary>
public enum AgentState
{
    Muted, Standby, Listening, Finalizing, Clarifying, Committed, Planning,
    AwaitingApproval, Executing, Verifying, Speaking, FollowUp, Paused, Cancelled, Failed,
}

/// <summary>Immutable, committed user instruction. Only this can lead to an executable run.</summary>
public sealed record CommandEnvelope(
    Guid SessionId,
    Guid CommandId,
    string FinalizedTranscript,
    string TranscriptHash,
    string Language,
    IReadOnlyList<string> ConversationContext,
    DateTimeOffset CommittedAt,
    InputMode InputMode,
    string? SelectedProvider,
    string? RequestedScope);

/// <summary>Canonical, provider-neutral tool definition. The JSON schema is authoritative and validated locally.</summary>
public sealed record ToolDefinition(
    string Name,
    string Description,
    JsonObject ParametersSchema,
    RiskTier Risk,
    bool Mutates);

public sealed record ToolRequest(
    Guid CommandId,
    string StepId,
    string IdempotencyKey,
    int SchemaVersion,
    string ToolName,
    JsonObject Arguments,
    string? ProviderCallId = null,
    // Set by the live companion in careful mode: confirm this change first, asking with this text when the tool has no
    // approval card of its own (the broker asks ONCE: the tool's own card when it has one). Null: no such request.
    string? ConfirmFirst = null);

public sealed record ToolResult(
    ToolOutcome Outcome,
    JsonNode? ObservedState,
    string? ErrorCode,
    string? Message,
    bool Verified,
    bool Retryable,
    IReadOnlyList<string> ChangedResources,
    string? RollbackRef,
    TimeSpan Duration)
{
    public static ToolResult Fail(string code, string message, bool retryable = false) =>
        new(ToolOutcome.Failure, null, code, message, false, retryable, [], null, TimeSpan.Zero);

    public static ToolResult Ok(JsonNode? state, string message, bool verified, IReadOnlyList<string>? changed = null, string? rollbackRef = null) =>
        new(ToolOutcome.Success, state, null, message, verified, false, changed ?? [], rollbackRef, TimeSpan.Zero);

    /// <summary>Told to the model with every partial, unverified result, so an action that happened is not repeated.</summary>
    public const string UnconfirmedNote = "Action attempted; outcome could not be verified. Do not repeat it. Tell the user exactly that (do not say it is done) and ask them to check.";

    /// <summary>Compact JSON returned to the reasoning provider. Never contains secrets or authorization data.</summary>
    public JsonObject ToProviderJson() => ToProviderJson(null);

    /// <summary>With <paramref name="mutates"/> known, the result also carries the shared status code.</summary>
    public JsonObject ToProviderJson(bool? mutates)
    {
        var o = new JsonObject
        {
            ["outcome"] = Outcome.ToString().ToLowerInvariant(),
            ["verified"] = Verified,
        };
        if (Message is not null) o["message"] = Message;
        if (ErrorCode is not null) o["error"] = ErrorCode;
        if (mutates is { } m) o["status"] = ExecutionStatuses.Code(ExecutionStatuses.Classify(this, m));
        if ((Outcome == ToolOutcome.Partial && !Verified) || Outcome == ToolOutcome.Unknown) o["note"] = UnconfirmedNote;
        if (ObservedState is not null) o["state"] = ObservedState.DeepClone();
        if (ChangedResources.Count > 0) o["changedCount"] = ChangedResources.Count;
        return o;
    }
}

/// <summary>A user approval bound to an exact manifest digest. Created only by trusted local UI.</summary>
public sealed record Approval(
    Guid ApprovalId,
    Guid RunId,
    string ManifestDigest,
    string Operation,
    DateTimeOffset ExpiresAt,
    string Evidence);

public sealed record TaskEvent(
    Guid RunId,
    long Sequence,
    long MonotonicTick,
    AgentState State,
    string Phase,
    string Message,
    string? StepId = null,
    int? Completed = null,
    int? Total = null,
    bool CanCancel = true);

/// <summary>A speech recognition segment. Revisions replace interim text; finals are ordered by StartMs/sequence.</summary>
public sealed record TranscriptEvent(
    Guid SessionId,
    string SegmentId,
    long Sequence,
    int Revision,
    bool IsFinal,
    string Text,
    long StartMs,
    long EndMs,
    double? Confidence = null);

/// <summary>Request for user approval of an exact manifest; rendered by trusted local UI only.</summary>
public sealed record ApprovalRequest(
    Guid RunId,
    string ToolName,
    string Operation,
    string ManifestDigest,
    string Title,
    IReadOnlyList<string> Lines,
    RiskTier Risk,
    string? Scope = null,
    bool AfterUntrusted = false);

public interface IUserApproval
{
    /// <summary>Returns an approval only after explicit local user interaction, or null if declined/cancelled.</summary>
    Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct);
}
