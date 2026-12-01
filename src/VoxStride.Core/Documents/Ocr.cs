namespace VoxStride.Core.Documents;

/// <summary>
/// Reads text out of pictures: photos, screenshots and the pages of scanned PDFs. The Windows implementation uses the
/// OCR built into Windows (offline, free). Text from OCR is untrusted file content like any other document text, and it
/// may contain recognition errors, so readers always say where it came from.
/// </summary>
public interface IOcrEngine
{
    /// <summary>Text in one picture (PNG, JPEG, BMP, GIF or TIFF bytes). Page is always 1.</summary>
    Task<OcrText> RecognizeImageAsync(byte[] image, CancellationToken ct);

    /// <summary>Renders the given 1-based pages of a PDF and reads their text, one result per requested page, in order.</summary>
    Task<IReadOnlyList<OcrText>> RecognizePdfPagesAsync(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct);
}

/// <summary>What OCR found on one page or picture. <see cref="Problem"/> is set when the page couldn't be read.</summary>
public sealed record OcrText(int Page, string Text, string? Language = null, string? Problem = null);

/// <summary>OCR can't run on this PC (for example no OCR language is installed). The message says what the user can do.</summary>
public sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>Applies an <see cref="IOcrEngine"/> to scanned PDF pages and pictures, inside fixed bounds.</summary>
public static class DocumentOcr
{
    public static readonly string[] Images = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];
    /// <summary>Most scanned pages read by OCR in one request; the rest are reported as not read.</summary>
    public const int MaxPdfPages = 20;
    public const long MaxImageBytes = 50L * 1024 * 1024;
    public static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(90);
    public const string Warning = "Some text came from OCR (reading a picture of the page), so it may contain errors.";
    public const string PageReason = "text from OCR, may contain errors";

    public static bool IsImage(string path) => Images.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Pages that have no text layer but do have pictures: the ones worth reading with OCR.</summary>
    public static List<int> ScannedPages(DocumentExtract x) =>
        x.Pages.Where(p => p.Status == "no_text" && p.HasImages).Select(p => p.Page).ToList();

    /// <summary>
    /// Reads the scanned pages of a PDF with OCR and puts their text in page order, marked as OCR text. Pages OCR can't
    /// read keep their no_text status with the reason. Throws <see cref="OcrUnavailableException"/> when OCR can't run.
    /// </summary>
    public static async Task ApplyToPdfAsync(DocumentExtract x, byte[] pdf, IOcrEngine ocr, CancellationToken ct)
    {
        var scanned = ScannedPages(x);
        if (scanned.Count == 0) return;
        var todo = scanned.Take(MaxPdfPages).ToList();
        IReadOnlyList<OcrText> results;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeBudget);
            try { results = await ocr.RecognizePdfPagesAsync(pdf, todo, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                x.Warn($"Reading the scanned pages took longer than {TimeBudget.TotalSeconds:0} seconds, so I stopped.");
                return;
            }
        }
        var budget = new ReadBudget(DocumentLimits.Default, ct);
        var read = new List<int>();
        foreach (var r in results)
        {
            var i = x.Pages.FindIndex(p => p.Page == r.Page);
            if (i < 0 || !todo.Contains(r.Page)) continue; // only the pages that were asked for
            var text = Clean(r.Text);
            if (r.Problem is not null) { x.Pages[i] = x.Pages[i] with { Reason = "OCR couldn't read this page: " + r.Problem }; continue; }
            if (text.Length == 0) { x.Pages[i] = x.Pages[i] with { Reason = "OCR found no text on this scanned page" }; continue; }
            x.Pages[i] = new PageStatus(r.Page, "ocr", PageReason, HasImages: true);
            x.Insert(new DocBlock($"page {r.Page}", "ocr-text", text), budget);
            read.Add(r.Page);
        }
        x.Warnings.RemoveAll(w => w.StartsWith("No readable text on page(s)", StringComparison.Ordinal));
        var left = x.Pages.Where(p => p.Status == "no_text").Select(p => p.Page).ToList();
        if (left.Count > 0) x.Warn($"No readable text on page(s) {string.Join(", ", left.Take(12))}{(left.Count > 12 ? $" and {left.Count - 12} more" : "")}.");
        if (scanned.Count > todo.Count) x.Warn($"Only the first {MaxPdfPages} scanned pages were read with OCR.");
        if (read.Count == 0) return;
        x.Flags.Add("ocr");
        x.Warn(Warning);
        x.Complete = !x.Truncated && x.Pages.All(p => p.Status is "complete" or "ocr" || (p.Status == "no_text" && !p.HasImages && p.Reason == "no text on this page"));
    }

    /// <summary>Reads the text in one picture. The result has one page with status ocr (text found) or no_text.</summary>
    public static async Task<DocumentExtract> ReadImageAsync(byte[] image, IOcrEngine ocr, CancellationToken ct)
    {
        if (image.LongLength > MaxImageBytes) throw new DocumentRejectedException("too_large", "This picture is too large to read.");
        OcrText r;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeBudget);
            try { r = await ocr.RecognizeImageAsync(image, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new DocumentRejectedException("too_slow", $"Reading this picture took longer than {TimeBudget.TotalSeconds:0} seconds, so I stopped."); }
        }
        if (r.Problem is not null) throw new DocumentRejectedException("corrupt", "I couldn't read this picture: " + r.Problem);
        var x = new DocumentExtract { Format = "image" };
        var text = Clean(r.Text);
        if (text.Length == 0)
        {
            x.Pages.Add(new PageStatus(1, "no_text", "OCR found no text in this picture", HasImages: true));
            x.Warn("I found no text in this picture.");
            return x;
        }
        x.Pages.Add(new PageStatus(1, "ocr", PageReason, HasImages: true));
        x.Add(new DocBlock("picture", "ocr-text", text), new ReadBudget(DocumentLimits.Default, ct));
        x.Flags.Add("ocr");
        x.Warn("This text came from OCR (reading the picture), so it may contain errors.");
        return x;
    }

    /// <summary>Trims each line, drops empty runs and control characters (OCR output is untrusted).</summary>
    internal static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var lines = s.Replace("\r\n", "\n").Split('\n')
            .Select(l => new string(l.Where(c => !char.IsControl(c) || c == '\t').ToArray()).Trim());
        var sb = new System.Text.StringBuilder();
        var blank = false;
        foreach (var l in lines)
        {
            if (l.Length == 0) { blank = sb.Length > 0; continue; }
            if (sb.Length > 0) sb.Append(blank ? "\n\n" : "\n");
            sb.Append(l);
            blank = false;
        }
        return sb.ToString();
    }
}
