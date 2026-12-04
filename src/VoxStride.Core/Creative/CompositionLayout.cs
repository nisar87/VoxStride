using System.Globalization;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Creative;

/// <summary>One computed panel of a composition: its box and the top of the caption space under it.</summary>
public sealed record PanelBox(int X, int Y, int W, int H, int CaptionY, int CaptionH);

/// <summary>
/// Layout helpers of create_image_composition (owner request 2026-12-04, "the tool computes the coordinates"): the model
/// names an arrangement (row, column or grid of panels with a locked aspect such as 3:2, gaps and margins) and places
/// layers inside a panel in percent of that panel, so items never touch, keep their true proportions and details stay
/// sized relative to their parent. The result is plain pixel layers, drawn and verified exactly as before.
/// </summary>
public static class CompositionLayout
{
    public const int MaxPanels = 12;

    /// <summary>Panels centred on the canvas, all the same size, as large as the canvas allows with the gaps and margins.</summary>
    public static IReadOnlyList<PanelBox> Arrange(int canvasW, int canvasH, JsonObject spec)
    {
        var count = Int(spec, "count", 0);
        if (count is < 1 or > MaxPanels) throw new CreativeRejectedException("invalid_layout", $"panels.count must be 1 to {MaxPanels}.");
        var arrange = spec["arrange"]?.GetValue<string>() ?? "row";
        var (cols, rows) = arrange switch
        {
            "row" => (count, 1),
            "column" => (1, count),
            "grid" => Grid(count, Int(spec, "columns", 0)),
            _ => throw new CreativeRejectedException("invalid_layout", "panels.arrange must be row, column or grid."),
        };
        var minSide = Math.Min(canvasW, canvasH);
        var gap = Int(spec, "gap", Math.Max(16, minSide / 20));
        var margin = Int(spec, "margin", Math.Max(16, minSide / 20));
        var caption = Int(spec, "captionHeight", 0);
        if (gap < 0 || margin < 0 || caption < 0) throw new CreativeRejectedException("invalid_layout", "gap, margin and captionHeight can't be negative.");
        var aspect = ParseAspect(spec["aspect"]?.GetValue<string>());

        double availW = canvasW - 2.0 * margin - (cols - 1) * gap;
        double availH = canvasH - 2.0 * margin - (rows - 1) * gap - rows * caption;
        double w = availW / cols, h = availH / rows;
        if (aspect is { } a)
        {
            if (w / h > a) w = h * a; else h = w / a;
        }
        if (w < 8 || h < 8) throw new CreativeRejectedException("invalid_layout", "The canvas is too small for that many panels with these gaps and margins; make the canvas bigger.");
        var totalW = cols * w + (cols - 1) * gap;
        var totalH = rows * (h + caption) + (rows - 1) * gap;
        var left = (canvasW - totalW) / 2; var top = (canvasH - totalH) / 2;
        var res = new List<PanelBox>(count);
        for (var i = 0; i < count; i++)
        {
            int c = i % cols, r = i / cols;
            // a last grid row that isn't full is centred too
            var inRow = r == rows - 1 ? count - r * cols : cols;
            var rowLeft = left + (totalW - (inRow * w + (inRow - 1) * gap)) / 2;
            var x = rowLeft + c * (w + gap);
            var y = top + r * (h + caption + gap);
            res.Add(new PanelBox((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(w), (int)Math.Round(h), (int)Math.Round(y + h), caption));
        }
        return res;
    }

    private static (int Cols, int Rows) Grid(int count, int columns)
    {
        var cols = columns > 0 ? Math.Min(columns, count) : (int)Math.Ceiling(Math.Sqrt(count));
        return (cols, (count + cols - 1) / cols);
    }

    /// <summary>"3:2", "16:9", "1:1" or "1.5" → width / height; null for none.</summary>
    public static double? ParseAspect(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var parts = s.Split(':', '/', 'x', 'X');
        double v;
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b > 0) v = a / b;
        else if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) v = 0;
        if (v is < 0.05 or > 20 || double.IsNaN(v)) throw new CreativeRejectedException("invalid_layout", $"'{s}' isn't an aspect ratio like 3:2 or 16:9.");
        return v;
    }

    /// <summary>
    /// Turns a layer that is placed relative to a panel (or to the canvas) into a plain pixel layer: 'box' is
    /// [x, y, w, h] in percent of the panel; with only [x, y, w] the height equals the width in pixels (a true circle,
    /// square or regular star); anchor 'center' means x, y is the centre. A text layer with a panel and no position
    /// becomes that panel's caption, centred in the caption space (or just under the panel). Layers without panel or
    /// box are returned unchanged.
    /// </summary>
    public static JsonObject Resolve(JsonObject layer, IReadOnlyList<PanelBox> panels, int canvasW, int canvasH)
    {
        var hasPanel = layer["panel"] is JsonValue;
        var box = layer["box"] as JsonArray;
        if (!hasPanel && box is null) return layer;
        var o = (JsonObject)layer.DeepClone();
        o.Remove("panel"); o.Remove("box"); o.Remove("anchor");
        PanelBox p;
        if (hasPanel)
        {
            var n = Int(layer, "panel", 0);
            if (n < 1 || n > panels.Count) throw new CreativeRejectedException("invalid_layout", panels.Count == 0 ? "A layer names a panel, but there are no panels: add 'panels' first." : $"panel must be 1 to {panels.Count}.");
            p = panels[n - 1];
        }
        else p = new PanelBox(0, 0, canvasW, canvasH, canvasH, 0);
        var type = layer["type"]?.GetValue<string>() ?? "";
        var center = layer["anchor"]?.GetValue<string>() == "center";
        if (box is null)
        {
            // panel only: an image/shape fills the panel; text is the caption
            if (type == "text")
            {
                var size = Int(layer, "fontSize", 16);
                var (tw, th) = TextRaster.Measure(layer["text"]?.GetValue<string>() ?? "", size);
                var capTop = p.CaptionH > 0 ? p.CaptionY + (p.CaptionH - th) / 2 : p.CaptionY + size * 0.4;
                o["x"] = (int)Math.Round(p.X + (p.W - tw) / 2); o["y"] = (int)Math.Round(capTop);
            }
            else { o["x"] = p.X; o["y"] = p.Y; o["w"] = p.W; o["h"] = p.H; }
            return o;
        }
        if (box.Count is < 2 or > 4) throw new CreativeRejectedException("invalid_layout", "box is [x, y, w, h] in percent of the panel.");
        double Pct(int i) => box[i] is JsonValue v && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d is >= -100 and <= 200
            ? d : throw new CreativeRejectedException("invalid_layout", "box values are percentages from -100 to 200.");
        var x = p.X + Pct(0) / 100 * p.W; var y = p.Y + Pct(1) / 100 * p.H;
        if (type == "text")
        {
            if (center)
            {
                var size = Int(layer, "fontSize", 16);
                var (tw, th) = TextRaster.Measure(layer["text"]?.GetValue<string>() ?? "", size);
                x -= tw / 2; y -= th / 2;
            }
            o["x"] = (int)Math.Round(x); o["y"] = (int)Math.Round(y);
            return o;
        }
        if (box.Count < 3) throw new CreativeRejectedException("invalid_layout", "box needs at least [x, y, w] for a shape or image.");
        var w = Pct(2) / 100 * p.W;
        var h = box.Count == 4 ? Pct(3) / 100 * p.H : w;
        if (center) { x -= w / 2; y -= h / 2; }
        o["x"] = (int)Math.Round(x); o["y"] = (int)Math.Round(y);
        o["w"] = Math.Max(1, (int)Math.Round(w)); o["h"] = Math.Max(1, (int)Math.Round(h));
        return o;
    }

    private static int Int(JsonObject a, string k, int def) =>
        a[k] is JsonValue v && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (int)Math.Round(d) : def;
}
