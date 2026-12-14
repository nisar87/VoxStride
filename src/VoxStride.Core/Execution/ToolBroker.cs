using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Tasks;
using VoxStride.Core.Events;
using VoxStride.Core.Json;

namespace VoxStride.Core.Execution;

/// <summary>Standing, user-configured local rules that may pre-authorize narrowly scoped reversible operations.</summary>
public interface IStandingRules
{
    bool Covers(ApprovalRequest request, out string ruleId);
}

public sealed class NoStandingRules : IStandingRules
{
    public bool Covers(ApprovalRequest request, out string ruleId) { ruleId = ""; return false; }
}

/// <summary>Operations that a standing rule may ever cover (spec §8: reversible same-root moves only).</summary>
public static class StandingRuleOperations
{
    public const string ReversibleSameRootMove = "files.reversible_same_root_move";
}

/// <summary>
/// The only path from a model/tool request to an OS effect. Enforces, in order: active run generation → tool
/// registered → schema → allowed tool → local risk → semantic validation/scope → approval → journal intent →
/// cancellation recheck → execute → independent verify → journal outcome.
/// </summary>
public sealed class ToolBroker(
    ToolRegistry registry,
    RunAuthority authority,
    IExecutionJournal journal,
    IUserApproval approvals,
    IStandingRules standingRules,
    IEventSink events,
    TimeProvider time)
{
    // Duplicate-effect guard (S-01): a bounded in-memory set catches concurrent replays; the durable journal catches
    // replays after eviction or a restart. Keys are run-scoped (RunId + idempotency key).
    private readonly ConcurrentDictionary<string, byte> _recentKeys = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _recentOrder = new();
    public TimeSpan DefaultToolTimeout { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Upper bound for independent verification (S-02). It is not tied to the user's cancellation, so an
    /// effect that already happened is still checked after a stop, but a hung verifier can never block the run.</summary>
    public TimeSpan VerifyTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public int DedupeCapacity { get; init; } = 4096;

    /// <summary>Shared desktop locks (keyboard, mouse, focus, clipboard, windows, browser, files, memory). One instance
    /// per app, shared by live commands, classic runs and background tasks, so they cannot interfere.</summary>
    public ResourceLocks? Locks { get; init; }
    /// <summary>A step waits at most this long for the desktop; then it is refused (nothing done), never left hanging.</summary>
    public TimeSpan LockWaitTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>The user's explicit "allow more clicks, drags and strokes in this app for this request" grants (§9/§10); null = off.</summary>
    public AppStepGrants? AppGrants { get; init; }
    public Func<string, JsonObject, bool, IReadOnlyList<ResourceClaim>> ClaimsFor { get; init; } = DesktopResources.ClaimsFor;

    /// <summary>Extra permission check for this broker (background tasks: the task's grant). Returns a refusal code and
    /// message, or null to allow. Runs after validation and before any approval prompt or effect.</summary>
    public Func<RunAuthorization, string, JsonObject, bool, (string Code, string Message)?>? Gate { get; init; }

    /// <summary>Must this change be confirmed by the user even though its risk alone wouldn't ask (background task after
    /// reading untrusted content: careful mode)?</summary>
    public Func<RunAuthorization, string, bool, bool>? RequireConfirmation { get; init; }

    /// <summary>
    /// Careful mode only asks for actions that could do harm when untrusted text steered them (owner decision 2026-12-15,
    /// <see cref="Policy.CarefulPolicy"/>). True: this careful-mode call goes ahead without the extra question (its own
    /// approval card, if it has one, still applies). Null: every change in careful mode is asked (background tasks).
    /// </summary>
    public Func<RunAuthorization, ToolRequest, CancellationToken, ValueTask<bool>>? CarefulExempt { get; init; }

    /// <summary>Prefix for approval titles from this broker (e.g. "Background task: "), so the user knows who is asking.</summary>
    public string ApprovalTitlePrefix { get; init; } = "";

    /// <summary>U9: the conversation goes first on the desktop. The conversation's broker leaves this false and marks its
    /// desktop steps; a task broker sets <see cref="YieldToConversation"/> and waits at each step boundary (before taking any
    /// lock) while the conversation is using the desktop.</summary>
    public ConversationPriority? Priority { get; init; }
    public bool YieldToConversation { get; init; }

    /// <summary>U9 latency: where a dispatched step's time went (raised for steps that reached execution).</summary>
    public event Action<RunAuthorization, ToolRequest, StepTiming>? Timed;

    /// <summary>Raised after every dispatched step is journaled (blocked steps included), so a task can checkpoint it.</summary>
    public event Action<RunAuthorization, ToolRequest, ToolResult, bool>? Completed;
    /// <summary>U10: raised when a step really starts executing (after approval, desktop locks and the journal intent),
    /// with the desktop resources it holds. Paired with <see cref="Completed"/>; a step blocked earlier never raises it.</summary>
    public event Action<RunAuthorization, ToolRequest, IReadOnlyList<ResourceClaim>>? Started;
    internal int RecentKeyCount => _recentKeys.Count;

    private bool Remember(string key)
    {
        if (!_recentKeys.TryAdd(key, 0)) return false;
        _recentOrder.Enqueue(key);
        while (_recentKeys.Count > DedupeCapacity && _recentOrder.TryDequeue(out var old)) _recentKeys.TryRemove(old, out _);
        return true;
    }

    private async Task<bool> AlreadyDispatchedAsync(Guid runId, string idempotencyKey, CancellationToken ct) =>
        (await journal.GetRunAsync(runId, ct)).Any(e => e.IdempotencyKey == idempotencyKey && e.Status != JournalStatus.Blocked);

    public event Action<string, string>? Blocked; // (tool, reason) redacted audit

    public async Task<ToolResult> DispatchAsync(ToolRequest request, RunAuthorization auth, CancellationToken ct)
    {
        var result = await DispatchCoreAsync(request, auth, ct);
        // §17: the step and its real outcome under the command's trace id (heard → routed → tool → result)
        if (authority.CommandOf(auth.RunId) is { } command) VoxStride.Core.Diagnostics.CommandTraces.Tool(command.CommandId, request.ToolName, result, registry.Mutates(request.ToolName));
        if (Completed is { } done)
        {
            var mutates = registry.Mutates(request.ToolName);
            try { done(auth, request, result, mutates); }
            catch (Exception ex) { Log.Warn("tool", "a step listener failed", ex); }
        }
        return result;
    }

    private async Task<ToolResult> DispatchCoreAsync(ToolRequest request, RunAuthorization auth, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var status = authority.Check(auth);
        if (status != AuthorizationStatus.Valid) return await BlockAsync(request, auth, "auth_" + status.ToString().ToLowerInvariant(), "Run is not authorized: " + status, ct);

        if (!registry.TryGet(request.ToolName, out var tool))
            return registry.UnavailableReason(request.ToolName) is { } why
                ? await BlockAsync(request, auth, "tool_unavailable", why, ct)     // registered, but its group failed to set up
                : await BlockAsync(request, auth, "unknown_tool", "Unsupported tool.", ct);
        if (request.SchemaVersion != 1) return await BlockAsync(request, auth, "schema_version", "Unsupported schema version.", ct);

        var schemaErrors = SchemaValidator.Validate(request.Arguments, tool.Definition.ParametersSchema);
        if (schemaErrors.Count > 0) return await BlockAsync(request, auth, "schema_invalid", string.Join("; ", schemaErrors.Take(5)), ct);

        if (!auth.AllowedTools.Contains(request.ToolName)) return await BlockAsync(request, auth, "tool_not_allowed", "Tool not allowed for this run.", ct);
        if (tool.Definition.Risk >= RiskTier.Prohibited) return await BlockAsync(request, auth, "prohibited", "Prohibited operation.", ct);

        var dedupeKey = auth.RunId + ":" + request.IdempotencyKey;
        if (tool.Definition.Mutates && (!Remember(dedupeKey) || await AlreadyDispatchedAsync(auth.RunId, request.IdempotencyKey, ct)))
            return await BlockAsync(request, auth, "duplicate", "Duplicate side-effect request was not repeated.", ct);

        var ctx = new ToolContext(auth, journal, events, request.StepId, () =>
        {
            authority.WaitWhilePaused(auth.RunId, ct); // pause holds every write (also each file inside a batch)
            return authority.Check(auth) == AuthorizationStatus.Valid;
        });
        ToolValidation validation;
        try { validation = await tool.ValidateAsync(request.Arguments, ctx, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Error("tool", $"{request.StepId} {request.ToolName} validation threw", ex);
            return await BlockAsync(request, auth, "validation_error", ex.GetType().Name, ct);
        }
        if (!validation.Ok)
        {
            Log.Warn("tool", $"{request.StepId} {request.ToolName} validation failed code={validation.ErrorCode ?? "invalid"} message={validation.Message}");
            return Finish(ToolResult.Fail(validation.ErrorCode ?? "invalid", validation.Message ?? "Invalid request."), sw);
        }

        if (Gate?.Invoke(auth, request.ToolName, request.Arguments, tool.Definition.Mutates) is { } refusal)
            return await BlockAsync(request, auth, refusal.Code, refusal.Message, ct);

        // Local risk policy: Moderate/High mutating tools require manifest-bound approval unless a narrow standing rule covers it.
        var careful = tool.Definition.Mutates && (request.ConfirmFirst is not null || RequireConfirmation?.Invoke(auth, request.ToolName, true) == true);
        if (careful && CarefulExempt is { } exempt && await exempt(auth, request, ct))
        {
            careful = false;
            Log.Info("tool", $"{request.StepId} {request.ToolName} careful mode: not asked (harmless, or in the app/site the user named)");
        }
        var needsApproval = validation.ApprovalNeeded is not null ||
                            (tool.Definition.Mutates && tool.Definition.Risk >= RiskTier.Moderate) || careful;
        if (needsApproval)
        {
            var req = validation.ApprovalNeeded;
            if (req is null && careful)
            {
                // careful mode: the tool wouldn't ask on its own; the exact call (tool + arguments) is what gets confirmed
                var shown = Redact(request.Arguments, tool.Definition.ParametersSchema);
                req = new ApprovalRequest(auth.RunId, request.ToolName, "task.confirm_after_untrusted",
                    RunAuthority.HashTranscript(request.ToolName + "\n" + request.Arguments.ToJsonString()),
                    request.ConfirmFirst ?? $"Allow: {tool.Definition.Description.Split('.')[0]}?", [shown, "Asked because content from the screen, a web page or files was read just before this step."], tool.Definition.Risk);
            }
            if (req is null) return await BlockAsync(request, auth, "approval_manifest_missing", "Tool did not produce an approval manifest.", ct);
            if (careful) req = req with { AfterUntrusted = true };   // Full control never auto-approves after untrusted content
            if (ApprovalTitlePrefix.Length > 0) req = req with { Title = ApprovalTitlePrefix + req.Title };
            if (req.RunId != auth.RunId) return await BlockAsync(request, auth, "approval_run_mismatch", "Approval request bound to another run.", ct);

            // careful mode (untrusted content was just read) is never covered by a saved rule: the user confirms this exact step
            if (!careful && req.Operation == StandingRuleOperations.ReversibleSameRootMove && req.Risk <= RiskTier.Moderate && standingRules.Covers(req, out var ruleId))
            {
                ctx.Approval = new Approval(Guid.NewGuid(), auth.RunId, req.ManifestDigest, req.Operation, time.GetUtcNow().AddMinutes(5), "standing-rule:" + ruleId);
                Log.Info("tool", $"{request.StepId} {request.ToolName} approved by standing rule {ruleId} op={req.Operation} risk={req.Risk}");
                events.Publish(auth.RunId, AgentState.Executing, "approval", $"Covered by your saved rule: {req.Title}", request.StepId);
            }
            else if (AppGrants is { } grants && grants.TryUse(req, careful, out _))
            {
                // the user earlier chose "allow more in this app" for this same request; Send/Delete/Pay never get here
                ctx.Approval = new Approval(Guid.NewGuid(), auth.RunId, req.ManifestDigest, req.Operation, time.GetUtcNow().AddMinutes(2), "app-scope:" + req.Scope);
                Log.Info("tool", $"{request.StepId} {request.ToolName} covered by the app grant {req.Scope} ({grants.StepsLeft(auth.RunId, req.Scope!)} steps left)");
                events.Publish(auth.RunId, AgentState.Executing, "approval", $"Allowed by your earlier OK for {AppStepGrants.AppName(req)}: {req.Title}", request.StepId);
            }
            else
            {
                events.Publish(auth.RunId, AgentState.AwaitingApproval, "approval", req.Title, request.StepId);
                Log.Info("tool", $"{request.StepId} {request.ToolName} waiting for approval op={req.Operation} risk={req.Risk} title={Log.Text(req.Title, 200)}");
                var waitSw = Stopwatch.StartNew();
                var approval = await approvals.RequestAsync(req, ct);
                Log.Info("tool", $"{request.StepId} {request.ToolName} approval {(approval is null ? "declined/expired" : "granted")} after {waitSw.Elapsed.TotalSeconds:0.0}s");
                if (approval is null) return await BlockAsync(request, auth, "approval_declined", "You declined or the approval expired. Nothing was changed.", ct, logBlocked: false);
                if (approval.RunId != auth.RunId || approval.ManifestDigest != req.ManifestDigest || approval.Operation != req.Operation || approval.ExpiresAt < time.GetUtcNow())
                    return await BlockAsync(request, auth, "approval_mismatch", "Approval does not match the exact manifest.", ct);
                ctx.Approval = approval;
                AppGrants?.OnApproved(req, approval, careful);
                if (authority.Check(auth) != AuthorizationStatus.Valid) return await BlockAsync(request, auth, "auth_revoked", "Run was cancelled while waiting for approval.", ct);
            }
        }

        // Desktop locks: taken after approval (never while waiting for the user), held through execution and verification.
        IAsyncDisposable? held = null;
        var claims = Locks is not null ? ClaimsFor(request.ToolName, request.Arguments, tool.Definition.Mutates) : [];
        // U9: a conversation step marks the desktop as wanted from here to the end of this dispatch (released on every path)
        // (only interactive claims — keyboard, clipboard, visible browser, windows — take a lease; file reads etc. don't)
        using var conversationTurn = claims.Count > 0 && Priority is not null && !YieldToConversation ? Priority.Enter(claims) : null;
        var deskSw = Stopwatch.StartNew();
        double yieldMs = 0;
        if (claims.Count > 0 && YieldToConversation && Priority is { } priority && priority.ShouldYield(claims))
        {
            // step boundary: nothing of this step has run yet, so waiting here never splits an effect
            Log.Info("tool", $"{request.StepId} {request.ToolName} waits: the conversation is using the desktop");
            try { await priority.WaitAsync(claims, ct); }
            catch (OperationCanceledException) { return await BlockAsync(request, auth, "cancelled", "Cancelled before anything was done.", ct, logBlocked: false); }
            yieldMs = deskSw.Elapsed.TotalMilliseconds;
            if (authority.Check(auth) != AuthorizationStatus.Valid) return await BlockAsync(request, auth, "auth_revoked", "Run was cancelled while waiting for the conversation.", ct);
        }
        if (claims.Count > 0)
        {
            using var lockWait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lockWait.CancelAfter(LockWaitTimeout);
            try { held = await Locks!.AcquireAsync(claims, lockWait.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return await BlockAsync(request, auth, "desktop_busy", "Another task is using the keyboard, mouse or that app right now, so I didn't do this. Try again in a moment.", ct, logBlocked: false);
            }
            catch (OperationCanceledException)
            {
                return await BlockAsync(request, auth, "cancelled", "Cancelled before anything was done.", ct, logBlocked: false);
            }
            if (authority.Check(auth) != AuthorizationStatus.Valid) { await held.DisposeAsync(); return await BlockAsync(request, auth, "auth_revoked", "Run was cancelled while waiting for the desktop.", ct); }
        }
        // permission may have changed while waiting for the user or the desktop (task paused, grant revoked): check again
        if (Gate?.Invoke(auth, request.ToolName, request.Arguments, tool.Definition.Mutates) is { } late)
        {
            if (held is not null) await held.DisposeAsync();
            return await BlockAsync(request, auth, late.Code, late.Message, ct);
        }
        await using var lease = held;
        var lockWaitMs = deskSw.Elapsed.TotalMilliseconds - yieldMs;

        var redacted = Redact(request.Arguments, tool.Definition.ParametersSchema);
        await journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth.RunId, request.StepId, request.IdempotencyKey, request.ToolName, redacted, JournalStatus.Intent, null, time.GetUtcNow()), CancellationToken.None);

        if (Started is { } started)
        {
            try { started(auth, request, claims.Count > 0 ? claims : ClaimsFor(request.ToolName, request.Arguments, tool.Definition.Mutates)); }
            catch (Exception ex) { Log.Warn("tool", "a step-start listener failed", ex); }
        }
        ToolResult result;
        var execSw = Stopwatch.StartNew();
        double verifyMs = 0;
        // the timeout runs on the broker's clock (TimeProvider.System in the app), so tests can make it land at a known point
        using var timeoutClock = new CancellationTokenSource(DefaultToolTimeout, time);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutClock.Token);
        try
        {
            if (tool.Definition.Mutates) ctx.EnsureCanWrite(timeout.Token);
            result = await tool.ExecuteAsync(request.Arguments, ctx, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutClock.IsCancellationRequested)
        {
            Log.Warn("tool", $"{request.StepId} {request.ToolName} timed out after {DefaultToolTimeout.TotalSeconds:0}s");
            result = new ToolResult(tool.Definition.Mutates ? ToolOutcome.Unknown : ToolOutcome.Failure, null, "timeout", "The operation timed out; its effect will be reconciled, not retried.", false, !tool.Definition.Mutates, [], null, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            result = new ToolResult(tool.Definition.Mutates ? ToolOutcome.Unknown : ToolOutcome.Failure, null, "cancelled", "Cancelled. Completed effects (if any) are reported in history.", false, false, [], null, sw.Elapsed);
        }
        catch (Exception ex)
        {
            Log.Error("tool", $"{request.StepId} {request.ToolName} threw", ex);
            result = new ToolResult(tool.Definition.Mutates ? ToolOutcome.Unknown : ToolOutcome.Failure, null, "tool_exception", ex.GetType().Name + ": " + ex.Message, false, false, [], null, sw.Elapsed);
        }

        var executeMs = execSw.Elapsed.TotalMilliseconds;
        if (result.Outcome is ToolOutcome.Success or ToolOutcome.Partial)
        {
            var verifySw = Stopwatch.StartNew();
            using var verifyBound = new CancellationTokenSource(VerifyTimeout);
            try
            {
                // off-thread and bounded by the wait itself, so even a verifier that ignores its token (e.g. a file
                // check on an unreachable network drive) cannot hold the step: review finding 1
                var verifyResult = result;
                var v = await Task.Run(() => tool.VerifyAsync(request.Arguments, verifyResult, ctx, verifyBound.Token).AsTask(), CancellationToken.None)
                                  .WaitAsync(VerifyTimeout, CancellationToken.None);
                Log.Write(v.Verified ? LogLevel.Debug : LogLevel.Warn, "tool", $"{request.StepId} {request.ToolName} verify verified={v.Verified} outcome={v.Outcome} message={Log.Text(v.Message ?? "", 200)}", null);
                result = result with { Verified = v.Verified, Outcome = v.Outcome, Message = v.Message ?? result.Message };
            }
            catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && verifyBound.IsCancellationRequested))
            {
                Log.Warn("tool", $"{request.StepId} {request.ToolName} verification timed out after {VerifyTimeout.TotalSeconds:0.#}s");
                result = result with { Verified = false, Outcome = ToolOutcome.Unknown, Message = "I couldn't confirm the result in time, so I'm not claiming it worked." };
            }
            catch (Exception ex)
            {
                Log.Error("tool", $"{request.StepId} {request.ToolName} verification threw", ex);
                result = result with { Verified = false, Outcome = ToolOutcome.Unknown, Message = "Verification failed: " + ex.GetType().Name };
            }
            verifyMs = verifySw.Elapsed.TotalMilliseconds;
        }

        // S-07: a change is reported as a full success only when its effect was confirmed. A mutating tool that acted but
        // could not observe the result (a button press, a click on a page that did not navigate) reports Partial with
        // verified=false, so neither the model nor the user hears "done" for an effect nobody checked.
        if (tool.Definition.Mutates && result.Outcome == ToolOutcome.Success && !result.Verified)
        {
            Log.Info("tool", $"{request.StepId} {request.ToolName} acted but the effect is unconfirmed: reported as partial");
            result = result with { Outcome = ToolOutcome.Partial };
        }

        // the journal uses the same status vocabulary as every other surface
        var js = result.Outcome == ToolOutcome.Unknown ? JournalStatus.Unknown : ExecutionStatuses.Classify(result, tool.Definition.Mutates) switch
        {
            ExecutionStatus.Verified or ExecutionStatus.Completed => JournalStatus.Succeeded,
            ExecutionStatus.PartiallyCompleted => JournalStatus.Partial,
            ExecutionStatus.Unverified => JournalStatus.Unverified,
            ExecutionStatus.Cancelled => JournalStatus.Cancelled,
            _ => JournalStatus.Failed,
        };
        await journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth.RunId, request.StepId, request.IdempotencyKey, request.ToolName, redacted, js, result.ErrorCode ?? result.Outcome.ToString(), time.GetUtcNow()), CancellationToken.None);
        var total = sw.Elapsed.TotalMilliseconds;
        if (Timed is { } timed)
            try { timed(auth, request, new StepTiming(total, yieldMs, lockWaitMs, executeMs, verifyMs, Math.Max(0, total - yieldMs - lockWaitMs - executeMs - verifyMs))); }
            catch (Exception ex) { Log.Warn("tool", "a timing listener failed", ex); }
        return Finish(result, sw);
    }

    private static ToolResult Finish(ToolResult r, Stopwatch sw) => r with { Duration = sw.Elapsed };


    private async Task<ToolResult> BlockAsync(ToolRequest req, RunAuthorization? auth, string code, string message, CancellationToken ct, bool logBlocked = true)
    {
        Log.Warn("tool", $"{req.StepId} {req.ToolName} BLOCKED code={code} reason={message}");
        if (logBlocked) Blocked?.Invoke(req.ToolName, code);
        await journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth?.RunId ?? Guid.Empty, req.StepId, req.IdempotencyKey, req.ToolName, "{}", JournalStatus.Blocked, code, time.GetUtcNow()), CancellationToken.None);
        return ToolResult.Fail(code, message);
    }

    private static readonly HashSet<string> SafeScalarNames = new(StringComparer.OrdinalIgnoreCase) { "driveLetter", "drive", "format", "mode", "schemaVersion" };

    /// <summary>
    /// Redacts arguments for the journal by schema (S-03): booleans, numbers, values from a fixed list (enum) and
    /// identifiers (names ending in "Id", short token-like values) are kept; every other string is replaced by its
    /// length, so typed text, field values, queries and file names never reach the database.
    /// </summary>
    internal static string Redact(JsonObject args, JsonObject? schema)
    {
        var props = schema?["properties"] as JsonObject;
        var o = new JsonObject();
        foreach (var (k, v) in args)
        {
            if (IsSecretName(k)) { o[k] = "[redacted]"; continue; }
            switch (v)
            {
                case JsonValue jv when jv.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False or System.Text.Json.JsonValueKind.Number:
                    o[k] = v.DeepClone(); break;
                case JsonValue jv when jv.GetValueKind() == System.Text.Json.JsonValueKind.String:
                    var text = jv.GetValue<string>();
                    var p = props?[k] as JsonObject;
                    bool isEnum = p?["enum"] is JsonArray e && e.Any(x => x?.ToString() == text);
                    bool isId = (k.EndsWith("Id", StringComparison.Ordinal) || SafeScalarNames.Contains(k)) && text.Length <= 64 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.');
                    o[k] = isEnum || isId ? v.DeepClone() : $"[text, {text.Length} chars]";
                    break;
                case JsonArray a: o[k] = $"[array, {a.Count} items]"; break;
                case null: o[k] = null; break;
                default: o[k] = "[" + v.GetValueKind() + "]"; break;
            }
        }
        return o.ToJsonString();
    }

    private static bool IsSecretName(string k) =>
        k.Contains("key", StringComparison.OrdinalIgnoreCase) || k.Contains("token", StringComparison.OrdinalIgnoreCase) || k.Contains("password", StringComparison.OrdinalIgnoreCase);

    /// <summary>Schema-aware redaction for log lines: uses the registered tool's schema when known, otherwise keeps no free text.</summary>
    public static string RedactFor(ToolRegistry registry, string toolName, JsonObject args) =>
        Redact(args, registry.TryGet(toolName, out var t) ? t.Definition.ParametersSchema : new JsonObject());

    /// <summary>Redacts argument values without a schema (blocked/unknown tools): keeps keys and short non-secret scalars only.</summary>
    internal static string Redact(JsonObject args)
    {
        var o = new JsonObject();
        foreach (var (k, v) in args)
        {
            if (k.Contains("key", StringComparison.OrdinalIgnoreCase) || k.Contains("token", StringComparison.OrdinalIgnoreCase) || k.Contains("password", StringComparison.OrdinalIgnoreCase))
                o[k] = "[redacted]";
            else if (v is JsonValue jv && jv.ToJsonString().Length <= 80) o[k] = v.DeepClone();
            else o[k] = "[" + (v?.GetValueKind().ToString() ?? "null") + "]";
        }
        return o.ToJsonString();
    }
}

/// <summary>U9: where a dispatched step's time went, in milliseconds. Overhead = policy, approval prompt, journal and
/// everything else the broker does around the tool itself.</summary>
public sealed record StepTiming(double TotalMs, double YieldMs, double LockWaitMs, double ExecuteMs, double VerifyMs, double OverheadMs);
