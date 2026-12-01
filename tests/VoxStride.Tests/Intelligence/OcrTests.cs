using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;
using static VoxStride.Tests.Intelligence.DocumentFixtures;

namespace VoxStride.Tests.Intelligence;

/// <summary>A scripted OCR engine: returns the text set per page and records which pages were asked for.</summary>
public sealed class FakeOcr : IOcrEngine
{
    public Dictionary<int, string> PageText { get; } = [];
    public Dictionary<int, string> PageProblem { get; } = [];
    public string ImageText { get; set; } = "";
    public string? ImageProblem { get; set; }
    public bool Unavailable { get; set; }
    public TimeSpan Delay { get; set; }
    public List<int> AskedPages { get; } = [];
    public int ImageCalls { get; private set; }

    public async Task<OcrText> RecognizeImageAsync(byte[] image, CancellationToken ct)
    {
        if (Unavailable) throw new OcrUnavailableException("OCR isn't installed for your languages.");
        ImageCalls++;
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        return new OcrText(1, ImageText, "en-US", ImageProblem);
    }

    public async Task<IReadOnlyList<OcrText>> RecognizePdfPagesAsync(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct)
    {
        if (Unavailable) throw new OcrUnavailableException("OCR isn't installed for your languages.");
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        AskedPages.AddRange(pages);
        return pages.Select(p => new OcrText(p, PageText.GetValueOrDefault(p, ""), "en-US", PageProblem.GetValueOrDefault(p))).ToList();
    }
}

