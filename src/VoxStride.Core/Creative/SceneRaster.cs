namespace VoxStride.Core.Creative;

using Color = (byte R, byte G, byte B, byte A);

/// <summary>A label the picture must show (checked on the decoded file by <see cref="LabelInk"/>).</summary>
public sealed record ExpectedLabel(string Owner, TextLine Line, Color Color);

/// <summary>A point that must be solid in a given colour in the decoded file (node outlines, arrowheads, map markers).</summary>
public sealed record ExpectedMark(string Owner, int X, int Y, Color Color);

/// <summary>What a rendered picture must show: its size, every label and structural marks.</summary>
public sealed record RasterPlan(int Width, int Height, IReadOnlyList<ExpectedLabel> Labels, IReadOnlyList<ExpectedMark> Marks);

/// <summary>
/// Renders a <see cref="DiagramScene"/> (flowchart or canvas) to pixels with the same geometry as the SVG renderer
/// (U11-D, G-1), so a diagram can be saved as a PNG that Paint and Photos open. Returns the picture and the plan the
/// read-back check uses.
/// </summary>
public static class SceneRaster
{
    public static readonly Color Ink = (0x11, 0x11, 0x11, 255), Line = (0x33, 0x33, 0x33, 255), White = (255, 255, 255, 255);
    public const double MinNodeFont = 10;
    public const int MaxImages = 20;

    public static Color Parse(string? c, Color fallback) => c is null or "none" ? fallback : ImageComposer.ParseColor(DiagramRenderer.ColorOr(c, "#000000"), fallback);

