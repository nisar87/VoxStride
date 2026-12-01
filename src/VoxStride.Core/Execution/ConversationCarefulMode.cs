using System.Collections.Concurrent;
using VoxStride.Contracts;

namespace VoxStride.Core.Execution;

/// <summary>
/// Careful mode for classic conversation runs (U11-A, F-2), with the same semantics as background tasks
/// (<c>TaskRunner.RequiresConfirmation</c>) and the live companion: once a run has read content someone else could have
/// written (a document, file names, a web page, the screen), every further change in that run is confirmed by the user
/// with an exact card before it runs, so injected text can never steer a change silently. Wired into the conversation
/// broker through the existing <see cref="ToolBroker.RequireConfirmation"/> hook and <see cref="ToolBroker.Completed"/>
/// event; no new authority path. Live runs are skipped here because the companion applies its own careful mode.
/// </summary>
public sealed class ConversationCarefulMode(RunAuthority authority, TimeProvider time)
{
    /// <summary>Reads whose output is the user's own PC state, not content someone else could have written (as for tasks).</summary>
    public static readonly IReadOnlySet<string> TrustedReads = new HashSet<string>(StringComparer.Ordinal) { "system_get_free_space", "system_list_drives", "task_status" };

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _careful = new();

    /// <summary>For <see cref="ToolBroker.Completed"/>: remembers runs that have read untrusted content.</summary>
    public void OnStepCompleted(RunAuthorization auth, ToolRequest request, ToolResult result, bool mutates)
    {
        if (authority.CommandOf(auth.RunId) is not { } cmd || cmd.InputMode == InputMode.Live) return;
        var untrusted = !mutates && !TrustedReads.Contains(request.ToolName) && result.Outcome is ToolOutcome.Success or ToolOutcome.Partial
            || Tools.WebSafety.CarriesUntrustedContent(result);
        if (!untrusted) return;
        var now = time.GetUtcNow();
        _careful[auth.RunId] = now;
        // bounded: a run that is no longer active can't act any more (the broker refuses its authorization), so its flag is
        // dropped; so is anything older than an hour (soak finding: with many short runs the set grew without bound)
        if (_careful.Count > 256)
            foreach (var (id, at) in _careful)
                if (now - at > TimeSpan.FromHours(1) || authority.CommandOf(id) is null) _careful.TryRemove(id, out _);
    }

    /// <summary>For <see cref="ToolBroker.RequireConfirmation"/>: must this change be confirmed before it runs?</summary>
    public bool RequiresConfirmation(RunAuthorization auth, string tool, bool mutates) => mutates && _careful.ContainsKey(auth.RunId);

    public bool IsCareful(Guid runId) => _careful.ContainsKey(runId);

    internal int Count => _careful.Count;
}