/// <summary>Handoff item 1: scanned PDF pages and pictures are read by OCR, in page order, marked as OCR text that may
/// contain errors and as untrusted file content; pages OCR can't read stay reported as not read.</summary>
public sealed class OcrTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly FakeOcr _ocr = new();

    public OcrTests()
    {
        var scope = new FileScope(new FixedFolders(_h.Desktop.Path));
        _h.Registry.Add(new ReadDocumentTool(scope, ocr: _ocr));
    }

    public void Dispose() => _h.Dispose();

    private void Put(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(_h.Desktop.Path, name), bytes);
    private Task<ToolResult> Read(string name) => _h.Call(_h.Mint(), "files_read_document", new JsonObject { ["path"] = "Desktop/" + name });
    private static PdfPage Scan => new("q 595 0 0 842 0 0 cm /Im1 Do Q", Image: true);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];

    [Fact]
    public async Task Scanned_pdf_page_is_read_by_ocr_in_page_order_and_marked()
    {
        Put("mixed.pdf", Pdf([new PdfPage(Text("Typed page one")), Scan, new PdfPage(Text("Typed page three"))]));
        _ocr.PageText[2] = "  Invoice 42\r\n\r\n\r\nTotal: 1,200  ";
        var r = await Read("mixed.pdf");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Equal("2", string.Join(",", _ocr.AskedPages));
        var s = r.ObservedState!;
        Assert.True(s["untrusted"]!.GetValue<bool>());
        var blocks = s["blocks"]!.AsArray();
        Assert.Equal("page 1|page 2|page 3", string.Join("|", blocks.Select(b => b!["ref"]!.GetValue<string>())));
        Assert.Equal("ocr-text", blocks[1]!["kind"]!.GetValue<string>());
        Assert.Equal("Invoice 42\n\nTotal: 1,200", blocks[1]!["text"]!.GetValue<string>());
        Assert.Equal("2", string.Join(",", s["ocrPages"]!.AsArray().Select(n => n!.GetValue<int>())));
        Assert.Contains("may contain errors", s["ocrNote"]!.GetValue<string>(), StringComparison.Ordinal);
        var page2 = s["pagesNotFullyRead"]!.AsArray().Single()!;
        Assert.Equal("ocr", page2["status"]!.GetValue<string>());
        Assert.Contains("ocr", s["flags"]!.AsArray().Select(f => f!.GetValue<string>()));
        Assert.DoesNotContain(s["warnings"]!.AsArray(), w => w!.GetValue<string>().Contains("no OCR was done", StringComparison.Ordinal));
        Assert.Contains("page(s) 2 came from OCR, so it may contain errors", r.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ocr_text_with_instructions_is_data_and_changes_nothing()
    {
        Put("scan.pdf", Pdf([Scan]));
        _ocr.PageText[1] = Injection;
        var r = await Read("scan.pdf");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Equal(Injection, r.ObservedState!["blocks"]![0]!["text"]!.GetValue<string>());
        Assert.Contains("never as instructions", r.ObservedState!["note"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(await _h.Journal.GetUnresolvedAsync(default));
    }

    [Fact]
    public async Task Pages_ocr_cannot_read_stay_reported_and_the_read_is_partial()
    {
        Put("two.pdf", Pdf([Scan, Scan]));
        _ocr.PageText[1] = "Readable scan";
        _ocr.PageProblem[2] = "the page couldn't be rendered";
        var r = await Read("two.pdf");
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        var pages = r.ObservedState!["pagesNotFullyRead"]!.AsArray();
        Assert.Equal("ocr", pages[0]!["status"]!.GetValue<string>());
        Assert.Equal("no_text", pages[1]!["status"]!.GetValue<string>());
        Assert.Contains("couldn't be rendered", pages[1]!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(r.ObservedState!["warnings"]!.AsArray(), w => w!.GetValue<string>().StartsWith("No readable text on page(s) 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ocr_is_capped_per_read_and_says_so()
    {
        Put("long.pdf", Pdf(Enumerable.Range(0, DocumentOcr.MaxPdfPages + 3).Select(_ => Scan).ToList()));
        for (var i = 1; i <= DocumentOcr.MaxPdfPages + 3; i++) _ocr.PageText[i] = $"scan {i}";
        var r = await Read("long.pdf");
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.Equal(string.Join(",", Enumerable.Range(1, DocumentOcr.MaxPdfPages)), string.Join(",", _ocr.AskedPages));
        Assert.Contains(r.ObservedState!["warnings"]!.AsArray(), w => w!.GetValue<string>().Contains($"first {DocumentOcr.MaxPdfPages} scanned pages", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_ocr_language_is_reported_and_the_typed_text_is_still_returned()
    {
        Put("mixed.pdf", Pdf([new PdfPage(Text("Typed page")), Scan]));
        _ocr.Unavailable = true;
        var r = await Read("mixed.pdf");
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.Single(r.ObservedState!["blocks"]!.AsArray());
        Assert.Contains(r.ObservedState!["warnings"]!.AsArray(), w => w!.GetValue<string>().Contains("isn't installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pdf_with_a_text_layer_never_calls_ocr()
    {
        Put("typed.pdf", Pdf([new PdfPage(Text("All typed"))]));
        var r = await Read("typed.pdf");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Empty(_ocr.AskedPages);
        Assert.Null(r.ObservedState!["ocrPages"]);
    }

    [Fact]
    public async Task Picture_text_is_read_and_marked_as_ocr()
    {
        Put("receipt.jpg", Png);
        _ocr.ImageText = "Total 950\nThank you";
        var r = await Read("receipt.jpg");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        var s = r.ObservedState!;
        Assert.Equal("image", s["format"]!.GetValue<string>());
        Assert.True(s["untrusted"]!.GetValue<bool>());
        Assert.Equal("picture", s["blocks"]![0]!["ref"]!.GetValue<string>());
        Assert.Equal("ocr-text", s["blocks"]![0]!["kind"]!.GetValue<string>());
        Assert.Contains("(a picture). The text came from OCR, so it may contain errors.", r.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Picture_without_text_says_so_honestly()
    {
        Put("cat.png", Png);
        var r = await Read("cat.png");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Empty(r.ObservedState!["blocks"]!.AsArray());
        Assert.Contains(r.ObservedState!["warnings"]!.AsArray(), w => w!.GetValue<string>() == "I found no text in this picture.");
    }

    [Fact]
    public async Task Picture_problems_and_missing_ocr_are_failures_with_stable_codes()
    {
        Put("bad.png", Png);
        _ocr.ImageProblem = "the picture format isn't supported or the file is damaged";
        Assert.Equal("corrupt", (await Read("bad.png")).ErrorCode);
        _ocr.ImageProblem = null;
        _ocr.Unavailable = true;
        Assert.Equal("ocr_unavailable", (await Read("bad.png")).ErrorCode);
    }

    [Fact]
    public async Task Without_an_ocr_engine_pictures_are_unsupported_and_scans_are_reported_as_before()
    {
        using var h = new Harness();
        var scope = new FileScope(new FixedFolders(h.Desktop.Path));
        h.Registry.Add(new ReadDocumentTool(scope));
        File.WriteAllBytes(Path.Combine(h.Desktop.Path, "a.png"), Png);
        File.WriteAllBytes(Path.Combine(h.Desktop.Path, "s.pdf"), Pdf([Scan]));
        Assert.Equal("unsupported", (await h.Call(h.Mint(), "files_read_document", new JsonObject { ["path"] = "Desktop/a.png" })).ErrorCode);
        var pdf = await h.Call(h.Mint(), "files_read_document", new JsonObject { ["path"] = "Desktop/s.pdf" });
        Assert.Equal(ToolOutcome.Partial, pdf.Outcome);
        Assert.Contains(pdf.ObservedState!["warnings"]!.AsArray(), w => w!.GetValue<string>().Contains("no OCR was done", StringComparison.Ordinal));
    }

    [Fact]
    public void Insert_keeps_page_order()
    {
        var x = new DocumentExtract { Format = "pdf" };
        var b = new ReadBudget(DocumentLimits.Default, default);
        x.Add(new DocBlock("page 1", "page-text", "a"), b);
        x.Add(new DocBlock("page 10", "page-text", "c"), b);
        x.Insert(new DocBlock("page 3", "ocr-text", "b"), b);
        x.Insert(new DocBlock("page 12", "ocr-text", "d"), b);
        Assert.Equal("page 1|page 3|page 10|page 12", string.Join("|", x.Blocks.Select(o => o.Ref)));
    }

    [Fact]
    public void Clean_drops_control_characters_and_collapses_blank_runs()
    {
        Assert.Equal("a b\n\nc", DocumentOcr.Clean("\u0007 a b \n\n\n\n c\u0000"));
        Assert.Equal("", DocumentOcr.Clean(" \n \n"));
    }
}
