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

    protected bool TryTarget(JsonObject args, string ext, out string target, out string error)
    {
        target = ""; error = "";
        // the folder is required, so the task gate's write-path check sees the real target folder
        if (!Scope.TryResolve(Str(args, "folder"), out var folder, out error)) return false;
        if (!Directory.Exists(folder)) { error = "That folder doesn't exist."; return false; }
        var name = Str(args, "name").Trim().TrimEnd('.');
        if (name.Length == 0 || CreateFolderTool.IsReservedName(name)) { error = "That isn't a valid file name."; return false; }
        target = CreateDocumentTool.FreeName(folder, name, ext);
        return Scope.TryResolve(target, out target, out error);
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

    protected static async Task WriteNewAsync(string target, byte[] bytes, CancellationToken ct)
    {
        await using var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await fs.WriteAsync(bytes, ct);
        await fs.FlushAsync(ct);
    }

    protected static byte[]? ReadBack(string target, int max)
    {
        var info = new FileInfo(target);
        return info.Exists && info.Length <= max ? File.ReadAllBytes(target) : null;
    }
}

/// <summary>
/// create_diagram: draws a flowchart (automatic layout) or a canvas (explicit shapes, optionally the user's own images) as
/// an SVG file. Deterministic geometry; verified by parsing the written file back (size, every label, every arrow, no
/// active content, no overlapping boxes).
/// </summary>
public sealed class CreateDiagramTool(FileScope scope) : CreativeToolBase(scope)
{
    private static JsonObject Num(string d, int min, int max) => Schema.Int(d, min, max);

