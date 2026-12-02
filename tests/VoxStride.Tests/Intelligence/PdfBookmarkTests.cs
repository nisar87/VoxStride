using System.Globalization;
using System.Text;
using VoxStride.Core.Documents;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Handoff item 4: bookmarks survive PDF combine and split, pointing at the copied pages; bookmarks that open web
/// pages, other files or scripts are not carried over; a bookmark to a page left out of a split part is dropped.</summary>
public sealed class PdfBookmarkTests
{
    /// <summary>A raw PDF: pages with one line of text each, plus extra objects; object 1 catalog, 2 page tree, 3 font,
    /// pages from 4, contents after them, extras after that (numbered from <see cref="ExtraBase"/>).</summary>
    private static byte[] Raw(string[] pageTexts, string catalogExtra, params string[] extras)
    {
        var n = pageTexts.Length;
        var objs = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalogExtra}>>",
            $"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, n).Select(i => $"{4 + i} 0 R"))}] /Count {n} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (var i = 0; i < n; i++) objs.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {4 + n + i} 0 R >>");
        foreach (var t in pageTexts) { var c = $"BT /F1 12 Tf 72 700 Td ({t}) Tj ET"; objs.Add($"<< /Length {c.Length} >>\nstream\n{c}\nendstream"); }
        objs.AddRange(extras);
        var sb = new StringBuilder("%PDF-1.4\n");
        var offs = new List<int>();
        for (var i = 0; i < objs.Count; i++) { offs.Add(sb.Length); sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
        var x = sb.Length;
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{x}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static int ExtraBase(int pages) => 4 + 2 * pages;

    /// <summary>Two pages; outline: Intro → p1, Chapter → p2 (child Section → p2 at /XYZ 0 500 0).</summary>
    private static byte[] DocA()
    {
        var e = ExtraBase(2);   // 8: outlines, 9 Intro, 10 Chapter, 11 Section
        return Raw(["Alpha one", "Alpha two"], $"/Outlines {e} 0 R",
            $"<< /Type /Outlines /First {e + 1} 0 R /Last {e + 2} 0 R /Count 3 >>",
            $"<< /Title (Intro) /Parent {e} 0 R /Next {e + 2} 0 R /Dest [4 0 R /Fit] >>",
            $"<< /Title (Chapter) /Parent {e} 0 R /Prev {e + 1} 0 R /First {e + 3} 0 R /Last {e + 3} 0 R /Count 1 /Dest [5 0 R /Fit] >>",
            $"<< /Title (Section) /Parent {e + 2} 0 R /Dest [5 0 R /XYZ 0 500 0] >>");
    }

    /// <summary>One page; outline: "B start" by a GoTo action with a named destination (/Dests), "Web" opens a URL.</summary>
    private static byte[] DocB()
    {
        var e = ExtraBase(1);   // 6: outlines, 7 B start, 8 Web, 9 dests
        return Raw(["Beta one"], $"/Outlines {e} 0 R /Dests {e + 3} 0 R",
            $"<< /Type /Outlines /First {e + 1} 0 R /Last {e + 2} 0 R /Count 2 >>",
            $"<< /Title (B start) /Parent {e} 0 R /Next {e + 2} 0 R /A << /S /GoTo /D /start >> >>",
            $"<< /Title (Web) /Parent {e} 0 R /Prev {e + 1} 0 R /A << /S /URI /URI (https://example.org) >> >>",
            "<< /start [4 0 R /FitH 700] >>");
    }

    /// <summary>The bookmarks of a written PDF as "title@page" (page index 1-based, 0 = none), nested with brackets.</summary>
    private static string Outline(byte[] pdf)
    {
        var (x, pages) = PdfTextExtractor.OpenPages(pdf, new ReadBudget(DocumentLimits.Default, default));
        var index = pages.Select((p, i) => (p.Num, i + 1)).ToDictionary(t => t.Num, t => t.Item2);
        string Show(List<PdfTextExtractor.Bookmark> marks) => string.Join(",", marks.Select(m =>
            Encoding.Latin1.GetString(m.Title) + "@" + (m.PageNum is { } n && index.TryGetValue(n, out var i) ? i : 0) + (m.Kids.Count > 0 ? "[" + Show(m.Kids) + "]" : "")));
        return Show(x.ReadBookmarks());
    }

    [Fact]
    public void Combine_keeps_bookmarks_in_order_pointing_at_the_copied_pages_and_drops_web_links()
    {
        var r = PdfCombiner.Combine([DocA(), DocB()], DocumentLimits.Default, default);
        Assert.Equal(3, r.Pages);
        Assert.Equal("Intro@1,Chapter@2[Section@2],B start@3", Outline(r.Bytes));
        Assert.Equal(4, r.Bookmarks);
        Assert.True(r.RemovedActiveItems >= 1);                       // the web-link bookmark
        Assert.DoesNotContain("example.org", Encoding.Latin1.GetString(r.Bytes), StringComparison.Ordinal);
        Assert.Contains("/XYZ 0 500 0", Encoding.Latin1.GetString(r.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Split_keeps_only_bookmarks_for_its_pages()
    {
        var part = PdfCombiner.Extract(DocA(), [2], DocumentLimits.Default, default);
        Assert.Equal("Chapter@1[Section@1]", Outline(part.Bytes));
        var first = PdfCombiner.Extract(DocA(), [1], DocumentLimits.Default, default);
        Assert.Equal("Intro@1", Outline(first.Bytes));               // Chapter and Section point at page 2: dropped
    }

    [Fact]
    public void Names_tree_destinations_resolve_and_a_looping_outline_ends()
    {
        var e = ExtraBase(1);   // 6 outlines, 7 item (Next points back at itself), 8 names root, 9 dests tree
        var pdf = Raw(["Gamma"], $"/Outlines {e} 0 R /Names {e + 2} 0 R",
            $"<< /Type /Outlines /First {e + 1} 0 R /Last {e + 1} 0 R /Count 1 >>",
            $"<< /Title (Loop) /Parent {e} 0 R /Next {e + 1} 0 R /Dest (here) >>",
            $"<< /Dests {e + 3} 0 R >>",
            "<< /Names [(here) [4 0 R /Fit]] >>");
        var r = PdfCombiner.Extract(pdf, [1], DocumentLimits.Default, default);
        Assert.Equal("Loop@1", Outline(r.Bytes));
    }

    [Fact]
    public void A_pdf_without_bookmarks_gets_no_outline()
    {
        var r = PdfCombiner.Combine([Raw(["One"], ""), Raw(["Two"], "")], DocumentLimits.Default, default);
        Assert.Equal(0, r.Bookmarks);
        Assert.DoesNotContain("/Outlines", Encoding.Latin1.GetString(r.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_combine_tool_keeps_and_verifies_bookmarks()
    {
        using var c = new CodeHarness();
        c.PutBytes("a.pdf", DocA());
        c.PutBytes("b.pdf", DocB());
        var r = await c.Call("files_combine_pdfs", new System.Text.Json.Nodes.JsonObject
        {
            ["files"] = new System.Text.Json.Nodes.JsonArray("Desktop/a.pdf", "Desktop/b.pdf"), ["folder"] = "Desktop", ["name"] = "Both",
        });
        Assert.Equal(VoxStride.Contracts.ExecutionStatus.Verified, VoxStride.Contracts.ExecutionStatuses.Classify(r, true));
        Assert.Equal(4, r.ObservedState!["bookmarks"]!.GetValue<int>());
        Assert.Equal("Intro@1,Chapter@2[Section@2],B start@3", Outline(File.ReadAllBytes(Path.Combine(c.Desk, "Both.pdf"))));
    }
}
