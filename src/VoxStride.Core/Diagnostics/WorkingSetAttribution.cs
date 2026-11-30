using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace VoxStride.Core.Diagnostics;

/// <summary>What kind of memory a working-set page belongs to.</summary>
public enum MemoryRegionKind
{
    /// <summary>A loaded executable image (an .exe/.dll, managed or native).</summary>
    Image,
    /// <summary>A mapped data file or section (fonts, locale tables, shared GPU/composition sections).</summary>
    Mapped,
    /// <summary>Process-private memory: native heaps, the managed (GC) heap, thread stacks, JIT code.</summary>
    Private,
    /// <summary>The page could not be resolved.</summary>
    Unknown,
}

/// <summary>An address range with its kind and a display name (module or file name, or a private-memory label).</summary>
public readonly record struct MemoryRegion(ulong Start, ulong End, MemoryRegionKind Kind, string Name);

/// <summary>Resident bytes attributed to one module, file or memory class.</summary>
public sealed record WorkingSetBucket(string Name, MemoryRegionKind Kind, long PrivateBytes, long SharedBytes)
{
    public long TotalBytes => PrivateBytes + SharedBytes;
}

/// <summary>
/// G-02 diagnostics: attributes every resident page of the process (from Windows' QueryWorkingSet) to the module, mapped
/// file or private-memory class it belongs to, so the idle-memory gate can show WHAT is resident instead of one number.
/// Pure logic (the Windows calls live in the desktop app's MemoryReport); read-only, no effect on the process.
/// </summary>
public static class WorkingSetAttribution
{
    public const int PageSize = 4096;

    /// <summary>
    /// Groups working-set entries (PSAPI_WORKING_SET_BLOCK values: page address in the high bits, flags in the low 12,
    /// bit 8 = shareable) by the region <paramref name="resolve"/> returns for each page address.
    /// </summary>
    public static IReadOnlyList<WorkingSetBucket> Attribute(IEnumerable<ulong> entries, Func<ulong, MemoryRegion?> resolve)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(resolve);
        var pages = entries.Select(e => (Address: e & ~0xFFFUL, Shared: ((e >> 8) & 1) == 1)).OrderBy(p => p.Address).ToList();
        var totals = new Dictionary<(string, MemoryRegionKind), (long Priv, long Shared)>();
        MemoryRegion? current = null;
        foreach (var (address, shared) in pages)
        {
            if (current is not { } c || address < c.Start || address >= c.End) current = resolve(address);
            var key = current is { } r ? (r.Name, r.Kind) : ("unresolved", MemoryRegionKind.Unknown);
            totals.TryGetValue(key, out var t);
            totals[key] = shared ? (t.Priv, t.Shared + PageSize) : (t.Priv + PageSize, t.Shared);
        }
        return totals.Select(kv => new WorkingSetBucket(kv.Key.Item1, kv.Key.Item2, kv.Value.Priv, kv.Value.Shared))
            .OrderByDescending(b => b.TotalBytes).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Per-kind totals followed by the largest buckets (one line each, sizes in KB).</summary>
    public static string Format(IReadOnlyList<WorkingSetBucket> buckets, int top)
    {
        ArgumentNullException.ThrowIfNull(buckets);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        long all = buckets.Sum(b => b.TotalBytes), priv = buckets.Sum(b => b.PrivateBytes);
        sb.Append(inv, $"working set {Kb(all)} KB (private {Kb(priv)} KB, shareable {Kb(all - priv)} KB)").AppendLine();
        foreach (var g in buckets.GroupBy(b => b.Kind).OrderByDescending(g => g.Sum(b => b.TotalBytes)))
            sb.Append(inv, $"  {g.Key,-8} {Kb(g.Sum(b => b.TotalBytes)),8} KB  private {Kb(g.Sum(b => b.PrivateBytes)),8} KB  shareable {Kb(g.Sum(b => b.SharedBytes)),8} KB  ({g.Count()} items)").AppendLine();
        sb.Append(inv, $"top {Math.Min(top, buckets.Count)} of {buckets.Count}:").AppendLine();
        foreach (var b in buckets.Take(top))
            sb.Append(inv, $"  {Kb(b.TotalBytes),8} KB  private {Kb(b.PrivateBytes),7}  shareable {Kb(b.SharedBytes),7}  {b.Kind,-7} {b.Name}").AppendLine();
        return sb.ToString();
    }

    private static long Kb(long bytes) => bytes / 1024;
}
