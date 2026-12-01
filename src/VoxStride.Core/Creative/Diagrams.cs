using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace VoxStride.Core.Creative;

/// <summary>A refused creative request (bad scene, unsupported asset, too large).</summary>
public sealed class CreativeRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record DiagramNode(string Id, string Label, string Shape = "box", string? Fill = null);
public sealed record DiagramEdge(string From, string To, string? Label = null);

/// <summary>A drawing element with explicit coordinates (canvas scenes).</summary>
public sealed record CanvasShape(string Type, double X, double Y, double W = 0, double H = 0, double X2 = 0, double Y2 = 0,
    string? Text = null, string? Fill = null, string? Stroke = null, double FontSize = 14, ImageAsset? Image = null);

/// <summary>A user-provided image embedded in a canvas (bytes already read from an allowed folder and type-checked).</summary>
public sealed record ImageAsset(string Name, string Mime, byte[] Bytes, string Sha256);

/// <summary>A typed, deterministic scene: a flowchart (automatic layered layout) or a canvas (explicit coordinates).</summary>
public sealed record DiagramScene(string Kind, string Title, IReadOnlyList<DiagramNode> Nodes, IReadOnlyList<DiagramEdge> Edges,
    IReadOnlyList<CanvasShape> Shapes, string Direction = "down", int Width = 0, int Height = 0, string? Attribution = null);

/// <summary>Placed node: its rectangle in the output.</summary>
public sealed record PlacedNode(DiagramNode Node, double X, double Y, double W, double H, string[] Lines);

