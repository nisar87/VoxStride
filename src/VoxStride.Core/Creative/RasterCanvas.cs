namespace VoxStride.Core.Creative;

using Color = (byte R, byte G, byte B, byte A);

/// <summary>
/// A small managed vector rasterizer (U11-D, G-1) for the limited shape set VoxStride draws into PNG pictures: filled
/// polygons (rectangles, rounded rectangles, ellipses, diamonds, arrowheads, glyph outlines), stroked lines and polylines,
/// and text in the bundled font. Anti-aliased by exact signed-area accumulation (non-zero fill, clamped), deterministic
/// (same scene, same pixels). No native code, nothing loaded until a picture is drawn.
/// </summary>
public sealed class RasterCanvas(RgbaImage img, RasterBudget? budget = null, CancellationToken ct = default)
{
    public RgbaImage Image { get; } = img;
    /// <summary>The work budget of this drawing (U11-D review): every fill charges its clipped bounding-box area.</summary>
    public RasterBudget Budget { get; } = budget ?? new RasterBudget();
    public CancellationToken Token => ct;
    /// <summary>Rows rasterized at a time: the accumulation buffer is (width + 3) × Band floats, reused across fills.</summary>
    public const int Band = 64;
    private float[] _acc = [];

    /// <summary>Fills closed polygons (non-zero winding; holes by opposite orientation, as in fonts). Works in bands of
    /// <see cref="Band"/> rows with one reused buffer, charges the area to the budget and checks cancellation per band.</summary>
    public void Fill(IReadOnlyList<IReadOnlyList<(double X, double Y)>> polys, Color c, double opacity = 1)
    {
        if (!Bounds(polys, Image.Width, Image.Height, out var ox, out var oy, out var w, out var h)) return;
        Budget.Charge((long)w * h);
        var stride = w + 3;
        if (_acc.Length < stride * Band) _acc = new float[stride * Band];
        var acc = _acc;
        var solid = c.A == 255 && opacity >= 1;
        for (var by = 0; by < h; by += Band)
        {
            ct.ThrowIfCancellationRequested();
            var bh = Math.Min(Band, h - by);
            Array.Clear(acc, 0, stride * bh);
            foreach (var p in polys)
            {
                if (p.Count < 2) continue;
                for (var i = 0; i < p.Count; i++)
                {
                    var a = p[i]; var b = p[(i + 1) % p.Count];
                    Line(acc, stride, bh, Math.Clamp(a.X - ox, 0, w + 1), a.Y - oy - by, Math.Clamp(b.X - ox, 0, w + 1), b.Y - oy - by);
                }
            }
            for (var y = 0; y < bh; y++)
            {
                float s = 0;
                var row = (oy + by + y) * Image.Width;
                for (var x = 0; x < w; x++)
                {
                    s += acc[y * stride + x];
                    var a = Math.Min(1f, Math.Abs(s));
                    if (a <= 0.002f) continue;
                    if (solid && a >= 0.998f)
                    {
                        var i = (row + ox + x) * 4;
                        Image.Pixels[i] = c.R; Image.Pixels[i + 1] = c.G; Image.Pixels[i + 2] = c.B; Image.Pixels[i + 3] = 255;
                    }
                    else ImageComposer.Blend(Image, ox + x, oy + by + y, c, opacity * a);
                }
            }
        }
    }

    private static bool Bounds(IReadOnlyList<IReadOnlyList<(double X, double Y)>> polys, int canvasW, int canvasH, out int ox, out int oy, out int w, out int h)
    {
        ox = oy = w = h = 0;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in polys)
            foreach (var (x, y) in p)
            {
                if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return false;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        if (minX > maxX) return false;
        ox = (int)Math.Max(0, Math.Floor(minX)); oy = (int)Math.Max(0, Math.Floor(minY));
        var ex = (int)Math.Min(canvasW, Math.Ceiling(maxX)); var ey = (int)Math.Min(canvasH, Math.Ceiling(maxY));
        w = ex - ox; h = ey - oy;
        return w > 0 && h > 0;
    }

