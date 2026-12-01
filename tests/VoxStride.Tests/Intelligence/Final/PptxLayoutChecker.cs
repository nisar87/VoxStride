using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>
/// Independent readability check of a .pptx slide layout (B30), written from the ECMA-376 PresentationML/DrawingML rules
/// and NOT from VoxStride's writer: it never calls <c>PptxWriter</c> or any product code, it reads only the zip bytes and
/// the bundled DejaVu Sans font file (its own minimal TrueType parser: head, hhea, hmtx, cmap format 4).
///
/// For every slide it resolves each shape's frame and text style the way PowerPoint does (slide → layout → master
/// placeholder by idx/type for position, body properties, list styles and the master's title/body/other text styles),
/// then checks: every frame lies inside the slide; text frames do not overlap each other or a picture; no slide-level
/// placeholder is left empty (it would show "Click to add…"); every run is at least <see cref="MinFontPt"/> after any
/// autofit scale; and the text, word-wrapped with real advance widths at its size, fits its frame's height and width.
///
/// Measurements are deliberately pessimistic: the deck asks for Calibri, which is ~10–15 % narrower than DejaVu Sans,
/// bold text is widened by 12 %, characters missing from the font subset take the font's widest advance, and lines are
/// 1.2 × the font size (PowerPoint's single spacing is ≈1.2 for Calibri). Text that fits here fits in PowerPoint.
/// This is a geometric layout check, not a pixel render: colour contrast, kerning and the look of the theme are not
/// judged (those stay with a human reviewer).
/// </summary>
public static class PptxLayoutChecker
{
    public const double MinFontPt = 18;          // common minimum for projected slide text
    public const double LineFactor = 1.2;
    public const double BoldFactor = 1.12;
    private const double EmuPerPt = 12700;
    private const long DefLIns = 91440, DefRIns = 91440, DefTIns = 45720, DefBIns = 45720;

    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";

    public sealed record Issue(int Slide, string Shape, string Problem)
    {
        public override string ToString() => $"slide {Slide} '{Shape}': {Problem}";
    }

    public sealed record Frame(int Slide, string Shape, long X, long Y, long Cx, long Cy, bool IsText, bool IsPicture, double MinPt, double MaxPt, int Lines, double UsedHeightPt, double AvailHeightPt);

    public sealed record Report(long SlideCx, long SlideCy, int Slides, List<Frame> Frames, List<Issue> Issues, int MissingGlyphs)
    {
        public bool Readable => Issues.Count == 0 && Slides > 0;
        public string Summary => $"{Slides} slides, {Frames.Count(f => f.IsText)} text frames, {Frames.Count(f => f.IsPicture)} pictures; " +
            (Frames.Count(f => f.IsText) == 0 ? "" : $"font {Frames.Where(f => f.IsText).Min(f => f.MinPt):0.#}–{Frames.Where(f => f.IsText).Max(f => f.MaxPt):0.#} pt, " +
             $"fullest frame {Frames.Where(f => f.IsText).Max(f => f.AvailHeightPt <= 0 ? 1 : f.UsedHeightPt / f.AvailHeightPt):P0} of its height; ") +
            $"{MissingGlyphs} chars measured with the widest advance (not in the font subset); " +
            (Issues.Count == 0 ? "no layout problems" : $"{Issues.Count} problems: " + string.Join("; ", Issues.Take(8)));
    }

    // ------------------------------------------------------------------------------------------------ font metrics
    /// <summary>Advance widths from a TrueType file, read without the product's font code.</summary>
    public sealed class FontMetrics
    {
        private readonly Dictionary<int, int> _glyphOf = new();
        private readonly ushort[] _advance;
        public int UnitsPerEm { get; }
        public int MaxAdvance { get; }

