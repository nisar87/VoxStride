using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using VoxStride.Core.Documents;
using VoxStride.Windows;
using Xunit;

namespace VoxStride.Tests.Windows;

/// <summary>Skipped (with the reason) only when this Windows has no OCR language at all; the CI runner has en-US.</summary>
public sealed class OcrFactAttribute : FactAttribute
{
    public OcrFactAttribute()
    {
        try
        {
            if (global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages() is null &&
                !global::Windows.Media.Ocr.OcrEngine.IsLanguageSupported(new global::Windows.Globalization.Language("en-US")))
                Skip = "Windows OCR has no installed language on this machine";
        }
        catch (Exception ex) { Skip = "Windows OCR isn't available here: " + ex.GetType().Name; }
    }
}

/// <summary>
/// Handoff item 1 on real Windows: the built-in OCR reads a rendered PDF page, a PNG picture and a truly scanned PDF
/// (a page that is only a picture, no text layer) end to end through the document reader. Synthetic content only.
/// </summary>
public sealed class WindowsOcrTests
{
    private const string Words = "INVOICE 4217 TOTAL 950";

    [OcrFact]
    public async Task Pdf_pages_are_rendered_and_read_and_missing_pages_are_reported()
    {
        var results = await new WindowsOcrEngine().RecognizePdfPagesAsync(TextPdf(Words), [1, 5], CancellationToken.None);
        Assert.Equal(2, results.Count);
        Assert.Null(results[0].Problem);
        Assert.Contains("4217", results[0].Text, StringComparison.Ordinal);
        Assert.Contains("INVOICE", results[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("the page doesn't exist", results[1].Problem);
    }

    [OcrFact]
    public async Task Png_picture_is_read()
    {
        var png = await RenderPng(TextPdf(Words));
        var r = await new WindowsOcrEngine().RecognizeImageAsync(png, CancellationToken.None);
        Assert.Null(r.Problem);
        Assert.Contains("4217", r.Text, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(r.Language));
    }

    [OcrFact]
    public async Task Damaged_picture_is_a_problem_not_an_exception()
    {
        var r = await new WindowsOcrEngine().RecognizeImageAsync([0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4], CancellationToken.None);
        Assert.NotNull(r.Problem);
        Assert.Equal("", r.Text);
    }

    [OcrFact]
    public async Task Scanned_pdf_is_read_end_to_end_through_the_document_reader()
    {
        var (gray, w, h) = await RenderGray(TextPdf(Words));
        var scanned = ImagePdf(gray, w, h);
        var x = DocumentReader.Read(scanned, ".pdf", DocumentLimits.Default, CancellationToken.None);
        Assert.Equal("no_text", x.Pages.Single().Status);          // the reader itself finds only a picture
        Assert.True(x.Pages.Single().HasImages);
        await DocumentOcr.ApplyToPdfAsync(x, scanned, new WindowsOcrEngine(), CancellationToken.None);
        Assert.Equal("ocr", x.Pages.Single().Status);
        var block = x.Blocks.Single();
        Assert.Equal("ocr-text", block.Kind);
        Assert.Contains("4217", block.Text, StringComparison.Ordinal);
        Assert.Contains("ocr", x.Flags);
        Assert.Contains(DocumentOcr.Warning, x.Warnings);
    }

    /// <summary>A one-page PDF with large Helvetica text (a text layer the Windows renderer draws).</summary>
    private static byte[] TextPdf(string text)
    {
        var content = $"BT /F1 40 Tf 60 700 Td ({text}) Tj ET";
        return BuildPdf([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ], Encoding.ASCII.GetBytes(content), null);
    }

    /// <summary>A one-page PDF whose page is only a grayscale picture: what a scanner produces.</summary>
    private static byte[] ImagePdf(byte[] gray, uint w, uint h)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(gray);
        var content = Encoding.ASCII.GetBytes("q 612 0 0 792 0 0 cm /Im1 Do Q");
        return BuildPdf([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im1 4 0 R >> >> /Contents 5 0 R >>",
            $"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /Length {ms.Length} >>",
        ], content, ms.ToArray());
    }

    /// <summary>Objects 1-4 from <paramref name="dicts"/> (object 4 becomes a stream when <paramref name="stream4"/> is set),
    /// object 5 the page content stream, with a correct xref table.</summary>
    private static byte[] BuildPdf(string[] dicts, byte[] content, byte[]? stream4)
    {
        using var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        var offsets = new List<long>();
        W("%PDF-1.4\n");
        for (var i = 0; i < dicts.Length; i++)
        {
            offsets.Add(ms.Position);
            W($"{i + 1} 0 obj\n{dicts[i]}\n");
            if (i == 3 && stream4 is not null) { W("stream\n"); ms.Write(stream4); W("\nendstream\n"); }
            W("endobj\n");
        }
        offsets.Add(ms.Position);
        W($"5 0 obj\n<< /Length {content.Length} >>\nstream\n");
        ms.Write(content);
        W("\nendstream\nendobj\n");
        var xref = ms.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W(o.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    private static async Task<global::Windows.Storage.Streams.InMemoryRandomAccessStream> RenderPage(byte[] pdf, uint width)
    {
        var input = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        await input.WriteAsync(pdf.AsBuffer());
        input.Seek(0);
        var doc = await global::Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(input);
        using var page = doc.GetPage(0);
        var output = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(output, new global::Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = width });
        output.Seek(0);
        return output;
    }

    private static async Task<byte[]> RenderPng(byte[] pdf)
    {
        using var png = await RenderPage(pdf, 1700);
        var bytes = new byte[png.Size];
        using var reader = new global::Windows.Storage.Streams.DataReader(png.GetInputStreamAt(0));
        await reader.LoadAsync((uint)png.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static async Task<(byte[] Gray, uint W, uint H)> RenderGray(byte[] pdf)
    {
        using var png = await RenderPage(pdf, 1700);
        var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(png);
        var pixels = await decoder.GetPixelDataAsync(
            global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
            new global::Windows.Graphics.Imaging.BitmapTransform(), global::Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
            global::Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        var bgra = pixels.DetachPixelData();
        var gray = new byte[bgra.Length / 4];
        for (var i = 0; i < gray.Length; i++)
        {
            // transparent pixels are paper (white); others by luminance
            var a = bgra[i * 4 + 3];
            var y = (bgra[i * 4 + 2] * 299 + bgra[i * 4 + 1] * 587 + bgra[i * 4] * 114) / 1000;
            gray[i] = (byte)((y * a + 255 * (255 - a)) / 255);
        }
        return (gray, decoder.PixelWidth, decoder.PixelHeight);
    }
}
