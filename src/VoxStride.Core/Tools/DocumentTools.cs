using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Documents;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>Opens a document VoxStride created (or one inside the allowed folders) with its default app.</summary>
public interface IFileOpener
{
    Task<bool> OpenAsync(string path, CancellationToken ct);
}

/// <summary>
/// Creates a new document — Word (.docx), PowerPoint (.pptx), Excel workbook (.xlsx, one or more sheets, optional plain
/// formulas), CSV, text, Markdown or HTML — in an allowed folder, and optionally opens it. Never overwrites: if the name is
/// taken, " (2)", " (3)"… is added. Verification re-opens the written file with the document reader and checks that
/// every heading, paragraph, table row, slide, note and cell that was meant to be written is there.
/// </summary>
public sealed class CreateDocumentTool(FileScope scope, IFileOpener? opener = null) : FileOpsToolBase(scope)
{
    public static readonly string[] Formats = ["xlsx", "csv", "txt", "md", "html", "docx", "pptx"];
    /// <summary>Where it is saved when no folder is given (task write checks use it too: <see cref="FileScope.ImplicitTargetFolders"/>).</summary>
    public const string DefaultFolder = "Documents";

    public override ToolDefinition Definition { get; } = new(
        "files_create_document",
        "Create a NEW document and (by default) open it: an Excel spreadsheet (xlsx) or CSV from rows (or several xlsx 'sheets'), a Word document (docx) or text/Markdown/HTML file from text, " +
        "or a PowerPoint deck (pptx) from 'slides'. Use this for requests like 'put the weather for France in an Excel sheet'. First row of 'rows' is the header. " +
        "For docx, text lines starting with '# ', '## ', '### ' are headings, '- ' bullets, '| a | b |' table rows (a '|---|' line ends the header row), **bold** works inside lines. " +
        "For xlsx, set formulas=true to make cells starting with '=' plain calculation formulas (SUM, AVERAGE, MIN, MAX, ROUND, IF…). Never overwrites existing files.",
        Schema.Object(
            ("folder", Schema.Str("Where to save it, e.g. 'Desktop' or 'Documents\\\\Reports' (default Documents)", null, 400), false),
            ("name", Schema.Str("File name without extension, e.g. 'France weather'", @"^[^\\/:*?""<>|]{1,100}$", 100), true),
            ("format", Schema.Str("File type", null, 8, Formats), true),
            ("rows", Schema.Array("Table rows for xlsx/csv; the first row is the header. Numbers can be given as text like '21.5'.", Schema.Array("Cells", Schema.Str("Cell value", null, 2000), 50), 2000), false),
            ("sheetName", Schema.Str("Worksheet name for xlsx", @"^[^\\/:*?\[\]]{1,31}$", 31), false),
            ("sheets", Schema.Array("xlsx with several sheets (instead of rows)", Schema.Object(
                ("name", Schema.Str("Sheet name", @"^[^\\/:*?\[\]]{1,31}$", 31), true),
                ("rows", Schema.Array("Rows; the first is the header", Schema.Array("Cells", Schema.Str("Cell value", null, 2000), 50), 2000), true)), 20), false),
            ("formulas", Schema.Bool("xlsx: cells starting with '=' are formulas (default false: they stay text)"), false),
            ("title", Schema.Str("docx: document title shown at the top", null, 200), false),
            ("slides", Schema.Array("pptx slides", Schema.Object(
                ("title", Schema.Str("Slide title", null, 200), true),
                ("bullets", Schema.Array("Bullet points", Schema.Str("Bullet", null, 500), 12), false),
                ("notes", Schema.Str("Speaker notes", null, 4000), false)), 60), false),
            ("text", Schema.Str("Content for docx/txt/md/html", null, 200_000), false),
            ("open", Schema.Bool("Open it after creating (default true)"), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var folderText = args["folder"]?.GetValue<string>() is { Length: > 0 } f && !string.IsNullOrWhiteSpace(f) ? f : DefaultFolder;
        if (!Scope.TryResolve(folderText, out var folder, out var err)) return Invalid("path_not_allowed", err);
        if (!Directory.Exists(folder)) return Invalid("not_found", "That folder doesn't exist.");
        var name = Str(args, "name").Trim().TrimEnd('.');
        if (name.Length == 0 || IsReservedName(name)) return Invalid("invalid_name", "That isn't a valid file name.");
        var format = Str(args, "format");
        var rows = Rows(args);
        var sheets = Sheets(args, rows);
        if (format == "xlsx" && (sheets.Count == 0 || sheets.All(s => s.Rows.Count == 0))) return Invalid("no_rows", "A spreadsheet needs at least one row.");
        if (format == "xlsx" && sheets.Select(s => s.Name.ToUpperInvariant()).Distinct().Count() != sheets.Count) return Invalid("duplicate_sheet", "Two sheets have the same name.");
        if (format == "csv" && rows.Count == 0) return Invalid("no_rows", "A spreadsheet needs at least one row.");
        if (format is "txt" or "md" or "html" or "docx" && string.IsNullOrWhiteSpace(args["text"]?.GetValue<string>())) return Invalid("no_text", "No text was given for the document.");
        if (format == "pptx" && Slides(args).Count == 0) return Invalid("no_slides", "A presentation needs at least one slide.");
        if (format == "xlsx" && Bool(args, "formulas", false))
            foreach (var s in sheets)
                foreach (var cell in s.Rows.SelectMany(r => r).Where(c => c.Length > 1 && c[0] == '='))
                    if (!FormulaPolicy.CanWrite(cell, out var why)) return Invalid("formula_refused", why);
        var target = FreeName(folder, name, format);
        if (!Scope.TryResolve(target, out target, out err)) return Invalid("path_not_allowed", err);
        ctx.Items["target"] = target;
        // F-3 (review): the exact name is only compared when it is itself an allowed path (not a link, hidden or system item)
        if (Scope.TryResolve(Path.Combine(folder, $"{name}.{format}"), out var exactPath, out _)) ctx.Items["exact"] = exactPath;
        ctx.Items["rows"] = rows;
        ctx.Items["sheets"] = sheets;
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    private static bool IsReservedName(string n) => CreateFolderTool.IsReservedName(n);
    private static ValueTask<ToolValidation> Invalid(string code, string message) => ValueTask.FromResult(ToolValidation.Invalid(code, message));

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"];
        var rows = (List<List<string>>)ctx.Items["rows"];
        var sheets = (List<SheetSpec>)ctx.Items["sheets"];
        var format = Str(args, "format");
        ctx.EnsureCanWrite(ct);
        if (File.Exists(target)) return ToolResult.Fail("exists", "A file with that name appeared just now; nothing was overwritten.");
        byte[] bytes;
        switch (format)
        {
            case "xlsx": bytes = Xlsx.BuildBook(sheets, Bool(args, "formulas", false)); break;
            case "csv": bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Csv(rows))).ToArray(); break;
            case "docx":
                {
                    var (b, expected) = DocxWriter.Build(args["text"]!.GetValue<string>(), args["title"]?.GetValue<string>());
                    bytes = b; ctx.Items["expected"] = expected;
                    break;
                }
            case "pptx":
                {
                    var (b, expected) = PptxWriter.Build(Slides(args));
                    bytes = b; ctx.Items["expected"] = expected;
                    break;
                }
            default: bytes = Encoding.UTF8.GetBytes(args["text"]!.GetValue<string>()); break;
        }
        // U11-A F-3: the same request again (e.g. repeated after a crash between the write and its receipt) finds the file
        // it would write already there, byte for byte: that effect exists, so it is reported instead of making "name (2)".
        if (ctx.Items.TryGetValue("exact", out var e) && e is string exact && exact != target
            && Scope.TryResolve(exact, out var exactNow, out _) && exactNow == exact          // re-checked now: still allowed, still not a link
            && File.Exists(exact) && !new FileInfo(exact).Attributes.HasFlag(FileAttributes.ReparsePoint)
            && new FileInfo(exact).Length == bytes.Length && (await File.ReadAllBytesAsync(exact, ct)).AsSpan().SequenceEqual(bytes))
        {
            ctx.Items["target"] = exact;
            ctx.Items["bytes"] = bytes.Length;
            var openedExisting = args["open"]?.GetValue<bool>() != false && opener is not null && format != "html" && await opener.OpenAsync(exact, ct);
            return ToolResult.Ok(new JsonObject { ["path"] = exact, ["opened"] = openedExisting, ["alreadyExisted"] = true },
                $"{Path.GetFileName(exact)} already exists in {Path.GetFileName(Path.GetDirectoryName(exact))} with exactly this content (probably from an earlier request that was interrupted), so I didn't make a second copy"
                + (openedExisting ? " and opened it." : "."), false);
        }
        await using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await fs.WriteAsync(bytes, ct);
        ctx.Items["bytes"] = bytes.Length;
        var opened = false;
        // HTML is never opened automatically: a page written from untrusted content could run scripts (audit F-11).
        if (args["open"]?.GetValue<bool>() != false && opener is not null && format != "html")
            opened = await opener.OpenAsync(target, ct);
        var what = format switch { "xlsx" => "Excel sheet", "docx" => "Word document", "pptx" => "PowerPoint deck", _ => format.ToUpperInvariant() + " file" };
        var state = new JsonObject { ["path"] = target, ["opened"] = opened };
        if (format is "xlsx" or "csv") state["rows"] = format == "xlsx" ? sheets.Sum(s => s.Rows.Count) : rows.Count;
        if (format == "pptx") state["slides"] = Slides(args).Count;
        return ToolResult.Ok(state, $"I created the {what} {Path.GetFileName(target)} in {Path.GetFileName(Path.GetDirectoryName(target))}" + (opened ? " and opened it." : "."), false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"];
        var format = Str(args, "format");
        var problems = new List<string>();
        if (!File.Exists(target) || new FileInfo(target).Length != (int)ctx.Items["bytes"]) problems.Add("the file isn't there or has the wrong size");
        else
        {
            try
            {
                if (format is "docx" or "pptx")
                    problems.AddRange(CheckBlocks(DocumentReader.Read(target, null, ct), (List<ExpectedBlock>)ctx.Items["expected"], format));
                else if (format == "xlsx")
                    problems.AddRange(CheckCells(DocumentReader.Read(target, null, ct), (List<SheetSpec>)ctx.Items["sheets"], Bool(args, "formulas", false)));
                else if (format == "csv")
                {
                    // every cell reads back as written (with the formula-injection guard applied)
                    var back = VoxStride.Core.Documents.Csv.Parse(DocumentReader.DecodeText(File.ReadAllBytes(target)));
                    var rows = (List<List<string>>)ctx.Items["rows"];
                    if (back.Count != rows.Count) problems.Add($"{back.Count} rows read back instead of {rows.Count}");
                    else for (var r = 0; r < rows.Count && problems.Count == 0; r++)
                        {
                            var want = rows[r].Select(SafeCsv).ToList();
                            if (!back[r].SequenceEqual(want)) problems.Add($"row {r + 1} reads back differently");
                        }
                }
                else if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Str(args, "text"))))
                    // txt/md/html: the bytes on disk must be exactly the requested text (derived from the arguments, not from
                    // what the write step reported), so wrong or altered content of the same size is never "verified" (U11-A, A05)
                    problems.Add("the text reads back differently from what was asked");
            }
            catch (DocumentRejectedException ex) { problems.Add(ex.Message); }
        }
        var ok = problems.Count == 0;
        return ValueTask.FromResult(new ToolVerification(ok, ok ? ToolOutcome.Success : ToolOutcome.Unknown, ok ? null : "The file could not be read back correctly: " + string.Join("; ", problems.Take(3))));
    }

    /// <summary>Every block the writer meant to write is read back, in order, with the same kind and text.</summary>
    internal static List<string> CheckBlocks(DocumentExtract read, List<ExpectedBlock> expected, string format)
    {
        var problems = new List<string>();
        var got = read.Blocks.Where(b => b.Kind is "heading" or "paragraph" or "list-item" or "table-row" or "slide-title" or "slide-text" or "notes").ToList();
        if (got.Count != expected.Count) problems.Add($"{got.Count} text blocks read back instead of {expected.Count}");
        for (var i = 0; i < Math.Min(got.Count, expected.Count); i++)
        {
            var e = expected[i]; var g = got[i];
            var refOk = format != "pptx" || g.Ref == (e.Kind == "notes" ? $"slide {e.Level} notes" : $"slide {e.Level}");
            var levelOk = format != "docx" || e.Kind != "heading" || g.Level == e.Level;
            if (g.Kind != e.Kind || g.Text != Pkg.XmlSafe(e.Text) || !refOk || !levelOk) { problems.Add($"block {i + 1} reads back as {g.Kind} '{Cut(g.Text)}' instead of {e.Kind} '{Cut(e.Text)}'"); break; }
        }
        if (format == "pptx" && read.SlideCount != expected.Select(x => x.Level).DefaultIfEmpty(0).Max()) problems.Add($"{read.SlideCount} slides read back");
        if (!read.Complete) problems.Add("the reader reported missing parts");
        return problems;
    }

    /// <summary>Every non-empty cell written is read back with the same number, text or formula.</summary>
    internal static List<string> CheckCells(DocumentExtract read, List<SheetSpec> sheets, bool formulas)
    {
        var problems = new List<string>();
        var map = read.Cells.ToDictionary(c => (c.Sheet.ToUpperInvariant(), c.Ref), c => c);
        if (!read.Sheets.SequenceEqual(sheets.Select(s => Pkg.XmlSafe(s.Name)))) problems.Add("sheet names differ");
        foreach (var s in sheets)
            for (var r = 0; r < s.Rows.Count; r++)
                for (var c = 0; c < s.Rows[r].Count; c++)
                {
                    var v = s.Rows[r][c];
                    if (v.Length == 0) continue;
                    var key = (Pkg.XmlSafe(s.Name).ToUpperInvariant(), CellRef.Name(c, r + 1));
                    map.TryGetValue(key, out var got);
                    bool ok;
                    if (formulas && v.Length > 1 && v[0] == '=') ok = got?.Formula == Pkg.XmlSafe(v[1..]);
                    else if (r > 0 && Xlsx.IsNumber(v, out var d)) ok = got?.Value is { } gv && double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out var gd) && gd == d;
                    else ok = got?.Value == Pkg.XmlSafe(v);
                    if (!ok) { problems.Add($"{s.Name}!{key.Item2} reads back as '{got?.Formula ?? got?.Value}'"); if (problems.Count > 5) return problems; }
                }
        return problems;
    }

    private static string Cut(string s) => s.Length > 40 ? s[..40] + "…" : s;

    private static List<SheetSpec> Sheets(JsonObject a, List<List<string>> rows)
    {
        if (a["sheets"] is JsonArray arr && arr.Count > 0)
            return arr.OfType<JsonObject>().Select(o => new SheetSpec(o["name"]?.GetValue<string>() ?? "Sheet",
                o["rows"] is JsonArray rs ? rs.Select(r => (IReadOnlyList<string>)(r is JsonArray cells ? cells.Select(c => c?.GetValue<string>() ?? "").ToList() : [])).Where(r => r.Count > 0).ToList() : [])).ToList();
        return rows.Count == 0 ? [] : [new SheetSpec(a["sheetName"]?.GetValue<string>() ?? "Sheet1", rows.Select(r => (IReadOnlyList<string>)r).ToList())];
    }

    private static List<SlideSpec> Slides(JsonObject a) =>
        a["slides"] is JsonArray arr ? arr.OfType<JsonObject>().Select(o => new SlideSpec(o["title"]?.GetValue<string>() ?? "",
            o["bullets"] is JsonArray b ? b.Select(x => x?.GetValue<string>() ?? "").ToList() : [], o["notes"]?.GetValue<string>())).ToList() : [];

    private static List<List<string>> Rows(JsonObject a) =>
        a["rows"] is JsonArray arr ? arr.Select(r => r is JsonArray cells ? cells.Select(c => c?.GetValue<string>() ?? "").ToList() : []).Where(r => r.Count > 0).ToList() : [];

    internal static string FreeName(string folder, string name, string ext)
    {
        var p = Path.Combine(folder, $"{name}.{ext}");
        for (var i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(folder, $"{name} ({i}).{ext}");
        return p;
    }

    internal static string Csv(IEnumerable<IReadOnlyList<string>> rows) =>
        string.Join("\r\n", rows.Select(r => string.Join(",", r.Select(c => CsvCell(SafeCsv(c)))))) + "\r\n";

    private static string CsvCell(string c) => c.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + c.Replace("\"", "\"\"") + "\"" : c;

    /// <summary>
    /// Cells starting with = + - @ (or tab/CR) are formulas to Excel, so text from a web page could run one when the
    /// CSV opens (audit F-15). Such cells get a leading apostrophe; plain numbers like -5 stay numbers.
    /// </summary>
    internal static string SafeCsv(string c)
    {
        if (c.Length == 0 || c[0] is not ('=' or '+' or '-' or '@' or '\t' or '\r')) return c;
        return c[0] is '-' or '+' && Xlsx.IsNumber(c, out _) ? c : "'" + c;
    }
}

