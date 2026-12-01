using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Documents;

/// <summary>What a writer put into a document, so the tool can verify the written file by parsing it back.</summary>
public sealed record ExpectedBlock(string Kind, string Text, int Level = 0);

internal static class Pkg
{
    public static void Add(ZipArchive zip, string name, string content)
    {
        using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    public static string Esc(string s) => SecurityElement.Escape(XmlSafe(s));

    /// <summary>Removes characters XML 1.0 does not allow (control characters, U+FFFE/U+FFFF, lone surrogates).</summary>
    public static string XmlSafe(string s)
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
            if (ch is '\t' or '\n' or '\r' || ch >= ' ' && ch <= '퟿' || ch >= '' && ch <= '�') sb.Append(ch);
        }
        return sb.ToString();
    }

    public const string Xml = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""";
    public const string RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    public const string OfficeRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
}

/// <summary>
/// Dependency-free Word (.docx) writer from simple structured text: "# ", "## ", "### " headings, "- " bullets,
/// "| a | b |" tables (a "|---|" line marks the header row) and plain paragraphs; **bold** spans inside lines.
/// </summary>
public static partial class DocxWriter
{
    public static (byte[] Bytes, List<ExpectedBlock> Expected) Build(string text, string? title = null)
    {
        var body = new StringBuilder();
        var expected = new List<ExpectedBlock>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (!string.IsNullOrWhiteSpace(title))
        {
            body.Append(Para(title.Trim(), "Title"));
            expected.Add(new ExpectedBlock("heading", title.Trim(), 1));
        }
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.Trim().Length == 0) continue;
            if (line.TrimStart().StartsWith('|'))
            {
                var rows = new List<List<string>>();
                var headerRows = 0;
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++)
                {
                    var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList();
                    if (cells.All(c => SeparatorCell().IsMatch(c))) { headerRows = rows.Count; continue; }
                    rows.Add(cells);
                }
                i--;
                var cols = rows.Max(r => r.Count);
                foreach (var r in rows) while (r.Count < cols) r.Add("");
                body.Append(Table(rows, headerRows));
                expected.AddRange(rows.Select(r => new ExpectedBlock("table-row", string.Join(" | ", r.Select(Plain)))));
                continue;
            }
            var m = HeadingLine().Match(line);
            if (m.Success)
            {
                var level = Math.Min(3, m.Groups[1].Value.Length);
                var h = m.Groups[2].Value.Trim();
                body.Append(Para(h, "Heading" + level));
                expected.Add(new ExpectedBlock("heading", Plain(h), level));
            }
            else if (BulletLine().Match(line) is { Success: true } b)
            {
                body.Append(Para(b.Groups[1].Value.Trim(), "ListBullet", bullet: true));
                expected.Add(new ExpectedBlock("list-item", Plain(b.Groups[1].Value.Trim())));
            }
            else
            {
                body.Append(Para(line.Trim(), null));
                expected.Add(new ExpectedBlock("paragraph", Plain(line.Trim())));
            }
        }
        if (expected.Count == 0) throw new ArgumentException("There is no text for the document.");

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Pkg.Add(zip, "[Content_Types].xml", Pkg.Xml + """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/><Override PartName="/word/numbering.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>""");
            Pkg.Add(zip, "_rels/.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>""");
            Pkg.Add(zip, "docProps/core.xml", Pkg.Xml + $"""<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title>{Pkg.Esc(title ?? "")}</dc:title><dc:creator>VoxStride</dc:creator><dcterms:created xsi:type="dcterms:W3CDTF">{DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}</dcterms:created></cp:coreProperties>""");
            Pkg.Add(zip, "word/_rels/document.xml.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/styles" Target="styles.xml"/><Relationship Id="rId2" Type="{Pkg.OfficeRel}/numbering" Target="numbering.xml"/></Relationships>""");
            Pkg.Add(zip, "word/document.xml", Pkg.Xml + $"""<w:document xmlns:w="{W}" xmlns:r="{Pkg.OfficeRel}"><w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="708" w:footer="708" w:gutter="0"/></w:sectPr></w:body></w:document>""");
            Pkg.Add(zip, "word/styles.xml", Styles);
            Pkg.Add(zip, "word/numbering.xml", Pkg.Xml + $"""<w:numbering xmlns:w="{W}"><w:abstractNum w:abstractNumId="0"><w:multiLevelType w:val="hybridMultilevel"/><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="bullet"/><w:lvlText w:val="•"/><w:lvlJc w:val="left"/><w:pPr><w:ind w:left="720" w:hanging="360"/></w:pPr></w:lvl></w:abstractNum><w:num w:numId="1"><w:abstractNumId w:val="0"/></w:num></w:numbering>""");
        }
        return (ms.ToArray(), expected);
    }

    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static readonly string Styles = Pkg.Xml + $"""<w:styles xmlns:w="{W}"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="Calibri" w:cs="Calibri"/><w:sz w:val="22"/><w:szCs w:val="22"/><w:lang w:val="en-US"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="160" w:line="264" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>""" +
        """<w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/><w:qFormat/></w:style>""" +
        """<w:style w:type="paragraph" w:styleId="Title"><w:name w:val="Title"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/><w:pPr><w:spacing w:after="240"/><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:rFonts w:ascii="Calibri Light" w:hAnsi="Calibri Light"/><w:color w:val="1F3864"/><w:sz w:val="52"/><w:szCs w:val="52"/></w:rPr></w:style>""" +
        """<w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/><w:pPr><w:keepNext/><w:spacing w:before="360" w:after="120"/><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:b/><w:color w:val="2F5496"/><w:sz w:val="32"/><w:szCs w:val="32"/></w:rPr></w:style>""" +
        """<w:style w:type="paragraph" w:styleId="Heading2"><w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/><w:pPr><w:keepNext/><w:spacing w:before="240" w:after="80"/><w:outlineLvl w:val="1"/></w:pPr><w:rPr><w:b/><w:color w:val="2F5496"/><w:sz w:val="26"/><w:szCs w:val="26"/></w:rPr></w:style>""" +
        """<w:style w:type="paragraph" w:styleId="Heading3"><w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/><w:pPr><w:keepNext/><w:spacing w:before="200" w:after="60"/><w:outlineLvl w:val="2"/></w:pPr><w:rPr><w:b/><w:color w:val="1F3864"/><w:sz w:val="24"/><w:szCs w:val="24"/></w:rPr></w:style>""" +
        """<w:style w:type="paragraph" w:styleId="ListBullet"><w:name w:val="List Bullet"/><w:basedOn w:val="Normal"/><w:pPr><w:numPr><w:numId w:val="1"/></w:numPr><w:spacing w:after="60"/></w:pPr></w:style>""" +
        """<w:style w:type="table" w:styleId="TableGrid"><w:name w:val="Table Grid"/><w:tblPr><w:tblBorders><w:top w:val="single" w:sz="4" w:space="0" w:color="8EAADB"/><w:left w:val="single" w:sz="4" w:space="0" w:color="8EAADB"/><w:bottom w:val="single" w:sz="4" w:space="0" w:color="8EAADB"/><w:right w:val="single" w:sz="4" w:space="0" w:color="8EAADB"/><w:insideH w:val="single" w:sz="4" w:space="0" w:color="8EAADB"/><w:insideV w:val="single" w:sz="4" w:space="0" w:color="8EAADB"/></w:tblBorders><w:tblCellMar><w:left w:w="108" w:type="dxa"/><w:right w:w="108" w:type="dxa"/></w:tblCellMar></w:tblPr></w:style></w:styles>""";

    private static string Para(string text, string? style, bool bullet = false)
    {
        var sb = new StringBuilder("<w:p>");
        if (style is not null) sb.Append("<w:pPr><w:pStyle w:val=\"").Append(style).Append("\"/>").Append(bullet ? "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>" : "").Append("</w:pPr>");
        sb.Append(Runs(text, false));
        return sb.Append("</w:p>").ToString();
    }

    private static string Runs(string text, bool bold)
    {
        var sb = new StringBuilder();
        var parts = text.Split("**");
        if (parts.Length % 2 == 0) parts = [text]; // unbalanced **: keep the literal text
        for (var k = 0; k < parts.Length; k++)
        {
            var t = parts[k];
            if (t.Length == 0) continue;
            var b = bold || k % 2 == 1;
            sb.Append("<w:r>").Append(b ? "<w:rPr><w:b/></w:rPr>" : "").Append("<w:t xml:space=\"preserve\">").Append(Pkg.Esc(t)).Append("</w:t></w:r>");
        }
        return sb.ToString();
    }

    /// <summary>The visible text of a line once **bold** markers are applied.</summary>
    internal static string Plain(string text) => text.Split("**").Length % 2 == 1 ? text.Replace("**", "", StringComparison.Ordinal) : text;

    private static string Table(List<List<string>> rows, int headerRows)
    {
        var cols = rows[0].Count;
        var width = 9000 / Math.Max(1, cols);
        var sb = new StringBuilder("<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/><w:tblW w:w=\"5000\" w:type=\"pct\"/></w:tblPr><w:tblGrid>");
        for (var c = 0; c < cols; c++) sb.Append(CultureInfo.InvariantCulture, $"<w:gridCol w:w=\"{width}\"/>");
        sb.Append("</w:tblGrid>");
        for (var r = 0; r < rows.Count; r++)
        {
            var header = r < headerRows;
            sb.Append("<w:tr>").Append(header ? "<w:trPr><w:tblHeader/></w:trPr>" : "");
            foreach (var cell in rows[r])
            {
                sb.Append(CultureInfo.InvariantCulture, $"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>").Append(header ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"D9E2F3\"/>" : "").Append("</w:tcPr><w:p><w:pPr><w:spacing w:after=\"0\"/></w:pPr>")
                  .Append(Runs(cell, header)).Append("</w:p></w:tc>");
            }
            sb.Append("</w:tr>");
        }
        return sb.Append("</w:tbl><w:p/>").ToString(); // empty paragraph: space after the table
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingLine();
    [GeneratedRegex(@"^\s*[-*•]\s+(.+)$")]
    private static partial Regex BulletLine();
    [GeneratedRegex(@"^:?-{3,}:?$")]
    private static partial Regex SeparatorCell();
}

public sealed record SlideSpec(string Title, IReadOnlyList<string> Bullets, string? Notes);

/// <summary>Dependency-free PowerPoint (.pptx) writer: 16:9 title-and-content slides with optional speaker notes.</summary>
public static class PptxWriter
{
    private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>Most bullets, and most bullet characters, one content box holds at the master's 20 pt body size
    /// (checked by the B30 layout checker); longer content continues on the next slide instead of overflowing.</summary>
    public const int MaxBulletsPerSlide = 6;
    public const int MaxBulletCharsPerSlide = 480;

    /// <summary>Splits a slide whose bullets would overflow its box into "Title (1/2)", "Title (2/2)" … in order; notes
    /// stay with the first part. Nothing is dropped or reordered.</summary>
    public static IReadOnlyList<SlideSpec> Paginate(IReadOnlyList<SlideSpec> slides)
    {
        var result = new List<SlideSpec>();
        foreach (var s in slides)
        {
            var bullets = s.Bullets.Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
            var parts = new List<List<string>>();
            var cur = new List<string>();
            var chars = 0;
            foreach (var b in bullets)
            {
                if (cur.Count > 0 && (cur.Count >= MaxBulletsPerSlide || chars + b.Length > MaxBulletCharsPerSlide)) { parts.Add(cur); cur = []; chars = 0; }
                cur.Add(b); chars += b.Length;
            }
            if (cur.Count > 0 || parts.Count == 0) parts.Add(cur);
            if (parts.Count == 1) { result.Add(s); continue; }
            var title = s.Title.Trim();
            for (var p = 0; p < parts.Count; p++)
                result.Add(new SlideSpec(string.Create(CultureInfo.InvariantCulture, $"{title} ({p + 1}/{parts.Count})").TrimStart(), parts[p], p == 0 ? s.Notes : null));
        }
        return result;
    }

    public static (byte[] Bytes, List<ExpectedBlock> Expected) Build(IReadOnlyList<SlideSpec> slides)
    {
        if (slides.Count == 0) throw new ArgumentException("A presentation needs at least one slide.");
        slides = Paginate(slides);
        var expected = new List<ExpectedBlock>();
        var anyNotes = slides.Any(s => !string.IsNullOrWhiteSpace(s.Notes));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var ct = new StringBuilder("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/><Override PartName="/ppt/slideMasters/slideMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"/><Override PartName="/ppt/slideLayouts/slideLayout1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml"/><Override PartName="/ppt/theme/theme1.xml" ContentType="application/vnd.openxmlformats-officedocument.theme+xml"/>""");
            if (anyNotes) ct.Append("""<Override PartName="/ppt/notesMasters/notesMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.notesMaster+xml"/><Override PartName="/ppt/theme/theme2.xml" ContentType="application/vnd.openxmlformats-officedocument.theme+xml"/>""");
            for (var i = 1; i <= slides.Count; i++)
            {
                ct.Append(CultureInfo.InvariantCulture, $"""<Override PartName="/ppt/slides/slide{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>""");
                if (!string.IsNullOrWhiteSpace(slides[i - 1].Notes)) ct.Append(CultureInfo.InvariantCulture, $"""<Override PartName="/ppt/notesSlides/notesSlide{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml"/>""");
            }
            Pkg.Add(zip, "[Content_Types].xml", Pkg.Xml + ct + "</Types>");
            Pkg.Add(zip, "_rels/.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/officeDocument" Target="ppt/presentation.xml"/></Relationships>""");

            var presRels = new StringBuilder($"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/slideMaster" Target="slideMasters/slideMaster1.xml"/><Relationship Id="rId2" Type="{Pkg.OfficeRel}/theme" Target="theme/theme1.xml"/>""");
            if (anyNotes) presRels.Append($"""<Relationship Id="rId3" Type="{Pkg.OfficeRel}/notesMaster" Target="notesMasters/notesMaster1.xml"/>""");
            var ids = new StringBuilder();
            for (var i = 1; i <= slides.Count; i++)
            {
                presRels.Append(CultureInfo.InvariantCulture, $"""<Relationship Id="rId{i + 10}" Type="{Pkg.OfficeRel}/slide" Target="slides/slide{i}.xml"/>""");
                ids.Append(CultureInfo.InvariantCulture, $"""<p:sldId id="{255 + i}" r:id="rId{i + 10}"/>""");
            }
            Pkg.Add(zip, "ppt/_rels/presentation.xml.rels", Pkg.Xml + presRels + "</Relationships>");
            Pkg.Add(zip, "ppt/presentation.xml", Pkg.Xml + $"""<p:presentation xmlns:a="{A}" xmlns:r="{Pkg.OfficeRel}" xmlns:p="{P}" saveSubsetFonts="1"><p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="rId1"/></p:sldMasterIdLst>""" +
                (anyNotes ? """<p:notesMasterIdLst><p:notesMasterId r:id="rId3"/></p:notesMasterIdLst>""" : "") +
                $"""<p:sldIdLst>{ids}</p:sldIdLst><p:sldSz cx="12192000" cy="6858000"/><p:notesSz cx="6858000" cy="9144000"/><p:defaultTextStyle><a:defPPr><a:defRPr lang="en-US"/></a:defPPr></p:defaultTextStyle></p:presentation>""");
            Pkg.Add(zip, "ppt/theme/theme1.xml", Theme);
            Pkg.Add(zip, "ppt/slideMasters/slideMaster1.xml", Master);
            Pkg.Add(zip, "ppt/slideMasters/_rels/slideMaster1.xml.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/slideLayout" Target="../slideLayouts/slideLayout1.xml"/><Relationship Id="rId2" Type="{Pkg.OfficeRel}/theme" Target="../theme/theme1.xml"/></Relationships>""");
            Pkg.Add(zip, "ppt/slideLayouts/slideLayout1.xml", Layout);
            Pkg.Add(zip, "ppt/slideLayouts/_rels/slideLayout1.xml.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/slideMaster" Target="../slideMasters/slideMaster1.xml"/></Relationships>""");
            if (anyNotes)
            {
                Pkg.Add(zip, "ppt/theme/theme2.xml", Theme);
                Pkg.Add(zip, "ppt/notesMasters/notesMaster1.xml", NotesMaster);
                Pkg.Add(zip, "ppt/notesMasters/_rels/notesMaster1.xml.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/theme" Target="../theme/theme2.xml"/></Relationships>""");
            }
            for (var i = 1; i <= slides.Count; i++)
            {
                var s = slides[i - 1];
                var title = s.Title.Trim();
                var bullets = s.Bullets.Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
                if (title.Length > 0) expected.Add(new ExpectedBlock("slide-title", title, i));
                if (bullets.Count > 0) expected.Add(new ExpectedBlock("slide-text", string.Join("\n", bullets), i));
                var hasNotes = !string.IsNullOrWhiteSpace(s.Notes);
                Pkg.Add(zip, $"ppt/slides/slide{i}.xml", Slide(title, bullets));
                Pkg.Add(zip, $"ppt/slides/_rels/slide{i}.xml.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/slideLayout" Target="../slideLayouts/slideLayout1.xml"/>""" +
                    (hasNotes ? $"""<Relationship Id="rId2" Type="{Pkg.OfficeRel}/notesSlide" Target="../notesSlides/notesSlide{i}.xml"/>""" : "") + "</Relationships>");
                if (hasNotes)
                {
                    var notes = s.Notes!.Trim();
                    expected.Add(new ExpectedBlock("notes", notes, i));
                    Pkg.Add(zip, $"ppt/notesSlides/notesSlide{i}.xml", NotesSlide(notes));
                    Pkg.Add(zip, $"ppt/notesSlides/_rels/notesSlide{i}.xml.rels", Pkg.Xml + $"""<Relationships xmlns="{Pkg.RelNs}"><Relationship Id="rId1" Type="{Pkg.OfficeRel}/notesMaster" Target="../notesMasters/notesMaster1.xml"/><Relationship Id="rId2" Type="{Pkg.OfficeRel}/slide" Target="../slides/slide{i}.xml"/></Relationships>""");
                }
            }
        }
        return (ms.ToArray(), expected);
    }

    private const string GroupStart = """<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/><a:chOff x="0" y="0"/><a:chExt cx="0" cy="0"/></a:xfrm></p:grpSpPr>""";

    private static string Shape(int id, string name, string ph, string? xfrm, string paragraphs) =>
        $"""<p:sp><p:nvSpPr><p:cNvPr id="{id}" name="{name}"/><p:cNvSpPr><a:spLocks noGrp="1"/></p:cNvSpPr><p:nvPr>{ph}</p:nvPr></p:nvSpPr><p:spPr>{xfrm}</p:spPr><p:txBody><a:bodyPr/><a:lstStyle/>{paragraphs}</p:txBody></p:sp>""";

    private static string Paras(IEnumerable<string> lines) =>
        string.Concat(lines.Select(l => $"""<a:p><a:r><a:rPr lang="en-US" dirty="0"/><a:t>{Pkg.Esc(l)}</a:t></a:r></a:p>"""));

    private static string Slide(string title, List<string> bullets) =>
        Pkg.Xml + $"""<p:sld xmlns:a="{A}" xmlns:r="{Pkg.OfficeRel}" xmlns:p="{P}"><p:cSld><p:spTree>{GroupStart}""" +
        Shape(2, "Title 1", """<p:ph type="title"/>""", null, title.Length > 0 ? Paras([title]) : "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>") +
        (bullets.Count > 0 ? Shape(3, "Content 2", """<p:ph idx="1"/>""", null, Paras(bullets)) : "") +
        """</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>""";

    private static string NotesSlide(string notes) =>
        Pkg.Xml + $"""<p:notes xmlns:a="{A}" xmlns:r="{Pkg.OfficeRel}" xmlns:p="{P}"><p:cSld><p:spTree>{GroupStart}""" +
        Shape(2, "Slide Image Placeholder 1", """<p:ph type="sldImg"/>""", null, "") .Replace("<p:txBody><a:bodyPr/><a:lstStyle/></p:txBody>", "", StringComparison.Ordinal) +
        Shape(3, "Notes Placeholder 2", """<p:ph type="body" idx="1"/>""", null, Paras(notes.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))) +
        """</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:notes>""";

    private const string ClrMap = """<p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/>""";

    private static readonly string Master = Pkg.Xml + $"""<p:sldMaster xmlns:a="{A}" xmlns:r="{Pkg.OfficeRel}" xmlns:p="{P}"><p:cSld><p:bg><p:bgRef idx="1001"><a:schemeClr val="bg1"/></p:bgRef></p:bg><p:spTree>{GroupStart}""" +
        Shape(2, "Title Placeholder 1", """<p:ph type="title"/>""", """<a:xfrm><a:off x="838200" y="365125"/><a:ext cx="10515600" cy="1325563"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom>""", "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>") +
        Shape(3, "Text Placeholder 2", """<p:ph type="body" idx="1"/>""", """<a:xfrm><a:off x="838200" y="1825625"/><a:ext cx="10515600" cy="4351338"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom>""", "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>") +
        $"""</p:spTree></p:cSld>{ClrMap}<p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst><p:txStyles>""" +
        """<p:titleStyle><a:lvl1pPr algn="l"><a:defRPr sz="4000" b="1"><a:solidFill><a:schemeClr val="tx2"/></a:solidFill><a:latin typeface="+mj-lt"/></a:defRPr></a:lvl1pPr></p:titleStyle>""" +
        """<p:bodyStyle><a:lvl1pPr marL="342900" indent="-342900"><a:buFont typeface="Arial"/><a:buChar char="•"/><a:defRPr sz="2400"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:latin typeface="+mn-lt"/></a:defRPr></a:lvl1pPr></p:bodyStyle>""" +
        """<p:otherStyle><a:lvl1pPr><a:defRPr sz="1800"/></a:lvl1pPr></p:otherStyle></p:txStyles></p:sldMaster>""";

    private static readonly string Layout = Pkg.Xml + $"""<p:sldLayout xmlns:a="{A}" xmlns:r="{Pkg.OfficeRel}" xmlns:p="{P}" type="obj" preserve="1"><p:cSld name="Title and Content"><p:spTree>{GroupStart}""" +
        Shape(2, "Title 1", """<p:ph type="title"/>""", null, "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>") +
        Shape(3, "Content Placeholder 2", """<p:ph idx="1"/>""", null, "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>") +
        """</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>""";

    private static readonly string NotesMaster = Pkg.Xml + $"""<p:notesMaster xmlns:a="{A}" xmlns:r="{Pkg.OfficeRel}" xmlns:p="{P}"><p:cSld><p:spTree>{GroupStart}""" +
        Shape(2, "Notes Placeholder 1", """<p:ph type="body" idx="1"/>""", """<a:xfrm><a:off x="685800" y="4400550"/><a:ext cx="5486400" cy="3600450"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom>""", "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>") +
        $"""</p:spTree></p:cSld>{ClrMap}</p:notesMaster>""";

    private static readonly string Theme = Pkg.Xml + $"""<a:theme xmlns:a="{A}" name="VoxStride"><a:themeElements><a:clrScheme name="VoxStride"><a:dk1><a:sysClr val="windowText" lastClr="000000"/></a:dk1><a:lt1><a:sysClr val="window" lastClr="FFFFFF"/></a:lt1><a:dk2><a:srgbClr val="1F3864"/></a:dk2><a:lt2><a:srgbClr val="E7E6E6"/></a:lt2><a:accent1><a:srgbClr val="4472C4"/></a:accent1><a:accent2><a:srgbClr val="ED7D31"/></a:accent2><a:accent3><a:srgbClr val="A5A5A5"/></a:accent3><a:accent4><a:srgbClr val="FFC000"/></a:accent4><a:accent5><a:srgbClr val="5B9BD5"/></a:accent5><a:accent6><a:srgbClr val="70AD47"/></a:accent6><a:hlink><a:srgbClr val="0563C1"/></a:hlink><a:folHlink><a:srgbClr val="954F72"/></a:folHlink></a:clrScheme>""" +
        """<a:fontScheme name="VoxStride"><a:majorFont><a:latin typeface="Calibri Light"/><a:ea typeface=""/><a:cs typeface=""/></a:majorFont><a:minorFont><a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont></a:fontScheme>""" +
        """<a:fmtScheme name="VoxStride"><a:fillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:fillStyleLst><a:lnStyleLst><a:ln w="6350"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="12700"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="19050"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln></a:lnStyleLst><a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst><a:bgFillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>""";
}
