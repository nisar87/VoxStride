using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Documents;

/// <summary>The text has letters the PDF writer can't show (it has no embedded font for them).</summary>
public sealed class PdfTextUnsupportedException(string message) : Exception(message);

/// <summary>
/// Dependency-free PDF writer (owner correction phase 2026-12-02, P2: "create a PDF" used to produce a Word file because
/// VoxStride had no PDF output). It takes the same structured text as <see cref="DocxWriter"/>: "# ", "## ", "### "
/// headings, "- " bullets, "| a | b |" tables (a "|---|" line ends the header row), plain paragraphs, **bold** markers
/// (removed). Pages are A4 with the PDF standard fonts Helvetica and Helvetica-Bold (WinAnsi encoding), so the file
/// opens in every PDF reader without embedded fonts. Limit, stated honestly: only Latin-script text (English, Roman Urdu,
/// most European languages); Urdu/Arabic script, Chinese and emoji need an embedded font and are refused with a clear
/// message instead of being dropped or replaced.
/// </summary>
public static partial class PdfWriter
{
    private const double PageW = 595.28, PageH = 841.89, Margin = 56;

    /// <summary>Characters the writer can't encode (first few, for the error message); empty when all are fine.</summary>
    public static string Unsupported(string text)
    {
        var bad = new List<string>();
        foreach (var r in text.EnumerateRunes())
        {
            if (r.Value is '\n' or '\r' or '\t' || Encode(r.Value) is not null) continue;
            var s = r.ToString();
            if (!bad.Contains(s)) bad.Add(s);
            if (bad.Count >= 5) break;
        }
        return string.Join(" ", bad);
    }

    public static (byte[] Bytes, List<ExpectedBlock> Expected) Build(string text, string? title = null)
    {
        var all = (title ?? "") + "\n" + text;
        if (Unsupported(all) is { Length: > 0 } bad)
            throw new PdfTextUnsupportedException($"PDF files from VoxStride can only hold Latin-script text (English, Roman Urdu and most European languages). These characters need a font the PDF writer doesn't have: {bad}. Use a Word document (docx) for this text, or remove those characters.");
        var blocks = Parse(text, title);
        if (blocks.Count == 0) throw new ArgumentException("There is no text for the document.");

        var pages = new List<StringBuilder>();
        var page = NewPage(pages);
        var y = PageH - Margin;
        void Need(double h) { if (y - h < Margin) { page = NewPage(pages); y = PageH - Margin; } }

        foreach (var b in blocks)
        {
            switch (b.Kind)
            {
                case "table-row-group":
                    {
                        var rows = b.Rows!;
                        var cols = rows.Max(r => r.Count);
                        var colW = (PageW - 2 * Margin) / cols;
                        const double size = 9.5, pad = 3, lead = size * 1.25;
                        y -= 4;
                        for (var ri = 0; ri < rows.Count; ri++)
                        {
                            var bold = ri < b.HeaderRows;
                            var cellLines = rows[ri].Select(c => Wrap(c, bold, size, colW - 2 * pad)).ToList();
                            var h = cellLines.Max(l => Math.Max(1, l.Count)) * lead + 2 * pad;
                            Need(h);
                            if (bold) page.Append(Inv($"0.91 0.94 0.98 rg {Margin:0.##} {y - h:0.##} {PageW - 2 * Margin:0.##} {h:0.##} re f 0 g\n"));
                            for (var c = 0; c < cols; c++)
                            {
                                var x = Margin + c * colW;
                                page.Append(Inv($"0.56 0.67 0.86 RG 0.5 w {x:0.##} {y - h:0.##} {colW:0.##} {h:0.##} re S 0 G\n"));
                                var lines = c < cellLines.Count ? cellLines[c] : [];
                                for (var li = 0; li < lines.Count; li++) Text(page, lines[li], bold, size, x + pad, y - pad - size - li * lead);
                            }
                            y -= h;
                        }
                        y -= 8;
                        break;
                    }
                default:
                    {
                        var (size, bold, indent, before, after) = b.Kind switch
                        {
                            "title" => (20.0, true, 0.0, 0.0, 10.0),
                            "heading" when b.Level == 1 => (16.0, true, 0.0, 10.0, 6.0),
                            "heading" when b.Level == 2 => (13.0, true, 0.0, 8.0, 4.0),
                            "heading" => (11.5, true, 0.0, 6.0, 3.0),
                            "list-item" => (11.0, false, 18.0, 0.0, 3.0),
                            _ => (11.0, false, 0.0, 0.0, 7.0),
                        };
                        var lead = size * 1.3;
                        var lines = Wrap(b.Text, bold, size, PageW - 2 * Margin - indent);
                        y -= before;
                        Need(b.Kind is "heading" or "title" ? lead * (lines.Count + 2) : lead); // a heading stays with what follows
                        for (var i = 0; i < lines.Count; i++)
                        {
                            Need(lead);
                            if (i == 0 && b.Kind == "list-item") Text(page, "•", false, size, Margin + 6, y - size);
                            Text(page, lines[i], bold, size, Margin + indent, y - size);
                            y -= lead;
                        }
                        y -= after;
                        break;
                    }
            }
        }
        return (Assemble(pages, title), Expected(blocks));
    }