/// <summary>One worksheet for <see cref="Xlsx.BuildBook"/>: the first row is the (bold) header.</summary>
public sealed record SheetSpec(string Name, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Minimal, dependency-free .xlsx (Office Open XML) writer: one or more sheets, inline strings and numbers, bold header,
/// and (only when the caller allows it and <see cref="FormulaPolicy"/> accepted every formula) plain calculation formulas
/// with cached values computed by <see cref="FormulaEvaluator"/>. Excel is told to recalculate on open either way.
/// </summary>
public static class Xlsx
{
    public static byte[] Build(IReadOnlyList<IReadOnlyList<string>> rows, string sheetName = "Sheet1") => BuildBook([new SheetSpec(sheetName, rows)], false);

    public static byte[] BuildBook(IReadOnlyList<SheetSpec> sheets, bool formulas)
    {
        if (sheets.Count == 0) throw new ArgumentException("A workbook needs at least one sheet.");
        var eval = new BookEvaluator(sheets);
        var anyFormula = false;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var ct = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""");
            var rels = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
            var list = new StringBuilder();
            for (var i = 1; i <= sheets.Count; i++)
            {
                ct.Append(CultureInfo.InvariantCulture, $"""<Override PartName="/xl/worksheets/sheet{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""");
                rels.Append(CultureInfo.InvariantCulture, $"""<Relationship Id="rId{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i}.xml"/>""");
                list.Append(CultureInfo.InvariantCulture, $"""<sheet name="{Esc(sheets[i - 1].Name)}" sheetId="{i}" r:id="rId{i}"/>""");
            }
            rels.Append(CultureInfo.InvariantCulture, $"""<Relationship Id="rId{sheets.Count + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
            var sheetXml = new List<string>();
            for (var i = 0; i < sheets.Count; i++) sheetXml.Add(Sheet(sheets[i].Rows, formulas, eval, i, ref anyFormula));
            Add(zip, "[Content_Types].xml", ct + "</Types>");
            Add(zip, "_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add(zip, "xl/workbook.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>{list}</sheets>{(anyFormula ? "<calcPr fullCalcOnLoad=\"1\"/>" : "")}</workbook>""");
            Add(zip, "xl/_rels/workbook.xml.rels", rels.ToString());
            Add(zip, "xl/styles.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="2"><xf fontId="0"/><xf fontId="1" applyFont="1"/></cellXfs></styleSheet>""");
            for (var i = 0; i < sheets.Count; i++) Add(zip, $"xl/worksheets/sheet{i + 1}.xml", sheetXml[i]);
        }
        return ms.ToArray();
    }

    private static string Sheet(IReadOnlyList<IReadOnlyList<string>> rows, bool formulas, BookEvaluator eval, int sheetIndex, ref bool anyFormula)
    {
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        var widths = new int[Math.Max(1, rows.Count == 0 ? 1 : rows.Max(r => r.Count))];
        foreach (var r in rows) for (var c = 0; c < r.Count; c++) widths[c] = Math.Max(widths[c], Math.Min(60, r[c].Length));
        sb.Append("<cols>");
        for (var c = 0; c < widths.Length; c++) sb.Append(CultureInfo.InvariantCulture, $"""<col min="{c + 1}" max="{c + 1}" width="{Math.Max(8, widths[c] + 2)}" customWidth="1"/>""");
        sb.Append("</cols><sheetData>");
        for (var i = 0; i < rows.Count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"""<row r="{i + 1}">""");
            for (var c = 0; c < rows[i].Count; c++)
            {
                var v = rows[i][c];
                var refName = Column(c) + (i + 1).ToString(CultureInfo.InvariantCulture);
                var style = i == 0 ? " s=\"1\"" : "";
                if (formulas && v.Length > 1 && v[0] == '=')
                {
                    anyFormula = true;
                    var cached = eval.TryValue(sheetIndex, new CellRef(c, i + 1), out var d) ? $"<v>{d.ToString("R", CultureInfo.InvariantCulture)}</v>" : "";
                    sb.Append(CultureInfo.InvariantCulture, $"""<c r="{refName}"{style}><f>{Esc(v[1..])}</f>{cached}</c>""");
                }
                else if (i > 0 && IsNumber(v, out var d))
                    sb.Append(CultureInfo.InvariantCulture, $"""<c r="{refName}"{style}><v>{d.ToString("R", CultureInfo.InvariantCulture)}</v></c>""");
                else
                    sb.Append(CultureInfo.InvariantCulture, $"""<c r="{refName}" t="inlineStr"{style}><is><t xml:space="preserve">{Esc(v)}</t></is></c>""");
            }
            sb.Append("</row>");
        }
        return sb.Append("</sheetData></worksheet>").ToString();
    }

    /// <summary>Evaluates formula cells of a workbook being written (cross-sheet, cycle-safe), for cached values.</summary>
    private sealed class BookEvaluator(IReadOnlyList<SheetSpec> sheets)
    {
        private readonly Dictionary<(int, CellRef), double?> _done = new();
        private readonly HashSet<(int, CellRef)> _active = new();

        public bool TryValue(int sheet, CellRef cell, out double value)
        {
            value = 0;
            try { var v = Value(sheet, cell); if (v is { } d) { value = d; return true; } return false; }
            catch (FormatException) { return false; }
        }

        private string? Raw(int sheet, CellRef c) =>
            c.Row - 1 < sheets[sheet].Rows.Count && c.Col < sheets[sheet].Rows[c.Row - 1].Count ? sheets[sheet].Rows[c.Row - 1][c.Col] : null;

        private double? Value(int sheet, CellRef cell)
        {
            var key = (sheet, cell);
            if (_done.TryGetValue(key, out var known)) return known ?? throw new FormatException("uncomputable");
            var raw = Raw(sheet, cell) ?? "";
            if (!(raw.Length > 1 && raw[0] == '=')) throw new FormatException("not a formula");
            if (!_active.Add(key) || _active.Count > 200) throw new FormatException("circular or too deep");
            try
            {
                var ev = new FormulaEvaluator((sheetName, r) => Lookup(sheetName is null ? sheet : Index(sheetName), r));
                double? result = ev.TryEvaluate(raw, out var d) ? d : null;
                _done[key] = result;
                return result ?? throw new FormatException("uncomputable");
            }
            finally { _active.Remove(key); }
        }

        private int Index(string name)
        {
            for (var i = 0; i < sheets.Count; i++) if (string.Equals(sheets[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            throw new FormatException("unknown sheet");
        }

        private EvalCell Lookup(int sheet, CellRef r)
        {
            var raw = Raw(sheet, r);
            if (string.IsNullOrEmpty(raw)) return EvalCell.Empty;
            if (raw.Length > 1 && raw[0] == '=') return EvalCell.Of(Value(sheet, r) ?? throw new FormatException("uncomputable"));
            if (r.Row > 1 && IsNumber(raw, out var d)) return EvalCell.Of(d);
            return EvalCell.Text;
        }
    }

    /// <summary>Plain numbers become numeric cells; codes with leading zeros (phone numbers, IDs) stay text.</summary>
    internal static bool IsNumber(string v, out double d)
    {
        d = 0;
        v = v.Trim();
        if (v.Length == 0 || v.Length > 20) return false;
        if (v.Count(char.IsDigit) > 15) return false; // Excel keeps 15 digits: longer IDs or account numbers stay text (audit F-15)
        if (v.Length > 1 && v[0] == '0' && v[1] != '.') return false;
        if (v.Length > 2 && v[0] == '-' && v[1] == '0' && v[2] != '.') return false;
        return double.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out d) && double.IsFinite(d);
    }

    internal static string Column(int index)
    {
        var s = "";
        for (index++; index > 0; index = (index - 1) / 26) s = (char)('A' + (index - 1) % 26) + s;
        return s;
    }

    private static string Esc(string s) => SecurityElement.Escape(XmlSafe(s));

    /// <summary>Removes characters that XML 1.0 does not allow (control characters, U+FFFE/U+FFFF, lone surrogates).</summary>
    internal static string XmlSafe(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(ch).Append(s[i + 1]); i++; }
                continue;
            }
            if (char.IsLowSurrogate(ch)) continue;
            if (ch is '\t' or '\n' or '\r' || ch >= ' ' && ch <= '\uD7FF' || ch >= '\uE000' && ch <= '\uFFFD') sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write(content);
    }
}
