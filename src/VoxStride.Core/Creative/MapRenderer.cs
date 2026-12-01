using System.Globalization;

namespace VoxStride.Core.Creative;

using Color = (byte R, byte G, byte B, byte A);

public sealed record MapPoint(string Name, double Lat, double Lon);

/// <summary>A labelled point map request: named WGS84 points in a lon/lat box, drawn in plate carrée.</summary>
public sealed record MapSpec(string Title, IReadOnlyList<MapPoint> Points, double West, double East, double South, double North, int Width, string Attribution);

/// <summary>Where a point and its label ended up (label null = no free place, so it was not drawn).</summary>
public sealed record PlacedPoint(MapPoint Point, double X, double Y, TextLine? Label);

/// <summary>
/// Labelled point maps (U11-D, B16): a marker and a label for each named coordinate, in a plate carrée (equirectangular)
/// projection of the given lon/lat box, with a footer that states the data source, the projection and that NO borders or
/// boundaries are drawn (so the picture makes no claim about them). Labels are placed next to their marker on the first
/// free side (right, left, above, below); a label with no free place is not drawn and is reported, never hidden.
/// </summary>
public static class MapRenderer
{
    public const int MaxPoints = 120, MinWidth = 300, MaxWidth = 4000, MaxHeight = 4000;
    public const double Margin = 20, LabelSize = 13, MarkerRadius = 4.5, LabelGap = 9, FooterSize = 11;
    public static readonly Color Marker = (220, 20, 20, 255), MarkerEdge = (110, 0, 0, 255), Frame = (170, 170, 170, 255), Grid = (232, 232, 232, 255);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed record Layout(MapSpec Spec, double Scale, double Top, double PlotW, double PlotH, int Width, int Height, IReadOnlyList<PlacedPoint> Points, IReadOnlyList<string> Footer);

    public static (double W, double E, double S, double N) AutoBounds(IReadOnlyList<MapPoint> pts)
    {
        double w = pts.Min(p => p.Lon), e = pts.Max(p => p.Lon), s = pts.Min(p => p.Lat), n = pts.Max(p => p.Lat);
        var padX = Math.Max(1, (e - w) * 0.12); var padY = Math.Max(1, (n - s) * 0.12);
        return (Math.Max(-180, Math.Floor(w - padX)), Math.Min(180, Math.Ceiling(e + padX)), Math.Max(-85, Math.Floor(s - padY)), Math.Min(85, Math.Ceiling(n + padY)));
    }