    public override ToolDefinition Definition { get; } = new(
        "create_diagram",
        "Draw a diagram as a NEW SVG image file. kind 'flowchart': give nodes (id, label, shape box/ellipse/diamond) and edges (from, to, optional label); the layout is automatic. " +
        "kind 'canvas': give width, height and shapes (rect, ellipse, line, arrow, text, image from the user's own files) with coordinates. Opens in any browser; never overwrites.",
        Schema.Object(
            ("folder", FolderArg, true),
            ("name", NameArg, true),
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
            ("attribution", Schema.Str("Sources/licences of any data or images used, stored in the file", null, 500), false)),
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

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!TryTarget(args, "svg", out var target, out var err)) return Invalid("path_not_allowed", err);
        long total = 0;
        try
        {
            var scene = Scene(args, p => ReadAsset(p, ref total));
            var svg = DiagramRenderer.Render(scene);
            // checked before anything is written: a drawing that wouldn't pass verification never reaches the disk
            var problems = CheckBytes(svg, scene);
            if (problems.Count > 0) return Invalid("render_failed", "The drawing didn't check out, so nothing was saved: " + string.Join("; ", problems.Take(3)));
            ctx.Items["target"] = target; ctx.Items["scene"] = scene; ctx.Items["svg"] = svg;
        }
        catch (CreativeRejectedException ex) { return Invalid(ex.Code, ex.Message); }
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"]; var svg = (byte[])ctx.Items["svg"]; var scene = (DiagramScene)ctx.Items["scene"];
        ctx.EnsureCanWrite(ct);
        try { await WriteNewAsync(target, svg, ct); }
        catch (IOException) when (File.Exists(target)) { return ToolResult.Fail("exists", "A file with that name appeared just now; nothing was overwritten."); }
        var r = SvgInspector.Inspect(svg);
        var state = new JsonObject
        {
            ["path"] = target, ["width"] = r.Width, ["height"] = r.Height, ["nodes"] = r.Nodes.Count, ["edges"] = r.Edges.Count,
            ["images"] = new JsonArray(scene.Shapes.Where(s => s.Image is not null).Select(s => (JsonNode)new JsonObject { ["file"] = s.Image!.Name, ["sha256"] = s.Image.Sha256 }).ToArray()),
            ["note"] = "SVG opens in a web browser and most drawing apps; Paint can't open SVG.",
        };
        return ToolResult.Ok(state, $"I drew the diagram and saved it as {Path.GetFileName(target)} ({r.Width:0}×{r.Height:0}).", false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var problems = Check((string)ctx.Items["target"], (byte[])ctx.Items["svg"], (DiagramScene)ctx.Items["scene"]);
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
        "Make a NEW PNG image by placing the user's own PNG or BMP images (and coloured rectangles or frames) on a canvas, e.g. a collage, a banner or photos side by side. " +
        "Images are scaled into their box (fit contain, cover or stretch). No text (use create_diagram with kind canvas for labels). JPEG inputs aren't supported here. Never overwrites.",
        Schema.Object(
            ("folder", FolderArg, true),
            ("name", NameArg, true),
            ("width", Schema.Int("Canvas width in pixels", 1, RasterLimits.MaxSide), true),
            ("height", Schema.Int("Canvas height in pixels", 1, RasterLimits.MaxSide), true),
            ("background", Schema.Str("Background colour (#RRGGBB, #RRGGBBAA, white, transparent…; default white)", null, 12), false),
            ("layers", Schema.Array("Drawn in order", Schema.Object(
                ("type", Schema.Str("image or rect", null, 6, "image", "rect"), true),
                ("path", Schema.Str("image: the user's PNG/BMP file", null, 400), false),
                ("x", Schema.Int("Left", -RasterLimits.MaxSide, RasterLimits.MaxSide), true),
                ("y", Schema.Int("Top", -RasterLimits.MaxSide, RasterLimits.MaxSide), true),
                ("w", Schema.Int("Box width", 1, RasterLimits.MaxSide), true),
                ("h", Schema.Int("Box height", 1, RasterLimits.MaxSide), true),
                ("fit", Schema.Str("contain (default), cover or stretch", null, 8, "contain", "cover", "stretch"), false),
                ("fill", Schema.Str("rect: fill colour", null, 12), false),
                ("stroke", Schema.Str("rect: frame colour", null, 12), false),
                ("strokeWidth", Schema.Int("rect: frame width", 0, 200), false),
                ("opacity", Schema.Int("0-100 (default 100)", 0, 100), false)), 40), true),
            ("attribution", Schema.Str("Sources/licences of the images, stored in the PNG", null, 500), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!TryTarget(args, "png", out var target, out var err)) return Invalid("path_not_allowed", err);
        try
        {
            long total = 0;
            var sources = new JsonArray();
            var layers = new List<CompositionLayer>();
            var decoded = new Dictionary<string, RgbaImage>(StringComparer.Ordinal);     // each distinct image is decoded once
            long pixelBudget = maxPixelsPerCall - (long)Int(args, "width", 1) * Int(args, "height", 1);
            foreach (var o in args["layers"]!.AsArray().OfType<JsonObject>())
            {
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
                else if (o["fill"] is null && o["stroke"] is null) throw new CreativeRejectedException("invalid_layer", "A rect layer needs a fill or a stroke colour.");
                layers.Add(new CompositionLayer(type, Int(o, "x", 0), Int(o, "y", 0), Int(o, "w", 1), Int(o, "h", 1), img, o["fit"]?.GetValue<string>() ?? "contain",
                    o["fill"] is null ? null : ImageComposer.ParseColor(o["fill"]!.GetValue<string>(), default),
                    o["stroke"] is null ? null : ImageComposer.ParseColor(o["stroke"]!.GetValue<string>(), default),
                    Int(o, "strokeWidth", o["stroke"] is null ? 0 : 2), Int(o, "opacity", 100) / 100.0));
            }
            var bg = ImageComposer.ParseColor(args["background"]?.GetValue<string>(), (255, 255, 255, 255));
            var composed = ImageComposer.Compose(Int(args, "width", 1), Int(args, "height", 1), bg, layers, ct);
            var text = new Dictionary<string, string> { ["Software"] = "VoxStride" };
            if (args["attribution"]?.GetValue<string>() is { Length: > 0 } attr) text["Source"] = attr;
            ctx.Items["target"] = target; ctx.Items["png"] = Png.Encode(composed, text); ctx.Items["pixels"] = Developer.CodeWorkspace.Sha256(composed.Pixels);
            ctx.Items["size"] = (composed.Width, composed.Height); ctx.Items["sources"] = sources;
        }
        catch (CreativeRejectedException ex) { return Invalid(ex.Code, ex.Message); }
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"]; var png = (byte[])ctx.Items["png"]; var (w, h) = ((int, int))ctx.Items["size"];
        ctx.EnsureCanWrite(ct);
        try { await WriteNewAsync(target, png, ct); }
        catch (IOException) when (File.Exists(target)) { return ToolResult.Fail("exists", "A file with that name appeared just now; nothing was overwritten."); }
        var state = new JsonObject { ["path"] = target, ["width"] = w, ["height"] = h, ["sources"] = ((JsonArray)ctx.Items["sources"]).DeepClone() };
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
        return ValueTask.FromResult(problem is null ? new ToolVerification(true, ToolOutcome.Success) : new ToolVerification(false, ToolOutcome.Unknown, "The saved image didn't check out: " + problem));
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
