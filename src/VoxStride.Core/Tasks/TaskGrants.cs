using System.Collections.Concurrent;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Tasks;

/// <summary>
/// The only place task grants come from (S-05). It takes the user's committed command (the same envelope that mints a
/// turn authorization, with its transcript hash re-checked) and never anything a model produced. Grants live only in
/// this process: after a restart every earlier grant reads as <see cref="GrantDecision.FromEarlierSession"/>.
/// </summary>
public sealed class TaskGrantIssuer(TimeProvider time)
{
    /// <summary>Identifies this run of the app; grants issued by an earlier run are never valid for writes.</summary>
    public Guid ProcessInstance { get; } = Guid.NewGuid();
    private readonly ConcurrentDictionary<Guid, byte> _revoked = new();

    public TaskGrant Issue(CommandEnvelope userCommand, Guid taskId, IEnumerable<string> tools, IEnumerable<string> writeRoots, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userCommand.FinalizedTranscript);
        if (userCommand.TranscriptHash != RunAuthority.HashTranscript(userCommand.FinalizedTranscript))
            throw new InvalidOperationException("Transcript hash mismatch: the command was modified after the user committed it.");
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromHours(12)) throw new ArgumentOutOfRangeException(nameof(lifetime), "A task grant lasts at most 12 hours.");
        var roots = writeRoots.Select(r => PathPolicy.Normalize(Path.GetFullPath(r))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var now = time.GetUtcNow();
        return new TaskGrant(Guid.NewGuid(), taskId, userCommand.TranscriptHash, "user-words:" + userCommand.InputMode,
            new HashSet<string>(tools, StringComparer.Ordinal), roots, now, now + lifetime, ProcessInstance);
    }

    public void Revoke(Guid grantId) => _revoked[grantId] = 0;

    /// <summary>May this task, under this grant, run this tool and write these paths?</summary>
    public GrantDecision Check(TaskGrant? grant, Guid taskId, string tool, IEnumerable<string> writePaths)
    {
        if (grant is null || grant.TaskId != taskId) return GrantDecision.NoGrant;
        if (grant.ProcessInstance != ProcessInstance) return GrantDecision.FromEarlierSession;
        if (_revoked.ContainsKey(grant.GrantId)) return GrantDecision.Revoked;
        if (time.GetUtcNow() > grant.ExpiresAt) return GrantDecision.Expired;
        if (!grant.AllowedTools.Contains(tool)) return GrantDecision.ToolNotGranted;
        foreach (var p in writePaths)
        {
            var n = PathPolicy.Normalize(Path.GetFullPath(p)); // resolves ".." before the containment check
            if (!grant.WriteRoots.Any(r => PathPolicy.IsUnder(n, r)))
                return GrantDecision.OutsideWriteRoots;
        }
        return GrantDecision.Allowed;
    }
}