    public static void Validate(MapSpec m)
    {
        if (m.Points.Count is 0 or > MaxPoints) throw new CreativeRejectedException("invalid_map", $"A map needs 1 to {MaxPoints} points.");
        double[] box = [m.West, m.East, m.South, m.North];
        if (box.Any(v => double.IsNaN(v) || double.IsInfinity(v)) || m.West < -180 || m.East > 180 || m.South < -85 || m.North > 85 || m.East - m.West < 0.01 || m.North - m.South < 0.01)
            throw new CreativeRejectedException("invalid_map", "The map area must be west < east (−180…180) and south < north (−85…85).");
        if (m.Width is < MinWidth or > MaxWidth) throw new CreativeRejectedException("invalid_size", $"The width must be {MinWidth}–{MaxWidth} pixels.");
        if (m.Attribution.Trim().Length < 3) throw new CreativeRejectedException("invalid_map", "Say where the coordinates come from (attribution): the actual file or website they were taken from, and its licence if known.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in m.Points)
        {
            if (p.Name.Trim().Length == 0) throw new CreativeRejectedException("invalid_map", "Every point needs a name (its label).");
            if (!names.Add(p.Name)) throw new CreativeRejectedException("invalid_map", $"'{p.Name}' is listed twice.");
            if (double.IsNaN(p.Lat) || double.IsNaN(p.Lon) || p.Lon < m.West || p.Lon > m.East || p.Lat < m.South || p.Lat > m.North)
                throw new CreativeRejectedException("outside_map", $"'{p.Name}' ({p.Lat.ToString("0.##", Inv)}, {p.Lon.ToString("0.##", Inv)}) is outside the map area.");
        }
    }

    public static string FooterText(MapSpec m) =>
        "Points only: no borders or boundaries are drawn, and none are claimed. " +
        $"Projection: plate carrée (equirectangular), {Deg(m.West, 'E', 'W')}–{Deg(m.East, 'E', 'W')}, {Deg(m.South, 'N', 'S')}–{Deg(m.North, 'N', 'S')}. Data: {m.Attribution.Trim()}";

    private static string Deg(double v, char pos, char neg) => Math.Abs(v).ToString("0.##", Inv) + "°" + (v >= 0 ? pos : neg);

    /// <summary>Word-wraps to a pixel width with the bundled font.</summary>
    public static List<string> Wrap(string text, double width, double size)
    {
        var lines = new List<string>(); var cur = "";
        foreach (var w in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = cur.Length == 0 ? w : cur + " " + w;
            if (cur.Length > 0 && TextRaster.Width(next, size) > width) { lines.Add(cur); cur = w; }
            else cur = next;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }

    public static (double X, double Y) Project(Layout l, double lat, double lon) => (Margin + (lon - l.Spec.West) * l.Scale, l.Top + (l.Spec.North - lat) * l.Scale);
    public static (double Lat, double Lon) Unproject(Layout l, double x, double y) => (l.Spec.North - (y - l.Top) / l.Scale, l.Spec.West + (x - Margin) / l.Scale);

    public static Layout Plan(MapSpec m)
    {
        Validate(m);
        var scale = (m.Width - 2 * Margin) / (m.East - m.West);
        var top = m.Title.Length > 0 ? 50.0 : Margin;
        var plotW = m.Width - 2 * Margin; var plotH = (m.North - m.South) * scale;
        var footer = Wrap(FooterText(m), plotW, FooterSize);
        var height = (int)Math.Ceiling(top + plotH + 12 + footer.Count * FooterSize * TextRaster.LineFactor + 10);
        if (height > MaxHeight) throw new CreativeRejectedException("too_large", "That map area is too tall for the width; choose a wider or smaller area.");
        var l0 = new Layout(m, scale, top, plotW, plotH, m.Width, height, [], footer);
        // markers first (labels must not cover any marker), then labels in the order given
        var pos = m.Points.Select(p => (P: p, XY: Project(l0, p.Lat, p.Lon))).ToList();
        var taken = pos.Select(q => (X: q.XY.X - MarkerRadius - 1, Y: q.XY.Y - MarkerRadius - 1, W: 2 * MarkerRadius + 2, H: 2 * MarkerRadius + 2)).ToList();
        var placed = new List<PlacedPoint>();
        double a = TextRaster.AscentPx(LabelSize), d = TextRaster.DescentPx(LabelSize);
        foreach (var (p, (x, y)) in pos)
        {
            var w = TextRaster.Width(p.Name, LabelSize);
            (double X, double B)[] options =
            [
                (x + LabelGap, y + (a - d) / 2), (x - LabelGap - w, y + (a - d) / 2),
                (x - w / 2, y - LabelGap - d), (x - w / 2, y + LabelGap + a),
            ];
            TextLine? chosen = null;
            foreach (var (lx, lb) in options)
            {
                var box = (X: lx - 2, Y: lb - a - 2, W: w + 4, H: a + d + 4);
                var inside = box.X >= Margin && box.Y >= top && box.X + box.W <= Margin + plotW && box.Y + box.H <= top + plotH;
                if (!inside || taken.Any(t => box.X < t.X + t.W && t.X < box.X + box.W && box.Y < t.Y + t.H && t.Y < box.Y + box.H)) continue;
                chosen = new TextLine(p.Name, lx, lb, LabelSize, lx, lb - a, w, a + d, TrueTypeFont.Default.CanDraw(p.Name, out _));
                taken.Add(box);
                break;
            }
            placed.Add(new PlacedPoint(p, x, y, chosen));
        }
        return l0 with { Points = placed };
    }

    /// <summary>Renders the planned map to pixels and returns what the read-back check must find.</summary>
    public static (RgbaImage Image, RasterPlan Plan) RenderPng(Layout l, CancellationToken ct = default)
    {
        var img = new RgbaImage(l.Width, l.Height);
        Array.Fill(img.Pixels, (byte)255);
        var c = new RasterCanvas(img, new RasterBudget(), ct);
        var labels = new List<ExpectedLabel>(); var marks = new List<ExpectedMark>();
        var m = l.Spec;
        // light graticule every 1, 2, 5 or 10 degrees (orientation only; not a boundary)
        var step = new[] { 1.0, 2, 5, 10, 20, 30 }.First(s => (m.East - m.West) / s <= 12 || s == 30);
        for (var lon = Math.Ceiling(m.West / step) * step; lon <= m.East + 1e-9; lon += step) { var x = Project(l, m.North, lon).X; c.Stroke([(x, l.Top), (x, l.Top + l.PlotH)], 1, Grid); }
        for (var lat = Math.Ceiling(m.South / step) * step; lat <= m.North + 1e-9; lat += step) { var y = Project(l, lat, m.West).Y; c.Stroke([(Margin, y), (Margin + l.PlotW, y)], 1, Grid); }
        c.Stroke(RasterCanvas.RectPath(Margin, l.Top, l.PlotW, l.PlotH), 1, Frame, closed: true);
        if (m.Title.Length > 0)
            foreach (var t in c.DrawText(m.Title, l.Width / 2.0, 32, 18, SceneRaster.Ink, "middle")) labels.Add(new ExpectedLabel("title", t, SceneRaster.Ink));
        // all dark rims first, then all red discs: markers that touch never hide each other's centre
        foreach (var p in l.Points) c.Fill([RasterCanvas.EllipsePath(p.X, p.Y, MarkerRadius + 1, MarkerRadius + 1)], MarkerEdge);
        foreach (var p in l.Points)
        {
            ct.ThrowIfCancellationRequested();
            c.Fill([RasterCanvas.EllipsePath(p.X, p.Y, MarkerRadius, MarkerRadius)], Marker);
            marks.Add(new ExpectedMark("marker " + p.Point.Name, (int)Math.Floor(p.X), (int)Math.Floor(p.Y), Marker));
        }
        foreach (var p in l.Points)
        {
            if (p.Label is { Drawn: true } lb)
            {
                c.FillRect(lb.BoxX - 2, lb.BoxY - 1, lb.BoxW + 4, lb.BoxH + 2, (255, 255, 255, 230));
                var drawn = c.DrawText(lb.Text, lb.X, lb.Baseline, lb.Size, SceneRaster.Ink, "start")[0];
                labels.Add(new ExpectedLabel("label " + p.Point.Name, drawn, SceneRaster.Ink));
            }
            else if (p.Label is { } bad)
                labels.Add(new ExpectedLabel("label " + p.Point.Name, bad, SceneRaster.Ink));   // can't be drawn: reported by the check
            else
                labels.Add(new ExpectedLabel("label " + p.Point.Name, new TextLine(p.Point.Name, p.X + LabelGap, p.Y, LabelSize, p.X + LabelGap, p.Y, 0, 0, false), SceneRaster.Ink));
        }
        var fy = l.Top + l.PlotH + 12 + TextRaster.AscentPx(FooterSize);
        foreach (var t in c.DrawText(string.Join("\n", l.Footer), Margin, fy, FooterSize, (60, 60, 60, 255), "start")) labels.Add(new ExpectedLabel("footer", t, (60, 60, 60, 255)));
        return (img, new RasterPlan(l.Width, l.Height, labels, marks));
    }

    /// <summary>The same map as an SVG canvas scene (format svg).</summary>
    public static DiagramScene SvgScene(Layout l)
    {
        var m = l.Spec;
        var shapes = new List<CanvasShape> { new("rect", Margin, l.Top, l.PlotW, l.PlotH, Fill: "none", Stroke: "gray") };
        if (m.Title.Length > 0) shapes.Add(new CanvasShape("text", Margin, 32, Text: m.Title, Fill: "black", FontSize: 18));
        foreach (var p in l.Points)
            shapes.Add(new CanvasShape("ellipse", p.X - MarkerRadius, p.Y - MarkerRadius, 2 * MarkerRadius, 2 * MarkerRadius, Fill: "red", Stroke: "#6e0000"));
        foreach (var p in l.Points.Where(p => p.Label is { Drawn: true }))
            shapes.Add(new CanvasShape("text", p.Label!.X, p.Label.Baseline, Text: p.Point.Name, Fill: "#111111", FontSize: LabelSize));
        shapes.Add(new CanvasShape("text", Margin, l.Top + l.PlotH + 12 + TextRaster.AscentPx(FooterSize), Text: string.Join("\n", l.Footer), Fill: "#3c3c3c", FontSize: FooterSize));
        return new DiagramScene("canvas", m.Title, [], [], shapes, "down", l.Width, l.Height, m.Attribution);
    }
}
