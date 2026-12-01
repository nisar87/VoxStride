using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Handoff item 4: files_split_pdf writes page ranges of one PDF into new files, checked by reopening each part;
/// the original is never changed and nothing of a left-out page is carried into a part.</summary>
public sealed class SplitPdfTests : IDisposable
{
    private readonly CodeHarness _c = new();
    public void Dispose() => _c.Dispose();

    private static ExecutionStatus Status(ToolResult r) => ExecutionStatuses.Classify(r, true);

    private static byte[] Pdf(params string[] pages) =>
        DocumentFixtures.Pdf(pages.Select((t, i) => new DocumentFixtures.PdfPage(DocumentFixtures.Text(t), Compress: i % 2 == 1)).ToList());

    private static string Texts(string path) =>
        string.Join("|", DocumentReader.Read(File.ReadAllBytes(path), ".pdf", DocumentLimits.Default, default).Blocks.Where(b => b.Kind == "page-text").Select(b => b.Text.Trim()));

    private static JsonObject Args(string file, string name, params string[] ranges) => new()
    {
        ["file"] = "Desktop/" + file, ["ranges"] = new JsonArray(ranges.Select(r => (JsonNode)r).ToArray()), ["folder"] = "Desktop", ["name"] = name,
    };

    private static string Hash(string p) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)));

    [Fact]
    public async Task Ranges_become_new_files_with_exactly_their_pages_and_the_original_is_unchanged()
    {
        var src = _c.PutBytes("report.pdf", Pdf("One", "Two", "Three", "Four"));
        var before = Hash(src);
        var r = await _c.Call("files_split_pdf", Args("report.pdf", "Report", "1-2", "3-end"));
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.Equal("One|Two", Texts(Path.Combine(_c.Desk, "Report (pages 1-2).pdf")));
        Assert.Equal("Three|Four", Texts(Path.Combine(_c.Desk, "Report (pages 3-4).pdf")));
        Assert.Equal(before, Hash(src));
        Assert.Equal(2, r.ObservedState!["parts"]!.AsArray().Count);
    }

    [Fact]
    public async Task Each_makes_one_file_per_page_and_never_overwrites()
    {
        _c.PutBytes("scan.pdf", Pdf("A", "B", "C"));
        var existing = _c.PutBytes("Scan (page 2).pdf", Encoding.ASCII.GetBytes("keep me"));
        var r = await _c.Call("files_split_pdf", Args("scan.pdf", "Scan", "each"));
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.Equal("A", Texts(Path.Combine(_c.Desk, "Scan (page 1).pdf")));
        Assert.Equal("keep me", File.ReadAllText(existing));
        Assert.Equal("B", Texts(Path.Combine(_c.Desk, "Scan (page 2) (2).pdf")));
        Assert.Equal("C", Texts(Path.Combine(_c.Desk, "Scan (page 3).pdf")));
    }

    [Theory]
    [InlineData("5")]
    [InlineData("3-2")]
    [InlineData("0-1")]
    public async Task Ranges_outside_the_document_are_refused_and_nothing_is_written(string range)
    {
        _c.PutBytes("three.pdf", Pdf("A", "B", "C"));
        var files = Directory.GetFiles(_c.Desk).Length;
        var r = await _c.Call("files_split_pdf", Args("three.pdf", "Part", range));
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.Equal(files, Directory.GetFiles(_c.Desk).Length);
    }

    [Fact]
    public void Range_parsing_is_exact()
    {
        var p = SplitPdfTool.ParseRanges(["1", "2-3", "4 - end"], 6, out _)!;
        Assert.Equal("page 1|pages 2-3|pages 4-6", string.Join("|", p.Select(x => x.Label)));
        Assert.Equal("4,5,6", string.Join(",", p[2].Pages));
        Assert.Null(SplitPdfTool.ParseRanges(["1", "1"], 3, out var e1));
        Assert.Contains("twice", e1, StringComparison.Ordinal);
        Assert.Null(SplitPdfTool.ParseRanges(["each", "1"], 3, out _));
        Assert.Null(SplitPdfTool.ParseRanges(["each"], SplitPdfTool.MaxParts + 1, out _));
        Assert.Equal(3, SplitPdfTool.ParseRanges(["EACH"], 3, out _)!.Count);
    }

    [Fact]
    public void A_left_out_page_is_never_carried_into_a_part_even_when_a_link_points_to_it()
    {
        // page 1 has a link to page 2; page 2's text must not appear anywhere in the part with page 1
        var pdf = LinkedPdf();
        Assert.Equal("Front page|SECRETTWO", string.Join("|", DocumentReader.Read(pdf, ".pdf", DocumentLimits.Default, default).Blocks.Select(b => b.Text.Trim())));
        var part = PdfCombiner.Extract(pdf, [1], DocumentLimits.Default, default);
        Assert.Equal(1, part.Pages);
        var text = Encoding.Latin1.GetString(part.Bytes);
        Assert.DoesNotContain("SECRETTWO", text, StringComparison.Ordinal);
        Assert.Contains("/Dest [null /Fit]", text, StringComparison.Ordinal);
        Assert.Equal("Front page", string.Join("|", DocumentReader.Read(part.Bytes, ".pdf", DocumentLimits.Default, default).Blocks.Select(b => b.Text.Trim())));
    }

    private static byte[] LinkedPdf()
    {
        string Page(int contents, string extra) => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {contents} 0 R {extra}>>";
        var objs = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [4 0 R 5 0 R] /Count 2 >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Page(6, "/Annots [8 0 R] "),
            Page(7, ""),
            Stream("BT /F1 12 Tf 72 700 Td (Front page) Tj ET"),
            Stream("BT /F1 12 Tf 72 700 Td (SECRETTWO) Tj ET"),
            "<< /Type /Annot /Subtype /Link /Rect [72 690 200 710] /Dest [5 0 R /Fit] >>",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objs.Count; i++) { offsets.Add(sb.Length); sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
        var xref = sb.Length;
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
        static string Stream(string s) => $"<< /Length {s.Length} >>\nstream\n{s}\nendstream";
    }
}
