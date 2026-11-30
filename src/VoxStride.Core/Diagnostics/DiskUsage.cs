using System.Diagnostics;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Diagnostics;

public sealed record FolderUsage(string Name, string Path, long Bytes, long Files, bool Incomplete);

public sealed record FolderUsageReport(string Folder, DateTimeOffset MeasuredAt, long TotalBytes, long TotalFiles, long LooseFileBytes, long LooseFiles, IReadOnlyList<FolderUsage> Children, bool Incomplete, int SkippedEntries);

/// <summary>
/// Measures how much space each sub-folder of one allowed folder uses. Bounded (entries and time), read-only, never
/// follows links or junctions, skips hidden and system items like every other file tool, and stays inside the folder.
/// </summary>
public static class FolderSizer
{
    public static FolderUsageReport Measure(string folder, PathPolicy policy, TimeProvider time, CancellationToken ct, int maxEntries = 200_000, TimeSpan? maxTime = null)
    {
        var limit = maxTime ?? TimeSpan.FromSeconds(8);
        var sw = Stopwatch.StartNew();
        var budget = new Budget { Max = maxEntries };
        var children = new List<FolderUsage>();
        long looseBytes = 0, looseFiles = 0;
        var top = new DirectoryInfo(folder);
        foreach (var e in Enumerate(top, budget))
        {
            ct.ThrowIfCancellationRequested();
            if (Skip(e) || policy.Check(e.FullName, out _) != PathDecision.Allowed) { budget.Skipped++; continue; }
            if (e is FileInfo fi) { looseBytes += fi.Length; looseFiles++; continue; }
            long bytes = 0, files = 0; var incomplete = false;
            var stack = new Stack<DirectoryInfo>();
            stack.Push((DirectoryInfo)e);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (budget.Seen >= budget.Max || sw.Elapsed > limit) { incomplete = true; budget.Stopped = true; break; }
                var d = stack.Pop();
                foreach (var x in Enumerate(d, budget))
                {
                    if (Skip(x)) { budget.Skipped++; continue; }
                    if (x is FileInfo f) { bytes += f.Length; files++; }
                    else stack.Push((DirectoryInfo)x);
                }
            }
            children.Add(new FolderUsage(e.Name, e.FullName, bytes, files, incomplete));
        }
        children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return new FolderUsageReport(folder, time.GetUtcNow(), children.Sum(c => c.Bytes) + looseBytes, children.Sum(c => c.Files) + looseFiles, looseBytes, looseFiles, children,
            budget.Stopped || children.Any(c => c.Incomplete), budget.Skipped);
    }

    private sealed class Budget { public int Max; public int Seen; public int Skipped; public bool Stopped; }

    private static IEnumerable<FileSystemInfo> Enumerate(DirectoryInfo d, Budget b)
    {
        IEnumerable<FileSystemInfo> items;
        try { items = d.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList(); }
        catch (Exception) { b.Skipped++; yield break; }
        foreach (var i in items) { b.Seen++; yield return i; }
    }

    internal static bool Skip(FileSystemInfo f) =>
        (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 || f.LinkTarget is not null || f.Name.StartsWith('.');
}