    /// <summary>
    /// Verification by reading the written file back with VoxStride's own PDF reader: every expected text appears, in
    /// order (white space ignored, because lines wrap), and every page has text.
    /// </summary>
    public static List<string> Check(DocumentExtract read, List<ExpectedBlock> expected)
    {
        var problems = new List<string>();
        if (read.Format != "pdf") { problems.Add("the file isn't read as a PDF"); return problems; }
        var all = Squash(string.Concat(read.Blocks.Where(b => b.Kind == "page-text").Select(b => b.Text)));
        var at = 0;
        foreach (var e in expected)
            foreach (var part in e.Kind == "table-row" ? e.Text.Split(" | ") : [e.Text])
            {
                var want = Squash(part);
                if (want.Length == 0) continue;
                var i = all.IndexOf(want, at, StringComparison.Ordinal);
                if (i < 0) { problems.Add($"'{(part.Length > 40 ? part[..40] + "…" : part)}' is not in the PDF text"); return problems; }
                at = i + want.Length;
            }
        if (!read.Complete) problems.Add("the reader reported missing parts");
        return problems;
    }

    private static string Squash(string s) => WhiteSpace().Replace(s.Normalize(NormalizationForm.FormC), "");

    // ---------------- structure ----------------

    private sealed record Block(string Kind, string Text, int Level = 0, List<List<string>>? Rows = null, int HeaderRows = 0);

