using System.Runtime.InteropServices.WindowsRuntime;
using VoxStride.Contracts;
using VoxStride.Core.Documents;

namespace VoxStride.Windows;

/// <summary>
/// OCR with the text recognizer built into Windows (Windows.Media.Ocr): offline and free. Scanned PDF pages are rendered
/// by Windows' own PDF renderer (Windows.Data.Pdf) and then read. Every Windows Runtime type is touched only inside the
/// methods below, so the Windows SDK projection assembly loads on the first OCR request, never at startup.
/// The recognizer uses the user's Windows display languages that have OCR installed (Urdu is not offered by Windows OCR).
/// </summary>
public sealed class WindowsOcrEngine : IOcrEngine
{
    /// <summary>Longest side of a rendered PDF page, in pixels (about 300 dpi for A4/Letter).</summary>
    private const uint RenderLongSide = 3300;
    /// <summary>Pictures larger than this are refused before decoding (a decompression bomb would exhaust memory).</summary>
    private const ulong MaxPixels = 100_000_000;

    public Task<OcrText> RecognizeImageAsync(byte[] image, CancellationToken ct) => Task.Run(() => ImageCore(image, ct), ct);

    public Task<IReadOnlyList<OcrText>> RecognizePdfPagesAsync(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct) =>
        Task.Run(() => PdfCore(pdf, pages, ct), ct);

    private static async Task<OcrText> ImageCore(byte[] image, CancellationToken ct)
    {
        var engine = CreateEngine();
        using var stream = await ToStream(image, ct).ConfigureAwait(false);
        global::Windows.Graphics.Imaging.SoftwareBitmap bmp;
        try { bmp = await Decode(stream, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not (OperationCanceledException or OcrUnavailableException))
        {
            Log.Warn("ocr", $"picture decode failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return new OcrText(1, "", null, ex is System.IO.InvalidDataException ? ex.Message : "the picture format isn't supported or the file is damaged");
        }
        using (bmp) return new OcrText(1, await Recognize(engine, bmp, ct).ConfigureAwait(false), engine.RecognizerLanguage.LanguageTag);
    }

    private static async Task<IReadOnlyList<OcrText>> PdfCore(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct)
    {
        var engine = CreateEngine();
        var results = new List<OcrText>();
        using var stream = await ToStream(pdf, ct).ConfigureAwait(false);
        global::Windows.Data.Pdf.PdfDocument doc;
        try { doc = await global::Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(stream).AsTask(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("ocr", $"Windows couldn't open the PDF: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return pages.Select(p => new OcrText(p, "", null, "Windows couldn't open this PDF to render its pages")).ToList();
        }
        var started = System.Diagnostics.Stopwatch.StartNew();
        foreach (var n in pages)
        {
            ct.ThrowIfCancellationRequested();
            if (n < 1 || n > doc.PageCount) { results.Add(new OcrText(n, "", null, "the page doesn't exist")); continue; }
            try
            {
                using var page = doc.GetPage((uint)(n - 1));
                var w = Math.Max(1.0, page.Size.Width);
                var h = Math.Max(1.0, page.Size.Height);
                var scale = RenderLongSide / Math.Max(w, h);
                var options = new global::Windows.Data.Pdf.PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(w * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(h * scale)),
                };
                using var png = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(png, options).AsTask(ct).ConfigureAwait(false);
                png.Seek(0);
                using var bmp = await Decode(png, ct).ConfigureAwait(false);
                results.Add(new OcrText(n, await Recognize(engine, bmp, ct).ConfigureAwait(false), engine.RecognizerLanguage.LanguageTag));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn("ocr", $"page {n} failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                results.Add(new OcrText(n, "", null, "the page couldn't be rendered"));
            }
        }
        Log.Info("ocr", $"read {results.Count(r => r.Problem is null)} of {pages.Count} scanned page(s) in {started.ElapsedMilliseconds} ms ({engine.RecognizerLanguage.LanguageTag})");
        return results;
    }

    private static global::Windows.Media.Ocr.OcrEngine CreateEngine()
    {
        var engine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null)
        {
            var en = new global::Windows.Globalization.Language("en-US");
            if (global::Windows.Media.Ocr.OcrEngine.IsLanguageSupported(en)) engine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(en);
        }
        return engine ?? throw new OcrUnavailableException(
            "Windows text recognition (OCR) isn't installed for your languages, so I can't read text in pictures. You can add it in Windows Settings > " +
            "Time & language > Language & region: open your language's options and install 'Optical character recognition' if it is offered.");
    }

    private static async Task<global::Windows.Storage.Streams.InMemoryRandomAccessStream> ToStream(byte[] bytes, CancellationToken ct)
    {
        var s = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        await s.WriteAsync(bytes.AsBuffer()).AsTask(ct).ConfigureAwait(false);
        s.Seek(0);
        return s;
    }

    private static async Task<global::Windows.Graphics.Imaging.SoftwareBitmap> Decode(global::Windows.Storage.Streams.IRandomAccessStream stream, CancellationToken ct)
    {
        var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
        var w = decoder.OrientedPixelWidth;
        var h = decoder.OrientedPixelHeight;
        if (w == 0 || h == 0) throw new System.IO.InvalidDataException("the picture is empty");
        if ((ulong)w * h > MaxPixels) throw new System.IO.InvalidDataException("the picture is too large to read");
        // the recognizer refuses pictures wider or taller than MaxImageDimension, so larger ones are scaled down
        var max = global::Windows.Media.Ocr.OcrEngine.MaxImageDimension;
        var scale = Math.Min(1.0, (double)max / Math.Max(w, h));
        var transform = new global::Windows.Graphics.Imaging.BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Floor(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Floor(decoder.PixelHeight * scale)),
            InterpolationMode = global::Windows.Graphics.Imaging.BitmapInterpolationMode.Fant,
        };
        return await decoder.GetSoftwareBitmapAsync(
            global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, transform,
            global::Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, global::Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage)
            .AsTask(ct).ConfigureAwait(false);
    }

    private static async Task<string> Recognize(global::Windows.Media.Ocr.OcrEngine engine, global::Windows.Graphics.Imaging.SoftwareBitmap bmp, CancellationToken ct)
    {
        var result = await engine.RecognizeAsync(bmp).AsTask(ct).ConfigureAwait(false);
        return string.Join("\n", result.Lines.Select(l => l.Text));
    }
}
