using VoxStride.Contracts;
using System.Text;
using System.Text.Json;

namespace VoxStride.Core.Documents;

/// <summary>
/// Reads PDF, Word, Excel, PowerPoint, text, Markdown, CSV and JSON files into referenced blocks, within
/// <see cref="DocumentLimits"/>. The path must already be checked against the user's allowed folders by the caller.
/// </summary>
public static class DocumentReader
{
    public static readonly string[] Word = [".docx", ".docm", ".dotx", ".dotm"];
    public static readonly string[] Excel = [".xlsx", ".xlsm", ".xltx", ".xltm"];
    public static readonly string[] PowerPoint = [".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm"];
    public static readonly string[] Text = [".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json"];

    public static bool IsSupported(string path)
    {
        var e = Path.GetExtension(path).ToLowerInvariant();
        return e == ".pdf" || Word.Contains(e) || Excel.Contains(e) || PowerPoint.Contains(e) || Text.Contains(e);
    }

    public static DocumentExtract Read(string path, DocumentLimits? limits = null, CancellationToken ct = default, string? sheet = null)
    {
        limits ??= DocumentLimits.Default;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".doc" or ".xls" or ".ppt" or ".xlsb" or ".rtf" or ".odt" or ".ods" or ".odp")
            throw new DocumentRejectedException("unsupported", $"I can't read {ext} files yet. Save it as .docx, .xlsx, .pptx or PDF and ask again.");
        if (!IsSupported(path)) throw new DocumentRejectedException("unsupported", $"I can't read {(ext.Length > 0 ? ext : "this kind of")} files.");
        var bytes = ReadBounded(path, Text.Contains(ext) ? Math.Min(limits.MaxFileBytes, 20L * 1024 * 1024) : limits.MaxFileBytes);
        return Read(bytes, ext, limits, ct, sheet);
    }

    public static DocumentExtract Read(byte[] bytes, string ext, DocumentLimits limits, CancellationToken ct, string? sheet = null)
    {
        try { return ReadCore(bytes, ext, limits, ct, sheet); }
        catch (Exception ex) when (ex is not (DocumentRejectedException or OperationCanceledException or OutOfMemoryException))
        {
            // any other parser failure is a damaged or malformed file, reported with the stable code, never an escape
            Log.Warn("documents", $"read failed for a {ext} file: {ex.GetType().Name}");
            throw new DocumentRejectedException("corrupt", "The file is damaged or malformed, so I couldn't read it.");
        }
    }

    private static DocumentExtract ReadCore(byte[] bytes, string ext, DocumentLimits limits, CancellationToken ct, string? sheet)
    {
        var budget = new ReadBudget(limits, ct);
        if (ext == ".pdf")
        {
            var pdf = new DocumentExtract { Format = "pdf" };
            PdfTextExtractor.Extract(bytes, pdf, budget);
            return pdf;
        }
        if (Text.Contains(ext)) return ReadText(bytes, ext, budget);
        var format = Word.Contains(ext) ? "docx" : Excel.Contains(ext) ? "xlsx" : "pptx";
        var x = new DocumentExtract { Format = format };
        using var pkg = SafePackage.Open(bytes, budget);
        pkg.InspectRisks(x, ext);
        switch (format)
        {
            case "docx": OoxmlReaders.ReadDocx(pkg, x, budget); break;
            case "xlsx": OoxmlReaders.ReadXlsx(pkg, x, budget, sheet); break;
            default: OoxmlReaders.ReadPptx(pkg, x, budget); break;
        }
        return x;
    }

    /// <summary>Reads at most <paramref name="max"/> bytes, sharing the file with other programs (never locks it).</summary>
    public static byte[] ReadBounded(string path, long max)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > max) throw new DocumentRejectedException("too_large", $"The file is {fs.Length / 1_048_576.0:0.#} MB, larger than the {max / 1_048_576} MB I read safely.");
            var buf = new byte[fs.Length];
            fs.ReadExactly(buf);
            return buf;
        }
        catch (FileNotFoundException) { throw new DocumentRejectedException("not_found", "I couldn't find that file."); }
        catch (DirectoryNotFoundException) { throw new DocumentRejectedException("not_found", "I couldn't find that file."); }
        catch (UnauthorizedAccessException) { throw new DocumentRejectedException("access_denied", "Windows didn't let me open that file."); }
        catch (EndOfStreamException) { throw new DocumentRejectedException("changed", "The file changed while I was reading it. Try again."); }
        catch (IOException ex) when (ex is not FileNotFoundException) { throw new DocumentRejectedException("in_use", "The file is locked by another program right now."); }
    }

    internal static string DecodeText(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(b); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
    }

    private static DocumentExtract ReadText(byte[] bytes, string ext, ReadBudget budget)
    {
        var text = DecodeText(bytes);
        if (ext == ".json")
        {
            var x = new DocumentExtract { Format = "json" };
            try
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                text = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
            }
            catch (JsonException) { throw new DocumentRejectedException("corrupt", "The JSON file isn't valid JSON (or is nested too deeply)."); }
            Lines(text, x, budget, markdown: false);
            return x;
        }
        if (ext is ".csv" or ".tsv")
        {
            var x = new DocumentExtract { Format = "csv" };
            var rowCounts = new HashSet<int>();
            var table = new List<List<string>>();
            var n = 0;
            foreach (var row in Csv.Rows(text, ext == ".tsv" ? '\t' : Csv.Sniff(text)))
            {
                if ((n & 1023) == 0) budget.Check();
                if (n >= budget.Limits.MaxBlocks)
                {
                    x.Truncated = true; x.Complete = false;
                    x.Warn($"The file has more than {budget.Limits.MaxBlocks:N0} rows; only the first {budget.Limits.MaxBlocks:N0} were read.");
                    break;
                }
                n++;
                rowCounts.Add(row.Count);
                if (row.Any(c => c.Length > 0 && c[0] is '=' or '+' or '@' || c.StartsWith('-') && c.Length > 1 && !double.TryParse(c, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)))
                    x.Flags.Add("formula-like-cells");
                if (table.Count < 10_000) table.Add(row); // structured copy for the first rows only; every row is in the blocks
                x.Add(new DocBlock($"row {n}", "row", string.Join(" | ", row)), budget);
            }
            x.Tables.Add(table);
            if (x.Flags.Contains("formula-like-cells")) x.Warn("Some cells start with = + - or @. Spreadsheet programs could run them as formulas; I treat them as plain text.");
            if (rowCounts.Count > 1) x.Warn("Rows have different numbers of columns; some rows may be malformed.");
            return x;
        }
        var t = new DocumentExtract { Format = ext is ".md" or ".markdown" ? "markdown" : "text" };
        Lines(text, t, budget, t.Format == "markdown");
        return t;
    }

    private static void Lines(string text, DocumentExtract x, ReadBudget budget, bool markdown)
    {
        var n = 0;
        string? section = null;
        for (var start = 0; start <= text.Length;)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var raw = text[start..end];
            start = end + 1;
            n++;
            if ((n & 1023) == 0) budget.Check();
            if (x.Truncated) break;
            var line = raw.TrimEnd(); // also drops the \r of \r\n
            if (line.Length == 0) continue;
            if (markdown && line.StartsWith('#'))
            {
                var level = line.TakeWhile(c => c == '#').Count();
                section = line[level..].Trim();
                x.Add(new DocBlock($"line {n}", "heading", section, Math.Min(level, 9), section), budget);
            }
            else x.Add(new DocBlock($"line {n}", "line", line, 0, section), budget);
        }
    }
}

/// <summary>RFC 4180 CSV parsing (quoted fields, doubled quotes, line breaks inside quotes).</summary>
public static class Csv
{
    public static char Sniff(string text)
    {
        var first = text.Split('\n', 2)[0];
        var counts = new[] { (',', first.Count(c => c == ',')), (';', first.Count(c => c == ';')), ('\t', first.Count(c => c == '\t')) };
        return counts.OrderByDescending(c => c.Item2).First() is var best && best.Item2 > 0 ? best.Item1 : ',';
    }

    public static List<List<string>> Parse(string text, char sep = ',', int maxRows = int.MaxValue) => Rows(text, sep).Take(maxRows).ToList();

    /// <summary>Rows one at a time, so a caller can stop at its row limit without building every row first.</summary>
    public static IEnumerable<List<string>> Rows(string text, char sep = ',')
    {
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; }
                else cell.Append(c);
                continue;
            }
            if (c == '"' && cell.Length == 0) { quoted = true; continue; }
            if (c == sep) { row.Add(cell.ToString()); cell.Clear(); continue; }
            if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (!(row.Count == 1 && row[0].Length == 0)) yield return row;
                row = [];
                continue;
            }
            cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); yield return row; }
    }
}