    private static List<Block> Parse(string text, string? title)
    {
        var list = new List<Block>();
        if (!string.IsNullOrWhiteSpace(title)) list.Add(new Block("title", DocxWriter.Plain(title.Trim()), 1));
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.Trim().Length == 0) continue;
            if (line.TrimStart().StartsWith('|'))
            {
                var rows = new List<List<string>>();
                var header = 0;
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++)
                {
                    var cells = lines[i].Trim().Trim('|').Split('|').Select(c => DocxWriter.Plain(c.Trim())).ToList();
                    if (cells.All(c => SeparatorCell().IsMatch(c))) { header = rows.Count; continue; }
                    rows.Add(cells);
                }
                i--;
                if (rows.Count == 0) continue;
                var cols = rows.Max(r => r.Count);
                foreach (var r in rows) while (r.Count < cols) r.Add("");
                list.Add(new Block("table-row-group", "", 0, rows, header));
                continue;
            }
            if (HeadingLine().Match(line) is { Success: true } h) list.Add(new Block("heading", DocxWriter.Plain(h.Groups[2].Value.Trim()), Math.Min(3, h.Groups[1].Value.Length)));
            else if (BulletLine().Match(line) is { Success: true } b) list.Add(new Block("list-item", DocxWriter.Plain(b.Groups[1].Value.Trim())));
            else list.Add(new Block("paragraph", DocxWriter.Plain(line.Trim())));
        }
        return list;
    }

    private static List<ExpectedBlock> Expected(List<Block> blocks)
    {
        var e = new List<ExpectedBlock>();
        foreach (var b in blocks)
            if (b.Kind == "table-row-group") e.AddRange(b.Rows!.Select(r => new ExpectedBlock("table-row", string.Join(" | ", r))));
            else e.Add(new ExpectedBlock(b.Kind == "title" ? "heading" : b.Kind, b.Text, b.Level));
        return e;
    }

    // ---------------- layout ----------------

    private static List<string> Wrap(string text, bool bold, double size, double width)
    {
        var lines = new List<string>();
        var cur = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var w = word;
            while (Width(w, bold, size) > width && w.Length > 1)      // a word longer than the line: hard break
            {
                if (cur.Length > 0) { lines.Add(cur.ToString()); cur.Clear(); }
                var n = w.Length - 1;
                while (n > 1 && Width(w[..n], bold, size) > width) n--;
                lines.Add(w[..n]);
                w = w[n..];
            }
            var trial = cur.Length == 0 ? w : cur + " " + w;
            if (Width(trial, bold, size) <= width) { cur.Clear().Append(trial); continue; }
            if (cur.Length > 0) lines.Add(cur.ToString());
            cur.Clear().Append(w);
        }
        if (cur.Length > 0) lines.Add(cur.ToString());
        return lines;
    }

    private static double Width(string s, bool bold, double size)
    {
        var units = 0;
        foreach (var ch in s)
        {
            var w = bold ? HelveticaBold : Helvetica;
            units += ch is >= ' ' and <= '~' ? w[ch - ' '] : 600;
        }
        return units * size / 1000.0;
    }

    private static void Text(StringBuilder page, string s, bool bold, double size, double x, double y) =>
        page.Append(Inv($"BT /{(bold ? "F2" : "F1")} {size:0.##} Tf {x:0.##} {y:0.##} Td ")).Append(PdfString(s)).Append(" Tj ET\n");

    private static StringBuilder NewPage(List<StringBuilder> pages) { var p = new StringBuilder(); pages.Add(p); return p; }

    // ---------------- file ----------------

    private static byte[] Assemble(List<StringBuilder> pages, string? title)
    {
        var objects = new List<byte[]>();
        int Add(byte[] body) { objects.Add(body); return objects.Count; }
        byte[] A(string s) => Encoding.Latin1.GetBytes(s);

        var catalog = Add([]); var pagesObj = Add([]);
        var f1 = Add(A("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
        var f2 = Add(A("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"));
        var kids = new List<int>();
        foreach (var p in pages)
        {
            var raw = Encoding.Latin1.GetBytes(p.ToString());
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
            var data = ms.ToArray();
            var content = Add([.. A(Inv($"<< /Length {data.Length} /Filter /FlateDecode >>\nstream\n")), .. data, .. A("\nendstream")]);
            kids.Add(Add(A(Inv($"<< /Type /Page /Parent {pagesObj} 0 R /MediaBox [0 0 {PageW:0.##} {PageH:0.##}] /Resources << /Font << /F1 {f1} 0 R /F2 {f2} 0 R >> >> /Contents {content} 0 R >>"))));
        }
        objects[catalog - 1] = A(Inv($"<< /Type /Catalog /Pages {pagesObj} 0 R >>"));
        objects[pagesObj - 1] = A(Inv($"<< /Type /Pages /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>"));
        var info = Add(A("<< /Producer (VoxStride) /Creator (VoxStride)" + (string.IsNullOrWhiteSpace(title) ? "" : " /Title " + InfoString(title.Trim())) +
                         " /CreationDate (D:" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z) >>"));

        using var o = new MemoryStream();
        void W(string s) => o.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.4\n"); o.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);
        var offsets = new long[objects.Count];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i] = o.Position;
            W(Inv($"{i + 1} 0 obj\n")); o.Write(objects[i]); W("\nendobj\n");
        }
        var xref = o.Position;
        W(Inv($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var off in offsets) W(Inv($"{off:0000000000} 00000 n \n"));
        W(Inv($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return o.ToArray();
    }

    private static string PdfString(string s)
    {
        var sb = new StringBuilder("(");
        foreach (var r in s.EnumerateRunes())
        {
            var code = Encode(r.Value) ?? '?';
            sb.Append(code switch { '(' => "\\(", ')' => "\\)", '\\' => "\\\\", _ => ((char)code).ToString() });
        }
        return sb.Append(')').ToString();
    }

    private static string InfoString(string s)
    {
        var sb = new StringBuilder("<FEFF");
        foreach (var ch in s) sb.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
        return sb.Append('>').ToString();
    }

    /// <summary>The WinAnsi code for a character, or null when it has none.</summary>
    private static int? Encode(int cp)
    {
        if (cp is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFF) return cp;
        var i = Array.IndexOf(WinAnsi80, cp);
        return i >= 0 ? 0x80 + i : null;
    }

    private static readonly int[] WinAnsi80 =
    [
        0x20AC, -1, 0x201A, 0x0192, 0x201E, 0x2026, 0x2020, 0x2021, 0x02C6, 0x2030, 0x0160, 0x2039, 0x0152, -1, 0x017D, -1,
        -1, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x02DC, 0x2122, 0x0161, 0x203A, 0x0153, -1, 0x017E, 0x0178,
    ];

    // Adobe standard metrics (1/1000 em) for characters 32..126.
    private static readonly int[] Helvetica =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556,
        556, 556, 278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556,
        556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    private static readonly int[] HelveticaBold =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556,
        556, 556, 333, 333, 584, 584, 584, 611, 975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556, 333, 556, 611, 556, 611, 556, 333, 611,
        611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584,
    ];

    private static string Inv(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingLine();
    [GeneratedRegex(@"^\s*[-*•]\s+(.+)$")]
    private static partial Regex BulletLine();
    [GeneratedRegex(@"^:?-{3,}:?$")]
    private static partial Regex SeparatorCell();
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}
