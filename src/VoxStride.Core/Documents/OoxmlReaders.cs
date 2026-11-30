using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VoxStride.Core.Documents;

/// <summary>
/// Reads Word, Excel and PowerPoint (Open XML) packages with the .NET base library only. Elements are matched by local
/// name so transitional and strict files both work. Reading never runs anything in the file: formulas are returned as
/// text with their cached values, macros and embedded objects are only reported.
/// </summary>
public static class OoxmlReaders
{
    internal static IEnumerable<XElement> Kids(XElement e, string local) => e.Elements().Where(c => c.Name.LocalName == local);
    internal static XElement? Kid(XElement e, string local) => e.Elements().FirstOrDefault(c => c.Name.LocalName == local);
    internal static string? Attr(XElement e, string local) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == local)?.Value;
    /// <summary>The r:id style attribute (relationship id) regardless of prefix.</summary>
    internal static string? RelId(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Contains("relationships", StringComparison.Ordinal))?.Value;

    /// <summary>Descendants in document order, skipping mc:Fallback copies (they duplicate the mc:Choice content).</summary>
    internal static IEnumerable<XElement> Walk(XElement root)
    {
        foreach (var c in root.Elements())
        {
            if (c.Name.LocalName == "Fallback") continue;
            yield return c;
            foreach (var d in Walk(c)) yield return d;
        }
    }

    public static string MainPart(SafePackage pkg, string fallback)
    {
        var rels = pkg.Rels("");
        return rels.Values.FirstOrDefault(r => r.Is("officeDocument") && !r.External)?.Target ?? fallback;
    }

    // ---------------------------------------------------------------- Word

    public static void ReadDocx(SafePackage pkg, DocumentExtract x, ReadBudget budget)
    {
        var main = MainPart(pkg, "word/document.xml");
        var doc = pkg.Xml(main) ?? throw new DocumentRejectedException("corrupt", "The Word document has no main text part.");
        var rels = pkg.Rels(main);
        var headingOf = DocxHeadingStyles(pkg, rels, out var listStyles);
        var body = Walk(doc.Root!).FirstOrDefault(e => e.Name.LocalName == "body") ?? throw new DocumentRejectedException("corrupt", "The Word document has no body.");
        var st = new DocxState();
        st.ListStyles = listStyles;
        DocxContainer(body, x, budget, headingOf, st);
        if (Walk(body).Any(e => e.Name.LocalName is "ins" or "del" or "moveFrom" or "moveTo"))
        {
            x.Flags.Add("tracked-changes");
            x.Warn("The document has tracked changes: inserted text is included, deleted text is not.");
        }
        var n = 0;
        foreach (var r in rels.Values.Where(r => !r.External && (r.Is("header") || r.Is("footer"))).OrderBy(r => r.Target, StringComparer.Ordinal))
        {
            var part = pkg.Xml(r.Target);
            if (part?.Root is null) continue;
            var kind = r.Is("header") ? "header" : "footer";
            var text = string.Join("\n", Walk(part.Root).Where(e => e.Name.LocalName == "p").Select(ParaText).Where(t => t.Trim().Length > 0));
            if (text.Length > 0) x.Add(new DocBlock($"{kind} {++n}", kind, text), budget);
        }
        foreach (var r in rels.Values.Where(r => !r.External && r.Is("footnotes")))
        {
            var part = pkg.Xml(r.Target);
            if (part?.Root is null) continue;
            foreach (var fn in Kids(part.Root, "footnote"))
            {
                if (Attr(fn, "type") is { } t && t != "normal") continue;
                var text = string.Join("\n", Walk(fn).Where(e => e.Name.LocalName == "p").Select(ParaText)).Trim();
                if (text.Length > 0) x.Add(new DocBlock("footnote " + Attr(fn, "id"), "footnote", text), budget);
            }
        }
        if (rels.Values.Any(r => r.Is("comments")))
        {
            x.Flags.Add("comments");
            x.Warn("The document has reviewer comments; they are not included in the text.");
        }
        x.Warn("Word files have no fixed pages; references are paragraph and table numbers.");
    }

    private sealed class DocxState { public int Para; public int Table; public string? Section; public HashSet<string> ListStyles = []; }

    private static void DocxContainer(XElement container, DocumentExtract x, ReadBudget budget, Dictionary<string, int> headingOf, DocxState st)
    {
        foreach (var c in container.Elements())
        {
            budget.Check();
            switch (c.Name.LocalName)
            {
                case "p":
                    {
                        var text = ParaText(c);
                        st.Para++;
                        if (text.Trim().Length == 0) break;
                        var pPr = Kid(c, "pPr");
                        var styleId = pPr is null ? null : Kid(pPr, "pStyle") is { } ps ? Attr(ps, "val") : null;
                        var outline = pPr is null ? null : Kid(pPr, "outlineLvl") is { } ol && int.TryParse(Attr(ol, "val"), out var o) ? o + 1 : (int?)null;
                        var level = styleId is not null && headingOf.TryGetValue(styleId, out var lv) ? lv : outline ?? 0;
                        if (level > 0)
                        {
                            st.Section = text.Trim();
                            x.Add(new DocBlock($"para {st.Para}", "heading", text, level, st.Section), budget);
                        }
                        else
                        {
                            var list = pPr is not null && Kid(pPr, "numPr") is not null || styleId is not null && st.ListStyles.Contains(styleId);
                            x.Add(new DocBlock($"para {st.Para}", list ? "list-item" : "paragraph", text, 0, st.Section), budget);
                        }
                        break;
                    }
                case "tbl":
                    {
                        st.Table++;
                        var table = new List<List<string>>();
                        var r = 0;
                        foreach (var tr in Kids(c, "tr"))
                        {
                            r++;
                            var cells = Kids(tr, "tc").Select(tc => string.Join("\n", Walk(tc).Where(e => e.Name.LocalName == "p").Select(ParaText)).Trim()).ToList();
                            table.Add(cells);
                            x.Add(new DocBlock($"table {st.Table} row {r}", "table-row", string.Join(" | ", cells), 0, st.Section), budget);
                        }
                        x.Tables.Add(table);
                        if (Walk(c).Any(e => e.Name.LocalName == "tbl"))
                            x.Warn("A table contains another table; the inner table's text is included in its cell.");
                        break;
                    }
                case "sdt":
                    if (Kid(c, "sdtContent") is { } content) DocxContainer(content, x, budget, headingOf, st);
                    break;
                case "customXml" or "ins" or "moveTo":
                    DocxContainer(c, x, budget, headingOf, st);
                    break;
                case "AlternateContent":
                    if (Kid(c, "Choice") is { } choice) DocxContainer(choice, x, budget, headingOf, st);
                    break;
            }
        }
    }

    /// <summary>Text of one paragraph: runs, tabs and line breaks; deleted text and field codes excluded.</summary>
    internal static string ParaText(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var e in Walk(p))
        {
            switch (e.Name.LocalName)
            {
                case "t": if (!e.Ancestors().Any(a => a.Name.LocalName is "del" or "moveFrom" or "rPh")) sb.Append(e.Value); break;
                case "tab": if (e.Parent?.Name.LocalName == "r") sb.Append('\t'); break;
                case "br" or "cr": sb.Append('\n'); break;
                case "noBreakHyphen": sb.Append('-'); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>styleId → heading level, from styles.xml (built-in names are English even when ids are localised).</summary>
    private static Dictionary<string, int> DocxHeadingStyles(SafePackage pkg, Dictionary<string, Rel> rels, out HashSet<string> listStyles)
    {
        listStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ListBullet", "ListNumber", "ListParagraph" };
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 9; i++) map["Heading" + i] = i;
        map["Title"] = 1;
        var stylesPart = rels.Values.FirstOrDefault(r => r.Is("styles") && !r.External)?.Target;
        var styles = stylesPart is null ? null : pkg.Xml(stylesPart);
        if (styles?.Root is null) return map;
        foreach (var s in Kids(styles.Root, "style"))
        {
            var id = Attr(s, "styleId");
            if (id is null) continue;
            var name = Kid(s, "name") is { } n ? Attr(n, "val") ?? "" : "";
            if (name.StartsWith("List ", StringComparison.OrdinalIgnoreCase) || (Kid(s, "pPr") is { } lp && Kid(lp, "numPr") is not null)) listStyles.Add(id);
            if (name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase) && int.TryParse(name[8..], out var lv) && lv is >= 1 and <= 9) map[id] = lv;
            else if (name.Equals("Title", StringComparison.OrdinalIgnoreCase)) map[id] = 1;
            else if (Kid(s, "pPr") is { } ppr && Kid(ppr, "outlineLvl") is { } ol && int.TryParse(Attr(ol, "val"), out var o) && o is >= 0 and < 9) map[id] = o + 1;
        }
        return map;
    }

    // ---------------------------------------------------------------- Excel

    public static void ReadXlsx(SafePackage pkg, DocumentExtract x, ReadBudget budget, string? onlySheet = null)
    {
        var main = MainPart(pkg, "xl/workbook.xml");
        var wb = pkg.Xml(main) ?? throw new DocumentRejectedException("corrupt", "The workbook has no main part.");
        var rels = pkg.Rels(main);
        var shared = SharedStrings(pkg, rels, budget);
        var dateStyles = DateStyles(pkg, rels);
        if (rels.Values.Any(r => r.Is("externalLink")))
        {
            x.Flags.Add("external-links");
            x.Warn("The workbook links to other workbooks. Their values were not fetched or updated; cached values are shown.");
        }
        if (pkg.PartNames.Any(p => p.StartsWith("xl/charts/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !p.Contains("/_rels/", StringComparison.Ordinal)))
            x.Flags.Add("charts");
        var sheets = Walk(wb.Root!).Where(e => e.Name.LocalName == "sheet").ToList();
        var found = false;
        foreach (var s in sheets)
        {
            var name = Attr(s, "name") ?? "Sheet";
            x.Sheets.Add(name);
            if (Attr(s, "state") is "hidden" or "veryHidden")
            {
                x.Flags.Add("hidden-sheets");
                x.Warn($"The sheet '{name}' is hidden in Excel.");
            }
            if (onlySheet is not null && !string.Equals(name, onlySheet, StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            if (RelId(s) is not { } rid || !rels.TryGetValue(rid, out var rel) || rel.External) { x.Warn($"The sheet '{name}' couldn't be found inside the file."); x.Complete = false; continue; }
            if (!rel.Is("worksheet"))
            {
                x.Warn($"'{name}' is a chart or macro sheet; it has no cells to read.");
                continue;
            }
            var sheet = pkg.ReadBytes(rel.Target);
            if (sheet is null) { x.Warn($"The sheet '{name}' is missing from the file."); x.Complete = false; continue; }
            ReadSheet(name, sheet, shared, dateStyles, x, budget);
        }
        if (onlySheet is not null && !found) throw new DocumentRejectedException("sheet_not_found", $"There's no sheet called '{onlySheet}'. Sheets: {string.Join(", ", x.Sheets)}.");
    }

    private static List<string> SharedStrings(SafePackage pkg, Dictionary<string, Rel> rels, ReadBudget budget)
    {
        var list = new List<string>();
        var part = rels.Values.FirstOrDefault(r => r.Is("sharedStrings") && !r.External)?.Target;
        var bytes = part is null ? null : pkg.ReadBytes(part);
        if (bytes is null) return list;
        // streamed one <si> at a time (a shared-strings part can be as large as the sheets)
        using var r = SafeXml.StreamReader(bytes, budget.Limits.MaxXmlDepth);
        try
        {
            r.MoveToContent();
            while (!r.EOF)
            {
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "si")
                {
                    if ((list.Count & 4095) == 0) budget.Check();
                    var si = (XElement)XNode.ReadFrom(r);
                    list.Add(string.Concat(Walk(si).Where(e => e.Name.LocalName == "t" && e.Parent?.Name.LocalName != "rPh").Select(e => e.Value)));
                    continue;
                }
                r.Read();
            }
        }
        catch (XmlException) { throw new DocumentRejectedException("corrupt", "The workbook's shared text is damaged."); }
        return list;
    }

    /// <summary>Cell style indexes whose number format is a date, so serial numbers can be shown as dates.</summary>
    private static HashSet<int> DateStyles(SafePackage pkg, Dictionary<string, Rel> rels)
    {
        var set = new HashSet<int>();
        var part = rels.Values.FirstOrDefault(r => r.Is("styles") && !r.External)?.Target;
        var doc = part is null ? null : pkg.Xml(part);
        if (doc?.Root is null) return set;
        var custom = new Dictionary<int, string>();
        if (Kid(doc.Root, "numFmts") is { } nf)
            foreach (var f in Kids(nf, "numFmt"))
                if (int.TryParse(Attr(f, "numFmtId"), out var id)) custom[id] = Attr(f, "formatCode") ?? "";
        if (Kid(doc.Root, "cellXfs") is not { } xfs) return set;
        var i = 0;
        foreach (var xf in Kids(xfs, "xf"))
        {
            if (int.TryParse(Attr(xf, "numFmtId"), out var id) && (id is >= 14 and <= 22 or >= 45 and <= 47 || custom.TryGetValue(id, out var code) && IsDateFormat(code)))
                set.Add(i);
            i++;
        }
        return set;
    }

    internal static bool IsDateFormat(string code)
    {
        var s = new StringBuilder();
        var inQuote = false;
        for (var i = 0; i < code.Length; i++)
        {
            var ch = code[i];
            if (ch == '"') { inQuote = !inQuote; continue; }
            if (inQuote) continue;
            if (ch == '\\') { i++; continue; }
            if (ch == '[') { var end = code.IndexOf(']', i); if (end < 0) break; i = end; continue; }
            s.Append(char.ToLowerInvariant(ch));
        }
        var t = s.ToString();
        return !t.Contains("general", StringComparison.Ordinal) && !t.Contains('0') && !t.Contains('#') && t.IndexOfAny(['y', 'd', 'm', 'h', 's']) >= 0;
    }

    /// <summary>
    /// Streams one worksheet: rows and cells are read one at a time with an XmlReader (only one small cell element is
    /// built at a time), so a large sheet does not become a large in-memory tree.
    /// </summary>
    private static void ReadSheet(string name, byte[] part, List<string> shared, HashSet<int> dateStyles, DocumentExtract x, ReadBudget budget)
    {
        var masters = new Dictionary<string, (string Formula, int Row, int Col)>(StringComparer.Ordinal);
        var rowIndex = 0;
        int col = 0, firstCol = -1, lastCol = -1;
        var parts = new List<string>();
        void Flush()
        {
            if (parts.Count > 0)
                x.Add(new DocBlock($"{SheetRefName(name)}!{CellRef.Name(firstCol, rowIndex)}:{CellRef.Name(lastCol, rowIndex)}", "row", string.Join(" | ", parts), 0, name), budget);
            parts.Clear(); firstCol = lastCol = -1;
        }
        using var r = SafeXml.StreamReader(part, budget.Limits.MaxXmlDepth);
        var steps = 0;
        try
        {
            r.MoveToContent();
            while (!r.EOF)
            {
                if ((++steps & 1023) == 0) budget.Check();
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "row")
                {
                    Flush();
                    rowIndex = int.TryParse(r.GetAttribute("r"), out var rr) && rr is >= 1 and <= CellRef.MaxRow ? rr : rowIndex + 1;
                    col = -1;
                    r.Read();
                    continue;
                }
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "c")
                {
                    if (x.Cells.Count >= budget.Limits.MaxCells)
                    {
                        x.Truncated = true; x.Complete = false;
                        x.Warn("The workbook is very large; only the first part of it was read.");
                        return;
                    }
                    var c = (XElement)XNode.ReadFrom(r);
                    var refText = Attr(c, "r");
                    if (refText is not null && CellRef.TryParse(refText, out var parsed)) { col = parsed.Col; rowIndex = parsed.Row; }
                    else col++;
                    Cell(name, c, rowIndex, col, shared, dateStyles, masters, x, parts, ref firstCol, ref lastCol);
                    continue;
                }
                r.Read();
            }
        }
        catch (XmlException) { throw new DocumentRejectedException("corrupt", $"The sheet '{name}' is damaged (it isn't valid XML)."); }
        Flush();
    }

    private static void Cell(string name, XElement c, int rowIndex, int col, List<string> shared, HashSet<int> dateStyles,
        Dictionary<string, (string Formula, int Row, int Col)> masters, DocumentExtract x, List<string> parts, ref int firstCol, ref int lastCol)
    {
        if (col < 0 || col > CellRef.MaxCol) return;
        var cellRef = CellRef.Name(col, rowIndex);
        var t = Attr(c, "t") ?? "n";
        var v = Kid(c, "v")?.Value;
        if (v is { Length: 0 }) v = null; // formula written without a stored result
        string? value = t switch
        {
            "s" => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var si) && si >= 0 && si < shared.Count ? shared[si] : null,
            "inlineStr" => Kid(c, "is") is { } inl ? string.Concat(Walk(inl).Where(e => e.Name.LocalName == "t" && e.Parent?.Name.LocalName != "rPh").Select(e => e.Value)) : null,
            "b" => v == "1" ? "TRUE" : v == "0" ? "FALSE" : v,
            _ => v,
        };
        if (t == "s" && value is null && v is not null) { x.Warn("Some text cells point to missing shared text; they're shown empty."); x.Complete = false; }
        string? formula = null;
        if (Kid(c, "f") is { } f)
        {
            var ft = Attr(f, "t");
            if (f.Value.Length > 0) formula = f.Value;
            if (ft == "shared" && Attr(f, "si") is { } si2)
            {
                if (f.Value.Length > 0) { if (masters.Count < 100_000) masters[si2] = (f.Value, rowIndex, col); }
                else if (masters.TryGetValue(si2, out var m)) formula = FormulaText.Shift(m.Formula, rowIndex - m.Row, col - m.Col);
            }
            if (formula is not null && FormulaPolicy.IsRisky(formula))
            {
                x.Flags.Add("risky-formulas");
                x.Warn("Some formulas call outside programs, web services or other files. They were not calculated; only stored values are shown.");
            }
        }
        string? display = null;
        if (t == "n" && value is not null && int.TryParse(Attr(c, "s"), out var style) && dateStyles.Contains(style)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 0 and < 2_958_466)
            display = DateTime.FromOADate(serial).ToString(serial % 1 == 0 ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (value is null && formula is null) return;
        x.Cells.Add(new SheetCell(name, cellRef, t, value, formula, display));
        if (firstCol < 0) firstCol = col;
        lastCol = col;
        var shown = display ?? value ?? "";
        parts.Add(formula is null ? $"{cellRef}: {shown}" : $"{cellRef}: ={formula} → {(value is null ? "(no stored value)" : shown)}");
    }

    internal static string SheetRefName(string name) =>
        name.Length > 0 && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_') && !char.IsDigit(name[0]) ? name : "'" + name.Replace("'", "''") + "'";

    // ---------------------------------------------------------------- PowerPoint

    public static void ReadPptx(SafePackage pkg, DocumentExtract x, ReadBudget budget)
    {
        var main = MainPart(pkg, "ppt/presentation.xml");
        var pres = pkg.Xml(main) ?? throw new DocumentRejectedException("corrupt", "The presentation has no main part.");
        var rels = pkg.Rels(main);
        var ids = Walk(pres.Root!).Where(e => e.Name.LocalName == "sldId").Select(RelId).ToList();
        var n = 0;
        foreach (var rid in ids)
        {
            n++;
            budget.Check();
            if (rid is null || !rels.TryGetValue(rid, out var rel) || rel.External) { x.Warn($"Slide {n} couldn't be found inside the file."); x.Complete = false; continue; }
            var slide = pkg.Xml(rel.Target);
            if (slide?.Root is null) { x.Warn($"Slide {n} is missing from the file."); x.Complete = false; continue; }
            if (Attr(slide.Root, "show") is "0" or "false") { x.Flags.Add("hidden-slides"); x.Warn($"Slide {n} is hidden in the slide show."); }
            SlideText(slide.Root, $"slide {n}", x, budget, notes: false);
            var srels = pkg.Rels(rel.Target);
            if (srels.Values.FirstOrDefault(r => r.Is("notesSlide") && !r.External) is { } nr && pkg.Xml(nr.Target)?.Root is { } notes)
                SlideText(notes, $"slide {n} notes", x, budget, notes: true);
        }
        x.SlideCount = n;
    }

    private static void SlideText(XElement root, string reference, DocumentExtract x, ReadBudget budget, bool notes)
    {
        foreach (var e in Walk(root))
        {
            if (e.Name.LocalName == "sp")
            {
                var ph = Walk(e).FirstOrDefault(d => d.Name.LocalName == "ph");
                var type = ph is null ? null : Attr(ph, "type");
                if (type is "sldNum" or "dt" or "ftr" or "hdr" or "sldImg") continue;
                if (notes && ph is not null && type is not ("body" or null)) continue;
                if (Kid(e, "txBody") is not { } body) continue;
                var text = DrawingText(body);
                if (text.Trim().Length == 0) continue;
                var kind = notes ? "notes" : type is "title" or "ctrTitle" ? "slide-title" : "slide-text";
                x.Add(new DocBlock(reference, kind, text, kind == "slide-title" ? 1 : 0), budget);
            }
            else if (e.Name.LocalName == "tbl" && !notes)
            {
                var table = Kids(e, "tr").Select(tr => Kids(tr, "tc").Select(tc => DrawingText(tc).Trim()).ToList()).ToList();
                x.Tables.Add(table);
                var r = 0;
                foreach (var row in table) x.Add(new DocBlock($"{reference} table row {++r}", "table-row", string.Join(" | ", row)), budget);
            }
        }
    }

    internal static string DrawingText(XElement body) =>
        string.Join("\n", Walk(body).Where(e => e.Name.LocalName == "p" && e.Name.NamespaceName.Contains("drawingml", StringComparison.Ordinal))
            .Select(p => string.Concat(p.Elements().Select(r => r.Name.LocalName switch
            {
                "r" or "fld" => string.Concat(Kids(r, "t").Select(t => t.Value)),
                "br" => "\n",
                _ => "",
            }))));
}