    public static (RgbaImage Image, RasterPlan Plan) Render(DiagramScene s, CancellationToken ct = default)
    {
        DiagramRenderer.Validate(s);
        if (s.Shapes.Count(x => x.Type == "image") > MaxImages) throw new CreativeRejectedException("too_large", $"A PNG picture can place at most {MaxImages} images.");
        double width, height;
        List<PlacedNode> nodes = [];
        List<List<(double X, double Y)>?> routes = [];
        if (s.Kind == "flowchart")
        {
            (nodes, width, height) = DiagramRenderer.Layout(s);
            routes = DiagramRenderer.Routes(s, nodes, ref width, ref height);
            // readable layout: no two node shapes overlap and every shape is inside the picture (as the SVG check)
            for (var i = 0; i < nodes.Count; i++)
            {
                var a = nodes[i];
                if (a.X < 0 || a.Y < 0 || a.X + a.W > width || a.Y + a.H > height) throw new CreativeRejectedException("render_failed", $"Node '{a.Node.Id}' would be outside the picture.");
                for (var j = i + 1; j < nodes.Count; j++)
                {
                    var b = nodes[j];
                    if (a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H) throw new CreativeRejectedException("render_failed", $"Nodes '{a.Node.Id}' and '{b.Node.Id}' would overlap.");
                }
            }
        }
        else { width = s.Width; height = s.Height; }
        if (width > DiagramRenderer.MaxSide || height > DiagramRenderer.MaxSide) throw new CreativeRejectedException("too_large", "The drawing would be too large; split it into smaller diagrams.");
        var img = new RgbaImage((int)Math.Ceiling(width), (int)Math.Ceiling(height));
        Array.Fill(img.Pixels, (byte)255);
        var c = new RasterCanvas(img, new RasterBudget(), ct);
        var labels = new List<ExpectedLabel>();
        var marks = new List<ExpectedMark>();
        void Text(string owner, string text, double x, double y, double size, Color col, string anchor)
        {
            foreach (var l in c.DrawText(text, x, y, size, col, anchor)) if (l.Text.Trim().Length > 0) labels.Add(new ExpectedLabel(owner, l, col));
        }
        if (s.Kind == "flowchart")
        {
            if (s.Title.Length > 0) Text("title", s.Title, width / 2, 28, 18, Ink, "middle");
            var byId = nodes.ToDictionary(n => n.Node.Id, StringComparer.Ordinal);
            for (var ei = 0; ei < s.Edges.Count; ei++)
            {
                ct.ThrowIfCancellationRequested();
                var e = s.Edges[ei];
                var a = byId[e.From];
                double mx, my;
                if (routes[ei] is not { } route)
                {
                    var pts = new List<(double, double)>();
                    double sx = a.X + a.W, sy = a.Y + a.H * 0.3, ex = a.X + a.W, ey = a.Y + a.H * 0.7, c1x = sx + 40, c1y = a.Y, c2x = sx + 40, c2y = a.Y + a.H;
                    for (var i = 0; i <= 16; i++)
                    {
                        var t = i / 16.0; var u = 1 - t;
                        pts.Add((u * u * u * sx + 3 * u * u * t * c1x + 3 * u * t * t * c2x + t * t * t * ex, u * u * u * sy + 3 * u * u * t * c1y + 3 * u * t * t * c2y + t * t * t * ey));
                    }
                    c.Stroke(pts[..^2], 1.5, Line);
                    c.Arrow(pts[^3].Item1, pts[^3].Item2, ex, ey, 1.5, Line, 9);
                    (mx, my) = (a.X + a.W + 30, a.Y + a.H / 2);
                }
                else
                {
                    if (route.Count > 2) c.Stroke(route[..^1], 1.5, Line);
                    var (x1, y1) = route[^2]; var (x2, y2) = route[^1];
                    c.Arrow(x1, y1, x2, y2, 1.5, Line);
                    var (hx, hy) = RasterCanvas.ArrowheadCentroid(x1, y1, x2, y2);
                    marks.Add(new ExpectedMark($"arrow {e.From}->{e.To}", (int)Math.Floor(hx), (int)Math.Floor(hy), Line));
                    (mx, my) = DiagramRenderer.LabelAt(route);
                }
                if (e.Label is { Length: > 0 } lbl)
                {
                    var t = lbl.Length > 40 ? lbl[..40] + "…" : lbl;
                    var w = TextRaster.Width(t, 12) + 10;
                    c.FillRect(mx - w / 2, my - 10, w, 18, White);
                    Text($"edge {e.From}->{e.To}", t, mx, my + 4, 12, Ink, "middle");
                }
            }
            foreach (var p in nodes)
            {
                ct.ThrowIfCancellationRequested();
                var fill = Parse(p.Node.Fill, White);
                List<(double, double)> path = p.Node.Shape switch
                {
                    "ellipse" => RasterCanvas.EllipsePath(Cx(p), Cy(p), p.W / 2, p.H / 2),
                    "diamond" => [(Cx(p), p.Y), (p.X + p.W, Cy(p)), (Cx(p), p.Y + p.H), (p.X, Cy(p))],
                    _ => RasterCanvas.RoundRectPath(p.X, p.Y, p.W, p.H, 6),
                };
                c.Fill([path], fill);
                c.Stroke(path, 1.5, Line, closed: true);
                // a point on the outline: the middle of the top edge (box, ellipse) or of the upper-left side (diamond)
                var (mx0, my0) = p.Node.Shape == "diamond" ? ((p.X + Cx(p)) / 2, (p.Y + Cy(p)) / 2) : (Cx(p), p.Y);
                marks.Add(new ExpectedMark($"node {p.Node.Id}", (int)Math.Floor(mx0), (int)Math.Floor(my0), Line));
                // the label must fit inside its shape: shrink the font for a wide label instead of letting it spill
                var size = DiagramRenderer.FontSize;
                var inner = p.Node.Shape == "diamond" ? p.W * 0.55 : p.Node.Shape == "ellipse" ? p.W * 0.75 : p.W - 12;
                var widest = p.Lines.Max(l => TextRaster.Width(l, size));
                if (widest > inner) size = Math.Max(MinNodeFont, size * inner / widest);
                var lh = size * TextRaster.LineFactor;
                var y0 = Cy(p) - (p.Lines.Length - 1) * lh / 2 + size * 0.36;
                Text($"node {p.Node.Id}", string.Join("\n", p.Lines), Cx(p), y0, size, Parse(null, Ink), "middle");
            }
        }
        else
        {
            foreach (var sh in s.Shapes)
            {
                ct.ThrowIfCancellationRequested();
                var stroke = Parse(DiagramRenderer.ColorOr(sh.Stroke, "black"), (0, 0, 0, 255));
                var hasFill = sh.Fill is not null and not "none";
                switch (sh.Type)
                {
                    case "rect":
                        if (hasFill) c.Fill([RasterCanvas.RectPath(sh.X, sh.Y, sh.W, sh.H)], Parse(sh.Fill, White));
                        if (sh.Stroke != "none") c.Stroke(RasterCanvas.RectPath(sh.X, sh.Y, sh.W, sh.H), 1.5, stroke, closed: true);
                        break;
                    case "ellipse":
                        var ep = RasterCanvas.EllipsePath(sh.X + sh.W / 2, sh.Y + sh.H / 2, sh.W / 2, sh.H / 2);
                        if (hasFill) c.Fill([ep], Parse(sh.Fill, White));
                        if (sh.Stroke != "none") c.Stroke(ep, 1.5, stroke, closed: true);
                        break;
                    case "line": c.Stroke([(sh.X, sh.Y), (sh.X2, sh.Y2)], 2, stroke); break;
                    case "arrow": c.Arrow(sh.X, sh.Y, sh.X2, sh.Y2, 2, stroke); break;
                    case "text":
                        var col = Parse(sh.Fill ?? "black", Ink);
                        Text("text", sh.Text!, sh.X, sh.Y, Math.Clamp(sh.FontSize, 6, 200), col, "start");
                        break;
                    case "image":
                        var a = sh.Image!;
                        var src = a.Mime switch
                        {
                            "image/png" => Png.Decode(a.Bytes, ct),
                            "image/bmp" => Bmp.Decode(a.Bytes, ct),
                            _ => throw new CreativeRejectedException("unsupported_image", $"'{a.Name}' is {a.Mime}; a PNG picture can place PNG or BMP images. Use format 'svg' for JPEG or GIF images."),
                        };
                        int bx = (int)Math.Round(sh.X), by = (int)Math.Round(sh.Y), bw = (int)Math.Round(sh.W), bh = (int)Math.Round(sh.H);
                        int cx0 = Math.Max(0, bx), cy0 = Math.Max(0, by), cx1 = Math.Min(img.Width, bx + bw), cy1 = Math.Min(img.Height, by + bh);
                        if (cx1 <= cx0 || cy1 <= cy0) break;
                        c.Budget.Charge((long)(cx1 - cx0) * (cy1 - cy0));
                        // composed in its own (clipped) box only, never a full-canvas temporary per image
                        var tmp = ImageComposer.Compose(cx1 - cx0, cy1 - cy0, (0, 0, 0, 0), [new CompositionLayer("image", bx - cx0, by - cy0, bw, bh, src)], ct);
                        for (var i = 0; i < tmp.Pixels.Length; i += 4)
                            if (tmp.Pixels[i + 3] > 0) ImageComposer.Blend(img, cx0 + i / 4 % tmp.Width, cy0 + i / 4 / tmp.Width, (tmp.Pixels[i], tmp.Pixels[i + 1], tmp.Pixels[i + 2], tmp.Pixels[i + 3]), 1);
                        break;
                }
            }
        }
        return (img, new RasterPlan(img.Width, img.Height, labels, marks));
    }

