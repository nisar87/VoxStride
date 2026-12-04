using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Sdk;

namespace VoxStride.Core.Tools;

/// <summary>Shared helpers of the create_* tools: new files only, in an allowed folder, never overwritten.</summary>
public abstract class CreativeToolBase(FileScope scope) : FileOpsToolBase(scope)
{
    protected const int MaxAssetBytes = 10 << 20, MaxAssetsTotal = 30 << 20;
    protected static JsonObject FolderArg => Schema.Str("Where to save it, e.g. 'Pictures' or 'Documents\\\\Diagrams'", null, 400);
    protected static JsonObject NameArg => Schema.Str("File name without extension", @"^[^\\/:*?""<>|]{1,100}$", 100);
    protected static ValueTask<ToolValidation> Invalid(string code, string message) => ValueTask.FromResult(ToolValidation.Invalid(code, message));

    /// <summary>Owner request 2026-12-04 (the squeezed Austria/Pakistan flags): how to draw well, in every drawing tool's description.</summary>
    protected const string DrawingRules =
        "DRAWING RULES: plan the layout first. Keep true proportions (most flags 3:2), never squeeze. Separate items get clear gaps and margins and never touch. " +
        "Main subject large and centred; size details against their parent (a flag's crescent spans about half its field's height). " +
        "Real colours: official hex for flags (Pakistan #01411C, Austria #C8102E), not bright defaults. Captions under their item. ";

    protected static JsonObject ReviseArg => Schema.Bool("true = redraw the picture you just made with this same folder and name (after looking at it), replacing it. Only for your own picture from a moment ago, at most " + DrawnPictures.MaxRevisions + " times.");

