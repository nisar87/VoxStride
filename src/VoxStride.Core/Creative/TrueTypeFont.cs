using System.Buffers.Binary;

namespace VoxStride.Core.Creative;

/// <summary>
/// A minimal, bounded TrueType reader for the one font VoxStride bundles (a subset of DejaVu Sans, Bitstream Vera licence,
/// see THIRD_PARTY_NOTICES): cmap format 4, hmtx, loca/glyf with simple and composite glyphs. Outlines are flattened to
/// polygons in font units. Every offset is bounds-checked; composite nesting and point counts are capped. Loaded lazily on
/// the first text drawn into a picture (never at startup) and then kept (about 30 KB).
/// </summary>
public sealed class TrueTypeFont
{
    private readonly byte[] _b;
    private readonly int _glyf, _glyfLen, _loca, _hmtx, _cmap4;
    private readonly bool _longLoca;
    private readonly int _numGlyphs, _numHMetrics;
    public int UnitsPerEm { get; }
    public int Ascent { get; }
    public int Descent { get; }   // negative

    private static readonly Lazy<TrueTypeFont> _default = new(() =>
    {
        using var s = typeof(TrueTypeFont).Assembly.GetManifestResourceStream("VoxStride.Core.Creative.Fonts.DejaVuSans-subset.ttf")
                      ?? throw new InvalidOperationException("The bundled font is missing from the build.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return new TrueTypeFont(ms.ToArray());
    });

    /// <summary>The bundled font (Latin, Latin-1, Latin Extended-A and common punctuation).</summary>
    public static TrueTypeFont Default => _default.Value;
    /// <summary>True once the bundled font has been loaded (idle-memory tests: never at startup).</summary>
    public static bool DefaultLoaded => _default.IsValueCreated;

    public TrueTypeFont(byte[] bytes)
    {
        _b = bytes;
        if (bytes.Length < 12 || bytes.Length > 4 << 20) throw Bad();
        var n = U16(4);
        if (n > 64) throw Bad();
        int head = -1, maxp = -1, hhea = -1, cmap = -1;
        for (var i = 0; i < n; i++)
        {
            var rec = 12 + i * 16;
            var tag = System.Text.Encoding.ASCII.GetString(bytes, Check(rec, 16), 4);
            var off = (int)Math.Min(U32(rec + 8), int.MaxValue); var len = (int)Math.Min(U32(rec + 12), int.MaxValue);
            Check(off, len);
            switch (tag)
            {
                case "head": head = off; break;
                case "maxp": maxp = off; break;
                case "hhea": hhea = off; break;
                case "cmap": cmap = off; break;
                case "loca": _loca = off; break;
                case "glyf": _glyf = off; _glyfLen = len; break;
                case "hmtx": _hmtx = off; break;
            }
        }
        if (head < 0 || maxp < 0 || hhea < 0 || cmap < 0 || _loca == 0 || _glyf == 0 || _hmtx == 0) throw Bad();
        UnitsPerEm = U16(head + 18);
        if (UnitsPerEm is < 16 or > 16384) throw Bad();
        _longLoca = S16(head + 50) == 1;
        _numGlyphs = U16(maxp + 4);
        Ascent = S16(hhea + 4); Descent = S16(hhea + 6);
        _numHMetrics = Math.Max(1, (int)U16(hhea + 34));
        Check(_hmtx, _numHMetrics * 4);
        Check(_loca, (_numGlyphs + 1) * (_longLoca ? 4 : 2));
        // the Windows Unicode BMP subtable (3,1) in format 4
        var tables = U16(cmap + 2);
        for (var i = 0; i < tables && _cmap4 == 0; i++)
        {
            var e = cmap + 4 + i * 8;
            var pid = U16(e); var eid = U16(e + 2); var off = cmap + (int)U32(e + 4);
            if ((pid == 3 && eid == 1 || pid == 0) && U16(off) == 4) _cmap4 = off;
        }
        if (_cmap4 == 0) throw Bad();
    }

    private static CreativeRejectedException Bad() => new("font_damaged", "The bundled font couldn't be read.");
    private int Check(int off, int len) => off >= 0 && len >= 0 && (long)off + len <= _b.Length ? off : throw Bad();
    private ushort U16(int o) => BinaryPrimitives.ReadUInt16BigEndian(_b.AsSpan(Check(o, 2), 2));
    private short S16(int o) => BinaryPrimitives.ReadInt16BigEndian(_b.AsSpan(Check(o, 2), 2));
    private uint U32(int o) => BinaryPrimitives.ReadUInt32BigEndian(_b.AsSpan(Check(o, 4), 4));

    /// <summary>The glyph for a character, or 0 (no glyph: the font can't draw it).</summary>
    public int GlyphOf(int codepoint)
    {
        if (codepoint is < 0 or > 0xFFFF) return 0;
        var segX2 = U16(_cmap4 + 6);
        var segs = segX2 / 2;
        var ends = _cmap4 + 14; var starts = ends + segX2 + 2; var deltas = starts + segX2; var ranges = deltas + segX2;
        for (var i = 0; i < segs; i++)
        {
            var end = U16(ends + i * 2);
            if (codepoint > end) continue;
            var start = U16(starts + i * 2);
            if (codepoint < start) return 0;
            var delta = S16(deltas + i * 2); var ro = U16(ranges + i * 2);
            if (ro == 0) return (codepoint + delta) & 0xFFFF;
            var gi = U16(ranges + i * 2 + ro + (codepoint - start) * 2);
            return gi == 0 ? 0 : (gi + delta) & 0xFFFF;
        }
        return 0;
    }

    /// <summary>True when every character of the text has a glyph (spaces and line breaks included).</summary>
    public bool CanDraw(string text, out string missing)
    {
        var miss = new List<string>();
        foreach (var r in text.EnumerateRunes())
            if (r.Value is not ('\n' or '\r') && GlyphOf(r.Value) == 0 && miss.Count < 5) miss.Add(r.ToString());
        missing = string.Join(" ", miss);
        return miss.Count == 0;
    }

    public int Advance(int glyph)
    {
        if (glyph < 0 || glyph >= _numGlyphs) return 0;
        return U16(_hmtx + Math.Min(glyph, _numHMetrics - 1) * 4);
    }

    private (int Off, int Len) GlyphRange(int glyph)
    {
        if (glyph < 0 || glyph >= _numGlyphs) return (0, 0);
        long a, b;
        if (_longLoca) { a = U32(_loca + glyph * 4); b = U32(_loca + glyph * 4 + 4); }
        else { a = U16(_loca + glyph * 2) * 2L; b = U16(_loca + glyph * 2 + 2) * 2L; }
        if (b < a || b > _glyfLen) throw Bad();
        return (_glyf + (int)a, (int)(b - a));
    }

    /// <summary>The glyph's outline as closed polygons in font units (y up), quadratic curves flattened.</summary>
    public List<List<(double X, double Y)>> Outline(int glyph) { var o = new List<List<(double, double)>>(); AddOutline(glyph, 1, 0, 0, 1, 0, 0, o, 0); return o; }

    private void AddOutline(int glyph, double a, double b, double c, double d, double dx, double dy, List<List<(double, double)>> into, int depth)
    {
        if (depth > 8 || into.Count > 2000) throw Bad();
        var (off, len) = GlyphRange(glyph);
        if (len == 0) return;
        Check(off, len);
        var contours = S16(off);
        if (contours < 0)
        {
            // composite: components with an offset and an optional scale
            var p = off + 10;
            for (var guard = 0; guard < 64; guard++)
            {
                var flags = U16(p); var gi = U16(p + 2); p += 4;
                double ox, oy;
                if ((flags & 1) != 0) { ox = S16(p); oy = S16(p + 2); p += 4; }
                else { ox = (sbyte)_b[Check(p, 1)]; oy = (sbyte)_b[Check(p + 1, 1)]; p += 2; }
                if ((flags & 2) == 0) ox = oy = 0;   // point-matched components are not used by this font; drawn unshifted
                double sa = 1, sb = 0, sc = 0, sd = 1;
                if ((flags & 8) != 0) { sa = sd = S16(p) / 16384.0; p += 2; }
                else if ((flags & 0x40) != 0) { sa = S16(p) / 16384.0; sd = S16(p + 2) / 16384.0; p += 4; }
                else if ((flags & 0x80) != 0) { sa = S16(p) / 16384.0; sb = S16(p + 2) / 16384.0; sc = S16(p + 4) / 16384.0; sd = S16(p + 6) / 16384.0; p += 8; }
                // compose: outer(a,b,c,d,dx,dy) ∘ inner(sa,sb,sc,sd,ox,oy)
                AddOutline(gi, a * sa + c * sb, b * sa + d * sb, a * sc + c * sd, b * sc + d * sd, a * ox + c * oy + dx, b * ox + d * oy + dy, into, depth + 1);
                if ((flags & 0x20) == 0) return;
            }
            throw Bad();
        }
        var endPts = new int[contours];
        for (var i = 0; i < contours; i++) endPts[i] = U16(off + 10 + i * 2);
        var count = contours == 0 ? 0 : endPts[^1] + 1;
        if (count > 10_000) throw Bad();
        var q = off + 10 + contours * 2;
        q += 2 + U16(q);                                   // skip instructions
        var fl = new byte[count];
        for (var i = 0; i < count;)
        {
            var f = _b[Check(q++, 1)];
            fl[i++] = f;
            if ((f & 8) != 0) { var rep = _b[Check(q++, 1)]; for (var k = 0; k < rep && i < count; k++) fl[i++] = f; }
        }
        var xs = new int[count]; var ys = new int[count];
        for (int i = 0, v = 0; i < count; i++)
        {
            var f = fl[i];
            if ((f & 2) != 0) { var dv = _b[Check(q++, 1)]; v += (f & 16) != 0 ? dv : -dv; }
            else if ((f & 16) == 0) { v += S16(q); q += 2; }
            xs[i] = v;
        }
        for (int i = 0, v = 0; i < count; i++)
        {
            var f = fl[i];
            if ((f & 4) != 0) { var dv = _b[Check(q++, 1)]; v += (f & 32) != 0 ? dv : -dv; }
            else if ((f & 32) == 0) { v += S16(q); q += 2; }
            ys[i] = v;
        }
        var startIdx = 0;
        foreach (var endIdx in endPts)
        {
            if (endIdx < startIdx || endIdx >= count) throw Bad();
            var pts = new List<(double X, double Y, bool On)>();
            for (var i = startIdx; i <= endIdx; i++)
                pts.Add((a * xs[i] + c * ys[i] + dx, b * xs[i] + d * ys[i] + dy, (fl[i] & 1) != 0));
            startIdx = endIdx + 1;
            if (pts.Count < 2) continue;
            into.Add(Flatten(pts));
        }
    }

    /// <summary>Quadratic B-spline contour (on/off-curve points, implied midpoints) to a polygon.</summary>
    private static List<(double, double)> Flatten(List<(double X, double Y, bool On)> pts)
    {
        // start at an on-curve point (or the midpoint of the first two off-curve points)
        var n = pts.Count;
        var first = pts.FindIndex(p => p.On);
        (double X, double Y) start;
        if (first < 0) { start = ((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2); first = 0; }
        else start = (pts[first].X, pts[first].Y);
        var poly = new List<(double, double)> { start };
        var cur = start;
        (double X, double Y)? ctrl = null;
        for (var k = 1; k <= n; k++)
        {
            var p = pts[(first + k) % n];
            if (p.On)
            {
                if (ctrl is { } c0) Quad(poly, cur, c0, (p.X, p.Y)); else poly.Add((p.X, p.Y));
                cur = (p.X, p.Y); ctrl = null;
            }
            else
            {
                if (ctrl is { } c0)
                {
                    var mid = ((c0.X + p.X) / 2, (c0.Y + p.Y) / 2);
                    Quad(poly, cur, c0, mid);
                    cur = mid;
                }
                ctrl = (p.X, p.Y);
            }
        }
        if (ctrl is { } cl) Quad(poly, cur, cl, start);
        return poly;
    }

    private static void Quad(List<(double, double)> poly, (double X, double Y) p0, (double X, double Y) c, (double X, double Y) p1)
    {
        const int steps = 6;
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (double)steps; var u = 1 - t;
            poly.Add((u * u * p0.X + 2 * u * t * c.X + t * t * p1.X, u * u * p0.Y + 2 * u * t * c.Y + t * t * p1.Y));
        }
    }
}