/// <summary>
/// Lays out and renders scenes to SVG. Same scene in → same bytes out (no randomness, invariant culture, fixed fonts and
/// sizes). Every text is XML-escaped; the output has no scripts, event handlers, external references or foreign objects.
/// </summary>
public static class DiagramRenderer
{
    public const int MaxNodes = 80, MaxEdges = 200, MaxShapes = 300, MaxSide = 8000;
    public const double FontSize = 14, LineHeight = 18, CharWidth = 8.4, Margin = 30, LayerGap = 70, NodeGap = 40;
    public const int WrapAt = 24;
    private static readonly Regex Color = new("^(#[0-9a-fA-F]{6}|none|white|black|gray|lightgray|red|green|blue|orange|yellow|purple|teal|navy|lightblue|lightyellow|lightgreen|pink)$", RegexOptions.CultureInvariant);
    public static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,40}$", RegexOptions.CultureInvariant);

    public static string ColorOr(string? c, string fallback)
    {
        if (c is null) return fallback;
        if (!Color.IsMatch(c)) throw new CreativeRejectedException("invalid_color", $"'{c}' isn't a colour I accept (use #RRGGBB or a basic colour name).");
        return c;
    }

    private static string F(double d) => Math.Round(d, 1).ToString("0.#", CultureInfo.InvariantCulture);

    public static string[] Wrap(string label)
    {
        var words = label.Replace("\r", "", StringComparison.Ordinal).Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var cur = new StringBuilder();
        foreach (var w0 in words)
        {
            var w = w0;
            while (w.Length > WrapAt) { if (cur.Length > 0) { lines.Add(cur.ToString()); cur.Clear(); } lines.Add(w[..WrapAt]); w = w[WrapAt..]; }
            if (cur.Length > 0 && cur.Length + 1 + w.Length > WrapAt) { lines.Add(cur.ToString()); cur.Clear(); }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(w);
        }
        if (cur.Length > 0) lines.Add(cur.ToString());
        if (lines.Count == 0) lines.Add("");
        return lines.ToArray();
    }

    /// <summary>Layered layout: layer = longest path from a source (back edges of cycles ignored), order within a layer =
    /// order of first mention. Returns placed nodes and the canvas size.</summary>
    public static (List<PlacedNode> Nodes, double Width, double Height) Layout(DiagramScene s)
    {
        var index = s.Nodes.Select((n, i) => (n.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var adj = s.Nodes.Select(_ => new List<int>()).ToArray();
        foreach (var e in s.Edges) adj[index[e.From]].Add(index[e.To]);
        // back edges by DFS in declaration order
        var state = new int[s.Nodes.Count];
        var back = new HashSet<(int, int)>();
        void Dfs(int u)
        {
            state[u] = 1;
            foreach (var v in adj[u])
                if (state[v] == 1) back.Add((u, v));
                else if (state[v] == 0) Dfs(v);
            state[u] = 2;
        }
        for (var i = 0; i < s.Nodes.Count; i++) if (state[i] == 0) Dfs(i);
        var layer = new int[s.Nodes.Count];
        for (var changed = true; changed;)
        {
            changed = false;
            for (var u = 0; u < s.Nodes.Count; u++)
                foreach (var v in adj[u])
                    if (!back.Contains((u, v)) && u != v && layer[v] < layer[u] + 1) { layer[v] = layer[u] + 1; changed = true; }
        }
        var sized = s.Nodes.Select(n =>
        {
            var lines = Wrap(n.Label);
            var w = Math.Max(120, lines.Max(l => l.Length) * CharWidth + 32);
            var h = 24 + lines.Length * LineHeight;
            if (n.Shape == "diamond") { w *= 1.5; h *= 1.6; }
            return (Node: n, W: w, H: h, Lines: lines);
        }).ToArray();
        var layers = Enumerable.Range(0, s.Nodes.Count).GroupBy(i => layer[i]).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var down = s.Direction != "right";
        // extent of each layer along the cross axis and its thickness along the flow axis
        var cross = layers.Select(l => l.Sum(i => down ? sized[i].W : sized[i].H) + NodeGap * (l.Count - 1)).ToList();
        var thick = layers.Select(l => l.Max(i => down ? sized[i].H : sized[i].W)).ToList();
        var maxCross = cross.Max();
        var placed = new PlacedNode[s.Nodes.Count];
        var flow = Margin;
        for (var li = 0; li < layers.Count; li++)
        {
            var c = Margin + (maxCross - cross[li]) / 2;
            foreach (var i in layers[li])
            {
                var (n, w, h, lines) = sized[i];
                placed[i] = down ? new PlacedNode(n, c, flow + (thick[li] - h) / 2, w, h, lines) : new PlacedNode(n, flow + (thick[li] - w) / 2, c, w, h, lines);
                c += (down ? w : h) + NodeGap;
            }
            flow += thick[li] + LayerGap;
        }
        var flowEnd = flow - LayerGap + Margin;
        var width = down ? maxCross + 2 * Margin : flowEnd;
        var height = (down ? flowEnd : maxCross + 2 * Margin) + (s.Title.Length > 0 ? 30 : 0);
        if (s.Title.Length > 0) placed = placed.Select(p => p with { Y = p.Y + 30 }).ToArray();
        return (placed.ToList(), Math.Ceiling(width), Math.Ceiling(height));
    }

    /// <summary>
    /// U11-D: the polyline of every edge (null for a self loop). A straight line that would pass through another node (an
    /// arrow skipping a layer, e.g. "if not urgent, reply directly") is routed around the side of the drawing instead, in
    /// its own lane, so it is never hidden under a box and its label stays visible. Lanes widen the canvas.
    /// </summary>
    public static List<List<(double X, double Y)>?> Routes(DiagramScene s, List<PlacedNode> nodes, ref double width, ref double height)
    {
        var byId = nodes.ToDictionary(n => n.Node.Id, StringComparer.Ordinal);
        var down = s.Direction != "right";
        var routes = new List<List<(double X, double Y)>?>();
        var lane = 0;
        var far = down ? nodes.Max(n => n.X + n.W) : nodes.Max(n => n.Y + n.H);
        foreach (var e in s.Edges)
        {
            var (a, b) = (byId[e.From], byId[e.To]);
            if (ReferenceEquals(a, b)) { routes.Add(null); continue; }
            var p1 = Boundary(a, Cx(b), Cy(b)); var p2 = Boundary(b, Cx(a), Cy(a));
            var blocked = nodes.Any(n => !ReferenceEquals(n, a) && !ReferenceEquals(n, b) && SegmentHitsBox(p1, p2, n.X - 4, n.Y - 4, n.W + 8, n.H + 8));
            if (!blocked) { routes.Add([p1, p2]); continue; }
            var l = far + 24 + 16 * lane++;
            routes.Add(down
                ? [(a.X + a.W, Cy(a)), (l, Cy(a)), (l, Cy(b)), (b.X + b.W, Cy(b))]
                : [(Cx(a), a.Y + a.H), (Cx(a), l), (Cx(b), l), (Cx(b), b.Y + b.H)]);
        }
        if (lane > 0)
        {
            var need = far + 24 + 16 * (lane - 1) + Margin + 20;   // room for the last lane and its label
            if (down) width = Math.Max(width, Math.Ceiling(need)); else height = Math.Max(height, Math.Ceiling(need));
        }
        return routes;
    }

    /// <summary>Where an edge's label goes: the middle of its longest segment.</summary>
    public static (double X, double Y) LabelAt(List<(double X, double Y)> route)
    {
        var best = 0; var bestLen = -1.0;
        for (var i = 0; i + 1 < route.Count; i++)
        {
            var len = Math.Abs(route[i + 1].X - route[i].X) + Math.Abs(route[i + 1].Y - route[i].Y);
            if (len > bestLen) { bestLen = len; best = i; }
        }
        return ((route[best].X + route[best + 1].X) / 2, (route[best].Y + route[best + 1].Y) / 2);
    }

    private static bool SegmentHitsBox((double X, double Y) p, (double X, double Y) q, double bx, double by, double bw, double bh)
    {
        // Liang-Barsky clip of the segment against the box
        double t0 = 0, t1 = 1, dx = q.X - p.X, dy = q.Y - p.Y;
        foreach (var (pp, qq) in new[] { (-dx, p.X - bx), (dx, bx + bw - p.X), (-dy, p.Y - by), (dy, by + bh - p.Y) })
        {
            if (Math.Abs(pp) < 1e-12) { if (qq < 0) return false; continue; }
            var r = qq / pp;
            if (pp < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
        }
        return t1 - t0 > 1e-9;
    }

    public static void Validate(DiagramScene s)
    {
        if (s.Kind is not ("flowchart" or "canvas")) throw new CreativeRejectedException("invalid_scene", "The scene kind must be 'flowchart' or 'canvas'.");
        if (s.Nodes.Count > MaxNodes || s.Edges.Count > MaxEdges || s.Shapes.Count > MaxShapes) throw new CreativeRejectedException("too_large", "The scene has too many parts.");
        if (s.Kind == "flowchart")
        {
            if (s.Nodes.Count == 0) throw new CreativeRejectedException("invalid_scene", "A flowchart needs at least one node.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in s.Nodes)
            {
                if (!IdPattern.IsMatch(n.Id)) throw new CreativeRejectedException("invalid_scene", $"Node id '{n.Id}' must be letters, digits, '-' or '_'.");
                if (!ids.Add(n.Id)) throw new CreativeRejectedException("invalid_scene", $"Node id '{n.Id}' is used twice.");
                if (n.Shape is not ("box" or "ellipse" or "diamond")) throw new CreativeRejectedException("invalid_scene", "Node shapes are box, ellipse or diamond.");
                ColorOr(n.Fill, "#ffffff");
            }
            foreach (var e in s.Edges)
                if (!ids.Contains(e.From) || !ids.Contains(e.To)) throw new CreativeRejectedException("invalid_scene", $"An arrow refers to a node that doesn't exist ({e.From} → {e.To}).");
        }
        else
        {
            if (s.Width is < 16 or > MaxSide || s.Height is < 16 or > MaxSide) throw new CreativeRejectedException("invalid_size", $"A canvas needs a width and height between 16 and {MaxSide}.");
            foreach (var sh in s.Shapes)
            {
                if (sh.Type is not ("rect" or "ellipse" or "line" or "arrow" or "text" or "image")) throw new CreativeRejectedException("invalid_scene", $"Unknown shape '{sh.Type}'.");
                double[] nums = [sh.X, sh.Y, sh.W, sh.H, sh.X2, sh.Y2, sh.FontSize];
                if (nums.Any(v => double.IsNaN(v) || double.IsInfinity(v) || v < -MaxSide || v > 2 * MaxSide)) throw new CreativeRejectedException("invalid_scene", "A shape has coordinates outside the canvas range.");
                if (sh.Type is "rect" or "ellipse" or "image" && (sh.W <= 0 || sh.H <= 0)) throw new CreativeRejectedException("invalid_scene", "Rectangles, ellipses and images need a positive width and height.");
                if (sh.Type == "text" && string.IsNullOrEmpty(sh.Text)) throw new CreativeRejectedException("invalid_scene", "A text shape needs text.");
                if (sh.Type == "image" && sh.Image is null) throw new CreativeRejectedException("invalid_scene", "An image shape needs an image file.");
                ColorOr(sh.Fill, "none"); ColorOr(sh.Stroke, "black");
            }
        }
    }

    public static byte[] Render(DiagramScene s)
    {
        Validate(s);
        var sb = new StringBuilder();
        double width, height;
        List<PlacedNode> nodes = [];
        List<List<(double X, double Y)>?> routes = [];
        if (s.Kind == "flowchart") { (nodes, width, height) = Layout(s); routes = Routes(s, nodes, ref width, ref height); }
        else { width = s.Width; height = s.Height; }
        if (width > MaxSide || height > MaxSide) throw new CreativeRejectedException("too_large", "The drawing would be too large; split it into smaller diagrams.");
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(width)}\" height=\"{F(height)}\" viewBox=\"0 0 {F(width)} {F(height)}\" role=\"img\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"{F(FontSize)}\">\n");
        sb.Append("<title>").Append(Esc(s.Title.Length > 0 ? s.Title : "Diagram")).Append("</title>\n");
        sb.Append("<desc>Made by VoxStride from a typed scene.").Append(s.Attribution is { Length: > 0 } a ? " Sources: " + Esc(a) : "").Append("</desc>\n");
        sb.Append("<defs><marker id=\"arrow\" viewBox=\"0 0 10 10\" refX=\"10\" refY=\"5\" markerWidth=\"8\" markerHeight=\"8\" orient=\"auto-start-reverse\"><path d=\"M0,0 L10,5 L0,10 z\" fill=\"#333333\"/></marker></defs>\n");
        sb.Append($"<rect class=\"background\" x=\"0\" y=\"0\" width=\"{F(width)}\" height=\"{F(height)}\" fill=\"#ffffff\"/>\n");
        if (s.Kind == "flowchart")
        {
            if (s.Title.Length > 0) sb.Append($"<text class=\"title\" x=\"{F(width / 2)}\" y=\"28\" text-anchor=\"middle\" font-size=\"18\" font-weight=\"bold\">{Esc(s.Title)}</text>\n");
            var byId = nodes.ToDictionary(n => n.Node.Id, StringComparer.Ordinal);
            for (var ei = 0; ei < s.Edges.Count; ei++)
            {
                var e = s.Edges[ei];
                var (a1, b1) = (byId[e.From], byId[e.To]);
                string d;
                double mx, my;
                if (routes[ei] is not { } route) // self loop: a small arc to the right
                {
                    d = $"M{F(a1.X + a1.W)},{F(a1.Y + a1.H * 0.3)} C{F(a1.X + a1.W + 40)},{F(a1.Y)} {F(a1.X + a1.W + 40)},{F(a1.Y + a1.H)} {F(a1.X + a1.W)},{F(a1.Y + a1.H * 0.7)}";
                    (mx, my) = (a1.X + a1.W + 30, Cy(a1));
                }
                else
                {
                    d = "M" + string.Join(" L", route.Select(q => $"{F(q.X)},{F(q.Y)}"));
                    (mx, my) = LabelAt(route);
                }
                sb.Append($"<g class=\"edge\" data-from=\"{Esc(e.From)}\" data-to=\"{Esc(e.To)}\"><path d=\"{d}\" fill=\"none\" stroke=\"#333333\" stroke-width=\"1.5\" marker-end=\"url(#arrow)\"/>");
                if (e.Label is { Length: > 0 } lbl)
                {
                    var w = Math.Min(lbl.Length, 40) * CharWidth * 0.85 + 10;
                    sb.Append($"<rect x=\"{F(mx - w / 2)}\" y=\"{F(my - 10)}\" width=\"{F(w)}\" height=\"18\" fill=\"#ffffff\"/><text class=\"edge-label\" x=\"{F(mx)}\" y=\"{F(my + 4)}\" text-anchor=\"middle\" font-size=\"12\">{Esc(lbl.Length > 40 ? lbl[..40] + "…" : lbl)}</text>");
                }
                sb.Append("</g>\n");
            }
            foreach (var p in nodes)
            {
                var fill = ColorOr(p.Node.Fill, "#ffffff");
                sb.Append($"<g class=\"node\" data-id=\"{Esc(p.Node.Id)}\" data-x=\"{F(p.X)}\" data-y=\"{F(p.Y)}\" data-w=\"{F(p.W)}\" data-h=\"{F(p.H)}\">");
                sb.Append(p.Node.Shape switch
                {
                    "ellipse" => $"<ellipse cx=\"{F(Cx(p))}\" cy=\"{F(Cy(p))}\" rx=\"{F(p.W / 2)}\" ry=\"{F(p.H / 2)}\" fill=\"{fill}\" stroke=\"#333333\" stroke-width=\"1.5\"/>",
                    "diamond" => $"<polygon points=\"{F(Cx(p))},{F(p.Y)} {F(p.X + p.W)},{F(Cy(p))} {F(Cx(p))},{F(p.Y + p.H)} {F(p.X)},{F(Cy(p))}\" fill=\"{fill}\" stroke=\"#333333\" stroke-width=\"1.5\"/>",
                    _ => $"<rect x=\"{F(p.X)}\" y=\"{F(p.Y)}\" width=\"{F(p.W)}\" height=\"{F(p.H)}\" rx=\"6\" fill=\"{fill}\" stroke=\"#333333\" stroke-width=\"1.5\"/>",
                });
                AppendText(sb, Cx(p), Cy(p) - (p.Lines.Length - 1) * LineHeight / 2 + 5, p.Lines, FontSize, "label");
                sb.Append("</g>\n");
            }
        }
        else
        {
            foreach (var sh in s.Shapes)
            {
                var stroke = ColorOr(sh.Stroke, "black"); var fill = ColorOr(sh.Fill, sh.Type == "text" ? "black" : "none");
                sb.Append(sh.Type switch
                {
                    "rect" => $"<rect class=\"shape\" x=\"{F(sh.X)}\" y=\"{F(sh.Y)}\" width=\"{F(sh.W)}\" height=\"{F(sh.H)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.5\"/>",
                    "ellipse" => $"<ellipse class=\"shape\" cx=\"{F(sh.X + sh.W / 2)}\" cy=\"{F(sh.Y + sh.H / 2)}\" rx=\"{F(sh.W / 2)}\" ry=\"{F(sh.H / 2)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.5\"/>",
                    "line" => $"<line class=\"shape\" x1=\"{F(sh.X)}\" y1=\"{F(sh.Y)}\" x2=\"{F(sh.X2)}\" y2=\"{F(sh.Y2)}\" stroke=\"{stroke}\" stroke-width=\"2\"/>",
                    "arrow" => $"<line class=\"shape\" x1=\"{F(sh.X)}\" y1=\"{F(sh.Y)}\" x2=\"{F(sh.X2)}\" y2=\"{F(sh.Y2)}\" stroke=\"{stroke}\" stroke-width=\"2\" marker-end=\"url(#arrow)\"/>",
                    "image" => $"<image class=\"shape\" x=\"{F(sh.X)}\" y=\"{F(sh.Y)}\" width=\"{F(sh.W)}\" height=\"{F(sh.H)}\" preserveAspectRatio=\"xMidYMid meet\" href=\"data:{sh.Image!.Mime};base64,{Convert.ToBase64String(sh.Image.Bytes)}\"/>",
                    _ => "",
                });
                if (sh.Type == "text")
                {
                    var tmp = new StringBuilder();
                    AppendText(tmp, sh.X, sh.Y, sh.Text!.Replace("\r", "", StringComparison.Ordinal).Split('\n'), Math.Clamp(sh.FontSize, 6, 200), "label", "start", fill);
                    sb.Append(tmp);
                }
                sb.Append('\n');
            }
        }
        sb.Append("</svg>\n");
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    private static double Cx(PlacedNode p) => p.X + p.W / 2;
    private static double Cy(PlacedNode p) => p.Y + p.H / 2;

    /// <summary>Where the line from the node's centre towards (tx, ty) leaves its bounding box.</summary>
    private static (double, double) Boundary(PlacedNode p, double tx, double ty)
    {
        double cx = Cx(p), cy = Cy(p), dx = tx - cx, dy = ty - cy;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return (cx, cy);
        var sx = Math.Abs(dx) < 1e-9 ? double.MaxValue : p.W / 2 / Math.Abs(dx);
        var sy = Math.Abs(dy) < 1e-9 ? double.MaxValue : p.H / 2 / Math.Abs(dy);
        var t = Math.Min(sx, sy);
        return (cx + dx * t, cy + dy * t);
    }

    private static void AppendText(StringBuilder sb, double x, double y, string[] lines, double size, string cls, string anchor = "middle", string fill = "#111111")
    {
        sb.Append($"<text class=\"{cls}\" x=\"{F(x)}\" y=\"{F(y)}\" text-anchor=\"{anchor}\" font-size=\"{F(size)}\" fill=\"{fill}\">");
        for (var i = 0; i < lines.Length; i++)
            sb.Append($"<tspan x=\"{F(x)}\" dy=\"{(i == 0 ? "0" : F(size * 1.3))}\">{Esc(lines[i])}</tspan>");
        sb.Append("</text>");
    }

    public static string Esc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (char.IsControl(c) && c is not '\t') continue;              // XML 1.0 forbids most control characters
            if (char.IsSurrogate(c)) { sb.Append(c); continue; }
            sb.Append(c switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;", '\'' => "&apos;", _ => c.ToString() });
        }
        return sb.ToString();
    }
}

/// <summary>What an independent parse of an SVG file finds (used to verify what was written).</summary>
public sealed record SvgReport(double Width, double Height, string Title, IReadOnlyList<(string Id, string Label, double X, double Y, double W, double H)> Nodes,
    IReadOnlyList<(string From, string To)> Edges, IReadOnlyList<string> Texts, IReadOnlyList<string> Forbidden, int Images);

public static class SvgInspector
{
    /// <summary>Parses SVG bytes with DTDs prohibited and no resolver; lists nodes, edges, texts, and anything active
    /// (scripts, event handlers, foreign objects, external references).</summary>
    public static SvgReport Inspect(byte[] svg)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L << 20 };
        var doc = new System.Xml.Linq.XDocument();
        try
        {
            using var r = XmlReader.Create(new MemoryStream(svg), settings);
            doc = System.Xml.Linq.XDocument.Load(r);
        }
        catch (XmlException ex) { throw new CreativeRejectedException("invalid_svg", "The SVG doesn't parse: " + ex.Message); }
        var root = doc.Root ?? throw new CreativeRejectedException("invalid_svg", "Empty SVG.");
        if (root.Name.LocalName != "svg") throw new CreativeRejectedException("invalid_svg", "Not an SVG document.");
        double D(System.Xml.Linq.XElement e, string a) => double.Parse(e.Attribute(a)?.Value ?? "0", CultureInfo.InvariantCulture);
        var forbidden = new List<string>();
        var images = 0;
        foreach (var e in root.DescendantsAndSelf())
        {
            if (e.Name.LocalName is "script" or "foreignObject" or "iframe" or "embed" or "object" or "handler" or "listener") forbidden.Add("element:" + e.Name.LocalName);
            foreach (var a in e.Attributes())
            {
                if (a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase)) forbidden.Add("handler:" + a.Name.LocalName);
                if (a.Name.LocalName == "href")
                {
                    if (e.Name.LocalName == "image" && Regex.IsMatch(a.Value, "^data:image/(png|jpeg|gif|bmp);base64,")) images++;
                    else forbidden.Add("reference:" + (a.Value.Length > 40 ? a.Value[..40] : a.Value));
                }
                if (a.Value.Contains("url(", StringComparison.Ordinal) && !a.Value.StartsWith("url(#", StringComparison.Ordinal)) forbidden.Add("external-url");
            }
        }
        string Text(System.Xml.Linq.XElement t) => string.Join("\n", t.Elements().Where(x => x.Name.LocalName == "tspan").Select(x => x.Value) is var spans && spans.Any() ? spans : [t.Value]);
        var nodes = root.Descendants().Where(e => e.Name.LocalName == "g" && (string?)e.Attribute("class") == "node")
            .Select(g => ((string)g.Attribute("data-id")!, string.Join(" ", g.Descendants().Where(x => x.Name.LocalName == "text").Select(Text)).Replace("\n", " ", StringComparison.Ordinal),
                D(g, "data-x"), D(g, "data-y"), D(g, "data-w"), D(g, "data-h"))).ToList();
        var edges = root.Descendants().Where(e => e.Name.LocalName == "g" && (string?)e.Attribute("class") == "edge")
            .Select(g => ((string)g.Attribute("data-from")!, (string)g.Attribute("data-to")!)).ToList();
        var texts = root.Descendants().Where(e => e.Name.LocalName == "text").Select(Text).ToList();
        var title = root.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value ?? "";
        return new SvgReport(D(root, "width"), D(root, "height"), title, nodes, edges, texts, forbidden, images);
    }

    /// <summary>Pairs of node rectangles that overlap (a readable layout has none).</summary>
    public static List<string> Overlaps(SvgReport r)
    {
        var list = new List<string>();
        for (var i = 0; i < r.Nodes.Count; i++)
            for (var j = i + 1; j < r.Nodes.Count; j++)
            {
                var (a, b) = (r.Nodes[i], r.Nodes[j]);
                if (a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H) list.Add($"{a.Id}/{b.Id}");
            }
        return list;
    }
}
