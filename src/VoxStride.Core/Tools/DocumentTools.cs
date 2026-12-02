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
    public static readonly string[] Formats = ["xlsx", "csv", "txt", "md", "html", "docx", "pptx", "pdf"];
    /// <summary>Where it is saved when no folder is given (task write checks use it too: <see cref="FileScope.ImplicitTargetFolders"/>).</summary>
    public const string DefaultFolder = "Documents";

    public override ToolDefinition Definition { get; } = new(
        "files_create_document",
        "Create ONE NEW document and (by default) open it: an Excel spreadsheet (xlsx) or CSV from rows (or several xlsx 'sheets'), a Word document (docx), a PDF (pdf) or text/Markdown/HTML file from text, " +
        "or a PowerPoint deck (pptx) from 'slides'. Use the format the user asked for (PDF means format 'pdf', never docx instead); for several files (e.g. one per city) call it once per file, each with its own content. " +
        "Use this for requests like 'put the weather for France in an Excel sheet'. First row of 'rows' is the header. " +
        "For docx and pdf, text lines starting with '# ', '## ', '### ' are headings, '- ' bullets, '| a | b |' table rows (a '|---|' line ends the header row), **bold** works inside lines. " +
        "For xlsx, add a native Excel chart (column, bar, line or pie) with 'chart' (or per sheet), naming the label column and the number columns by their header text. For xlsx, set formulas=true to make cells starting with '=' plain calculation formulas (SUM, AVERAGE, MIN, MAX, ROUND, IF…). Never overwrites existing files.",
        Schema.Object(
            ("folder", Schema.Str("Where to save it, e.g. 'Desktop' or 'Documents\\\\Reports' (default Documents)", null, 400), false),
            ("name", Schema.Str("File name without extension, e.g. 'France weather'", @"^[^\\/:*?""<>|]{1,100}$", 100), true),
            ("format", Schema.Str("File type", null, 8, Formats), true),
            ("rows", Schema.Array("Table rows for xlsx/csv; the first row is the header. Numbers can be given as text like '21.5'.", Schema.Array("Cells", Schema.Str("Cell value", null, 2000), 50), 2000), false),
            ("sheetName", Schema.Str("Worksheet name for xlsx", @"^[^\\/:*?\[\]]{1,31}$", 31), false),
            ("sheets", Schema.Array("xlsx with several sheets (instead of rows)", Schema.Object(
                ("name", Schema.Str("Sheet name", @"^[^\\/:*?\[\]]{1,31}$", 31), true),
                ("rows", Schema.Array("Rows; the first is the header", Schema.Array("Cells", Schema.Str("Cell value", null, 2000), 50), 2000), true),
                ("chart", ChartSchema(), false)), 20), false),
            ("chart", ChartSchema(), false),
            ("formulas", Schema.Bool("xlsx: cells starting with '=' are formulas (default false: they stay text)"), false),
            ("title", Schema.Str("docx/pdf: document title shown at the top", null, 200), false),
            ("slides", Schema.Array("pptx slides", Schema.Object(
                ("title", Schema.Str("Slide title", null, 200), true),
                ("bullets", Schema.Array("Bullet points", Schema.Str("Bullet", null, 500), 12), false),
                ("notes", Schema.Str("Speaker notes", null, 4000), false)), 60), false),
            ("text", Schema.Str("Content for docx/pdf/txt/md/html", null, 200_000), false),
            ("open", Schema.Bool("Open it after creating (default true)"), false)),
        RiskTier.LowReversible, true);

    private static JsonObject ChartSchema() => Schema.Object(
        ("type", Schema.Str("xlsx chart: column, bar, line or pie", null, 8, ChartSpec.Types), true),
        ("title", Schema.Str("Chart title", null, 120), false),
        ("category", Schema.Str("Header of the column with the labels (x axis / pie slices)", null, 200), true),
        ("values", Schema.Array("Headers of the number columns to chart (pie: exactly one)", Schema.Str("Header", null, 200), 6), true));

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
        if (format == "xlsx")
            for (var i = 0; i < sheets.Count; i++)
            {
                var co = args["sheets"] is JsonArray sa && sa.Count > 0 ? sa[i]?["chart"] as JsonObject : args["chart"] as JsonObject;
                if (co is null) continue;
                if (!TryChart(sheets[i], co, out var chart, out var why)) return Invalid("chart_invalid", why);
                sheets[i] = sheets[i] with { Chart = chart };
            }
        else if (args["chart"] is not null || args["sheets"] is JsonArray { Count: > 0 } cs && cs.Any(x => x?["chart"] is not null))
            return Invalid("chart_invalid", "Charts can only be added to xlsx workbooks.");
        if (format == "csv" && rows.Count == 0) return Invalid("no_rows", "A spreadsheet needs at least one row.");
        if (format is "txt" or "md" or "html" or "docx" or "pdf" && string.IsNullOrWhiteSpace(args["text"]?.GetValue<string>())) return Invalid("no_text", "No text was given for the document.");
        // P2: say it plainly before anything is written, instead of producing another format or dropping letters
        if (format == "pdf" && PdfWriter.Unsupported((args["title"]?.GetValue<string>() ?? "") + "\n" + args["text"]!.GetValue<string>()) is { Length: > 0 } bad)
            return Invalid("pdf_script_unsupported", $"I can't put these characters in a PDF yet: {bad}. VoxStride's PDF writer handles Latin-script text (English, Roman Urdu); Urdu script, emoji and other scripts need a Word document (docx). Tell the user this and ask which they prefer; don't switch format on your own.");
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
            case "pdf":
                {
                    var (b, expected) = PdfWriter.Build(args["text"]!.GetValue<string>(), args["title"]?.GetValue<string>());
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
        var what = format switch { "xlsx" => "Excel sheet", "docx" => "Word document", "pptx" => "PowerPoint deck", "pdf" => "PDF", _ => format.ToUpperInvariant() + " file" };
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
                if (format == "pdf")
                {
                    // P2: a real PDF (header, structure and text all parse with VoxStride's own reader) with the exact content
                    if (!File.ReadAllBytes(target).AsSpan().StartsWith("%PDF-"u8)) problems.Add("the file is not a PDF");
                    else problems.AddRange(PdfWriter.Check(DocumentReader.Read(target, null, ct), (List<ExpectedBlock>)ctx.Items["expected"]));
                }
                else if (format is "docx" or "pptx")
                    problems.AddRange(CheckBlocks(DocumentReader.Read(target, null, ct), (List<ExpectedBlock>)ctx.Items["expected"], format));
                else if (format == "xlsx")
                {
                    problems.AddRange(CheckCells(DocumentReader.Read(target, null, ct), (List<SheetSpec>)ctx.Items["sheets"], Bool(args, "formulas", false)));
                    problems.AddRange(CheckCharts(target, (List<SheetSpec>)ctx.Items["sheets"]));
                }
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

    /// <summary>Independent read-back of every chart: the sheet links a drawing that links the chart part, the chart has the
    /// requested type and one series per value column, each series points at the right ranges, and its cached categories
    /// and numbers equal the sheet's cells.</summary>
    internal static List<string> CheckCharts(string path, IReadOnlyList<SheetSpec> sheets)
    {
        var problems = new List<string>();
        if (sheets.All(s => s.Chart is null)) return problems;
        using var zip = ZipFile.OpenRead(path);
        string? Part(string name)
        {
            var e = zip.GetEntry(name);
            if (e is null || e.Length > 8 * 1024 * 1024) return null;
            using var r = new StreamReader(e.Open());
            return r.ReadToEnd();
        }
        System.Xml.Linq.XNamespace c = "http://schemas.openxmlformats.org/drawingml/2006/chart";
        for (var i = 0; i < sheets.Count; i++)
        {
            if (sheets[i].Chart is not { } want) continue;
            var n = i + 1;
            var sheetXml = Part($"xl/worksheets/sheet{n}.xml");
            var sheetRels = Part($"xl/worksheets/_rels/sheet{n}.xml.rels");
            var drawRels = Part($"xl/drawings/_rels/drawing{n}.xml.rels");
            var chartXml = Part($"xl/charts/chart{n}.xml");
            if (sheetXml is null || !sheetXml.Contains("<drawing r:id=\"rId1\"/>", StringComparison.Ordinal) || sheetRels is null || !sheetRels.Contains($"../drawings/drawing{n}.xml", StringComparison.Ordinal)
                || drawRels is null || !drawRels.Contains($"../charts/chart{n}.xml", StringComparison.Ordinal) || chartXml is null)
            { problems.Add($"the chart on '{sheets[i].Name}' isn't linked into the workbook"); continue; }
            var doc = System.Xml.Linq.XDocument.Parse(chartXml);
            var kind = want.Type switch { "pie" => "pieChart", "line" => "lineChart", _ => "barChart" };
            var plot = doc.Descendants(c + kind).FirstOrDefault();
            if (plot is null) { problems.Add($"the chart on '{sheets[i].Name}' isn't a {want.Type} chart"); continue; }
            if (kind == "barChart" && plot.Element(c + "barDir")?.Attribute("val")?.Value != (want.Type == "bar" ? "bar" : "col")) problems.Add($"the chart on '{sheets[i].Name}' has the wrong bar direction");
            var sers = plot.Elements(c + "ser").ToList();
            if (sers.Count != want.ValueColumns.Count) { problems.Add($"the chart on '{sheets[i].Name}' has {sers.Count} series instead of {want.ValueColumns.Count}"); continue; }
            var data = sheets[i].Rows.Skip(1).ToList();
            string Cell(IReadOnlyList<string> r, int col) => col < r.Count ? r[col] : "";
            for (var s = 0; s < sers.Count; s++)
            {
                var vc = want.ValueColumns[s];
                var valF = sers[s].Element(c + "val")?.Descendants(c + "f").FirstOrDefault()?.Value;
                var catF = sers[s].Element(c + "cat")?.Descendants(c + "f").FirstOrDefault()?.Value;
                if (valF != Xlsx.Range(sheets[i].Name, vc, 2, data.Count + 1) || catF != Xlsx.Range(sheets[i].Name, want.CategoryColumn, 2, data.Count + 1))
                { problems.Add($"series {s + 1} on '{sheets[i].Name}' points at the wrong cells"); continue; }
                var nums = sers[s].Element(c + "val")!.Descendants(c + "pt").ToDictionary(p => (int)p.Attribute("idx")!, p => p.Element(c + "v")?.Value);
                var cats = sers[s].Element(c + "cat")!.Descendants(c + "pt").ToDictionary(p => (int)p.Attribute("idx")!, p => p.Element(c + "v")?.Value);
                for (var r = 0; r < data.Count; r++)
                {
                    Xlsx.IsNumber(Cell(data[r], vc), out var d);
                    if (!nums.TryGetValue(r, out var got) || !double.TryParse(got, NumberStyles.Float, CultureInfo.InvariantCulture, out var g) || g != d)
                    { problems.Add($"series {s + 1} on '{sheets[i].Name}' shows a different number in row {r + 2}"); break; }
                    if (!cats.TryGetValue(r, out var cv) || cv != Xlsx.XmlSafe(Cell(data[r], want.CategoryColumn)))
                    { problems.Add($"the chart on '{sheets[i].Name}' shows a different label in row {r + 2}"); break; }
                }
            }
        }
        return problems;
    }

    /// <summary>Resolves chart headers to columns of the sheet. Every data row's value cells must be plain numbers (formula
    /// results aren't known until Excel recalculates, so they can't be charted honestly here).</summary>
    internal static bool TryChart(SheetSpec sheet, JsonObject o, out ChartSpec? chart, out string why)
    {
        chart = null; why = "";
        if (sheet.Rows.Count < 2) { why = $"Sheet '{sheet.Name}' needs a header row and at least one data row for a chart."; return false; }
        var header = sheet.Rows[0].Select(h => h.Trim()).ToList();
        int Col(string h) => header.FindIndex(x => string.Equals(x, h.Trim(), StringComparison.OrdinalIgnoreCase));
        var type = o["type"]?.GetValue<string>() ?? "";
        var cat = Col(o["category"]?.GetValue<string>() ?? "");
        if (cat < 0) { why = $"No column called '{o["category"]}' in sheet '{sheet.Name}'."; return false; }
        var names = (o["values"] as JsonArray)?.Select(v => v?.GetValue<string>() ?? "").ToList() ?? [];
        if (names.Count == 0 || type == "pie" && names.Count != 1) { why = type == "pie" ? "A pie chart needs exactly one value column." : "Name at least one number column to chart."; return false; }
        var cols = new List<int>();
        foreach (var n in names)
        {
            var c = Col(n);
            if (c < 0) { why = $"No column called '{n}' in sheet '{sheet.Name}'."; return false; }
            if (c == cat || cols.Contains(c)) { why = $"Column '{n}' is used twice in the chart."; return false; }
            for (var r = 1; r < sheet.Rows.Count; r++)
                if (!Xlsx.IsNumber(c < sheet.Rows[r].Count ? sheet.Rows[r][c] : "", out _)) { why = $"Row {r + 1} of '{n}' isn't a plain number, so it can't be charted."; return false; }
            cols.Add(c);
        }
        chart = new ChartSpec(type, o["title"]?.GetValue<string>(), cat, cols);
        return true;
    }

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
public sealed record SheetSpec(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, ChartSpec? Chart = null);

/// <summary>A native Excel chart on a sheet: "column", "bar", "line" or "pie", categories from one column and one
/// series per value column (0-based column indexes; row 1 is the header, every data row is charted).</summary>
public sealed record ChartSpec(string Type, string? Title, int CategoryColumn, IReadOnlyList<int> ValueColumns)
{
    public static readonly string[] Types = ["column", "bar", "line", "pie"];
}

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
                if (sheets[i - 1].Chart is not null)
                    ct.Append(CultureInfo.InvariantCulture, $"""<Override PartName="/xl/drawings/drawing{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/><Override PartName="/xl/charts/chart{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.drawingml.chart+xml"/>""");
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
            for (var i = 0; i < sheets.Count; i++)
            {
                var xml = sheetXml[i];
                if (sheets[i].Chart is { } chart)
                {
                    var n = i + 1;
                    xml = xml.Replace("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">",
                              "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">", StringComparison.Ordinal)
                             .Replace("</sheetData></worksheet>", "</sheetData><drawing r:id=\"rId1\"/></worksheet>", StringComparison.Ordinal);
                    Add(zip, $"xl/worksheets/_rels/sheet{n}.xml.rels", Rels($"""<Relationship Id="rId1" Type="{RelBase}/drawing" Target="../drawings/drawing{n}.xml"/>"""));
                    Add(zip, $"xl/drawings/drawing{n}.xml", Drawing(sheets[i].Rows.Max(r => r.Count) + 1));
                    Add(zip, $"xl/drawings/_rels/drawing{n}.xml.rels", Rels($"""<Relationship Id="rId1" Type="{RelBase}/chart" Target="../charts/chart{n}.xml"/>"""));
                    Add(zip, $"xl/charts/chart{n}.xml", ChartXml(sheets[i], chart));
                }
                Add(zip, $"xl/worksheets/sheet{i + 1}.xml", xml);
            }
        }
        return ms.ToArray();
    }

    private const string RelBase = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string ChartNs = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string DrawNs = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static string Rels(string body) =>
        $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{body}</Relationships>""";

    /// <summary>Anchors the chart to the right of the data (columns after the last used one, rows 2–17).</summary>
    private static string Drawing(int firstCol) =>
        $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" xmlns:a="{DrawNs}"><xdr:twoCellAnchor><xdr:from><xdr:col>{firstCol}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:to><xdr:col>{firstCol + 8}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>17</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to><xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="2" name="Chart 1"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="{ChartNs}"><c:chart xmlns:c="{ChartNs}" xmlns:r="{RelBase}" r:id="rId1"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>""";

    /// <summary>Sheet-qualified absolute range, e.g. 'Sales 2026'!$B$2:$B$13.</summary>
    internal static string Range(string sheet, int col, int r1, int r2) =>
        string.Create(CultureInfo.InvariantCulture, $"'{sheet.Replace("'", "''", StringComparison.Ordinal)}'!${Column(col)}${r1}") + (r2 > r1 ? string.Create(CultureInfo.InvariantCulture, $":${Column(col)}${r2}") : "");

    private static string StrCache(IEnumerable<string> values)
    {
        var list = values.ToList();
        var sb = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<c:strCache><c:ptCount val=\"{list.Count}\"/>"));
        for (var i = 0; i < list.Count; i++) sb.Append(CultureInfo.InvariantCulture, $"<c:pt idx=\"{i}\"><c:v>{Esc(list[i])}</c:v></c:pt>");
        return sb.Append("</c:strCache>").ToString();
    }

    /// <summary>The chart part, with cached categories and numbers so the chart shows before Excel recalculates.</summary>
    internal static string ChartXml(SheetSpec sheet, ChartSpec chart)
    {
        var data = sheet.Rows.Skip(1).ToList();
        var last = data.Count + 1;
        string Cell(IReadOnlyList<string> r, int c) => c < r.Count ? r[c] : "";
        var series = new StringBuilder();
        for (var s = 0; s < chart.ValueColumns.Count; s++)
        {
            var vc = chart.ValueColumns[s];
            var nums = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<c:numCache><c:formatCode>General</c:formatCode><c:ptCount val=\"{data.Count}\"/>"));
            for (var i = 0; i < data.Count; i++)
                if (IsNumber(Cell(data[i], vc), out var d)) nums.Append(CultureInfo.InvariantCulture, $"<c:pt idx=\"{i}\"><c:v>{d.ToString("R", CultureInfo.InvariantCulture)}</c:v></c:pt>");
            nums.Append("</c:numCache>");
            series.Append(CultureInfo.InvariantCulture, $"<c:ser><c:idx val=\"{s}\"/><c:order val=\"{s}\"/>")
                  .Append("<c:tx><c:strRef><c:f>").Append(Esc(Range(sheet.Name, vc, 1, 1))).Append("</c:f>").Append(StrCache([Cell(sheet.Rows[0], vc)])).Append("</c:strRef></c:tx>")
                  .Append(chart.Type == "line" ? "<c:marker><c:symbol val=\"circle\"/></c:marker>" : "")
                  .Append("<c:cat><c:strRef><c:f>").Append(Esc(Range(sheet.Name, chart.CategoryColumn, 2, last))).Append("</c:f>").Append(StrCache(data.Select(r => Cell(r, chart.CategoryColumn)))).Append("</c:strRef></c:cat>")
                  .Append("<c:val><c:numRef><c:f>").Append(Esc(Range(sheet.Name, vc, 2, last))).Append("</c:f>").Append(nums).Append("</c:numRef></c:val>")
                  .Append(chart.Type == "line" ? "<c:smooth val=\"0\"/>" : "").Append("</c:ser>");
        }
        const string Axes = "<c:catAx><c:axId val=\"1\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:catAx><c:valAx><c:axId val=\"2\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/><c:majorGridlines/><c:numFmt formatCode=\"General\" sourceLinked=\"1\"/><c:crossAx val=\"1\"/></c:valAx>";
        var plot = chart.Type switch
        {
            "pie" => $"<c:pieChart><c:varyColors val=\"1\"/>{series}<c:firstSliceAng val=\"0\"/></c:pieChart>",
            "line" => $"<c:lineChart><c:grouping val=\"standard\"/><c:varyColors val=\"0\"/>{series}<c:marker val=\"1\"/><c:axId val=\"1\"/><c:axId val=\"2\"/></c:lineChart>{Axes}",
            _ => $"<c:barChart><c:barDir val=\"{(chart.Type == "bar" ? "bar" : "col")}\"/><c:grouping val=\"clustered\"/><c:varyColors val=\"0\"/>{series}<c:gapWidth val=\"150\"/><c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart>{Axes}",
        };
        var title = string.IsNullOrWhiteSpace(chart.Title) ? "<c:autoTitleDeleted val=\"1\"/>"
            : $"<c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{Esc(chart.Title!.Trim())}</a:t></a:r></a:p></c:rich></c:tx><c:overlay val=\"0\"/></c:title><c:autoTitleDeleted val=\"0\"/>";
        return $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><c:chartSpace xmlns:c="{ChartNs}" xmlns:a="{DrawNs}" xmlns:r="{RelBase}"><c:chart>{title}<c:plotArea><c:layout/>{plot}</c:plotArea><c:legend><c:legendPos val="{(chart.Type == "pie" ? "r" : "b")}"/><c:overlay val="0"/></c:legend><c:plotVisOnly val="1"/></c:chart></c:chartSpace>""";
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