        public FontMetrics(byte[] b)
        {
            int U16(int o) => (b[o] << 8) | b[o + 1];
            long U32(int o) => ((long)b[o] << 24) | ((long)b[o + 1] << 16) | ((long)b[o + 2] << 8) | b[o + 3];
            var tables = new Dictionary<string, int>(StringComparer.Ordinal);
            var n = U16(4);
            for (var i = 0; i < n; i++)
            {
                var rec = 12 + 16 * i;
                tables[System.Text.Encoding.ASCII.GetString(b, rec, 4)] = (int)U32(rec + 8);
            }
            foreach (var t in new[] { "head", "hhea", "hmtx", "cmap" })
                if (!tables.ContainsKey(t)) throw new InvalidDataException("font lacks table " + t);
            UnitsPerEm = U16(tables["head"] + 18);
            var numberOfHMetrics = U16(tables["hhea"] + 34);
            _advance = new ushort[numberOfHMetrics];
            for (var i = 0; i < numberOfHMetrics; i++) _advance[i] = (ushort)U16(tables["hmtx"] + 4 * i);
            MaxAdvance = _advance.Max();
            var cmap = tables["cmap"];
            int? sub = null;
            for (var i = 0; i < U16(cmap + 2); i++)
            {
                var rec = cmap + 4 + 8 * i;
                var off = cmap + (int)U32(rec + 4);
                if (U16(off) == 4 && (U16(rec) == 3 || U16(rec) == 0)) { sub = off; break; }
            }
            if (sub is not { } s) throw new InvalidDataException("font has no cmap format 4");
            var segX2 = U16(s + 6);
            var ends = s + 14; var starts = ends + segX2 + 2; var deltas = starts + segX2; var ranges = deltas + segX2;
            for (var i = 0; i < segX2 / 2; i++)
            {
                int end = U16(ends + 2 * i), start = U16(starts + 2 * i), delta = (short)U16(deltas + 2 * i), ro = U16(ranges + 2 * i);
                if (start == 0xFFFF) break;
                for (var c = start; c <= end; c++)
                {
                    int g;
                    if (ro == 0) g = (c + delta) & 0xFFFF;
                    else
                    {
                        var at = ranges + 2 * i + ro + 2 * (c - start);
                        g = U16(at);
                        if (g != 0) g = (g + delta) & 0xFFFF;
                    }
                    if (g != 0) _glyphOf[c] = g;
                }
            }
        }

        /// <summary>Advance of one character in font units; false when the font subset lacks it (widest advance used).</summary>
        public bool TryAdvance(int codepoint, out int units)
        {
            if (_glyphOf.TryGetValue(codepoint, out var g)) { units = _advance[Math.Min(g, _advance.Length - 1)]; return true; }
            units = MaxAdvance;
            return false;
        }
    }

    private static readonly Lazy<FontMetrics> BundledFont = new(() => new FontMetrics(File.ReadAllBytes(
        Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Core", "Creative", "Fonts", "DejaVuSans-subset.ttf"))));

    // ------------------------------------------------------------------------------------------------ package model
    private sealed class Pkg(Dictionary<string, XDocument> parts)
    {
        public XDocument this[string name] => parts.TryGetValue(name, out var d) ? d : throw new InvalidDataException("missing part " + name);

        public string? Target(string part, string type)
        {
            var dir = part.Contains('/', StringComparison.Ordinal) ? part[..part.LastIndexOf('/')] : "";
            var relsName = (dir.Length > 0 ? dir + "/" : "") + "_rels/" + part[(part.LastIndexOf('/') + 1)..] + ".rels";
            if (!parts.TryGetValue(relsName, out var rels)) return null;
            var rel = rels.Root!.Elements(Rel + "Relationship").FirstOrDefault(e => ((string?)e.Attribute("Type") ?? "").EndsWith("/" + type, StringComparison.Ordinal));
            return rel is null ? null : Resolve(dir, (string)rel.Attribute("Target")!);
        }

        public string? TargetById(string part, string id)
        {
            var dir = part[..part.LastIndexOf('/')];
            var rels = parts.GetValueOrDefault(dir + "/_rels/" + part[(part.LastIndexOf('/') + 1)..] + ".rels");
            var rel = rels?.Root!.Elements(Rel + "Relationship").FirstOrDefault(e => (string?)e.Attribute("Id") == id);
            return rel is null ? null : Resolve(dir, (string)rel.Attribute("Target")!);
        }

        private static string Resolve(string dir, string target)
        {
            if (target.StartsWith('/')) return target.TrimStart('/');
            var stack = new List<string>(dir.Split('/', StringSplitOptions.RemoveEmptyEntries));
            foreach (var seg in target.Split('/'))
            {
                if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); }
                else if (seg != ".") stack.Add(seg);
            }
            return string.Join("/", stack);
        }
    }

    private sealed record Ph(string Type, string? Idx);

    private static Ph? PhOf(XElement sp)
    {
        var ph = sp.Descendants(P + "ph").FirstOrDefault();
        return ph is null ? null : new Ph((string?)ph.Attribute("type") ?? "obj", (string?)ph.Attribute("idx"));
    }

    /// <summary>Layout/master shape a slide placeholder inherits from (ECMA-376 19.3.1.36: match by idx, else by type).</summary>
    private static XElement? Match(XDocument? doc, Ph ph)
    {
        if (doc is null) return null;
        var sps = doc.Descendants(P + "sp").Where(s => PhOf(s) is not null).ToList();
        static string Family(string t) => t switch { "ctrTitle" or "title" => "title", "subTitle" or "obj" or "body" => "body", _ => t };
        return (ph.Idx is not null ? sps.FirstOrDefault(s => PhOf(s)!.Idx == ph.Idx) : null)
            ?? sps.FirstOrDefault(s => PhOf(s)!.Type == ph.Type)
            ?? sps.FirstOrDefault(s => Family(PhOf(s)!.Type) == Family(ph.Type));
    }

    // ------------------------------------------------------------------------------------------------ check
    public static Report Check(string pptxPath) => Check(File.ReadAllBytes(pptxPath));

    public static Report Check(byte[] pptx, FontMetrics? font = null)
    {
        font ??= BundledFont.Value;
        Dictionary<string, XDocument> parts;
        using (var z = new ZipArchive(new MemoryStream(pptx), ZipArchiveMode.Read))
            parts = z.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal) || e.FullName.EndsWith(".rels", StringComparison.Ordinal))
                .ToDictionary(e => e.FullName, e => { using var s = e.Open(); return XDocument.Load(s); });
        var pkg = new Pkg(parts);
        var issues = new List<Issue>();
        var frames = new List<Frame>();
        var missing = 0;