    /// <summary>Coverage (0..1) of the polygons over their pixel bounding box clipped to the canvas; null when empty.</summary>
    /// <summary>Coverage (0..1) of the polygons over their pixel bounding box clipped to the canvas; null when empty. Used
    /// for single label lines in read-back checks (their area was already charged when they were drawn).</summary>
    public static float[]? Coverage(IReadOnlyList<IReadOnlyList<(double X, double Y)>> polys, int canvasW, int canvasH, out int ox, out int oy, out int w, out int h)
    {
        if (!Bounds(polys, canvasW, canvasH, out ox, out oy, out w, out h)) return null;
        var stride = w + 3;
        var acc = new float[stride * h];
        foreach (var p in polys)
        {
            if (p.Count < 2) continue;
            for (var i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count];
                // x is clamped to the box: area left of it collapses onto column 0 (winding is kept), right of it is never read
                Line(acc, stride, h, Math.Clamp(a.X - ox, 0, w + 1), a.Y - oy, Math.Clamp(b.X - ox, 0, w + 1), b.Y - oy);
            }
        }
        var mask = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            float s = 0;
            for (var x = 0; x < w; x++) { s += acc[y * stride + x]; mask[y * w + x] = Math.Min(1f, Math.Abs(s)); }
        }
        return mask;
    }

    /// <summary>Signed-area accumulation of one edge (after font-rs, Apache-2.0/MIT; reimplemented here).</summary>
    private static void Line(float[] acc, int stride, int h, double x0, double y0, double x1, double y1)
    {
        if (Math.Abs(y0 - y1) < 1e-9) return;
        double dir = 1;
        if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); dir = -1; }
        var dxdy = (x1 - x0) / (y1 - y0);
        var x = x0;
        if (y0 < 0) x -= y0 * dxdy;
        var yStart = (int)Math.Max(0, Math.Floor(y0)); var yEnd = (int)Math.Min(h, Math.Ceiling(y1));
        if (y0 > 0 && yStart > 0) { /* x already at y0 */ }
        for (var y = yStart; y < yEnd; y++)
        {
            var row = y * stride;
            var dy = Math.Min(y + 1, y1) - Math.Max(y, y0);
            var xnext = x + dxdy * dy;
            var d = dy * dir;
            double xa = Math.Min(x, xnext), xb = Math.Max(x, xnext);
            var xaf = Math.Floor(xa); var xai = (int)xaf;
            var xbc = Math.Ceiling(xb); var xbi = (int)xbc;
            if (xai < 0) { xai = 0; xaf = 0; }
            if (xbi <= xai + 1)
            {
                var xmf = 0.5 * (x + xnext) - xaf;
                acc[row + xai] += (float)(d - d * xmf);
                acc[row + xai + 1] += (float)(d * xmf);
            }
            else
            {
                var s = 1 / (xb - xa);
                var x0f = xa - xaf;
                var a0 = 0.5 * s * (1 - x0f) * (1 - x0f);
                var x1f = xb - xbc + 1;
                var am = 0.5 * s * x1f * x1f;
                acc[row + xai] += (float)(d * a0);
                if (xbi == xai + 2) acc[row + xai + 1] += (float)(d * (1 - a0 - am));
                else
                {
                    var a1 = s * (1.5 - x0f);
                    acc[row + xai + 1] += (float)(d * (a1 - a0));
                    for (var xi = xai + 2; xi < xbi - 1; xi++) acc[row + xi] += (float)(d * s);
                    var a2 = a1 + (xbi - xai - 3) * s;
                    acc[row + xbi - 1] += (float)(d * (1 - a2 - am));
                }
                acc[row + xbi] += (float)(am * d);
            }
            x = xnext;
        }
    }

    // ------------------------------------------------------------------ shapes
    public static List<(double, double)> RectPath(double x, double y, double w, double h) => [(x, y), (x + w, y), (x + w, y + h), (x, y + h)];

    public static List<(double, double)> RoundRectPath(double x, double y, double w, double h, double r)
    {
        r = Math.Max(0, Math.Min(r, Math.Min(w, h) / 2));
        if (r < 0.5) return RectPath(x, y, w, h);
        var p = new List<(double, double)>();
        void Arc(double cx, double cy, double a0)
        {
            for (var i = 0; i <= 6; i++) { var a = a0 + i * Math.PI / 12; p.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a))); }
        }
        Arc(x + w - r, y + r, -Math.PI / 2); Arc(x + w - r, y + h - r, 0); Arc(x + r, y + h - r, Math.PI / 2); Arc(x + r, y + r, Math.PI);
        return p;
    }

    public static List<(double, double)> EllipsePath(double cx, double cy, double rx, double ry)
    {
        var n = (int)Math.Clamp(Math.Max(rx, ry) * 1.5, 16, 180);
        var p = new List<(double, double)>(n);
        for (var i = 0; i < n; i++) { var a = 2 * Math.PI * i / n; p.Add((cx + rx * Math.Cos(a), cy + ry * Math.Sin(a))); }
        return p;
    }

    public void FillRect(double x, double y, double w, double h, Color c, double opacity = 1) => Fill([RectPath(x, y, w, h)], c, opacity);

    /// <summary>A stroked open or closed polyline: one consistently oriented quad per segment plus round joins, all in one
    /// coverage pass (overlaps add up and clamp, so joins don't double-darken).</summary>
    public void Stroke(IReadOnlyList<(double X, double Y)> pts, double width, Color c, bool closed = false, double opacity = 1)
    {
        // one fill per segment (its own small bounding box), never one box around the whole outline: a frame around a
        // large picture costs its perimeter, not its area (U11-D review)
        var hw = width / 2;
        var n = closed ? pts.Count : pts.Count - 1;
        for (var i = 0; i < n; i++)
        {
            var a = pts[i]; var b = pts[(i + 1) % pts.Count];
            var dx = b.X - a.X; var dy = b.Y - a.Y; var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) continue;
            var nx = -dy / len * hw; var ny = dx / len * hw;
            var seg = new List<IReadOnlyList<(double, double)>> { Oriented([(a.X + nx, a.Y + ny), (b.X + nx, b.Y + ny), (b.X - nx, b.Y - ny), (a.X - nx, a.Y - ny)]) };
            if (width >= 2) seg.Add(Oriented(EllipsePath(b.X, b.Y, hw, hw)));     // round join at the segment's end
            Fill(seg, c, opacity);
        }
    }

    private static List<(double, double)> Oriented(List<(double X, double Y)> p)
    {
        double area = 0;
        for (var i = 0; i < p.Count; i++) { var a = p[i]; var b = p[(i + 1) % p.Count]; area += a.X * b.Y - b.X * a.Y; }
        if (area < 0) p.Reverse();
        return p.Select(q => (q.X, q.Y)).ToList();
    }

    /// <summary>A line with a filled arrowhead at its end; the shaft stops at the head's base.</summary>
    public void Arrow(double x1, double y1, double x2, double y2, double width, Color c, double head = 11)
    {
        var dx = x2 - x1; var dy = y2 - y1; var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return;
        var ux = dx / len; var uy = dy / len;
        var hl = Math.Min(head, len * 0.6); var hw = hl * 0.45;
        var bx = x2 - ux * hl; var by = y2 - uy * hl;
        Stroke([(x1, y1), (bx, by)], width, c);
        Fill([[(x2, y2), (bx - uy * hw, by + ux * hw), (bx + uy * hw, by - ux * hw)]], c);
    }

    /// <summary>Where an arrowhead drawn by <see cref="Arrow"/> is solid (its centroid), for read-back checks.</summary>
    public static (double X, double Y) ArrowheadCentroid(double x1, double y1, double x2, double y2, double head = 11)
    {
        var dx = x2 - x1; var dy = y2 - y1; var len = Math.Sqrt(dx * dx + dy * dy);
        var hl = Math.Min(head, len * 0.6);
        return (x2 - dx / len * hl * 2 / 3, y2 - dy / len * hl * 2 / 3);
    }

    /// <summary>Draws (possibly multi-line) text; returns the lines it drew with their boxes. Lines with characters the font
    /// can't draw are not drawn at all (and come back with Drawn = false), so a missing label can never look present.</summary>
    public List<TextLine> DrawText(string text, double x, double baseline, double size, Color c, string anchor = "start", double opacity = 1)
    {
        var lines = TextRaster.Layout(text, x, baseline, size, anchor);
        var drawable = lines.Where(l => l.Drawn).ToList();
        if (drawable.Count > 0) Fill(drawable.SelectMany(l => TextRaster.Outline(l.Text, l.X, l.Baseline, size)).ToList(), c, opacity);
        return lines;
    }
}

