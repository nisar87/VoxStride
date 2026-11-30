using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using VoxStride.Core.Files;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Diagnostics;

public static class CleanupCategories
{
    public const string Temp = "temp";
    public const string OldInstallers = "old_installers";
    public const string Duplicates = "downloads_duplicates";
    public static readonly string[] All = [Temp, OldInstallers, Duplicates];

    public static string Describe(string c) => c switch
    {
        Temp => "old temporary files",
        OldInstallers => "old installer files in Downloads",
        Duplicates => "duplicate copies in Downloads",
        _ => c,
    };
}

/// <summary>One file proposed for the Recycle Bin, with the evidence for why it is safe to propose.</summary>
public sealed record PcCleanupItem(string Path, long Length, DateTime LastWriteUtc, string Category, string Reason, string? KeptCopyPath = null, string? Sha256 = null);

public sealed record PcCleanupManifest(
    string ManifestId,
    DateTimeOffset CreatedAt,
    IReadOnlyDictionary<string, string> CategoryRoots,
    IReadOnlyList<PcCleanupItem> Items,
    IReadOnlyList<string> UnavailableCategories,
    bool Truncated,
    RecycleBinUsage? RecycleBin);

/// <summary>
/// Finds cleanup candidates in a few well-known safe places only: the user's temp folder (older than a day), old
/// installer files in Downloads, and exact duplicate copies in Downloads (same size and SHA-256; the original is always
/// kept). Browser caches are left to the browser's own "clear browsing data" option. Nothing is removed here.
/// </summary>
public sealed class PcCleanupPlanner(TempCleaner temp, TimeProvider time)
{
    public static readonly IReadOnlySet<string> InstallerExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" };

    public int MaxFiles { get; init; } = 20_000;
    public int MaxDepth { get; init; } = 4;
    public long MaxHashBytes { get; init; } = 4L * 1024 * 1024 * 1024;
    public long MaxFileHashBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    public TimeSpan MaxTime { get; init; } = TimeSpan.FromSeconds(15);

    public PcCleanupManifest Plan(string? tempRoot, string? downloadsRoot, PathPolicy downloadsPolicy, int installerMinAgeDays, RecycleBinUsage? bin, CancellationToken ct)
    {
        var items = new List<PcCleanupItem>();
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        var unavailable = new List<string>();
        var truncated = false;

        if (tempRoot is not null && Directory.Exists(tempRoot))
        {
            var m = temp.Preview([tempRoot], TempPolicy(tempRoot));
            truncated |= m.Truncated;
            roots[CleanupCategories.Temp] = PathPolicy.Normalize(Path.GetFullPath(tempRoot));
            items.AddRange(m.Items.Select(i => new PcCleanupItem(i.Path, i.Length, i.LastWriteUtc, CleanupCategories.Temp, "temporary file older than a day")));
        }
        else unavailable.Add(CleanupCategories.Temp);

        if (downloadsRoot is not null && Directory.Exists(downloadsRoot) && downloadsPolicy.Check(downloadsRoot, out var dl) == PathDecision.Allowed)
        {
            roots[CleanupCategories.OldInstallers] = dl;
            roots[CleanupCategories.Duplicates] = dl;
            var files = ScanDownloads(dl, downloadsPolicy, ct, out var scanTruncated);
            truncated |= scanTruncated;
            var dupes = FindDuplicates(files, ct, out var hashTruncated);
            truncated |= hashTruncated;
            var dupePaths = new HashSet<string>(dupes.Select(d => d.Path), StringComparer.OrdinalIgnoreCase);
            items.AddRange(dupes);
            var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-Math.Max(1, installerMinAgeDays));
            foreach (var f in files)
                if (!dupePaths.Contains(f.FullName) && InstallerExtensions.Contains(f.Extension) && f.LastWriteTimeUtc < cutoff)
                    items.Add(new PcCleanupItem(f.FullName, f.Length, f.LastWriteTimeUtc, CleanupCategories.OldInstallers, $"installer not changed for more than {Math.Max(1, installerMinAgeDays)} days"));
        }
        else { unavailable.Add(CleanupCategories.OldInstallers); unavailable.Add(CleanupCategories.Duplicates); }

