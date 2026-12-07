using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Routines;

/// <summary>
/// Approvals for routine runs. The user approved a routine once, in full view of what it does (tool, folder, schedule),
/// when they created it: exactly that operation is answered automatically for a run of that routine, nothing else is.
/// Any other question (a different operation, a step after untrusted content was read) goes to the user as usual and,
/// when nobody answers, is declined: nothing unapproved ever runs on a schedule.
/// </summary>
public sealed class RoutineApprovals(IUserApproval fallback, TimeProvider time) : IUserApproval
{
    private readonly ConcurrentDictionary<Guid, (string Operation, string Routine)> _allowed = new();

    public void Allow(Guid runId, string operation, string routineId) => _allowed[runId] = (operation, routineId);
    public void Forget(Guid runId) => _allowed.TryRemove(runId, out _);

    public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct)
    {
        if (!request.AfterUntrusted && _allowed.TryGetValue(request.RunId, out var a) && a.Operation == request.Operation)
            return Task.FromResult<Approval?>(new Approval(Guid.NewGuid(), request.RunId, request.ManifestDigest, request.Operation, time.GetUtcNow().AddMinutes(2), "routine:" + a.Routine));
        return fallback.RequestAsync(request, ct);
    }
}

/// <summary>
/// Runs one due routine. A "cleanup_temp" routine runs the same two tools as the conversation does (preview, then remove)
/// through the tool broker: authorization from the user's words, schema, risk, approval (answered by
/// <see cref="RoutineApprovals"/> for exactly the operation the user approved), journal, recheck, execute, verify. A "task"
/// routine starts a normal background task with the tools that were approved when it was created.
/// </summary>
public sealed class RoutineRunner(ToolBroker broker, RunAuthority authority, RoutineApprovals approvals,
    Func<RoutineRecord, CommandEnvelope, CancellationToken, Task<string>> startTask, TimeProvider time)
{
    public const string TempCleanupOperation = "files.cleanup_temp_permanent";

    public Task<RoutineRunResult> RunAsync(RoutineRecord r, CancellationToken ct) => r.Kind switch
    {
        RoutineKinds.CleanupTemp => CleanTempAsync(r, ct),
        RoutineKinds.Task => StartTaskAsync(r, ct),
        _ => Task.FromResult(new RoutineRunResult(false, "I don't know how to run this kind of routine.")),
    };

    private CommandEnvelope Envelope(RoutineRecord r) =>
        new(Guid.NewGuid(), Guid.NewGuid(), r.Goal, RunAuthority.HashTranscript(r.Goal), "en", [], time.GetUtcNow(), InputMode.Typed, null, null);

    private async Task<RoutineRunResult> StartTaskAsync(RoutineRecord r, CancellationToken ct)
    {
        var note = await startTask(r, Envelope(r), ct).ConfigureAwait(false);
        return new RoutineRunResult(true, note);
    }

    private async Task<RoutineRunResult> CleanTempAsync(RoutineRecord r, CancellationToken ct)
    {
        var env = Envelope(r);
        var auth = authority.Mint(env, ["cleanup_preview_temp", "cleanup_apply_temp"], TimeSpan.FromMinutes(15));
        approvals.Allow(auth.RunId, TempCleanupOperation, r.ShortId);
        try
        {
            var key = auth.RunId.ToString("N");
            var preview = await broker.DispatchAsync(new ToolRequest(env.CommandId, "s1", key + "-preview", 1, "cleanup_preview_temp", new JsonObject()), auth, ct).ConfigureAwait(false);
            if (preview.Outcome is not (ToolOutcome.Success or ToolOutcome.Partial) || preview.ObservedState?["manifestId"]?.GetValue<string>() is not { } manifest)
                return new RoutineRunResult(false, preview.Message ?? "I couldn't look at the temp folder.");
            var apply = await broker.DispatchAsync(new ToolRequest(env.CommandId, "s2", key + "-apply", 1, "cleanup_apply_temp",
                new JsonObject { ["manifestId"] = manifest, ["mode"] = "permanent" }), auth, ct).ConfigureAwait(false);
            if (apply.ErrorCode == "nothing_to_do") return new RoutineRunResult(true, "The temp folder was already clean.");
            var ok = apply.Outcome is ToolOutcome.Success or ToolOutcome.Partial && apply.Verified;
            return new RoutineRunResult(ok, apply.Message ?? (ok ? "Temporary files cleaned." : "I couldn't clean the temp folder."));
        }
        finally
        {
            approvals.Forget(auth.RunId);
            authority.Revoke(auth.RunId);
        }
    }
}