/// <summary>
/// Work budget of one rendering call (U11-D review): the summed clipped bounding-box area of every fill and placed image.
/// A scene that would rasterize more is refused ("too_large") instead of running for minutes inside validation.
/// </summary>
public sealed class RasterBudget(long maxPixels = RasterBudget.DefaultMaxPixels)
{
    /// <summary>About 4 full 25-megapixel canvases of fills; ordinary diagrams and maps use well under 1 %.</summary>
    public const long DefaultMaxPixels = 100_000_000;
    public long Used { get; private set; }
    public long Max { get; } = maxPixels;
    public void Charge(long pixels)
    {
        Used += Math.Max(0, pixels);
        if (Used > Max) throw new CreativeRejectedException("too_large", "That picture has too much to draw (many large filled shapes); simplify it or make it smaller.");
    }
}

/// <summary>One drawn line of text: its string, origin (left x, baseline y), size and box (top-left, width, height).</summary>
public sealed record TextLine(string Text, double X, double Baseline, double Size, double BoxX, double BoxY, double BoxW, double BoxH, bool Drawn);

/// <summary>Text layout and glyph outlines in the bundled font.</summary>
public static class TextRaster
{
    public const double LineFactor = 1.3;   // same line spacing as the SVG renderer (dy = 1.3 em)
    public static double Scale(double size) => size / TrueTypeFont.Default.UnitsPerEm;
    public static double AscentPx(double size) => TrueTypeFont.Default.Ascent * Scale(size);
    public static double DescentPx(double size) => -TrueTypeFont.Default.Descent * Scale(size);