        return new PcCleanupManifest("pc-" + Guid.NewGuid().ToString("N")[..12], time.GetUtcNow(), roots, items, unavailable, truncated, bin);
    }

    public static PathPolicy TempPolicy(string tempRoot) => new([tempRoot]) { AllowHidden = true };

    private List<FileInfo> ScanDownloads(string root, PathPolicy policy, CancellationToken ct, out bool truncated)
    {
        truncated = false;
        var sw = Stopwatch.StartNew();
        var list = new List<FileInfo>();
        var stack = new Stack<(DirectoryInfo dir, int depth)>();
        stack.Push((new DirectoryInfo(root), 0));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Count >= MaxFiles || sw.Elapsed > MaxTime) { truncated = true; break; }
            var (d, depth) = stack.Pop();
            List<FileSystemInfo> entries;
            try { entries = d.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList(); }
            catch (Exception) { continue; }
            foreach (var e in entries)
            {
                if (FolderSizer.Skip(e)) continue;
                if (e is DirectoryInfo sub) { if (depth + 1 <= MaxDepth) stack.Push((sub, depth + 1)); else truncated = true; continue; }
                if (policy.Check(e.FullName, out _) != PathDecision.Allowed || PathPolicy.IsProtectedLocation(e.FullName)) continue;
                list.Add((FileInfo)e);
            }
        }
        return list;
    }

    /// <summary>Exact duplicates: same length, then same SHA-256. In every set one copy is kept (a name without a copy
    /// marker, then the oldest, then the shortest path); the others become candidates that name the kept copy.</summary>
    private List<PcCleanupItem> FindDuplicates(List<FileInfo> files, CancellationToken ct, out bool truncated)
    {
        truncated = false;
        var sw = Stopwatch.StartNew();
        long hashed = 0;
        var result = new List<PcCleanupItem>();
        foreach (var bySize in files.Where(f => f.Length > 0).GroupBy(f => f.Length).Where(g => g.Count() > 1).OrderByDescending(g => g.Key))
        {
            var byHash = new Dictionary<string, List<FileInfo>>(StringComparer.Ordinal);
            foreach (var f in bySize)
            {
                ct.ThrowIfCancellationRequested();
                if (f.Length > MaxFileHashBytes || hashed + f.Length > MaxHashBytes || sw.Elapsed > MaxTime) { truncated = true; continue; }
                var h = Hash(f.FullName);
                hashed += f.Length;
                if (h is null) continue;
                (byHash.TryGetValue(h, out var l) ? l : byHash[h] = []).Add(f);
            }
            foreach (var (hash, set) in byHash.Where(kv => kv.Value.Count > 1))
            {
                var keep = set.OrderBy(f => LooksLikeCopy(f.Name) ? 1 : 0).ThenBy(f => f.LastWriteTimeUtc).ThenBy(f => f.FullName.Length).ThenBy(f => f.FullName, StringComparer.Ordinal).First();
                foreach (var f in set.Where(f => f != keep))
                    result.Add(new PcCleanupItem(f.FullName, f.Length, f.LastWriteTimeUtc, CleanupCategories.Duplicates, $"identical copy of {keep.Name}", keep.FullName, hash));
            }
        }
        return result;
    }

    internal static bool LooksLikeCopy(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return System.Text.RegularExpressions.Regex.IsMatch(stem, @"(\s\(\d+\)|\s-\s[Cc]opy(\s\(\d+\))?|[ _]copy\d*|\(copy\))$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    public static string? Hash(string path) => Hash(path, null, CancellationToken.None);

    /// <summary>SHA-256 of a file, reading in chunks so it can be cancelled and bounded: <paramref name="budget"/> is
    /// charged for every byte read and the hash gives up (null) once it is spent or its deadline has passed.</summary>
    public static string? Hash(string path, HashBudget? budget, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (budget is not null && !budget.Spend(n)) return null;
                sha.AppendData(buf, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    public static string Digest(IEnumerable<PcCleanupItem> items)
    {
        var sb = new StringBuilder("pc-cleanup-recycle\n");
        foreach (var i in items.OrderBy(i => i.Path, StringComparer.Ordinal))
            sb.Append(i.Category).Append('|').Append(i.Path).Append('|').Append(i.Length).Append('|').Append(i.LastWriteUtc.Ticks).Append('|').Append(i.KeptCopyPath).Append('|').Append(i.Sha256).Append('\n');
        return "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

/// <summary>Bytes and time a sequence of hashes may use (review U6-8).</summary>
public sealed class HashBudget(long maxBytes, TimeSpan maxTime)
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private long _left = maxBytes;
    public bool Exhausted { get; private set; }
    public bool Spend(long bytes)
    {
        _left -= bytes;
        if (_left < 0 || _sw.Elapsed > maxTime) Exhausted = true;
        return !Exhausted;
    }
}

/// <summary>Short-lived previews (15 minutes, at most 8); nothing kept beyond that, so idle memory stays flat.</summary>
public sealed class PcCleanupStore(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const int MaxEntries = 8;
    private readonly ConcurrentDictionary<string, PcCleanupManifest> _m = new(StringComparer.Ordinal);

    public void Put(PcCleanupManifest m)
    {
        foreach (var kv in _m) if (time.GetUtcNow() - kv.Value.CreatedAt >= Lifetime) _m.TryRemove(kv.Key, out _);
        while (_m.Count >= MaxEntries && _m.Values.OrderBy(x => x.CreatedAt).FirstOrDefault() is { } oldest) _m.TryRemove(oldest.ManifestId, out _);
        _m[m.ManifestId] = m;
    }

    public PcCleanupManifest? Get(string id) => _m.TryGetValue(id, out var m) && time.GetUtcNow() - m.CreatedAt < Lifetime ? m : null;
    public bool Consume(string id) => _m.TryRemove(id, out _);
}