        var presPart = pkg.Target("", "officeDocument") ?? "ppt/presentation.xml";
        var pres = pkg[presPart];
        var sz = pres.Root!.Element(P + "sldSz") ?? throw new InvalidDataException("presentation has no slide size");
        long slideCx = L(sz, "cx"), slideCy = L(sz, "cy");
        var defaultStyle = pres.Root.Element(P + "defaultTextStyle");
        var slideParts = pres.Root.Element(P + "sldIdLst")?.Elements(P + "sldId").Select(e => pkg.TargetById(presPart, (string)e.Attribute(R + "id")!)).ToList() ?? [];

        for (var si = 0; si < slideParts.Count; si++)
        {
            var slideNo = si + 1;
            var slidePart = slideParts[si];
            if (slidePart is null) { issues.Add(new Issue(slideNo, "-", "slide relationship does not resolve")); continue; }
            var slide = pkg[slidePart];
            var layoutPart = pkg.Target(slidePart, "slideLayout");
            var layout = layoutPart is null ? null : pkg[layoutPart];
            var masterPart = layoutPart is null ? null : pkg.Target(layoutPart, "slideMaster");
            var master = masterPart is null ? null : pkg[masterPart];
            var slideFrames = new List<Frame>();

            foreach (var (shape, ox, oy, sx, sy) in Shapes(slide.Root!.Element(P + "cSld")!.Element(P + "spTree")!))
            {
                var isPic = shape.Name == P + "pic";
                var name = (string?)shape.Descendants(P + "cNvPr").FirstOrDefault()?.Attribute("name") ?? shape.Name.LocalName;
                var ph = isPic ? null : PhOf(shape);
                var layoutSp = ph is null ? null : Match(layout, ph);
                var masterSp = ph is null ? null : Match(master, layoutSp is not null ? PhOf(layoutSp)! : ph);
                var xfrm = new[] { shape, layoutSp, masterSp }.Select(s => s?.Element(isPic ? P + "spPr" : P + "spPr")?.Element(A + "xfrm")).FirstOrDefault(x => x is not null);
                if (xfrm is null) { issues.Add(new Issue(slideNo, name, "no position (neither the shape nor its layout/master placeholder has a frame)")); continue; }
                long x = ox + (long)(L(xfrm.Element(A + "off")!, "x") * sx), y = oy + (long)(L(xfrm.Element(A + "off")!, "y") * sy);
                long cx = (long)(L(xfrm.Element(A + "ext")!, "cx") * sx), cy = (long)(L(xfrm.Element(A + "ext")!, "cy") * sy);
                if (cx <= 0 || cy <= 0) issues.Add(new Issue(slideNo, name, $"empty frame {cx}x{cy} EMU"));
                if (x < 0 || y < 0 || x + cx > slideCx || y + cy > slideCy)
                    issues.Add(new Issue(slideNo, name, $"frame ({x},{y})+({cx}x{cy}) EMU leaves the {slideCx}x{slideCy} slide"));

                if (isPic) { slideFrames.Add(new Frame(slideNo, name, x, y, cx, cy, false, true, 0, 0, 0, 0, 0)); continue; }
                var txBody = shape.Element(P + "txBody");
                var paras = txBody?.Elements(A + "p").ToList() ?? [];
                var text = string.Concat(paras.SelectMany(p => p.Descendants(A + "t")).Select(t => t.Value));
                if (text.Trim().Length == 0)
                {
                    if (ph is not null) issues.Add(new Issue(slideNo, name, $"empty {ph.Type} placeholder (shows a 'Click to add' prompt in PowerPoint)"));
                    continue;
                }

                // body properties: insets, wrap, autofit (slide shape, else layout, else master)
                var bodyPrs = new[] { txBody, layoutSp?.Element(P + "txBody"), masterSp?.Element(P + "txBody") }.Select(t => t?.Element(A + "bodyPr")).ToList();
                long Ins(string a, long d) => bodyPrs.Select(bp => (string?)bp?.Attribute(a)).FirstOrDefault(v => v is not null) is { } v ? long.Parse(v, CultureInfo.InvariantCulture) : d;
                long lIns = Ins("lIns", DefLIns), rIns = Ins("rIns", DefRIns), tIns = Ins("tIns", DefTIns), bIns = Ins("bIns", DefBIns);
                var noWrap = bodyPrs.Select(bp => (string?)bp?.Attribute("wrap")).FirstOrDefault(v => v is not null) == "none";
                var autofit = bodyPrs.Select(bp => bp?.Elements().FirstOrDefault(e => e.Name.LocalName is "normAutofit" or "spAutoFit" or "noAutofit")).FirstOrDefault(e => e is not null);
                var fontScale = autofit?.Name.LocalName == "normAutofit" && (string?)autofit.Attribute("fontScale") is { } fs ? double.Parse(fs, CultureInfo.InvariantCulture) / 100000.0 : 1.0;
                var lnReduction = autofit?.Name.LocalName == "normAutofit" && (string?)autofit.Attribute("lnSpcReduction") is { } lr ? double.Parse(lr, CultureInfo.InvariantCulture) / 100000.0 : 0.0;
                var growsToFit = autofit?.Name.LocalName == "spAutoFit";

                // text style chain for this shape, most specific first
                var masterStyleKind = ph is null ? "other" : ph.Type is "title" or "ctrTitle" ? "title" : ph.Type is "body" or "obj" or "subTitle" ? "body" : "other";
                var masterTx = master?.Root!.Element(P + "txStyles")?.Element(P + masterStyleKind + "Style");
                var lstStyles = new[] { txBody?.Element(A + "lstStyle"), layoutSp?.Element(P + "txBody")?.Element(A + "lstStyle"), masterSp?.Element(P + "txBody")?.Element(A + "lstStyle"), masterTx, defaultStyle };

                double availW = (cx - lIns - rIns) / EmuPerPt, availH = (cy - tIns - bIns) / EmuPerPt;
                double used = 0, minPt = double.MaxValue, maxPt = 0;
                var lines = 0;
                foreach (var p in paras)
                {
                    var pPr = p.Element(A + "pPr");
                    var lvl = (int?)pPr?.Attribute("lvl") ?? 0;
                    var lvlName = $"lvl{lvl + 1}pPr";
                    XElement?[] chain = [pPr, .. lstStyles.Select(ls => ls?.Element(A + lvlName))];
                    string? PAttr(string a) => chain.Select(e => (string?)e?.Attribute(a)).FirstOrDefault(v => v is not null);
                    string? DefR(string a) => chain.Select(e => (string?)e?.Element(A + "defRPr")?.Attribute(a)).FirstOrDefault(v => v is not null);
                    var marL = PAttr("marL") is { } m ? long.Parse(m, CultureInfo.InvariantCulture) / EmuPerPt : 0;
                    var indent = PAttr("indent") is { } ind ? long.Parse(ind, CultureInfo.InvariantCulture) / EmuPerPt : 0;
                    var defSz = DefR("sz") is { } ds ? int.Parse(ds, CultureInfo.InvariantCulture) / 100.0 : 18.0;
                    var defBold = DefR("b") is "1" or "true";

                    // runs → (text, size, bold)
                    var runs = p.Elements().Where(e => e.Name == A + "r" || e.Name == A + "fld" || e.Name == A + "br").Select(r =>
                    {
                        if (r.Name == A + "br") return (Text: "\n", Pt: defSz * fontScale, Bold: defBold);
                        var rPr = r.Element(A + "rPr");
                        var pt = ((string?)rPr?.Attribute("sz") is { } rs ? int.Parse(rs, CultureInfo.InvariantCulture) / 100.0 : defSz) * fontScale;
                        var bold = (string?)rPr?.Attribute("b") is { } rb ? rb is "1" or "true" : defBold;
                        return (Text: string.Concat(r.Elements(A + "t").Select(t => t.Value)), Pt: pt, Bold: bold);
                    }).ToList();
                    var endSz = ((string?)p.Element(A + "endParaRPr")?.Attribute("sz") is { } es ? int.Parse(es, CultureInfo.InvariantCulture) / 100.0 : defSz) * fontScale;
                    foreach (var r in runs.Where(r => r.Text.Trim().Length > 0))
                    {
                        minPt = Math.Min(minPt, r.Pt); maxPt = Math.Max(maxPt, r.Pt);
                        if (r.Pt < MinFontPt) issues.Add(new Issue(slideNo, name, $"text '{Trunc(r.Text)}' is {r.Pt:0.#} pt (minimum {MinFontPt} pt)"));
                    }

                    // word wrap with real advances; the first line starts at marL+indent, later lines at marL
                    var lineH = (runs.Count == 0 ? endSz : runs.Max(r => r.Pt)) * LineFactor * (1 - lnReduction);
                    var spcBef = SpacingPt(chain, "spcBef", lineH / LineFactor);
                    var spcAft = SpacingPt(chain, "spcAft", lineH / LineFactor);
                    var tokens = Tokens(runs);
                    var width = availW - marL;
                    var firstWidth = availW - Math.Max(0, marL + indent);
                    var paraLines = 1;
                    double cur = 0;
                    foreach (var (tok, pt, bold) in tokens)
                    {
                        if (tok == "\n") { paraLines++; cur = 0; continue; }
                        var w = 0.0;
                        foreach (var rune in tok.EnumerateRunes())
                        {
                            if (!font.TryAdvance(rune.Value, out var adv)) missing++;
                            w += adv * pt / font.UnitsPerEm * (bold ? BoldFactor : 1);
                        }
                        var lineWidth = paraLines == 1 ? firstWidth : width;
                        var isSpace = tok.Trim().Length == 0;
                        if (!isSpace && cur + w > lineWidth && cur > 0 && !noWrap) { paraLines++; cur = 0; lineWidth = width; }
                        if (!isSpace && w > lineWidth)
                            issues.Add(new Issue(slideNo, name, noWrap ? $"line is {cur + w:0} pt wide in a {lineWidth:0} pt frame that does not wrap" : $"word '{Trunc(tok)}' ({w:0} pt) is wider than the {lineWidth:0} pt frame and would be split mid-word"));
                        if (!(isSpace && cur == 0)) cur += w;
                    }
                    lines += paraLines;
                    used += paraLines * lineH + (p == paras[0] ? 0 : spcBef) + spcAft;
                }
                if (used > availH + 0.5)
                {
                    if (growsToFit)
                    {
                        var grownBottom = y + (long)((used * EmuPerPt) + tIns + bIns);
                        if (grownBottom > slideCy) issues.Add(new Issue(slideNo, name, $"shape grows to fit {used:0} pt of text and then leaves the slide"));
                        cy = grownBottom - y;
                    }
                    else issues.Add(new Issue(slideNo, name, $"text needs {used:0} pt ({lines} lines) but the frame has {availH:0} pt: it overflows the box"));
                }
                slideFrames.Add(new Frame(slideNo, name, x, y, cx, cy, true, false, minPt, maxPt, lines, used, availH));
            }

            // overlaps: text/text and text/picture (pictures may overlap pictures)
            for (var i = 0; i < slideFrames.Count; i++)
                for (var j = i + 1; j < slideFrames.Count; j++)
                {
                    var (f, g) = (slideFrames[i], slideFrames[j]);
                    if (f.IsPicture && g.IsPicture) continue;
                    var ix = Math.Min(f.X + f.Cx, g.X + g.Cx) - Math.Max(f.X, g.X);
                    var iy = Math.Min(f.Y + f.Cy, g.Y + g.Cy) - Math.Max(f.Y, g.Y);
                    if (ix > 0 && iy > 0) issues.Add(new Issue(slideNo, f.Shape, $"overlaps '{g.Shape}' by {ix / EmuPerPt:0}x{iy / EmuPerPt:0} pt"));
                }
            frames.AddRange(slideFrames);
        }
        return new Report(slideCx, slideCy, slideParts.Count, frames, issues, missing);
    }

    /// <summary>Shapes and pictures with their group transform applied (child offset/extent mapped to the group frame).</summary>
    private static IEnumerable<(XElement Shape, long Ox, long Oy, double Sx, double Sy)> Shapes(XElement tree, long ox = 0, long oy = 0, double sx = 1, double sy = 1)
    {
        foreach (var e in tree.Elements())
        {
            if (e.Name == P + "sp" || e.Name == P + "pic") yield return (e, ox, oy, sx, sy);
            else if (e.Name == P + "grpSp")
            {
                var gx = e.Element(P + "grpSpPr")?.Element(A + "xfrm");
                if (gx is null) { foreach (var s in Shapes(e, ox, oy, sx, sy)) yield return s; continue; }
                double ext(string el, string a) => L(gx.Element(A + el)!, a);
                var cxs = ext("chExt", "cx") == 0 ? 1 : ext("ext", "cx") / ext("chExt", "cx");
                var cys = ext("chExt", "cy") == 0 ? 1 : ext("ext", "cy") / ext("chExt", "cy");
                var nox = ox + (long)((ext("off", "x") - ext("chOff", "x") * cxs) * sx);
                var noy = oy + (long)((ext("off", "y") - ext("chOff", "y") * cys) * sy);
                foreach (var s in Shapes(e, nox, noy, sx * cxs, sy * cys)) yield return s;
            }
        }
    }

    private static double SpacingPt(XElement?[] chain, string what, double fontPt)
    {
        var el = chain.Select(e => e?.Element(A + what)).FirstOrDefault(e => e is not null);
        if (el?.Element(A + "spcPts")?.Attribute("val") is { } pts) return int.Parse(pts.Value, CultureInfo.InvariantCulture) / 100.0;
        if (el?.Element(A + "spcPct")?.Attribute("val") is { } pct) return int.Parse(pct.Value, CultureInfo.InvariantCulture) / 100000.0 * fontPt * LineFactor;
        return 0;
    }

    /// <summary>Splits runs into words and single spaces, keeping each piece's size and weight.</summary>
    private static List<(string Tok, double Pt, bool Bold)> Tokens(List<(string Text, double Pt, bool Bold)> runs)
    {
        var list = new List<(string, double, bool)>();
        foreach (var r in runs)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var ch in r.Text)
            {
                if (ch is ' ' or '\n' or '\t')
                {
                    if (sb.Length > 0) { list.Add((sb.ToString(), r.Pt, r.Bold)); sb.Clear(); }
                    list.Add((ch == '\t' ? "    " : ch.ToString(), r.Pt, r.Bold));
                }
                else sb.Append(ch);
            }
            if (sb.Length > 0) list.Add((sb.ToString(), r.Pt, r.Bold));
        }
        // a word split across two runs (different formatting, no space between) is one word for wrapping: merge them
        var merged = new List<(string Tok, double Pt, bool Bold)>();
        foreach (var t in list)
        {
            if (merged.Count > 0 && t.Item1.Trim().Length > 0 && merged[^1].Tok.Trim().Length > 0 && merged[^1].Tok != "\n" && t.Item1 != "\n")
                merged[^1] = (merged[^1].Tok + t.Item1, Math.Max(merged[^1].Pt, t.Item2), merged[^1].Bold || t.Item3);
            else merged.Add(t);
        }
        return merged;
    }

    private static long L(XElement e, string a) => long.Parse((string?)e.Attribute(a) ?? "0", CultureInfo.InvariantCulture);
    private static string Trunc(string s) => s.Length > 30 ? s[..30] + "…" : s;
}