    public static double Width(string line, double size)
    {
        var f = TrueTypeFont.Default;
        double w = 0;
        foreach (var r in line.EnumerateRunes()) w += f.Advance(f.GlyphOf(r.Value));
        return w * Scale(size);
    }

    public static (double W, double H) Measure(string text, double size)
    {
        var lines = Split(text);
        return (lines.Max(l => Width(l, size)), AscentPx(size) + DescentPx(size) + (lines.Length - 1) * size * LineFactor);
    }

    public static string[] Split(string text) => text.Replace("\r", "", StringComparison.Ordinal).Split('\n');

    public static List<TextLine> Layout(string text, double x, double baseline, double size, string anchor)
    {
        var res = new List<TextLine>();
        var lines = Split(text);
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i];
            var w = Width(t, size);
            var lx = anchor switch { "middle" => x - w / 2, "end" => x - w, _ => x };
            var by = baseline + i * size * LineFactor;
            var ok = TrueTypeFont.Default.CanDraw(t, out _);
            res.Add(new TextLine(t, lx, by, size, lx, by - AscentPx(size), w, AscentPx(size) + DescentPx(size), ok));
        }
        return res;
    }

    public static List<IReadOnlyList<(double X, double Y)>> Outline(string line, double x, double baseline, double size)
    {
        var f = TrueTypeFont.Default; var s = Scale(size);
        var res = new List<IReadOnlyList<(double, double)>>();
        var pen = x;
        foreach (var r in line.EnumerateRunes())
        {
            var g = f.GlyphOf(r.Value);
            foreach (var contour in f.Outline(g)) res.Add(contour.Select(p => (pen + p.X * s, baseline - p.Y * s)).ToList());
            pen += f.Advance(g) * s;
        }
        return res;
    }
}

