using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Independent readers for test verification (they share no code with the product's codecs).</summary>
public static class IndependentImages
{
    /// <summary>Decodes an 8-bit RGBA, non-interlaced PNG whose rows all use filter 0 (what VoxStride writes).</summary>
    public static (int W, int H, byte[] Rgba, Dictionary<string, string> Text) ReadPng(byte[] b)
    {
        Assert.True(b.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "PNG signature");
        int w = 0, h = 0; var idat = new MemoryStream(); var text = new Dictionary<string, string>();
        for (var pos = 8; pos < b.Length;)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(pos)); var type = Encoding.ASCII.GetString(b, pos + 4, 4);
            var data = b.AsSpan(pos + 8, len);
            if (type == "IHDR") { w = BinaryPrimitives.ReadInt32BigEndian(data); h = BinaryPrimitives.ReadInt32BigEndian(data[4..]); Assert.Equal(8, data[8]); Assert.Equal(6, data[9]); Assert.Equal(0, data[12]); }
            if (type == "IDAT") idat.Write(data);
            if (type == "tEXt") { var z = data.IndexOf((byte)0); text[Encoding.Latin1.GetString(data[..z])] = Encoding.Latin1.GetString(data[(z + 1)..]); }
            pos += 12 + len;
        }
        idat.Position = 0;
        var raw = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.CopyTo(raw);
        var r = raw.ToArray();
        Assert.Equal((w * 4 + 1) * h, r.Length);
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++) { Assert.Equal(0, r[y * (w * 4 + 1)]); Array.Copy(r, y * (w * 4 + 1) + 1, px, y * w * 4, w * 4); }
        return (w, h, px, text);
    }

    public static (byte R, byte G, byte B, byte A) Px((int W, int H, byte[] Rgba, Dictionary<string, string> T) img, int x, int y)
    {
        var i = (y * img.W + x) * 4;
        return (img.Rgba[i], img.Rgba[i + 1], img.Rgba[i + 2], img.Rgba[i + 3]);
    }

    public static byte[] SolidPng(int w, int h, byte r, byte g, byte b)
    {
        var img = new RgbaImage(w, h);
        for (var i = 0; i < img.Pixels.Length; i += 4) { img.Pixels[i] = r; img.Pixels[i + 1] = g; img.Pixels[i + 2] = b; img.Pixels[i + 3] = 255; }
        return Png.Encode(img);
    }

    public static byte[] SolidBmp(int w, int h, byte r, byte g, byte b)
    {
        var stride = (w * 3 + 3) & ~3; var size = 54 + stride * h; var o = new byte[size];
        o[0] = (byte)'B'; o[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(2), size); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(10), 54); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(18), w); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(22), h); BinaryPrimitives.WriteInt16LittleEndian(o.AsSpan(26), 1); BinaryPrimitives.WriteInt16LittleEndian(o.AsSpan(28), 24);
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) { var i = 54 + y * stride + x * 3; o[i] = b; o[i + 1] = g; o[i + 2] = r; }
        return o;
    }
}

/// <summary>U7 creative artifacts: deterministic SVG diagrams, PNG composition from the user's own images, templates.</summary>
public sealed class U7CreativeTests : IDisposable
{
    private readonly CodeHarness _c = new();
    public void Dispose() => _c.Dispose();

    private static JsonObject Flow(string name, string? injected = null) => new()
    {
        ["folder"] = "Desktop", ["name"] = name, ["format"] = "svg", ["kind"] = "flowchart", ["title"] = "Order process",
        ["nodes"] = new JsonArray(
            new JsonObject { ["id"] = "start", ["label"] = "Order received", ["shape"] = "ellipse" },
            new JsonObject { ["id"] = "check", ["label"] = "In stock?", ["shape"] = "diamond" },
            new JsonObject { ["id"] = "ship", ["label"] = injected ?? "Pack and ship the parcel to the customer" },
            new JsonObject { ["id"] = "wait", ["label"] = "Back-order", ["fill"] = "#fff3cd" },
            new JsonObject { ["id"] = "done", ["label"] = "Done", ["shape"] = "ellipse" }),
        ["edges"] = new JsonArray(
            new JsonObject { ["from"] = "start", ["to"] = "check" },
            new JsonObject { ["from"] = "check", ["to"] = "ship", ["label"] = "yes" },
            new JsonObject { ["from"] = "check", ["to"] = "wait", ["label"] = "no" },
            new JsonObject { ["from"] = "wait", ["to"] = "check" },
            new JsonObject { ["from"] = "ship", ["to"] = "done" }),
    };

