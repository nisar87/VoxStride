using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using VoxStride.Core.Tools;
using static VoxStride.Core.Documents.OoxmlReaders;

namespace VoxStride.Core.Documents;

/// <summary>One requested cell change. <see cref="Formula"/>: <see cref="Value"/> is a formula (without "=").</summary>
public sealed record CellEdit(string Sheet, string Cell, string Value, bool Formula = false)
{
    public string Key => Sheet.ToUpperInvariant() + "!" + Cell.ToUpperInvariant();
}

/// <summary>A cell change as previewed for the user: what is there now and what it will become.</summary>
public sealed record CellChange(string Sheet, string Cell, string? Before, string After);

/// <summary>
/// Changes cells in an existing .xlsx while keeping everything else as it was: every other part of the package (other
/// sheets, styles, charts, pivot tables, defined names, macros-free content) is copied unchanged, and inside an edited
/// sheet only the target cells change (their style is kept). Excel is told to recalculate when the file opens; the
/// optional calculation-order cache (calcChain) is dropped so Excel rebuilds it. Refuses rather than risk damage: protected
/// sheets, merged-cell interiors, table header cells, shared/array formula anchors, macro-enabled workbooks.
/// </summary>
public static class WorkbookEditor
{
    public const int MaxEdits = 500;

    private sealed record SheetInfo(string Name, string Part);