/// <summary>
/// Read-back check that a label is really legible in a decoded picture (OCR-free, documented in U11-D): the expected
/// text is rasterized again on its own at its recorded place; where that glyph mask covers at least half a pixel the
/// picture must show the text colour (≥ 97 % of those pixels within tolerance plus the uncovered share, composited over white), and ≥ 80 % of the
/// pixels clear of the glyphs inside the label box must NOT be the text colour (contrast: the label isn't covered,
/// smeared or drawn on a same-coloured background). A label with characters the font can't draw, or entirely outside the
/// picture, fails. This proves the expected glyph shapes are present at that place; it does not read arbitrary text.
/// </summary>
public static class LabelInk
{
    public const int Tolerance = 64;

    public static (bool Ok, string Why) Check(RgbaImage pic, TextLine line, Color color)
    {
        if (!TrueTypeFont.Default.CanDraw(line.Text, out var miss)) return (false, $"'{line.Text}' has characters the picture font can't draw ({miss})");
        if (!line.Drawn) return (false, $"'{line.Text}' wasn't drawn (no free place for it)");
        if (line.Text.Trim().Length == 0) return (true, "blank line");
        var mask = RasterCanvas.Coverage(TextRaster.Outline(line.Text, line.X, line.Baseline, line.Size), pic.Width, pic.Height, out var ox, out var oy, out var w, out var h);
        if (mask is null) return (false, $"'{line.Text}' is outside the picture");
        // the whole label must be inside the picture, not clipped
        if (line.BoxX < -0.5 || line.BoxY < -0.5 || line.BoxX + line.BoxW > pic.Width + 0.5 || line.BoxY + line.BoxH > pic.Height + 0.5) return (false, $"'{line.Text}' runs off the edge of the picture");
        int solid = 0, inkOk = 0, around = 0, aroundDiff = 0;
        var tc = Over(color.R, color.G, color.B, color.A);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var px = pic.Get(ox + x, oy + y);
                var pc = Over(px.R, px.G, px.B, px.A);
                var m = mask[y * w + x];
                // where the glyph covers most of a pixel, the pixel must be the text colour up to the uncovered share
                if (m >= 0.5f) { solid++; if (Diff(pc, tc) <= Tolerance + (1 - m) * 255) inkOk++; }
                else if (m <= 0.001f && Clear(mask, w, h, x, y)) { around++; if (Diff(pc, tc) > 2 * Tolerance) aroundDiff++; }
            }
        var glyphs = line.Text.Count(ch => !char.IsWhiteSpace(ch));
        if (solid < Math.Max(4, glyphs * 2)) return (false, $"'{line.Text}' is too small to read");
        if (inkOk < solid * 0.97) return (false, $"'{line.Text}' isn't visible ({inkOk}/{solid} glyph pixels show the text colour; covered or overdrawn)");
        if (around > 0 && aroundDiff < around * 0.8) return (false, $"'{line.Text}' has no contrast with what's behind it");
        return (true, $"'{line.Text}' legible ({inkOk}/{solid} glyph pixels)");
    }

    private static bool Clear(float[] m, int w, int h, int x, int y)
    {
        for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && yy >= 0 && xx < w && yy < h && m[yy * w + xx] > 0.001f) return false;
            }
        return true;
    }

    private static (int R, int G, int B) Over(byte r, byte g, byte b, byte a)
    {
        var al = a / 255.0;
        return ((int)Math.Round(r * al + 255 * (1 - al)), (int)Math.Round(g * al + 255 * (1 - al)), (int)Math.Round(b * al + 255 * (1 - al)));
    }

    private static int Diff((int R, int G, int B) a, (int R, int G, int B) b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
}