    protected static bool IsRevision(JsonObject args) => args["revise"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    protected bool TryTarget(JsonObject args, string ext, out string target, out string error)
    {
        target = ""; error = "";
        // the folder is required, so the task gate's write-path check sees the real target folder
        if (!Scope.TryResolve(Str(args, "folder"), out var folder, out error)) return false;
        if (!Directory.Exists(folder)) { error = "That folder doesn't exist."; return false; }
        var name = Str(args, "name").Trim().TrimEnd('.');
        if (name.Length == 0 || CreateFolderTool.IsReservedName(name)) { error = "That isn't a valid file name."; return false; }
        if (IsRevision(args))
        {
            // look-and-fix: only the picture this app itself made a moment ago, still unchanged on disk, is replaced
            target = Path.Combine(folder, name + "." + ext);
            if (!Scope.TryResolve(target, out target, out error)) return false;
            return DrawnPictures.CanRevise(target, out error);
        }
        target = CreateDocumentTool.FreeName(folder, name, ext);
        return Scope.TryResolve(target, out target, out error);
    }

    /// <summary>Writes the picture (a new file, or the replacement of our own picture for a revision), remembers it for a
    /// later revision and adds a small preview to the result so the model can look at what it drew.</summary>
    protected static async Task<ToolResult?> WritePictureAsync(JsonObject args, string target, byte[] bytes, ToolContext ctx, CancellationToken ct)
    {
        var revise = IsRevision(args);
        ctx.EnsureCanWrite(ct);
        if (revise && !DrawnPictures.CanRevise(target, out var why)) return ToolResult.Fail("not_revisable", why);
        try { await WriteNewAsync(target, bytes, ct, replace: revise); }
        catch (IOException) when (!revise && File.Exists(target)) { return ToolResult.Fail("exists", "A file with that name appeared just now; nothing was overwritten."); }
        DrawnPictures.Remember(target, bytes);
        return null;
    }

    /// <summary>Adds the look-and-fix fields to a successful picture result (PNG only).</summary>
    protected static void AddLook(JsonObject state, string target, byte[] png, CancellationToken ct)
    {
        var left = DrawnPictures.RevisionsLeft(target);
        state["revisionsLeft"] = left;
        if (left <= 0) return;   // no fix is possible any more, so no picture is sent (saves a model image)
        if (DrawnPictures.Preview(png, ct) is not { } id) return;
        state["imageRef"] = id;
        state["review"] = "The picture you drew is sent with this result. Compare it with what the user asked: true proportions, a clear gap between separate items, " +
                          "the main subject large and centred, details sized correctly against their parent, real colours, correct words. Only if something is clearly wrong, " +
                          "call this tool again with the same folder and name, revise true and the corrected input. If it looks right, don't redraw; just tell the user it's ready.";
    }

    /// <summary>Reads a user-provided image inside the allowed folders (no web assets), with its type taken from the bytes.</summary>
    protected ImageAsset ReadAsset(string input, ref long total)
    {
        if (!Scope.TryResolve(input, out var path, out var err)) throw new CreativeRejectedException("path_not_allowed", err);
        if (Developer.CodeWorkspace.IsSecretLike(path)) throw new CreativeRejectedException("sensitive_file", "That looks like a credentials or key file, so I don't use it.");
        var info = new FileInfo(path);
        if (!info.Exists) throw new CreativeRejectedException("not_found", $"I couldn't find the image '{Path.GetFileName(path)}'.");
        if (info.Length > MaxAssetBytes || (total += info.Length) > MaxAssetsTotal) throw new CreativeRejectedException("too_large", "The images are too large (10 MB each, 30 MB together).");
        var bytes = File.ReadAllBytes(path);
        var mime = Png.IsPng(bytes) ? "image/png"
            : bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? "image/jpeg"
            : bytes.Length > 6 && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8' ? "image/gif"
            : Bmp.IsBmp(bytes) ? "image/bmp"
            : throw new CreativeRejectedException("unsupported_image", $"'{Path.GetFileName(path)}' isn't a PNG, JPEG, GIF or BMP image.");
        return new ImageAsset(Path.GetFileName(path), mime, bytes, Developer.CodeWorkspace.Sha256(bytes));
    }

    /// <summary>
    /// Writes a NEW file atomically (U11-D review): the bytes go to a temporary file in the same folder, which is flushed to
    /// disk and then moved to the target name without overwriting (an existing file makes the move fail; nothing is
    /// replaced). On any failure or cancellation the temporary file is deleted, so a partial file never appears under the
    /// target name.
    /// </summary>
    internal static async Task WriteNewAsync(string target, byte[] bytes, CancellationToken ct, bool replace = false)
    {
        var dir = Path.GetDirectoryName(target)!;
        CleanStaleTemps(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.vxtmp");
        try
        {
            await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                // hidden while it is being written (Windows), so the user never sees the half-written copy
                if (OperatingSystem.IsWindows()) File.SetAttributes(temp, File.GetAttributes(temp) | FileAttributes.Hidden);
                await fs.WriteAsync(bytes, ct);
                await fs.FlushAsync(ct);
                fs.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows()) File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.Hidden);   // the new file itself is visible
            File.Move(temp, target, overwrite: replace);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { /* best effort; the temp name is hidden-style and never the target */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex OwnTemp = new(@"^\..+\.[0-9a-f]{32}\.vxtmp$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    /// <summary>Temp files of OUR pattern left by a crash (older than 10 minutes, so a write in progress is never touched).</summary>
    internal static void CleanStaleTemps(string dir, DateTime? nowUtc = null)
    {
        try
        {
            var limit = (nowUtc ?? DateTime.UtcNow) - TimeSpan.FromMinutes(10);
            foreach (var f in Directory.EnumerateFiles(dir, "*.vxtmp").Take(200))
                if (OwnTemp.IsMatch(Path.GetFileName(f)) && File.GetLastWriteTimeUtc(f) < limit)
                    try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// U11-D: independent read-back of a written picture: the file must be exactly what was written, decode as a PNG of
    /// the planned size and show every planned mark; every planned label must be legible on the decoded pixels. A missing
    /// label makes the step Partial (the file is there, the rest verified), so a picture without its labels is never
    /// reported as a success.
    /// </summary>
    internal static ToolVerification VerifyPicture(string target, byte[] written, RasterPlan plan, string what, CancellationToken ct)
    {
        var disk = ReadBack(target, RasterLimits.MaxFileBytes);
        if (disk is null) return new ToolVerification(false, ToolOutcome.Unknown, $"The saved {what} isn't there.");
        if (!disk.AsSpan().SequenceEqual(written)) return new ToolVerification(false, ToolOutcome.Unknown, $"The saved {what} isn't what was written.");
        RgbaImage pic;
        try { pic = Png.Decode(disk, ct); }
        catch (CreativeRejectedException ex) { return new ToolVerification(false, ToolOutcome.Unknown, $"The saved {what} doesn't open as a picture: " + ex.Message); }
        var problems = SceneRaster.Check(pic, plan, out var missing);
        if (problems.Count > 0) return new ToolVerification(false, ToolOutcome.Unknown, $"The saved {what} didn't check out: " + string.Join("; ", problems.Take(3)));
        if (missing.Count > 0)
            return new ToolVerification(true, ToolOutcome.Partial, $"I saved the {what} as {Path.GetFileName(target)}, but {missing.Count} label(s) aren't legible in it, so it isn't finished: " +
                string.Join("; ", missing.Take(4)) + (missing.Count > 4 ? $"; and {missing.Count - 4} more" : "") + ".");
        return new ToolVerification(true, ToolOutcome.Success, $"I saved the {what} as {Path.GetFileName(target)} ({plan.Width}×{plan.Height}); all {plan.Labels.Count} labels match the planned rendering in the saved file.");
    }

    protected static byte[]? ReadBack(string target, int max)
    {
        var info = new FileInfo(target);
        return info.Exists && info.Length <= max ? File.ReadAllBytes(target) : null;
    }
}

/// <summary>
/// create_diagram: draws a flowchart (automatic layout) or a canvas (explicit shapes, optionally the user's own images) as
/// a PNG picture (U11-D, G-1: opens in Paint, Photos and every viewer; files_open allows it) or an SVG file. Deterministic
/// geometry. SVG is verified by parsing the written file back (size, every label, every arrow, no active content, no
/// overlapping boxes); PNG by decoding the written file and checking its size, every node outline and arrowhead, and that
/// every label is legible at its place (<see cref="LabelInk"/>). A label that isn't legible makes the result Partial,
/// never a success.
/// </summary>
public sealed class CreateDiagramTool(FileScope scope) : CreativeToolBase(scope)
{
    private static JsonObject Num(string d, int min, int max) => Schema.Int(d, min, max);

    public override ToolDefinition Definition { get; } = new(
        "create_diagram",
        "Draw a diagram as a NEW picture: format 'png' (default; opens in Paint, Photos and any image editor) or 'svg' (browsers, vector editors). kind 'flowchart': give nodes (id, label, shape box/ellipse/diamond) and edges (from, to, optional label); the layout is automatic. " +
        "kind 'canvas': give width, height and shapes (rect, ellipse, line, arrow, text, image from the user's own files) with coordinates. PNG text uses Latin letters only (use svg for other scripts). " +
        "Flags and side-by-side pictures: create_image_composition. " + DrawingRules + "Never overwrites another file.",
        Schema.Object(
            ("folder", FolderArg, true),
            ("name", NameArg, true),
            ("format", Schema.Str("png (default) or svg", null, 3, "png", "svg"), false),
            ("kind", Schema.Str("flowchart or canvas", null, 10, "flowchart", "canvas"), true),
            ("title", Schema.Str("Title shown at the top", null, 120), false),
            ("direction", Schema.Str("Flowchart direction: down (default) or right", null, 6, "down", "right"), false),
            ("width", Num("Canvas width in pixels", 16, DiagramRenderer.MaxSide), false),
            ("height", Num("Canvas height in pixels", 16, DiagramRenderer.MaxSide), false),
            ("nodes", Schema.Array("Flowchart nodes", Schema.Object(
                ("id", Schema.Str("Short id", "^[A-Za-z0-9_-]{1,40}$", 40), true),
                ("label", Schema.Str("Text in the box", null, 200), true),
                ("shape", Schema.Str("box (default), ellipse or diamond", null, 8, "box", "ellipse", "diamond"), false),
                ("fill", Schema.Str("Colour, e.g. #e8f0fe or lightblue", null, 12), false)), DiagramRenderer.MaxNodes), false),
            ("edges", Schema.Array("Flowchart arrows", Schema.Object(
                ("from", Schema.Str("Node id", "^[A-Za-z0-9_-]{1,40}$", 40), true),
                ("to", Schema.Str("Node id", "^[A-Za-z0-9_-]{1,40}$", 40), true),
                ("label", Schema.Str("Text on the arrow", null, 60), false)), DiagramRenderer.MaxEdges), false),
            ("shapes", Schema.Array("Canvas shapes", Schema.Object(
                ("type", Schema.Str("rect, ellipse, line, arrow, text or image", null, 8, "rect", "ellipse", "line", "arrow", "text", "image"), true),
                ("x", Num("Left / start x", -DiagramRenderer.MaxSide, 2 * DiagramRenderer.MaxSide), true),
                ("y", Num("Top / start y (text: baseline)", -DiagramRenderer.MaxSide, 2 * DiagramRenderer.MaxSide), true),
                ("w", Num("Width", 0, 2 * DiagramRenderer.MaxSide), false),
                ("h", Num("Height", 0, 2 * DiagramRenderer.MaxSide), false),
                ("x2", Num("Line end x", -DiagramRenderer.MaxSide, 2 * DiagramRenderer.MaxSide), false),
                ("y2", Num("Line end y", -DiagramRenderer.MaxSide, 2 * DiagramRenderer.MaxSide), false),
                ("text", Schema.Str("Text (type text)", null, 500), false),
                ("fill", Schema.Str("Fill colour", null, 12), false),
                ("stroke", Schema.Str("Line colour", null, 12), false),
                ("fontSize", Num("Font size", 6, 200), false),
                ("imagePath", Schema.Str("The user's image file (type image), e.g. 'Pictures\\\\logo.png'", null, 400), false)), DiagramRenderer.MaxShapes), false),
            ("attribution", Schema.Str("Sources/licences of any data or images used, stored in the file", null, 500), false),
            ("revise", ReviseArg, false)),
        RiskTier.LowReversible, true);

    internal static DiagramScene Scene(JsonObject a, Func<string, ImageAsset> asset)
    {
        string S(JsonObject o, string k, string d = "") => o[k]?.GetValue<string>() ?? d;
        double N(JsonObject o, string k, double d = 0) => o[k] is JsonValue v ? double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : d;
        var nodes = (a["nodes"] as JsonArray ?? []).OfType<JsonObject>().Select(o => new DiagramNode(S(o, "id"), S(o, "label"), S(o, "shape", "box"), o["fill"]?.GetValue<string>())).ToList();
        var edges = (a["edges"] as JsonArray ?? []).OfType<JsonObject>().Select(o => new DiagramEdge(S(o, "from"), S(o, "to"), o["label"]?.GetValue<string>())).ToList();
        var shapes = (a["shapes"] as JsonArray ?? []).OfType<JsonObject>().Select(o => new CanvasShape(S(o, "type"), N(o, "x"), N(o, "y"), N(o, "w"), N(o, "h"), N(o, "x2"), N(o, "y2"),
            o["text"]?.GetValue<string>(), o["fill"]?.GetValue<string>(), o["stroke"]?.GetValue<string>(), N(o, "fontSize", 14),
            S(o, "type") == "image" && o["imagePath"]?.GetValue<string>() is { } p ? asset(p) : null)).ToList();
        return new DiagramScene(S(a, "kind"), S(a, "title"), nodes, edges, shapes, S(a, "direction", "down"), (int)N(a, "width"), (int)N(a, "height"), a["attribution"]?.GetValue<string>());
    }

    /// <summary>A plain-text account of what the picture shows (stored in the PNG, like the SVG's own text), for search
    /// and accessibility: node labels, arrows, canvas texts.</summary>
    internal static string Describe(DiagramScene s)
    {
        string One(string t) => t.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        if (s.Kind == "flowchart")
            return "Nodes: " + string.Join(" | ", s.Nodes.Select(n => $"{n.Id}={One(n.Label)}")) + ". Arrows: " +
                   string.Join(" | ", s.Edges.Select(e => $"{e.From}->{e.To}" + (e.Label is { Length: > 0 } l ? $" ({One(l)})" : ""))) + ".";
        return "Texts: " + string.Join(" | ", s.Shapes.Where(x => x.Type == "text").Select(x => One(x.Text!))) + ".";
    }

    private static string Format(JsonObject args) => args["format"]?.GetValue<string>() == "svg" ? "svg" : "png";

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var format = Format(args);
        if (!TryTarget(args, format, out var target, out var err)) return Invalid("path_not_allowed", err);
        long total = 0;
        try
        {
            var scene = Scene(args, p => ReadAsset(p, ref total));
            if (format == "png")
            {
                var (img, plan) = SceneRaster.Render(scene, ct);
                var meta = new Dictionary<string, string> { ["Software"] = "VoxStride", ["Title"] = scene.Title.Length > 0 ? scene.Title : "Diagram" };
                if (scene.Attribution is { Length: > 0 } attr) meta["Source"] = attr;
                meta["Description"] = Describe(scene);
                var png = Png.Encode(img, meta);
                // the structure (size, outlines, arrows) is checked before anything is written; labels are checked after
                // writing, on the file, and a missing one makes the result Partial (it is never hidden)
                var problems = SceneRaster.Check(Png.Decode(png, ct), plan, out _);
                if (problems.Count > 0) return Invalid("render_failed", "The drawing didn't check out, so nothing was saved: " + string.Join("; ", problems.Take(3)));
                ctx.Items["target"] = target; ctx.Items["scene"] = scene; ctx.Items["bytes"] = png; ctx.Items["plan"] = plan;
            }
            else
            {
                var svg = DiagramRenderer.Render(scene);
                // checked before anything is written: a drawing that wouldn't pass verification never reaches the disk
                var problems = CheckBytes(svg, scene);
                if (problems.Count > 0) return Invalid("render_failed", "The drawing didn't check out, so nothing was saved: " + string.Join("; ", problems.Take(3)));
                ctx.Items["target"] = target; ctx.Items["scene"] = scene; ctx.Items["bytes"] = svg;
            }
        }
        catch (CreativeRejectedException ex) { return Invalid(ex.Code, ex.Message); }
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"]; var bytes = (byte[])ctx.Items["bytes"]; var scene = (DiagramScene)ctx.Items["scene"];
        if (await WritePictureAsync(args, target, bytes, ctx, ct) is { } failed) return failed;
        var images = new JsonArray(scene.Shapes.Where(s => s.Image is not null).Select(s => (JsonNode)new JsonObject { ["file"] = s.Image!.Name, ["sha256"] = s.Image.Sha256 }).ToArray());
        if (ctx.Items.TryGetValue("plan", out var pl))
        {
            var plan = (RasterPlan)pl;
            var st = new JsonObject
            {
                ["path"] = target, ["format"] = "png", ["width"] = plan.Width, ["height"] = plan.Height, ["nodes"] = scene.Nodes.Count, ["edges"] = scene.Edges.Count,
                ["labels"] = plan.Labels.Count, ["images"] = images, ["note"] = "PNG picture: opens in Paint, Photos and any image editor.",
            };
            AddLook(st, target, bytes, ct);
            return ToolResult.Ok(st, $"I drew the diagram and saved it as {Path.GetFileName(target)} ({plan.Width}×{plan.Height}).", false, [target]);
        }
        var r = SvgInspector.Inspect(bytes);
        var state = new JsonObject
        {
            ["path"] = target, ["format"] = "svg", ["width"] = r.Width, ["height"] = r.Height, ["nodes"] = r.Nodes.Count, ["edges"] = r.Edges.Count,
            ["images"] = images,
            ["note"] = "SVG opens in a web browser and most drawing apps; Paint can't open SVG (use format png for Paint).",
        };
        return ToolResult.Ok(state, $"I drew the diagram and saved it as {Path.GetFileName(target)} ({r.Width:0}×{r.Height:0}).", false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var target = (string)ctx.Items["target"]; var bytes = (byte[])ctx.Items["bytes"];
        if (ctx.Items.TryGetValue("plan", out var pl))
            return ValueTask.FromResult(VerifyPicture(target, bytes, (RasterPlan)pl, "diagram", ct));
        var problems = Check(target, bytes, (DiagramScene)ctx.Items["scene"]);
        return ValueTask.FromResult(problems.Count == 0 ? new ToolVerification(true, ToolOutcome.Success)
            : new ToolVerification(false, ToolOutcome.Unknown, "The saved drawing didn't check out: " + string.Join("; ", problems.Take(3))));
    }

    /// <summary>Re-reads the file and checks it against the scene, not against the renderer's own claims.</summary>
    internal static List<string> Check(string target, byte[] written, DiagramScene scene)
    {
        var disk = ReadBack(target, 64 << 20);
        if (disk is null) return ["the file isn't there"];
        if (!disk.AsSpan().SequenceEqual(written)) return ["the file isn't what was written"];
        return CheckBytes(disk, scene);
    }

    internal static List<string> CheckBytes(byte[] disk, DiagramScene scene)
    {
        SvgReport r;
        try { r = SvgInspector.Inspect(disk); }
        catch (CreativeRejectedException ex) { return [ex.Message]; }
        var problems = new List<string>();
        if (r.Forbidden.Count > 0) problems.Add("active content: " + string.Join(",", r.Forbidden.Take(3)));
        if (scene.Kind == "flowchart")
        {
            foreach (var n in scene.Nodes)
                if (!r.Nodes.Any(x => x.Id == n.Id && x.Label == string.Join(" ", DiagramRenderer.Wrap(n.Label)))) problems.Add($"node '{n.Id}' missing or mislabelled");
            if (r.Edges.Count != scene.Edges.Count || scene.Edges.Any(e => !r.Edges.Contains((e.From, e.To)))) problems.Add("arrows don't match");
            if (SvgInspector.Overlaps(r) is { Count: > 0 } o) problems.Add("overlapping boxes: " + string.Join(",", o.Take(3)));
            if (r.Nodes.Any(n => n.X < 0 || n.Y < 0 || n.X + n.W > r.Width || n.Y + n.H > r.Height)) problems.Add("a box is outside the drawing");
        }
        else
        {
            if (Math.Abs(r.Width - scene.Width) > 0.01 || Math.Abs(r.Height - scene.Height) > 0.01) problems.Add("size differs");
            foreach (var s in scene.Shapes.Where(s => s.Type == "text"))
                if (!r.Texts.Contains(s.Text!.Replace("\r", "", StringComparison.Ordinal))) problems.Add($"text '{s.Text}' missing");
            if (r.Images != scene.Shapes.Count(s => s.Type == "image")) problems.Add("images missing");
        }
        return problems;
    }
}

/// <summary>
/// create_image_composition: places the user's own PNG/BMP images and coloured rectangles on a canvas and saves a NEW
/// PNG. No web images, no generated art. Verified by decoding the written PNG and comparing every pixel and the size.
/// </summary>
public sealed class CreateImageCompositionTool(FileScope scope, long maxPixelsPerCall = RasterLimits.MaxPixelsPerCall) : CreativeToolBase(scope)
{
    public override ToolDefinition Definition { get; } = new(
        "create_image_composition",
        "Make a NEW PNG from PNG/BMP images (the user's own or downloaded with web_download), rectangles, frames, circles, ellipses, five-pointed stars and text: collages, banners, captioned photos, flags. " +
        DrawingRules +
        "Prefer 'panels' (equal panels in a row, column or grid, centred, with gaps, margins and an aspect like 3:2) and put layers in a panel with 'box' in percent of it; the tool computes the pixels. " +
        "Layers draw in order: a crescent is a circle partly covered by a smaller offset circle in the colour behind it. Text: Latin letters only. Never overwrites another file.",
        Schema.Object(
            ("folder", FolderArg, true),
            ("name", NameArg, true),
            ("width", Schema.Int("Canvas width in pixels", 1, RasterLimits.MaxSide), true),
            ("height", Schema.Int("Canvas height in pixels", 1, RasterLimits.MaxSide), true),
            ("background", Schema.Str("Background colour (#RRGGBB, #RRGGBBAA, white, transparent…; default white)", null, 12), false),
            ("panels", Schema.Object(
                ("arrange", Schema.Str("row (default), column or grid", null, 6, "row", "column", "grid"), false),
                ("count", Schema.Int("How many panels", 1, CompositionLayout.MaxPanels), true),
                ("columns", Schema.Int("grid: panels per row", 1, CompositionLayout.MaxPanels), false),
                ("aspect", Schema.Str("Width:height of every panel, e.g. 3:2 for most flags, 2:1, 1:1", null, 12), false),
                ("gap", Schema.Int("Pixels between panels (default 5% of the canvas)", 0, RasterLimits.MaxSide), false),
                ("margin", Schema.Int("Pixels around the edge (default 5% of the canvas)", 0, RasterLimits.MaxSide), false),
                ("captionHeight", Schema.Int("Pixels reserved under each panel for its caption (default 0)", 0, RasterLimits.MaxSide), false)), false),
            ("layers", Schema.Array("Drawn in order", Schema.Object(
                ("type", Schema.Str("image, rect, ellipse, star or text", null, 7, "image", "rect", "ellipse", "star", "text"), true),
                ("path", Schema.Str("image: a PNG/BMP file in the user's folders", null, 400), false),
                ("panel", Schema.Int("Place inside this panel (1 = first); box is then in percent of it. Without box an image/shape fills the panel and text becomes its centred caption below it (set panels.captionHeight)", 1, CompositionLayout.MaxPanels), false),
                ("box", new JsonObject { ["type"] = "array", ["description"] = "[x, y, w, h] in percent of the panel (or of the canvas without panel); [x, y, w] keeps h = w in pixels", ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = -100, ["maximum"] = 200 }, ["minItems"] = 2, ["maxItems"] = 4 }, false),
                ("anchor", Schema.Str("topleft (default) or center: what x, y of box mean", null, 7, "topleft", "center"), false),
                ("x", Schema.Int("Left in pixels (or use panel/box)", -RasterLimits.MaxSide, RasterLimits.MaxSide), false),
                ("y", Schema.Int("Top in pixels (or use panel/box)", -RasterLimits.MaxSide, RasterLimits.MaxSide), false),
                ("w", Schema.Int("Box width (image, rect, ellipse, star)", 1, RasterLimits.MaxSide), false),
                ("h", Schema.Int("Box height (image, rect, ellipse, star); w = h gives a circle or a regular star", 1, RasterLimits.MaxSide), false),
                ("rotate", Schema.Num("star: degrees clockwise (0 = one point straight up)", -360, 360), false),
                ("text", Schema.Str("text: the words to draw (\\n for a new line)", null, 300), false),
                ("fontSize", Schema.Int("text: size in pixels (default 16)", 6, 200), false),
                ("plate", Schema.Str("text: colour of a plate behind the text, for contrast", null, 12), false),
                ("fit", Schema.Str("contain (default), cover or stretch", null, 8, "contain", "cover", "stretch"), false),
                ("fill", Schema.Str("rect, ellipse, star: fill colour; text: text colour (default black)", null, 12), false),
                ("stroke", Schema.Str("rect: frame colour", null, 12), false),
                ("strokeWidth", Schema.Int("rect: frame width", 0, 200), false),
                ("opacity", Schema.Int("0-100 (default 100)", 0, 100), false)), 40), true),
            ("attribution", Schema.Str("Sources/licences of the images, stored in the PNG", null, 500), false),
            ("revise", ReviseArg, false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!TryTarget(args, "png", out var target, out var err)) return Invalid("path_not_allowed", err);
        try
        {
            long total = 0;
            var sources = new JsonArray();
            var layers = new List<CompositionLayer>();
            var labels = new List<ExpectedLabel>();
            var decoded = new Dictionary<string, RgbaImage>(StringComparer.Ordinal);     // each distinct image is decoded once
            long pixelBudget = maxPixelsPerCall - (long)Int(args, "width", 1) * Int(args, "height", 1);
            int canvasW = Int(args, "width", 1), canvasH = Int(args, "height", 1);
            var panels = args["panels"] is JsonObject ps ? CompositionLayout.Arrange(canvasW, canvasH, ps) : [];
            if (panels.Count > 0)
                ctx.Items["panels"] = new JsonArray(panels.Select((p, i) => (JsonNode)new JsonObject { ["panel"] = i + 1, ["x"] = p.X, ["y"] = p.Y, ["w"] = p.W, ["h"] = p.H }).ToArray());
            foreach (var given in args["layers"]!.AsArray().OfType<JsonObject>())
            {
                var o = CompositionLayout.Resolve(given, panels, canvasW, canvasH);
                if (o["x"] is null || o["y"] is null) throw new CreativeRejectedException("invalid_layer", "Each layer needs x and y, or a panel/box.");
                var type = o["type"]!.GetValue<string>();
                RgbaImage? img = null;
                if (type == "image")
                {
                    if (o["path"]?.GetValue<string>() is not { Length: > 0 } p) throw new CreativeRejectedException("invalid_layer", "An image layer needs 'path'.");
                    var asset = ReadAsset(p, ref total);
                    if (!decoded.TryGetValue(asset.Sha256, out img))
                    {
                        if (pixelBudget <= 0) throw new CreativeRejectedException("too_large", "The images are too large together.");
                        img = asset.Mime switch
                        {
                            "image/png" => Png.Decode(asset.Bytes, ct, pixelBudget),
                            "image/bmp" => Bmp.Decode(asset.Bytes, ct, pixelBudget),
                            _ => throw new CreativeRejectedException("unsupported_image", $"'{asset.Name}' is {asset.Mime}; this tool reads PNG and BMP. Use create_diagram (canvas) to place JPEG or GIF images, or save it as PNG first."),
                        };
                        pixelBudget -= (long)img.Width * img.Height;
                        decoded[asset.Sha256] = img;
                    }
                    sources.Add(new JsonObject { ["file"] = asset.Name, ["sha256"] = asset.Sha256, ["width"] = img.Width, ["height"] = img.Height });
                }
                else if (type == "text")
                {
                    if (o["text"]?.GetValue<string>() is not { } t || t.Trim().Length == 0) throw new CreativeRejectedException("invalid_layer", "A text layer needs 'text'.");
                    var size = Int(o, "fontSize", 16);
                    var color = ImageComposer.ParseColor(o["fill"]?.GetValue<string>(), (0, 0, 0, 255));
                    var plate = o["plate"] is null ? ((byte, byte, byte, byte)?)null : ImageComposer.ParseColor(o["plate"]!.GetValue<string>(), default);
                    var words = t.Replace("\r", "", StringComparison.Ordinal);
                    layers.Add(new CompositionLayer("text", Int(o, "x", 0), Int(o, "y", 0), 1, 1, null, "contain", color, plate, 0, 1, words, size));   // labels are always fully opaque
                    foreach (var line in TextRaster.Layout(words, Int(o, "x", 0), Int(o, "y", 0) + TextRaster.AscentPx(size), size, "start"))
                        if (line.Text.Trim().Length > 0) labels.Add(new ExpectedLabel("text", line, color));
                    continue;
                }
                else if (type is "ellipse" or "star" && o["fill"] is null) throw new CreativeRejectedException("invalid_layer", $"An {type} layer needs a fill colour.");
                else if (o["fill"] is null && o["stroke"] is null) throw new CreativeRejectedException("invalid_layer", "A rect layer needs a fill or a stroke colour.");
                if (o["w"] is null || o["h"] is null) throw new CreativeRejectedException("invalid_layer", $"An {type} layer needs 'w' and 'h'.");
                layers.Add(new CompositionLayer(type, Int(o, "x", 0), Int(o, "y", 0), Int(o, "w", 1), Int(o, "h", 1), img, o["fit"]?.GetValue<string>() ?? "contain",
                    o["fill"] is null ? null : ImageComposer.ParseColor(o["fill"]!.GetValue<string>(), default),
                    o["stroke"] is null ? null : ImageComposer.ParseColor(o["stroke"]!.GetValue<string>(), default),
                    type == "rect" ? Int(o, "strokeWidth", o["stroke"] is null ? 0 : 2) : 0, Int(o, "opacity", 100) / 100.0,
                    Rotate: o["rotate"] is JsonValue rv ? double.Parse(rv.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : 0));
            }
            var bg = ImageComposer.ParseColor(args["background"]?.GetValue<string>(), (255, 255, 255, 255));
            var composed = ImageComposer.Compose(Int(args, "width", 1), Int(args, "height", 1), bg, layers, ct);
            var text = new Dictionary<string, string> { ["Software"] = "VoxStride" };
            if (args["attribution"]?.GetValue<string>() is { Length: > 0 } attr) text["Source"] = attr;
            ctx.Items["target"] = target; ctx.Items["png"] = Png.Encode(composed, text); ctx.Items["pixels"] = Developer.CodeWorkspace.Sha256(composed.Pixels);
            ctx.Items["size"] = (composed.Width, composed.Height); ctx.Items["sources"] = sources;
            ctx.Items["labels"] = new RasterPlan(composed.Width, composed.Height, labels, []);
        }
        catch (CreativeRejectedException ex) { return Invalid(ex.Code, ex.Message); }
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"]; var png = (byte[])ctx.Items["png"]; var (w, h) = ((int, int))ctx.Items["size"];
        if (await WritePictureAsync(args, target, png, ctx, ct) is { } failed) return failed;
        var state = new JsonObject { ["path"] = target, ["width"] = w, ["height"] = h, ["sources"] = ((JsonArray)ctx.Items["sources"]).DeepClone() };
        if (ctx.Items.TryGetValue("panels", out var pn)) state["panels"] = ((JsonArray)pn).DeepClone();
        AddLook(state, target, png, ct);
        return ToolResult.Ok(state, $"I made the image {Path.GetFileName(target)} ({w}×{h}).", false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var disk = ReadBack((string)ctx.Items["target"], RasterLimits.MaxFileBytes * 3);
        string? problem = null;
        if (disk is null) problem = "the file isn't there";
        else
        {
            try
            {
                var back = Png.Decode(disk, ct);
                var (w, h) = ((int, int))ctx.Items["size"];
                if (back.Width != w || back.Height != h) problem = "size differs";
                else if (Developer.CodeWorkspace.Sha256(back.Pixels) != (string)ctx.Items["pixels"]) problem = "pixels differ";
            }
            catch (CreativeRejectedException ex) { problem = ex.Message; }
        }
        if (problem is not null) return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "The saved image didn't check out: " + problem));
        // U11-D: text layers must be legible on the saved pixels (not covered by a later layer, not on a same-coloured
        // background, not with characters the font can't draw); otherwise the result is Partial, never a success
        var plan = (RasterPlan)ctx.Items["labels"];
        return ValueTask.FromResult(plan.Labels.Count == 0 ? new ToolVerification(true, ToolOutcome.Success)
            : VerifyPicture((string)ctx.Items["target"], (byte[])ctx.Items["png"], plan, "image", ct));
    }
}

/// <summary>
/// Bundled SDK adapter (U7): fills a logic-free text template with the user's values and saves a NEW txt/md/html/csv
/// file. It is hosted by <see cref="CapabilityHost"/>, gets only the 'files:read' and 'files:create' scopes, and is verified
/// by re-reading the file.
/// </summary>
public sealed class TemplateCapability : ICapabilityAdapter
{
    public CapabilityManifest Manifest { get; } = new(
        "voxstride.text-template", "1.0.0", CapabilitySdk.ApiMajor, "create_from_template",
        "Make a NEW text, Markdown, HTML or CSV file from a template: {{name}} inserts a value, {{#list}}…{{/list}} repeats for each row of a list (fields as {{field}}). " +
        "Every placeholder needs a value. The template can be given inline or read from a file in the allowed folders. Nothing in it is run. Never overwrites.",
        Schema.Object(
            ("folder", Schema.Str("Where to save it, e.g. 'Documents' or 'Desktop\\\\Reports'", null, 400), true),
            ("name", Schema.Str("File name without extension", @"^[^\\/:*?""<>|]{1,100}$", 100), true),
            ("format", Schema.Str("txt, md, html or csv", null, 4, "txt", "md", "html", "csv"), true),
            ("template", Schema.Str("The template text (or use templatePath)", null, TextTemplate.MaxTemplateChars), false),
            ("templatePath", Schema.Str("A template file in the allowed folders", null, 400), false),
            ("values", Schema.Array("Single values", Schema.Object(
                ("name", Schema.Str("Placeholder name", "^[A-Za-z][A-Za-z0-9_]{0,39}$", 40), true),
                ("value", Schema.Str("Value", null, 20_000), true)), 200), false),
            ("lists", Schema.Array("Repeated sections", Schema.Object(
                ("name", Schema.Str("Section name", "^[A-Za-z][A-Za-z0-9_]{0,39}$", 40), true),
                ("fields", Schema.Array("Field names", Schema.Str("Field", "^[A-Za-z][A-Za-z0-9_]{0,39}$", 40), 30), true),
                ("rows", Schema.Array("Rows (values in field order)", Schema.Array("Values", Schema.Str("Value", null, 4000), 30), TextTemplate.MaxRows), true)), 10), false)),
        new DataHandling(["user-files", "user-provided-values"], ["new-user-file"], false, false, "none"),
        ["files:read", "files:create"], RiskTier.LowReversible, true,
        ["template has every placeholder filled", "output folder inside the allowed folders", "no existing file is overwritten"],
        new VerifierSpec("read-back", "The written file is read back and must equal the rendered text exactly."),
        new RollbackSpec("remove-created", "The created file can be recycled by the user; nothing existing is changed."),
        15, new TestContract(["fills-values-and-rows", "html-escapes-values"], ["missing-value-refused", "outside-scope-refused", "no-overwrite"]),
        "VoxStride", CapabilityOrigin.Bundled);

    private static JsonObject Values(JsonObject a)
    {
        var v = new JsonObject();
        foreach (var o in (a["values"] as JsonArray ?? []).OfType<JsonObject>()) v[o["name"]!.GetValue<string>()] = o["value"]!.GetValue<string>();
        foreach (var l in (a["lists"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var fields = l["fields"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
            var rows = new JsonArray();
            foreach (var r in l["rows"]!.AsArray().OfType<JsonArray>())
            {
                if (r.Count != fields.Count) throw new CreativeRejectedException("invalid_values", $"Each row of '{l["name"]}' needs {fields.Count} values.");
                var row = new JsonObject();
                for (var i = 0; i < fields.Count; i++) row[fields[i]] = r[i]!.GetValue<string>();
                rows.Add(row);
            }
            v[l["name"]!.GetValue<string>()] = rows;
        }
        return v;
    }

    public ValueTask<CapabilityCheck> CheckAsync(JsonObject args, CapabilityContext ctx, CancellationToken ct)
    {
        string template;
        if (args["template"]?.GetValue<string>() is { Length: > 0 } t) template = t;
        else if (args["templatePath"]?.GetValue<string>() is { Length: > 0 } p)
        {
            byte[] bytes;
            try { bytes = ctx.Files.ReadAllBytes(p); }
            catch (FileNotFoundException) { return V(CapabilityCheck.Fail("not_found", "I couldn't find that template file.")); }
            try { template = Developer.TextFile.Decode(bytes).Text; }
            catch (Developer.CodeRejectedException ex) { return V(CapabilityCheck.Fail(ex.Code, ex.Message)); }
        }
        else return V(CapabilityCheck.Fail("no_template", "Give a template or a template file."));
        TextTemplate.Result r;
        try { r = TextTemplate.Render(template, Values(args), args["format"]!.GetValue<string>()); }
        catch (CreativeRejectedException ex) { return V(CapabilityCheck.Fail(ex.Code, ex.Message)); }
        ctx.Items["text"] = r.Text; ctx.Items["unused"] = r.UnusedValues;
        return V(CapabilityCheck.Pass());
    }

    private static ValueTask<CapabilityCheck> V(CapabilityCheck c) => ValueTask.FromResult(c);

    public ValueTask<CapabilityEffect> RunAsync(JsonObject args, CapabilityContext ctx, CancellationToken ct)
    {
        var text = (string)ctx.Items["text"];
        var path = ctx.Files.CreateNew(args["folder"]!.GetValue<string>(), args["name"]!.GetValue<string>().Trim(), args["format"]!.GetValue<string>(), new System.Text.UTF8Encoding(false).GetBytes(text), ctx.WriteGate, ct);
        ctx.Items["path"] = path;
        var unused = (IReadOnlyList<string>)ctx.Items["unused"];
        var state = new JsonObject { ["path"] = path, ["characters"] = text.Length, ["unusedValues"] = new JsonArray(unused.Select(u => (JsonNode)u).ToArray()) };
        return ValueTask.FromResult(new CapabilityEffect(state, $"I made {Path.GetFileName(path)} from the template.", [path]));
    }

    public ValueTask<(bool Verified, string? Problem)> VerifyAsync(JsonObject args, CapabilityEffect effect, CapabilityContext ctx, CancellationToken ct)
    {
        var path = (string)ctx.Items["path"];
        byte[] bytes;
        try { bytes = ctx.Files.ReadAllBytes(path); }                       // through the same scoped files as everything else
        catch (FileNotFoundException) { return ValueTask.FromResult((false, (string?)"the file isn't there")); }
        var ok = bytes.AsSpan().SequenceEqual(new System.Text.UTF8Encoding(false).GetBytes((string)ctx.Items["text"]));
        return ValueTask.FromResult((ok, ok ? null : (string?)"the file's text isn't what was rendered"));
    }

    public ValueTask<bool> RollbackAsync(JsonObject args, CapabilityEffect effect, CapabilityContext ctx, CancellationToken ct) =>
        ValueTask.FromResult(false); // a wrong new file is reported, not deleted; the user decides (no permanent delete through the SDK)
}

/// <summary>
/// create_map (U11-D, B16): a NEW labelled point map from named coordinates the user supplied (e.g. read from their CSV):
/// one marker and one label per point, plate carrée projection of a lon/lat box, a footer that names the data source and
/// states that no borders are drawn. PNG (default; Paint/Photos) or SVG. Verified on the saved file: size, every marker
/// at its projected pixel and, inverted, within half a pixel's worth of degrees of the source coordinates, every label
/// legible and next to its own marker, the footer legible. A label that couldn't be placed or drawn makes it Partial.
/// </summary>
public sealed class CreateMapTool(FileScope scope) : CreativeToolBase(scope)
{
    public const int MaxCountries = 6;

    public override ToolDefinition Definition { get; } = new(
        "create_map",
        "Draw a NEW map picture. Give country (e.g. Pakistan or PAK) to draw that country's outline from the bundled Natural Earth data (public domain), with its neighbours and with disputed areas shaded and named; " +
        "to highlight several countries on one map (e.g. Pakistan and Austria), give countries with all of them (up to " + MaxCountries + ") and the map fits them all; " +
        "add points (latitude/longitude in degrees) for cities, each with a marker and a label. For 'a map of <country>' always give country, plus its main cities as points if the user wants cities. " +
        "Without country it draws points only, no borders. Plate carrée projection; the footer names the sources. format png (default; opens in Paint/Photos) or svg (points only). Never overwrites.",
        Schema.Object(
            ("folder", FolderArg, true),
            ("name", NameArg, true),
            ("title", Schema.Str("Title at the top", null, 120), false),
            ("country", Schema.Str("Country whose outline to draw: English name or ISO-3 code (Pakistan, PAK)", null, 60), false),
            ("countries", Schema.Array("Several countries to highlight on the same map (English names or ISO-3 codes)", Schema.Str("Country", null, 60), MaxCountries), false),
            ("points", Schema.Array("Named points", Schema.Object(
                ("name", Schema.Str("Label, e.g. a city name", null, 60), true),
                ("lat", Schema.Num("Latitude in degrees (north positive)", -85, 85), true),
                ("lon", Schema.Num("Longitude in degrees (east positive)", -180, 180), true)), MapRenderer.MaxPoints), false),
            ("west", Schema.Num("Map area: west longitude (optional; default fits the points)", -180, 180), false),
            ("east", Schema.Num("Map area: east longitude", -180, 180), false),
            ("south", Schema.Num("Map area: south latitude", -85, 85), false),
            ("north", Schema.Num("Map area: north latitude", -85, 85), false),
            ("width", Schema.Int("Picture width in pixels (default 800)", MapRenderer.MinWidth, MapRenderer.MaxWidth), false),
            ("format", Schema.Str("png (default) or svg", null, 3, "png", "svg"), false),
            ("attribution", Schema.Str("The actual source of the point coordinates (the user's file or the website they came from) and its licence if known; printed on the map. Never invent a source. With only a country outline: 'Natural Earth'.", null, 300), true),
            ("revise", ReviseArg, false)),
        RiskTier.LowReversible, true);

    internal static MapSpec Spec(JsonObject a)
    {
        double D(JsonNode? n) => n is JsonValue v ? double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
        var pts = (a["points"] as JsonArray ?? []).OfType<JsonObject>().Select(o => new MapPoint((o["name"]?.GetValue<string>() ?? "").Trim(), D(o["lat"]), D(o["lon"]))).ToList();
        var named = new List<string>();
        if (a["country"]?.GetValue<string>() is { } cn && cn.Trim().Length > 0) named.Add(cn.Trim());
        foreach (var n0 in (a["countries"] as JsonArray ?? []).OfType<JsonValue>())
            if (n0.TryGetValue<string>(out var one) && one.Trim().Length > 0) named.Add(one.Trim());
        if (named.Count > MaxCountries) throw new CreativeRejectedException("invalid_map", $"A map highlights at most {MaxCountries} countries.");
        var outlines = named.Select(x => CountryOutlines.Find(x) ?? throw new CreativeRejectedException("unknown_country", $"I don't have an outline for '{x}'. Use the country's English name or ISO-3 code.")).Distinct().ToList();
        var country = outlines.FirstOrDefault();
        if (pts.Count == 0 && country is null) throw new CreativeRejectedException("invalid_map", "A map needs a country or at least one point.");
        var given = new[] { "west", "east", "south", "north" }.Count(k => a[k] is not null);
        if (given is > 0 and < 4) throw new CreativeRejectedException("invalid_map", "Give all four of west, east, south and north, or none.");
        var (w, e, s, n) = given == 4 ? (D(a["west"]), D(a["east"]), D(a["south"]), D(a["north"])) : country is not null ? MapRenderer.AutoBounds(outlines, pts) : MapRenderer.AutoBounds(pts);
        return new MapSpec(a["title"]?.GetValue<string>() ?? "", pts, w, e, s, n, a["width"] is null ? 800 : (int)Math.Round(D(a["width"])), a["attribution"]?.GetValue<string>() ?? "", country, outlines.Skip(1).ToList());
    }

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var format = args["format"]?.GetValue<string>() == "svg" ? "svg" : "png";
        if (!TryTarget(args, format, out var target, out var err)) return Invalid("path_not_allowed", err);
        if (format == "svg" && (args["country"] is JsonValue || args["countries"] is JsonArray { Count: > 0 })) return Invalid("invalid_map", "Country outlines are drawn in PNG maps only; leave format out (PNG) or drop country.");
        try
        {
            var layout = MapRenderer.Plan(Spec(args));
            ctx.Items["target"] = target; ctx.Items["layout"] = layout;
            if (format == "png")
            {
                var (img, plan) = MapRenderer.RenderPng(layout, ct);
                var png = Png.Encode(img, new Dictionary<string, string> { ["Software"] = "VoxStride", ["Title"] = layout.Spec.Title.Length > 0 ? layout.Spec.Title : "Map", ["Source"] = layout.Spec.Attribution.Trim(), ["Comment"] = MapRenderer.FooterText(layout.Spec) });
                var problems = SceneRaster.Check(Png.Decode(png, ct), plan, out _);
                if (problems.Count > 0) return Invalid("render_failed", "The map didn't check out, so nothing was saved: " + string.Join("; ", problems.Take(3)));
                ctx.Items["bytes"] = png; ctx.Items["plan"] = plan;
            }
            else
            {
                var scene = MapRenderer.SvgScene(layout);
                var svg = DiagramRenderer.Render(scene);
                var problems = CreateDiagramTool.CheckBytes(svg, scene);
                if (problems.Count > 0) return Invalid("render_failed", "The map didn't check out, so nothing was saved: " + string.Join("; ", problems.Take(3)));
                ctx.Items["bytes"] = svg; ctx.Items["scene"] = scene;
            }
        }
        catch (CreativeRejectedException ex) { return Invalid(ex.Code, ex.Message); }
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"]; var bytes = (byte[])ctx.Items["bytes"]; var l = (MapRenderer.Layout)ctx.Items["layout"];
        if (await WritePictureAsync(args, target, bytes, ctx, ct) is { } failed) return failed;
        var state = new JsonObject
        {
            ["path"] = target, ["format"] = Path.GetExtension(target).TrimStart('.'), ["width"] = l.Width, ["height"] = l.Height, ["points"] = l.Points.Count,
            ["labelsPlaced"] = l.Points.Count(p => p.Label is { Drawn: true }),
            ["projection"] = "plate carrée (equirectangular)", ["bordersDrawn"] = l.Spec.Country is not null, ["attribution"] = l.Spec.Attribution.Trim(),
            ["note"] = l.Spec.Country is not null
                ? $"Outline of {string.Join(" and ", l.Spec.Highlighted.Select(h => h.Name))} and the neighbours from {CountryOutlines.Source}; disputed areas shaded: {string.Join("; ", l.InView.Where(o => o.Kind == 'D').Select(o => o.Name + " (" + o.Note + ")").Distinct())}. Tell the user the outline follows Natural Earth's de facto lines and that disputed areas are shaded."
                : "Points and labels only; no borders or boundaries are drawn or claimed.",
        };
        if (ctx.Items.ContainsKey("plan")) AddLook(state, target, bytes, ct);
        return ToolResult.Ok(state, $"I drew the map and saved it as {Path.GetFileName(target)} ({l.Width}×{l.Height}).", false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var target = (string)ctx.Items["target"]; var bytes = (byte[])ctx.Items["bytes"]; var l = (MapRenderer.Layout)ctx.Items["layout"];
        var where = Positions(target, l, ct, out var problem);
        if (problem is not null) return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "The saved map didn't check out: " + problem));
        // every marker found on the saved file, inverted back to degrees, must match its source coordinates
        var tol = 0.75 / l.Scale;
        var unverifiable = l.Points.Where(p => Crowded(l, p)).Select(p => p.Point.Name).ToList();
        var off = l.Points.Where(p => !Crowded(l, p) && (!where.TryGetValue(p.Point.Name, out var ll) || Math.Abs(ll.Lat - p.Point.Lat) > tol || Math.Abs(ll.Lon - p.Point.Lon) > tol)).Select(p => p.Point.Name).ToList();
        if (off.Count > 0) return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "The saved map has markers away from their coordinates: " + string.Join(", ", off.Take(5))));
        // each placed label must sit next to its own marker
        var far = l.Points.Where(p => p.Label is { } lb && Distance(lb, p.X, p.Y) > MapRenderer.LabelGap + 4).Select(p => p.Point.Name).ToList();
        if (far.Count > 0) return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "Labels aren't next to their markers: " + string.Join(", ", far.Take(5))));
        ToolVerification Unverifiable(ToolVerification v) => unverifiable.Count == 0 || !v.Verified ? v
            : new ToolVerification(true, ToolOutcome.Partial, (v.Outcome == ToolOutcome.Partial ? v.Message + " Also, " : $"I saved the map as {Path.GetFileName(target)}, but ") +
                $"{unverifiable.Count} marker(s) overlap others, so their positions couldn't be checked on the saved file: {string.Join(", ", unverifiable.Take(6))}" + (unverifiable.Count > 6 ? "…" : "") + ".");
        if (ctx.Items.TryGetValue("plan", out var pl)) return ValueTask.FromResult(Unverifiable(VerifyPicture(target, bytes, (RasterPlan)pl, "map", ct)));
        var problems = CreateDiagramTool.Check(target, bytes, (DiagramScene)ctx.Items["scene"]);
        if (problems.Count > 0) return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "The saved map didn't check out: " + string.Join("; ", problems.Take(3))));
        var unplaced = l.Points.Where(p => p.Label is not { Drawn: true }).Select(p => p.Point.Name).ToList();
        return ValueTask.FromResult(Unverifiable(unplaced.Count == 0 ? new ToolVerification(true, ToolOutcome.Success, $"I saved the map as {Path.GetFileName(target)}; every point and label matches the planned rendering in the saved file.")
            : new ToolVerification(true, ToolOutcome.Partial, $"I saved the map as {Path.GetFileName(target)}, but {unplaced.Count} label(s) couldn't be drawn, so it isn't finished: " + string.Join(", ", unplaced.Take(6)) + ".")));
    }

    /// <summary>A marker that touches another one: its own centre can't be measured on the saved picture.</summary>
    internal static bool Crowded(MapRenderer.Layout l, PlacedPoint p) =>
        l.Points.Any(o => !ReferenceEquals(o, p) && Math.Abs(o.X - p.X) < 2 * MapRenderer.MarkerRadius + 8 && Math.Abs(o.Y - p.Y) < 2 * MapRenderer.MarkerRadius + 8);

    private static double Distance(TextLine b, double x, double y)
    {
        var dx = Math.Max(Math.Max(b.BoxX - x, 0), x - (b.BoxX + b.BoxW));
        var dy = Math.Max(Math.Max(b.BoxY - y, 0), y - (b.BoxY + b.BoxH));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Marker centres found in the SAVED file (red-pixel centroid near each expected spot for PNG; ellipse centres
    /// for SVG), inverted to degrees.</summary>
    private static Dictionary<string, (double Lat, double Lon)> Positions(string target, MapRenderer.Layout l, CancellationToken ct, out string? problem)
    {
        problem = null;
        var res = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
        var disk = ReadBack(target, RasterLimits.MaxFileBytes);
        if (disk is null) { problem = "the file isn't there"; return res; }
        if (Png.IsPng(disk))
        {
            RgbaImage pic;
            try { pic = Png.Decode(disk, ct); } catch (CreativeRejectedException ex) { problem = ex.Message; return res; }
            foreach (var p in l.Points)
            {
                // a marker that overlaps another one has no centroid of its own: its colour at its pixel is checked by
                // the picture's marks instead (VerifyPicture); every separate marker is located and inverted here
                if (Crowded(l, p)) continue;     // no position of its own can be measured: reported as unverifiable, never assumed
                double sx = 0, sy = 0, n = 0;
                for (var y = (int)p.Y - 8; y <= (int)p.Y + 8; y++)
                    for (var x = (int)p.X - 8; x <= (int)p.X + 8; x++)
                    {
                        if (x < 0 || y < 0 || x >= pic.Width || y >= pic.Height) continue;
                        var c = pic.Get(x, y);
                        if (c.R > 180 && c.G < 90 && c.B < 90) { sx += x + 0.5; sy += y + 0.5; n++; }
                    }
                if (n >= 9) res[p.Point.Name] = MapRenderer.Unproject(l, sx / n, sy / n);
            }
            return res;
        }
        try
        {
            using var ms = new MemoryStream(disk);
            var doc = System.Xml.Linq.XDocument.Load(System.Xml.XmlReader.Create(ms, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit }));
            var dots = doc.Descendants().Where(e => e.Name.LocalName == "ellipse")
                .Select(e => (X: double.Parse((string?)e.Attribute("cx") ?? "NaN", System.Globalization.CultureInfo.InvariantCulture), Y: double.Parse((string?)e.Attribute("cy") ?? "NaN", System.Globalization.CultureInfo.InvariantCulture))).ToList();
            foreach (var p in l.Points)
            {
                var near = dots.Where(d => Math.Abs(d.X - p.X) < 8 && Math.Abs(d.Y - p.Y) < 8).ToList();
                if (near.Count > 0) res[p.Point.Name] = MapRenderer.Unproject(l, near[0].X, near[0].Y);
            }
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException) { problem = "the SVG doesn't parse"; }
        return res;
    }
}