    /// <summary>Checks a decoded picture against its plan: size, every label legible, every structural mark present.</summary>
    public static List<string> Check(RgbaImage pic, RasterPlan plan, out List<string> missingLabels)
    {
        var problems = new List<string>();
        missingLabels = [];
        if (pic.Width != plan.Width || pic.Height != plan.Height) { problems.Add($"size is {pic.Width}x{pic.Height}, expected {plan.Width}x{plan.Height}"); return problems; }
        foreach (var l in plan.Labels)
        {
            var (ok, why) = LabelInk.Check(pic, l.Line, l.Color);
            if (!ok) missingLabels.Add($"{l.Owner}: {why}");
        }
        foreach (var m in plan.Marks)
        {
            if (m.X < 0 || m.Y < 0 || m.X >= pic.Width || m.Y >= pic.Height) { problems.Add($"{m.Owner} is outside the picture"); continue; }
            // a 3x3 neighbourhood, so a mark exactly on an anti-aliased edge still counts
            var found = false;
            for (var dy = -1; dy <= 1 && !found; dy++)
                for (var dx = -1; dx <= 1 && !found; dx++)
                {
                    int x = m.X + dx, y = m.Y + dy;
                    if (x < 0 || y < 0 || x >= pic.Width || y >= pic.Height) continue;
                    var p = pic.Get(x, y);
                    found = Math.Abs(p.R - m.Color.R) <= 70 && Math.Abs(p.G - m.Color.G) <= 70 && Math.Abs(p.B - m.Color.B) <= 70 && p.A > 128;
                }
            if (!found) problems.Add($"{m.Owner} isn't drawn");
        }
        return problems;
    }

    private static double Cx(PlacedNode p) => p.X + p.W / 2;
    private static double Cy(PlacedNode p) => p.Y + p.H / 2;

    private static (double, double) Boundary(PlacedNode p, double tx, double ty)
    {
        double cx = Cx(p), cy = Cy(p), dx = tx - cx, dy = ty - cy;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return (cx, cy);
        var sx = Math.Abs(dx) < 1e-9 ? double.MaxValue : p.W / 2 / Math.Abs(dx);
        var sy = Math.Abs(dy) < 1e-9 ? double.MaxValue : p.H / 2 / Math.Abs(dy);
        var t = Math.Min(sx, sy);
        return (cx + dx * t, cy + dy * t);
    }
}
