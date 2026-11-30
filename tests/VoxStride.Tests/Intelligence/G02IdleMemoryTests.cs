using System.Collections.Generic;
using System.Linq;
using VoxStride.Core.Diagnostics;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>G-02: the idle-memory report attributes resident pages correctly (pure logic; the Windows calls run in CI).</summary>
public class G02IdleMemoryTests
{
    private static ulong Page(ulong address, bool shared) => (address & ~0xFFFUL) | (shared ? 0x100UL : 0) | 0x4; // 0x4 = protection bits (ignored)

    private static readonly MemoryRegion[] Regions =
    [
        new(0x10000, 0x20000, MemoryRegionKind.Image, "PresentationFramework.dll"),
        new(0x20000, 0x30000, MemoryRegionKind.Private, "private rw"),
        new(0x40000, 0x50000, MemoryRegionKind.Mapped, "segoeui.ttf"),
    ];

    private static MemoryRegion? Resolve(ulong a) => Regions.Where(r => a >= r.Start && a < r.End).Select(r => (MemoryRegion?)r).FirstOrDefault();

    [Fact]
    public void Pages_are_attributed_to_their_region_with_the_shareable_bit_split()
    {
        var entries = new List<ulong>
        {
            Page(0x11000, true), Page(0x12000, true), Page(0x13000, false), // image: 2 shared, 1 private (copy-on-write)
            Page(0x21000, false), Page(0x22000, false),                    // private
            Page(0x41000, true),                                           // mapped font
            Page(0x90000, false),                                          // nothing known there
        };
        var buckets = WorkingSetAttribution.Attribute(entries, Resolve);
        var image = Assert.Single(buckets, b => b.Name == "PresentationFramework.dll");
        Assert.Equal(2 * 4096L, image.SharedBytes);
        Assert.Equal(4096L, image.PrivateBytes);
        Assert.Equal(MemoryRegionKind.Image, image.Kind);
        Assert.Equal(2 * 4096L, Assert.Single(buckets, b => b.Name == "private rw").PrivateBytes);
        Assert.Equal(4096L, Assert.Single(buckets, b => b.Name == "segoeui.ttf").SharedBytes);
        Assert.Equal(MemoryRegionKind.Unknown, Assert.Single(buckets, b => b.Name == "unresolved").Kind);
        Assert.Equal(7 * 4096L, buckets.Sum(b => b.TotalBytes));
        Assert.Equal("PresentationFramework.dll", buckets[0].Name); // largest first
    }

    [Fact]
    public void Unsorted_entries_resolve_each_region_once_per_run_of_pages()
    {
        var calls = 0;
        MemoryRegion? Counting(ulong a) { calls++; return Resolve(a); }
        var entries = new[] { Page(0x22000, false), Page(0x11000, true), Page(0x21000, false), Page(0x12000, true) };
        var buckets = WorkingSetAttribution.Attribute(entries, Counting);
        Assert.Equal(2, calls); // sorted: two image pages, then two private pages
        Assert.Equal(2, buckets.Count);
    }

    [Fact]
    public void The_report_lists_totals_per_kind_and_the_largest_buckets()
    {
        var buckets = WorkingSetAttribution.Attribute([Page(0x11000, true), Page(0x21000, false), Page(0x22000, false)], Resolve);
        var text = WorkingSetAttribution.Format(buckets, top: 1);
        Assert.Contains("working set 12 KB (private 8 KB, shareable 4 KB)", text);
        Assert.Contains("Private", text);
        Assert.Contains("private rw", text);
        Assert.DoesNotContain("PresentationFramework.dll", text.Split("top 1 of 2:")[1]); // only the top bucket is listed
    }
}