    [Fact]
    public async Task Flowcharts_are_deterministic_readable_and_verified_by_parsing_the_file()
    {
        var r1 = await _c.Call("create_diagram", Flow("process"));
        var r2 = await _c.Call("create_diagram", Flow("process"));
        Assert.Equal(ToolOutcome.Success, r1.Outcome);
        Assert.True(r1.Verified);
        var a = File.ReadAllBytes(Path.Combine(_c.Desk, "process.svg"));
        var b = File.ReadAllBytes(Path.Combine(_c.Desk, "process (2).svg"));   // never overwritten
        Assert.True(a.SequenceEqual(b));                                     // same scene → same bytes

        var doc = XDocument.Parse(Encoding.UTF8.GetString(a));
        var nodes = doc.Descendants().Where(e => e.Name.LocalName == "g" && (string?)e.Attribute("class") == "node").ToList();
        Assert.Equal(5, nodes.Count);
        var labels = nodes.Select(n => string.Join(" ", n.Descendants().Where(t => t.Name.LocalName == "tspan").Select(t => t.Value))).ToList();
        Assert.Contains("Pack and ship the parcel to the customer", labels);
        Assert.Equal(5, doc.Descendants().Count(e => e.Name.LocalName == "g" && (string?)e.Attribute("class") == "edge"));
        Assert.Equal("Order process", doc.Root!.Elements().First(e => e.Name.LocalName == "title").Value);
        var report = SvgInspector.Inspect(a);
        Assert.Empty(SvgInspector.Overlaps(report));
        Assert.Empty(report.Forbidden);
        // layered: start above check above ship/wait above done
        double Y(string id) { var n = report.Nodes.Single(n => n.Id == id); return n.Y + n.H / 2; }
        Assert.True(Y("start") < Y("check") && Y("check") < Y("ship") && Y("ship") < Y("done"));
        Assert.Equal(Y("ship"), Y("wait"));
    }

    [Fact]
    public async Task Labels_are_data_markup_in_them_is_escaped_and_never_becomes_active_content()
    {
        var r = await _c.Call("create_diagram", Flow("hostile", "</text><script>alert(1)</script><a href=\"http://x\">x</a>"));
        Assert.True(r.Verified);
        var svg = File.ReadAllBytes(Path.Combine(_c.Desk, "hostile.svg"));
        var doc = XDocument.Parse(Encoding.UTF8.GetString(svg));
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "script" or "a" or "foreignObject");
        Assert.Contains(doc.Descendants().Where(e => e.Name.LocalName == "tspan"), t => t.Value.Contains("<script>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_scenes_and_assets_outside_the_allowed_folders_are_refused_without_a_file()
    {
        var bad = Flow("bad");
        bad["edges"]!.AsArray().Add(new JsonObject { ["from"] = "start", ["to"] = "nowhere" });
        Assert.Equal("invalid_scene", (await _c.Call("create_diagram", bad)).ErrorCode);
        var outsideDir = new TempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(outsideDir.Path, "logo.png"), IndependentImages.SolidPng(2, 2, 1, 2, 3));
            var canvas = new JsonObject
            {
                ["folder"] = "Desktop", ["name"] = "c", ["kind"] = "canvas", ["width"] = 100, ["height"] = 100,
                ["shapes"] = new JsonArray(new JsonObject { ["type"] = "image", ["x"] = 0, ["y"] = 0, ["w"] = 10, ["h"] = 10, ["imagePath"] = Path.Combine(outsideDir.Path, "logo.png") }),
            };
            Assert.Equal("path_not_allowed", (await _c.Call("create_diagram", canvas)).ErrorCode);
            _c.Put("notes.png", "not an image");
            canvas["shapes"]![0]!["imagePath"] = "Desktop/notes.png";
            Assert.Equal("unsupported_image", (await _c.Call("create_diagram", canvas)).ErrorCode);
            canvas["shapes"]![0]!["imagePath"] = "Desktop/logo.png";
            canvas["shapes"]![0]!["fill"] = "url(http://evil)";
            Assert.Equal("schema_invalid", (await _c.Call("create_diagram", canvas)).ErrorCode);
        }
        finally { outsideDir.Dispose(); }
        Assert.DoesNotContain(Directory.EnumerateFiles(_c.Desk), f => Path.GetFileName(f) != "notes.png" && (f.EndsWith(".svg", StringComparison.Ordinal) || f.EndsWith(".png", StringComparison.Ordinal)));   // nothing created (notes.png is the fixture)
    }

