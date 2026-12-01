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
    private readonly ConcurrentQueue<Guid> _revokedOrder = new();
    /// <summary>Revoked ids kept only to report "revoked" rather than "not issued"; a revoked grant is also removed from
    /// the issued set, so an evicted id is still refused (soak finding: the set grew by one per task forever).</summary>
    public const int RevokedMemory = 1024;
    // The exact grant objects this issuer minted. A copy made with `with { ... }` (wider roots, more tools, later expiry)
    // is a different object and is refused: a grant cannot be widened or forged by any other code path (review finding 3).
    private readonly ConcurrentDictionary<Guid, TaskGrant> _issued = new();

    public TaskGrant Issue(CommandEnvelope userCommand, Guid taskId, IEnumerable<string> tools, IEnumerable<string> writeRoots, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userCommand.FinalizedTranscript);
        if (userCommand.TranscriptHash != RunAuthority.HashTranscript(userCommand.FinalizedTranscript))
            throw new InvalidOperationException("Transcript hash mismatch: the command was modified after the user committed it.");
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromHours(12)) throw new ArgumentOutOfRangeException(nameof(lifetime), "A task grant lasts at most 12 hours.");
        var roots = new List<string>();
        foreach (var r in writeRoots)
            roots.Add(Canonical(r) ?? throw new ArgumentException($"Not a usable folder: {r}", nameof(writeRoots)));
        var now = time.GetUtcNow();
        var g = new TaskGrant(Guid.NewGuid(), taskId, userCommand.TranscriptHash, "user-words:" + userCommand.InputMode,
            new HashSet<string>(tools, StringComparer.Ordinal), roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), now, now + lifetime, ProcessInstance);
        _issued[g.GrantId] = g;
        return g;
    }

    /// <summary>A fully qualified, normalized path, or null for anything relative, device-prefixed or invalid.</summary>
    private static string? Canonical(string p)
    {
        if (string.IsNullOrWhiteSpace(p) || p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(p)) return null;
        try { return PathPolicy.Normalize(Path.GetFullPath(p)); }      // resolves ".." before any containment check
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public void Revoke(Guid grantId)
    {
        _issued.TryRemove(grantId, out _);
        if (_revoked.TryAdd(grantId, 0)) _revokedOrder.Enqueue(grantId);
        while (_revoked.Count > RevokedMemory && _revokedOrder.TryDequeue(out var old)) _revoked.TryRemove(old, out _);
    }

    internal int RevokedCount => _revoked.Count;

    /// <summary>May this task, under this grant, run this tool and write these paths?</summary>
    public GrantDecision Check(TaskGrant? grant, Guid taskId, string tool, IEnumerable<string> writePaths)
    {
        if (grant is null || grant.TaskId != taskId) return GrantDecision.NoGrant;
        if (grant.ProcessInstance != ProcessInstance) return GrantDecision.FromEarlierSession;
        if (!_issued.TryGetValue(grant.GrantId, out var minted) || !ReferenceEquals(minted, grant)) return GrantDecision.NotIssued;
        if (_revoked.ContainsKey(grant.GrantId)) return GrantDecision.Revoked;
        if (time.GetUtcNow() > grant.ExpiresAt) return GrantDecision.Expired;
        if (!grant.AllowedTools.Contains(tool)) return GrantDecision.ToolNotGranted;
        foreach (var p in writePaths)
        {
            var n = Canonical(p);
            if (n is null || !grant.WriteRoots.Any(r => PathPolicy.IsUnder(n, r)))
                return GrantDecision.OutsideWriteRoots;
        }
        return GrantDecision.Allowed;
    }
}