    private static Dictionary<string, SheetInfo> Sheets(SafePackage pkg, string main)
    {
        var wb = pkg.Xml(main) ?? throw new DocumentRejectedException("corrupt", "The workbook has no main part.");
        var rels = pkg.Rels(main);
        var map = new Dictionary<string, SheetInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Walk(wb.Root!).Where(e => e.Name.LocalName == "sheet"))
            if (Attr(s, "name") is { } name && RelId(s) is { } rid && rels.TryGetValue(rid, out var rel) && rel.Is("worksheet") && !rel.External)
                map[name] = new SheetInfo(name, rel.Target);
        return map;
    }

    /// <summary>Checks every edit against the workbook and returns the current and new value of each cell.</summary>
    public static List<CellChange> Preview(byte[] original, IReadOnlyList<CellEdit> edits, DocumentLimits limits, CancellationToken ct)
    {
        Validate(edits);
        var current = DocumentReader.Read(original, ".xlsx", limits, ct);
        if (current.Flags.Contains("macros")) throw new DocumentRejectedException("macros", "This workbook contains macros. I don't change macro workbooks; save a copy without macros (.xlsx) and ask again.");
        var budget = new ReadBudget(limits, ct);
        using var pkg = SafePackage.Open(original, budget);
        var sheets = Sheets(pkg, MainPart(pkg, "xl/workbook.xml"));
        var changes = new List<CellChange>();
        foreach (var g in edits.GroupBy(e => e.Sheet, StringComparer.OrdinalIgnoreCase))
        {
            if (!sheets.TryGetValue(g.Key, out var info))
                throw new DocumentRejectedException("sheet_not_found", $"There's no sheet called '{g.Key}'. Sheets: {string.Join(", ", sheets.Keys)}.");
            var doc = pkg.Xml(info.Part) ?? throw new DocumentRejectedException("corrupt", $"The sheet '{info.Name}' is missing from the file.");
            CheckEditable(pkg, info, doc.Root!, g.ToList());
            foreach (var e in g)
            {
                var cell = current.Cells.FirstOrDefault(c => c.Sheet.Equals(info.Name, StringComparison.OrdinalIgnoreCase) && c.Ref.Equals(Norm(e.Cell), StringComparison.OrdinalIgnoreCase));
                var before = cell is null ? null : cell.Formula is not null ? "=" + cell.Formula : cell.Display ?? cell.Value;
                changes.Add(new CellChange(info.Name, Norm(e.Cell), before, e.Formula ? "=" + e.Value : e.Value));
            }
        }
        return changes;
    }

    private static string Norm(string cell) => CellRef.TryParse(cell, out var r) ? r.ToString() : cell.ToUpperInvariant();

    private static void Validate(IReadOnlyList<CellEdit> edits)
    {
        if (edits.Count == 0) throw new DocumentRejectedException("no_edits", "No cells to change were given.");
        if (edits.Count > MaxEdits) throw new DocumentRejectedException("too_many_edits", $"That's more than {MaxEdits} cells in one go.");
        foreach (var e in edits)
        {
            if (!CellRef.TryParse(e.Cell, out _) || e.Cell.Contains(':', StringComparison.Ordinal)) throw new DocumentRejectedException("bad_cell", $"'{e.Cell}' isn't a single cell like B4.");
            if (e.Formula && !FormulaPolicy.CanWrite(e.Value, out var why)) throw new DocumentRejectedException("formula_refused", why);
            if (e.Value.Length > 32_767) throw new DocumentRejectedException("too_long", "A cell can hold at most 32,767 characters.");
        }
        var dup = edits.GroupBy(e => e.Key.Replace("$", "", StringComparison.Ordinal)).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new DocumentRejectedException("duplicate_cell", $"The cell {dup.Key} is listed more than once.");
    }

    private static void CheckEditable(SafePackage pkg, SheetInfo info, XElement root, List<CellEdit> edits)
    {
        if (Kid(root, "sheetProtection") is { } prot && Attr(prot, "sheet") is "1" or "true")
            throw new DocumentRejectedException("sheet_protected", $"The sheet '{info.Name}' is protected. Unprotect it in Excel first if you want me to change it.");
        var targets = edits.Select(e => { CellRef.TryParse(e.Cell, out var r); return r; }).ToList();
        if (Kid(root, "mergeCells") is { } merges)
            foreach (var m in Kids(merges, "mergeCell"))
                if (Range(Attr(m, "ref")) is { } rg)
                    foreach (var t in targets)
                        if (Inside(t, rg) && !(t.Col == rg.A.Col && t.Row == rg.A.Row))
                            throw new DocumentRejectedException("merged_cell", $"{t} is inside merged cells {Attr(m, "ref")}; only the top-left cell of a merge can hold a value.");
        foreach (var rel in pkg.Rels(info.Part).Values.Where(r => r.Is("table") && !r.External))
        {
            var table = pkg.Xml(rel.Target)?.Root;
            if (table is null || Range(Attr(table, "ref")) is not { } rg) continue;
            var headerRows = int.TryParse(Attr(table, "headerRowCount"), out var h) ? h : 1;
            foreach (var t in targets)
                if (headerRows > 0 && t.Row == rg.A.Row && Inside(t, rg))
                    throw new DocumentRejectedException("table_header", $"{t} is a column heading of the table '{Attr(table, "displayName") ?? Attr(table, "name")}'. I don't rename table columns; change it in Excel.");
        }
        if (Kid(root, "sheetData") is not { } data) return;
        foreach (var row in Kids(data, "row"))
            foreach (var c in Kids(row, "c"))
            {
                // cells located by position (no "r") would be shifted when a cell is inserted before them: refuse
                if (Attr(c, "r") is not { } r || !CellRef.TryParse(r, out var cr))
                    throw new DocumentRejectedException("unusual_layout", $"The sheet '{info.Name}' stores some cells without their address, so I won't change it safely.");
                if (Kid(c, "f") is not { } f) continue;
                var ft = Attr(f, "t");
                var isTarget = targets.Contains(cr);
                if (ft == "shared" && f.Value.Length > 0 && Attr(f, "ref") is { } sref && sref.Contains(':', StringComparison.Ordinal) && isTarget)
                    throw new DocumentRejectedException("shared_formula", $"{cr} holds a formula that other cells copy from. Changing it here could break them; change it in Excel.");
                if (ft == "array" && Range(Attr(f, "ref")) is { } arr && targets.Any(t => Inside(t, arr)))
                    throw new DocumentRejectedException("array_formula", $"{Attr(f, "ref")} is an array formula; I don't change parts of it.");
            }
        if (Kids(data, "row").Any(r => Attr(r, "r") is null))
            throw new DocumentRejectedException("unusual_layout", "This sheet is stored in an unusual way (rows without numbers), so I won't change it safely.");
    }

    private static (CellRef A, CellRef B)? Range(string? r)
    {
        if (r is null) return null;
        var p = r.Split(':');
        if (!CellRef.TryParse(p[0], out var a)) return null;
        var b = a;
        if (p.Length > 1 && !CellRef.TryParse(p[1], out b)) return null;
        return (new CellRef(Math.Min(a.Col, b.Col), Math.Min(a.Row, b.Row)), new CellRef(Math.Max(a.Col, b.Col), Math.Max(a.Row, b.Row)));
    }

    private static bool Inside(CellRef t, (CellRef A, CellRef B) r) => t.Col >= r.A.Col && t.Col <= r.B.Col && t.Row >= r.A.Row && t.Row <= r.B.Row;

    /// <summary>Builds the edited workbook. The caller must have run <see cref="Preview"/> (same checks run again here).</summary>
    public static byte[] Apply(byte[] original, IReadOnlyList<CellEdit> edits, DocumentLimits limits, CancellationToken ct, out List<string> notes)
    {
        Validate(edits);
        notes = [];
        var budget = new ReadBudget(limits, ct);
        using var pkg = SafePackage.Open(original, budget);
        var main = MainPart(pkg, "xl/workbook.xml");
        var sheets = Sheets(pkg, main);
        var replaced = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in edits.GroupBy(e => e.Sheet, StringComparer.OrdinalIgnoreCase))
        {
            if (!sheets.TryGetValue(g.Key, out var info)) throw new DocumentRejectedException("sheet_not_found", $"There's no sheet called '{g.Key}'.");
            var doc = pkg.Xml(info.Part) ?? throw new DocumentRejectedException("corrupt", $"The sheet '{info.Name}' is missing.");
            var list = g.ToList();
            CheckEditable(pkg, info, doc.Root!, list);
            foreach (var e in list) SetCell(doc.Root!, e);
            replaced[info.Part] = Serialize(doc);
        }

        // workbook: ask Excel to recalculate on open (cached results of dependent formulas are now stale)
        var wb = pkg.Xml(main)!;
        var wbRoot = wb.Root!;
        var calcPr = Kid(wbRoot, "calcPr");
        if (calcPr is null)
        {
            calcPr = new XElement(wbRoot.Name.Namespace + "calcPr");
            var anchor = wbRoot.Elements().LastOrDefault(e => e.Name.LocalName is "sheets" or "functionGroups" or "externalReferences" or "definedNames");
            if (anchor is null) wbRoot.Add(calcPr); else anchor.AddAfterSelf(calcPr);
        }
        calcPr.SetAttributeValue("fullCalcOnLoad", "1");
        replaced[main] = Serialize(wb);
        notes.Add("Formulas that depend on the changed cells will be recalculated by Excel when the file is opened; values stored in the file before then may be old.");

        // drop the calculation-chain cache (optional; Excel rebuilds it) so it can't disagree with changed formula cells
        var relsPart = RelsPathOf(main);
        string? calcChain = null;
        if (pkg.Rels(main).Values.FirstOrDefault(r => r.Is("calcChain") && !r.External) is { } cc)
        {
            calcChain = cc.Target;
            var relsDoc = pkg.Xml(relsPart)!;
            relsDoc.Root!.Elements().Where(e => ((string?)e.Attribute("Type") ?? "").EndsWith("/calcChain", StringComparison.Ordinal)).Remove();
            replaced[relsPart] = Serialize(relsDoc);
            var types = pkg.Xml("[Content_Types].xml")!;
            types.Root!.Elements().Where(e => string.Equals(((string?)e.Attribute("PartName"))?.TrimStart('/'), calcChain, StringComparison.OrdinalIgnoreCase)).Remove();
            replaced["[Content_Types].xml"] = Serialize(types);
        }

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var part in pkg.OrderedParts)
            {
                budget.Check();
                if (calcChain is not null && part.Equals(calcChain, StringComparison.OrdinalIgnoreCase)) continue;
                var bytes = replaced.TryGetValue(part, out var nb) ? nb : pkg.ReadBytes(part)!;
                var entry = zip.CreateEntry(part, CompressionLevel.Optimal);
                entry.LastWriteTime = replaced.ContainsKey(part) ? DateTimeOffset.Now : pkg.LastWrite(part);
                using var s = entry.Open();
                s.Write(bytes);
            }
        }
        return ms.ToArray();
    }

    internal static string RelsPathOf(string part)
    {
        var i = part.LastIndexOf('/');
        return i < 0 ? "_rels/" + part + ".rels" : part[..i] + "/_rels/" + part[(i + 1)..] + ".rels";
    }

    private static byte[] Serialize(XDocument doc)
    {
        using var ms = new MemoryStream();
        using (var w = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, NewLineHandling = NewLineHandling.None }))
            doc.Save(w);
        return ms.ToArray();
    }

    private static void SetCell(XElement root, CellEdit e)
    {
        var ns = root.Name.Namespace;
        CellRef.TryParse(e.Cell, out var target);
        var data = Kid(root, "sheetData");
        if (data is null)
        {
            data = new XElement(ns + "sheetData");
            var before = root.Elements().LastOrDefault(x => x.Name.LocalName is "sheetPr" or "dimension" or "sheetViews" or "sheetFormatPr" or "cols");
            if (before is null) root.AddFirst(data); else before.AddAfterSelf(data);
        }
        var row = Kids(data, "row").FirstOrDefault(r => int.TryParse(Attr(r, "r"), out var n) && n == target.Row);
        if (row is null)
        {
            row = new XElement(ns + "row", new XAttribute("r", target.Row.ToString(CultureInfo.InvariantCulture)));
            var after = Kids(data, "row").LastOrDefault(r => int.TryParse(Attr(r, "r"), out var n) && n < target.Row);
            if (after is null) data.AddFirst(row); else after.AddAfterSelf(row);
        }
        var cell = Kids(row, "c").FirstOrDefault(c => Attr(c, "r") is { } r && CellRef.TryParse(r, out var cr) && cr == target);
        if (cell is null)
        {
            cell = new XElement(ns + "c", new XAttribute("r", target.ToString()));
            var after = Kids(row, "c").LastOrDefault(c => Attr(c, "r") is { } r && CellRef.TryParse(r, out var cr) && cr.Col < target.Col);
            if (after is null) row.AddFirst(cell); else after.AddAfterSelf(cell);
            if (Attr(row, "spans") is not null) row.Attribute("spans")!.Remove(); // optional hint; may no longer cover the row
            // a new cell takes the row's style when the row has one
            if (Attr(row, "customFormat") is "1" && Attr(row, "s") is { } rs) cell.SetAttributeValue("s", rs);
        }
        cell.Elements().Where(x => x.Name.LocalName is "f" or "v" or "is").Remove();
        cell.Attribute("t")?.Remove();
        cell.Attribute("cm")?.Remove();
        cell.Attribute("vm")?.Remove();
        if (e.Formula) cell.Add(new XElement(ns + "f", Pkg.XmlSafe(e.Value.TrimStart('='))));
        else if (Xlsx.IsNumber(e.Value, out var d)) cell.Add(new XElement(ns + "v", d.ToString("R", CultureInfo.InvariantCulture)));
        else if (e.Value.Length > 0)
        {
            cell.SetAttributeValue("t", "inlineStr");
            var t = new XElement(ns + "t", Pkg.XmlSafe(e.Value));
            if (e.Value.Trim() != e.Value) t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
            cell.Add(new XElement(ns + "is", t));
        }
        if (Kid(root, "dimension") is { } dim && Range(Attr(dim, "ref")) is { } rg && !Inside(target, rg))
        {
            var a = new CellRef(Math.Min(rg.A.Col, target.Col), Math.Min(rg.A.Row, target.Row));
            var b = new CellRef(Math.Max(rg.B.Col, target.Col), Math.Max(rg.B.Row, target.Row));
            dim.SetAttributeValue("ref", a + ":" + b);
        }
    }

    /// <summary>
    /// Independent read-back of an edit: every part the edit had no reason to touch is byte-identical after decompression;
    /// in the workbook part only calcPr may differ; in edited sheets everything except the target cells (and the used-range
    /// hint) is identical; and each target cell now holds the requested value. Returns problems found (empty = verified).
    /// </summary>
    public static List<string> Verify(byte[] original, byte[] edited, IReadOnlyList<CellEdit> edits, DocumentLimits limits, CancellationToken ct)
    {
        var problems = new List<string>();
        var budget = new ReadBudget(limits, ct);
        using var a = SafePackage.Open(original, budget);
        using var b = SafePackage.Open(edited, new ReadBudget(limits, ct));
        var main = MainPart(a, "xl/workbook.xml");
        var sheets = Sheets(a, main);
        var editedParts = edits.Select(e => sheets.TryGetValue(e.Sheet, out var s) ? s.Part : "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var calcChain = a.Rels(main).Values.FirstOrDefault(r => r.Is("calcChain"))?.Target;
        var relsPart = RelsPathOf(main);
        foreach (var part in a.OrderedParts)
        {
            if (part.Equals(calcChain, StringComparison.OrdinalIgnoreCase)) { if (b.Has(part)) problems.Add("calcChain still present"); continue; }
            if (!b.Has(part)) { problems.Add("missing part " + part); continue; }
            if (editedParts.Contains(part)) continue;
            if (part.Equals(main, StringComparison.OrdinalIgnoreCase))
            {
                var x = a.Xml(part)!; var y = b.Xml(part)!;
                foreach (var d in new[] { x, y }) d.Root!.Elements().Where(e => e.Name.LocalName == "calcPr").Remove();
                if (!XNode.DeepEquals(x.Root, y.Root)) problems.Add("workbook part changed beyond recalculation settings");
                continue;
            }
            if (calcChain is not null && (part.Equals(relsPart, StringComparison.OrdinalIgnoreCase) || part == "[Content_Types].xml"))
            {
                var x = a.Xml(part)!; var y = b.Xml(part)!;
                foreach (var d in new[] { x, y })
                    d.Root!.Elements().Where(e => ((string?)e.Attribute("Type") ?? "").EndsWith("/calcChain", StringComparison.Ordinal)
                        || string.Equals(((string?)e.Attribute("PartName"))?.TrimStart('/'), calcChain, StringComparison.OrdinalIgnoreCase)).Remove();
                if (!XNode.DeepEquals(x.Root, y.Root)) problems.Add(part + " changed");
                continue;
            }
            if (!a.ReadBytes(part)!.AsSpan().SequenceEqual(b.ReadBytes(part)!)) problems.Add(part + " changed");
        }
        foreach (var part in b.OrderedParts) if (!a.Has(part)) problems.Add("unexpected new part " + part);

        foreach (var g in edits.GroupBy(e => e.Sheet, StringComparer.OrdinalIgnoreCase))
        {
            if (!sheets.TryGetValue(g.Key, out var info)) { problems.Add("sheet not found " + g.Key); continue; }
            var targets = g.Select(e => { CellRef.TryParse(e.Cell, out var r); return r; }).ToHashSet();
            var x = a.Xml(info.Part)!; var y = b.Xml(info.Part)!;
            foreach (var d in new[] { x, y })
                if (d.Descendants().Any(e => e.Name.LocalName == "c" && e.Parent?.Name.LocalName == "row" && (Attr(e, "r") is not { } rr || !CellRef.TryParse(rr, out _))))
                    problems.Add($"sheet '{info.Name}' has cells without an address, so cell positions can't be checked");
            var originalRows = Kids(Kid(x.Root!, "sheetData") ?? new XElement("x"), "row").Select(r => Attr(r, "r")).ToHashSet();
            foreach (var d in new[] { x, y })
            {
                Kid(d.Root!, "dimension")?.Remove();
                if (Kid(d.Root!, "sheetData") is not { } data) continue;
                foreach (var row in Kids(data, "row").ToList())
                {
                    Kids(row, "c").Where(c => Attr(c, "r") is { } r && CellRef.TryParse(r, out var cr) && targets.Contains(cr)).Remove();
                    row.Attribute("spans")?.Remove();
                    if (d == y && !row.Elements().Any() && !originalRows.Contains(Attr(row, "r"))) row.Remove();
                }
            }
            if (!XNode.DeepEquals(x.Root, y.Root)) problems.Add($"sheet '{info.Name}' changed outside the requested cells");
        }

        var read = DocumentReader.Read(edited, ".xlsx", limits, ct);
        // cell by computed address (row number + position when a cell has no address): every cell other than the targets
        // must read back with the same value and formula
        var before = DocumentReader.Read(original, ".xlsx", limits, ct);
        var targetKeys = edits.Select(e => e.Sheet.ToUpperInvariant() + "!" + Norm(e.Cell)).ToHashSet(StringComparer.Ordinal);
        static Dictionary<string, (string? V, string? F)> Map(DocumentExtract d, HashSet<string> skip) =>
            d.Cells.Select(c => (Key: c.Sheet.ToUpperInvariant() + "!" + c.Ref, c)).Where(k => !skip.Contains(k.Key))
             .GroupBy(k => k.Key).ToDictionary(g => g.Key, g => (g.First().c.Value, g.First().c.Formula));
        var mb = Map(before, targetKeys); var ma = Map(read, targetKeys);
        var moved = mb.Where(kv => !ma.TryGetValue(kv.Key, out var v) || v != kv.Value).Select(kv => kv.Key)
            .Concat(ma.Keys.Where(k => !mb.ContainsKey(k))).Take(5).ToList();
        if (moved.Count > 0) problems.Add("cells other than the requested ones read back differently: " + string.Join(", ", moved));
        foreach (var e in edits)
        {
            var c = read.Cells.FirstOrDefault(x => x.Sheet.Equals(e.Sheet, StringComparison.OrdinalIgnoreCase) && x.Ref.Equals(Norm(e.Cell), StringComparison.OrdinalIgnoreCase));
            var ok = e.Formula ? c?.Formula == e.Value.TrimStart('=')
                : e.Value.Length == 0 ? c is null || (c.Value ?? "").Length == 0
                : Xlsx.IsNumber(e.Value, out var d) ? c?.Value is { } v && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var got) && got == d
                : c?.Value == Pkg.XmlSafe(e.Value);
            if (!ok) problems.Add($"{e.Sheet}!{Norm(e.Cell)} reads back as '{c?.Formula ?? c?.Value}' instead of '{e.Value}'");
        }
        return problems;
    }
}