    [Fact]
    public async Task A_canvas_places_text_shapes_and_the_users_own_image_with_exact_size()
    {
        var logo = IndependentImages.SolidPng(4, 4, 200, 10, 10);
        _c.PutBytes("logo.png", logo);
        var r = await _c.Call("create_diagram", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "poster", ["format"] = "svg", ["kind"] = "canvas", ["width"] = 640, ["height"] = 360, ["attribution"] = "Logo: my own drawing",
            ["shapes"] = new JsonArray(
                new JsonObject { ["type"] = "rect", ["x"] = 10, ["y"] = 10, ["w"] = 620, ["h"] = 340, ["stroke"] = "navy" },
                new JsonObject { ["type"] = "text", ["x"] = 40, ["y"] = 60, ["text"] = "Spring sale", ["fontSize"] = 32 },
                new JsonObject { ["type"] = "arrow", ["x"] = 40, ["y"] = 100, ["x2"] = 300, ["y2"] = 100 },
                new JsonObject { ["type"] = "image", ["x"] = 400, ["y"] = 40, ["w"] = 200, ["h"] = 200, ["imagePath"] = "Desktop/logo.png" }),
        });
        Assert.True(r.Verified);
        var svg = File.ReadAllText(Path.Combine(_c.Desk, "poster.svg"));
        var doc = XDocument.Parse(svg);
        Assert.Equal("640", (string?)doc.Root!.Attribute("width"));
        Assert.Equal("360", (string?)doc.Root.Attribute("height"));
        Assert.Contains("data:image/png;base64," + Convert.ToBase64String(logo), svg, StringComparison.Ordinal);
        Assert.Contains("Logo: my own drawing", svg, StringComparison.Ordinal);
        Assert.Equal(CodeWorkspaceSha(logo), r.ObservedState!["images"]![0]!["sha256"]!.GetValue<string>());
    }

    private static string CodeWorkspaceSha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b));

    [Fact]
    public async Task Compositions_put_the_users_images_and_frames_exactly_where_asked()
    {
        _c.PutBytes("red.png", IndependentImages.SolidPng(10, 10, 255, 0, 0));
        _c.PutBytes("blue.bmp", IndependentImages.SolidBmp(20, 10, 0, 0, 255));
        var r = await _c.Call("create_image_composition", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "collage", ["width"] = 200, ["height"] = 100, ["background"] = "white", ["attribution"] = "Photos by the user",
            ["layers"] = new JsonArray(
                new JsonObject { ["type"] = "image", ["path"] = "Desktop/red.png", ["x"] = 0, ["y"] = 0, ["w"] = 100, ["h"] = 100 },
                new JsonObject { ["type"] = "image", ["path"] = "Desktop/blue.bmp", ["x"] = 100, ["y"] = 0, ["w"] = 100, ["h"] = 100, ["fit"] = "contain" },
                new JsonObject { ["type"] = "rect", ["x"] = 0, ["y"] = 0, ["w"] = 200, ["h"] = 100, ["stroke"] = "#00ff00", ["strokeWidth"] = 3 }),
        });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        var img = IndependentImages.ReadPng(File.ReadAllBytes(Path.Combine(_c.Desk, "collage.png")));
        Assert.Equal((200, 100), (img.W, img.H));
        Assert.Equal(((byte)255, (byte)0, (byte)0, (byte)255), IndependentImages.Px(img, 50, 50));      // red fills its box
        Assert.Equal(((byte)0, (byte)0, (byte)255, (byte)255), IndependentImages.Px(img, 150, 50));     // blue 2:1 contained: rows 25..74
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), IndependentImages.Px(img, 150, 10)); // letterbox stays background
        Assert.Equal(((byte)0, (byte)255, (byte)0, (byte)255), IndependentImages.Px(img, 1, 50));       // frame
        Assert.Equal("Photos by the user", img.Text["Source"]);
    }

    /// <summary>
    /// Owner report 2026-12-02: "create the Pakistan flag" gave the white band and green field without the crescent and
    /// star, because the tool could only draw rectangles. Built here the way the model is told to: rectangles, a circle
    /// covered by a second circle in the field colour, and a turned star. Geometry from the published construction
    /// (Pakistan Standard 1700-1985 as reconstructed on FOTW): flag 2:3, white = 1/4 of the length; on the diagonal of
    /// the green panel, outer circle r = 3/10 H at its centre A, inner circle r = 1.1/4 H at B = 13/20 H from the upper fly
    /// corner, star circle r = 1/10 H touching the outer circle, one point toward the crescent.
    /// </summary>
    [Fact]
    public async Task Compositions_draw_circles_crescents_and_stars_for_a_flag()
    {
        const int H = 600, W = 900;
        double u = H / 20.0;                                              // 20 × 30 construction units
        (double X, double Y) top = (30 * u, 0), dir = (-22.5 / Math.Sqrt(22.5 * 22.5 + 400), 20 / Math.Sqrt(22.5 * 22.5 + 400));
        (double X, double Y) At(double d) => (top.X + dir.X * d * u, top.Y + dir.Y * d * u);
        var a = At(Math.Sqrt(22.5 * 22.5 + 400) / 2); var b = At(13); var c = At(Math.Sqrt(22.5 * 22.5 + 400) / 2 - 8);
        JsonObject Circle(string fill, (double X, double Y) p, double r) => new() { ["type"] = "ellipse", ["fill"] = fill, ["x"] = (int)Math.Round(p.X - r * u), ["y"] = (int)Math.Round(p.Y - r * u), ["w"] = (int)Math.Round(2 * r * u), ["h"] = (int)Math.Round(2 * r * u) };
        var turn = Math.Atan2(dir.Y, dir.X) * 180 / Math.PI + 90;      // one point toward the crescent (down the diagonal)
        var r = await _c.Call("create_image_composition", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "pakistan-flag", ["width"] = W, ["height"] = H, ["background"] = "#01411C",
            ["layers"] = new JsonArray(
                new JsonObject { ["type"] = "rect", ["fill"] = "white", ["x"] = 0, ["y"] = 0, ["w"] = W / 4, ["h"] = H },
                Circle("white", a, 6), Circle("#01411C", b, 5.5),
                new JsonObject { ["type"] = "star", ["fill"] = "white", ["x"] = (int)Math.Round(c.X - 2 * u), ["y"] = (int)Math.Round(c.Y - 2 * u), ["w"] = (int)(4 * u), ["h"] = (int)(4 * u), ["rotate"] = turn }),
        });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        var bytes = File.ReadAllBytes(Path.Combine(_c.Desk, "pakistan-flag.png"));
        var img = IndependentImages.ReadPng(bytes);
        var white = ((byte)255, (byte)255, (byte)255, (byte)255); var green = ((byte)1, (byte)0x41, (byte)0x1C, (byte)255);
        (int, int) P((double X, double Y) p) => ((int)p.X, (int)p.Y);
        Assert.Equal(white, IndependentImages.Px(img, 100, 300));                          // hoist band
        Assert.Equal(green, IndependentImages.Px(img, 300, 300));                          // field next to the band
        var (ax, ay) = P(a); Assert.Equal(green, IndependentImages.Px(img, ax, ay));       // inside the inner circle: no full disc
        var (hx, hy) = P(At(Math.Sqrt(22.5 * 22.5 + 400) / 2 + 5.5));                      // the crescent's thick part, toward the hoist
        Assert.Equal(white, IndependentImages.Px(img, hx, hy));
        var (cx, cy) = P(c); Assert.Equal(white, IndependentImages.Px(img, cx, cy));       // star centre
        var (px, py) = P(At(Math.Sqrt(22.5 * 22.5 + 400) / 2 - 6.25));                    // inside the point that faces the crescent
        Assert.Equal(white, IndependentImages.Px(img, px, py));
        var (gx, gy) = ((int)(c.X - dir.Y * 1.5 * u), (int)(c.Y + dir.X * 1.5 * u));     // 1.5 units sideways: between two arms
        Assert.Equal(green, IndependentImages.Px(img, gx, gy));
        Assert.Equal(green, IndependentImages.Px(img, 880, 580));                          // lower fly corner
        if (Environment.GetEnvironmentVariable("INTELLIGENCE_RESULTS_DIR") is { Length: > 0 } dir2) { Directory.CreateDirectory(dir2); File.WriteAllBytes(Path.Combine(dir2, "flag-pakistan.png"), bytes); }   // the folder may not exist yet when this test runs first

        var noFill = new JsonObject { ["folder"] = "Desktop", ["name"] = "x", ["width"] = 10, ["height"] = 10, ["layers"] = new JsonArray(new JsonObject { ["type"] = "star", ["x"] = 0, ["y"] = 0, ["w"] = 9, ["h"] = 9 }) };
        Assert.Equal("invalid_layer", (await _c.Call("create_image_composition", noFill)).ErrorCode);
    }

    [Fact]
    public async Task Jpeg_inputs_and_hostile_pngs_are_refused_honestly()
    {
        _c.PutBytes("photo.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F']);
        var layer = new JsonObject { ["type"] = "image", ["path"] = "Desktop/photo.jpg", ["x"] = 0, ["y"] = 0, ["w"] = 10, ["h"] = 10 };
        var args = new JsonObject { ["folder"] = "Desktop", ["name"] = "x", ["width"] = 10, ["height"] = 10, ["layers"] = new JsonArray(layer) };
        Assert.Equal("unsupported_image", (await _c.Call("create_image_composition", args)).ErrorCode);

        var good = IndependentImages.SolidPng(3, 3, 1, 1, 1);
        Assert.Equal("invalid_image", Assert.Throws<CreativeRejectedException>(() => Png.Decode(good[..^20])).Code);
        var huge = (byte[])good.Clone();
        BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(16), 50_000);
        Assert.Equal("invalid_image", Assert.Throws<CreativeRejectedException>(() => Png.Decode(huge)).Code); // CRC catches the edit
        Assert.Equal("too_large", Assert.Throws<CreativeRejectedException>(() => Png.Decode(WithIhdr(50_000, 50_000, 8, 6, 0))).Code);
        Assert.Equal("unsupported_image", Assert.Throws<CreativeRejectedException>(() => Png.Decode(WithIhdr(4, 4, 8, 6, 1))).Code);
        Assert.Empty(Directory.EnumerateFiles(_c.Desk, "x*.png"));
    }

    private static byte[] WithIhdr(int w, int h, byte depth, byte color, byte interlace)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w); BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = depth; ihdr[9] = color; ihdr[12] = interlace;
        var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string t, byte[] d)
        {
            var len = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(len, d.Length); ms.Write(len);
            var td = Encoding.ASCII.GetBytes(t).Concat(d).ToArray(); ms.Write(td);
            var crc = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(crc, Png.Crc(td)); ms.Write(crc);
        }
        Chunk("IHDR", ihdr); Chunk("IDAT", []); Chunk("IEND", []);
        return ms.ToArray();
    }

    [Fact]
    public void The_png_reader_undoes_every_filter_type()
    {
        // 3x2 RGB image, row 0 with Sub filter, row 1 with Paeth; built by hand with independent filter arithmetic
        byte[][] rows = [[10, 20, 30, 40, 50, 60, 70, 80, 90], [11, 22, 33, 44, 55, 66, 77, 88, 99]];
        byte[] Sub(byte[] r) => r.Select((v, i) => (byte)(v - (i >= 3 ? r[i - 3] : 0))).ToArray();
        byte[] PaethF(byte[] r, byte[] up) => r.Select((v, i) =>
        {
            int a = i >= 3 ? r[i - 3] : 0, b = up[i], c = i >= 3 ? up[i - 3] : 0, p = a + b - c;
            int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return (byte)(v - (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
        }).ToArray();
        var raw = new byte[] { 1 }.Concat(Sub(rows[0])).Concat(new byte[] { 4 }).Concat(PaethF(rows[1], rows[0])).ToArray();
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, 3); BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), 2); ihdr[8] = 8; ihdr[9] = 2;
        var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string t, byte[] d)
        {
            var len = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(len, d.Length); ms.Write(len);
            var td = Encoding.ASCII.GetBytes(t).Concat(d).ToArray(); ms.Write(td);
            var crc = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(crc, Png.Crc(td)); ms.Write(crc);
        }
        Chunk("IHDR", ihdr); Chunk("IDAT", z.ToArray()); Chunk("IEND", []);
        var img = Png.Decode(ms.ToArray());
        Assert.Equal(((byte)40, (byte)50, (byte)60, (byte)255), img.Get(1, 0));
        Assert.Equal(((byte)77, (byte)88, (byte)99, (byte)255), img.Get(2, 1));
        Assert.Equal(0xAE426082u, Png.Crc(Encoding.ASCII.GetBytes("IEND")));
    }

    [Fact]
    public async Task Templates_fill_values_and_rows_escape_for_the_format_and_refuse_missing_values()
    {
        var args = new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "weekly", ["format"] = "html",
            ["template"] = "<h1>{{title}}</h1>\n<ul>{{#items}}<li>{{client}}: {{amount}}</li>{{/items}}</ul>",
            ["values"] = new JsonArray(new JsonObject { ["name"] = "title", ["value"] = "Week 48 <draft>" }),
            ["lists"] = new JsonArray(new JsonObject { ["name"] = "items", ["fields"] = new JsonArray("client", "amount"),
                ["rows"] = new JsonArray(new JsonArray("Acme & Co", "120"), new JsonArray("Birch", "80")) }),
        };
        var r = await _c.Call("create_from_template", args);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Equal("<h1>Week 48 &lt;draft&gt;</h1>\n<ul><li>Acme &amp; Co: 120</li><li>Birch: 80</li></ul>", File.ReadAllText(Path.Combine(_c.Desk, "weekly.html")));
        Assert.Equal("voxstride.text-template 1.0.0", r.ObservedState!["capability"]!.GetValue<string>());

        var missing = (JsonObject)args.DeepClone();
        missing["template"] = "{{title}} {{owner}}";
        missing["name"] = "m";
        var m = await _c.Call("create_from_template", missing);
        Assert.Equal("missing_values", m.ErrorCode);
        Assert.Contains("owner", m.Message!, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_c.Desk, "m.html")));

        var csv = new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "rows", ["format"] = "csv", ["template"] = "client,amount\n{{#r}}{{c}},{{a}}\n{{/r}}",
            ["lists"] = new JsonArray(new JsonObject { ["name"] = "r", ["fields"] = new JsonArray("c", "a"), ["rows"] = new JsonArray(new JsonArray("=HYPERLINK(\"http://x\")", "1,5")) }),
        };
        Assert.True((await _c.Call("create_from_template", csv)).Verified);
        Assert.Equal("client,amount\n\"'=HYPERLINK(\"\"http://x\"\")\",\"1,5\"\n", File.ReadAllText(Path.Combine(_c.Desk, "rows.csv")));
    }

    [Fact]
    public async Task Template_files_are_read_only_inside_the_allowed_folders()
    {
        _c.Put("t.md", "# {{name}}\n");
        var ok = await _c.Call("create_from_template", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "out", ["format"] = "md", ["templatePath"] = "Desktop/t.md",
            ["values"] = new JsonArray(new JsonObject { ["name"] = "name", ["value"] = "Report" }),
        });
        Assert.True(ok.Verified);
        Assert.Equal("# Report\n", File.ReadAllText(Path.Combine(_c.Desk, "out.md")));
        var outside = await _c.Call("create_from_template", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "out2", ["format"] = "md", ["templatePath"] = "/etc/hostname",
        });
        Assert.Equal("scope_denied", outside.ErrorCode);
        var parent = await _c.Call("create_from_template", new JsonObject { ["folder"] = "/tmp", ["name"] = "x", ["format"] = "txt", ["template"] = "hi" });
        Assert.Equal(ToolOutcome.Failure, parent.Outcome);
        Assert.Equal("scope_denied", parent.ErrorCode);
    }
}
