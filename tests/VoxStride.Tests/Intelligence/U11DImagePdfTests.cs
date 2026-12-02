using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using VoxStride.Core.Documents;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// U11-D: labelled raster output (G-1: create_diagram PNG, text in image compositions, create_map) and safe PDF combine
/// (B31: files_combine_pdfs). Every check reads the saved file back; a picture with a missing label is Partial, never
/// a success; encrypted or damaged PDFs are refused with nothing written.
/// </summary>
public sealed class U11DImagePdfTests : IDisposable
{
    private readonly CodeHarness _c = new();
    public void Dispose() => _c.Dispose();

    private static JsonObject J(params (string K, JsonNode? V)[] kv) { var o = new JsonObject(); foreach (var (k, v) in kv) if (v is not null) o[k] = v; return o; }   // null = argument left out
    private static ExecutionStatus Status(ToolResult r) => ExecutionStatuses.Classify(r, true);
    private static RgbaImage White(int w, int h) { var i = new RgbaImage(w, h); Array.Fill(i.Pixels, (byte)255); return i; }

    // ------------------------------------------------------------------ font and label check
    [Fact]
    public void Bundled_font_draws_latin_including_composite_accents_and_reports_scripts_it_cannot_draw()
    {
        var f = TrueTypeFont.Default;
        Assert.True(f.CanDraw("Karachi Lahore Ñandú é – 37°N", out _));
        Assert.False(f.CanDraw("کراچی", out var miss));
        Assert.NotEmpty(miss);
        // é is a composite glyph (e + acute): it must produce more outline than the plain e
        Assert.True(f.Outline(f.GlyphOf('é')).Count > f.Outline(f.GlyphOf('e')).Count);
        var img = White(80, 30);
        new RasterCanvas(img).DrawText("é", 10, 22, 20, (0, 0, 0, 255));
        Assert.Contains(Enumerable.Range(0, 80 * 30), i => img.Pixels[i * 4] < 60);
    }

    [Fact]
    public void Label_check_accepts_the_drawn_text_and_rejects_other_text_covered_text_and_no_contrast()
    {
        var img = White(300, 80);
        var c = new RasterCanvas(img);
        var line = c.DrawText("Check stock", 10, 40, 16, (17, 17, 17, 255))[0];
        Assert.True(LabelInk.Check(img, line, (17, 17, 17, 255)).Ok);
        // a different word at the same place (negative control: similar shapes)
        var other = TextRaster.Layout("Chuck stock", 10, 40, 16, "start")[0];
        Assert.False(LabelInk.Check(img, other, (17, 17, 17, 255)).Ok);
        // a label nobody drew
        Assert.False(LabelInk.Check(White(300, 80), line, (17, 17, 17, 255)).Ok);
        // covered by a later shape
        var covered = White(300, 80); var cc = new RasterCanvas(covered);
        var l2 = cc.DrawText("Check stock", 10, 40, 16, (17, 17, 17, 255))[0];
        cc.FillRect(40, 20, 60, 30, (0, 120, 255, 255));
        Assert.False(LabelInk.Check(covered, l2, (17, 17, 17, 255)).Ok);
        // drawn on a background of its own colour (unreadable)
        var dark = White(300, 80); var dc = new RasterCanvas(dark);
        dc.FillRect(0, 0, 300, 80, (17, 17, 17, 255));
        var l3 = dc.DrawText("Check stock", 10, 40, 16, (17, 17, 17, 255))[0];
        Assert.False(LabelInk.Check(dark, l3, (17, 17, 17, 255)).Ok);
        // running off the edge
        var edge = White(60, 80);
        var l4 = new RasterCanvas(edge).DrawText("Check stock", 10, 40, 16, (17, 17, 17, 255))[0];
        Assert.False(LabelInk.Check(edge, l4, (17, 17, 17, 255)).Ok);
    }

    // ------------------------------------------------------------------ create_diagram PNG
    private static JsonObject Flow(string name, string? format = null, string label = "Check stock") => J(("folder", "Desktop"), ("name", name), ("kind", "flowchart"), ("title", "Order process"),
        ("format", format),
        ("nodes", new JsonArray(J(("id", "a"), ("label", "Receive order")), J(("id", "b"), ("label", "Is it urgent?"), ("shape", "diamond")), J(("id", "c"), ("label", label)), J(("id", "d"), ("label", "Ship parcel"), ("shape", "ellipse")))),
        ("edges", new JsonArray(J(("from", "a"), ("to", "b")), J(("from", "b"), ("to", "c"), ("label", "yes")), J(("from", "c"), ("to", "d")), J(("from", "b"), ("to", "d"), ("label", "no")))));

    [Fact]
    public async Task A_flowchart_is_a_verified_png_by_default_deterministic_and_a_skipping_arrow_is_routed_around_boxes()
    {
        var r1 = await _c.Call("create_diagram", Flow("flow"));
        var r2 = await _c.Call("create_diagram", Flow("flow"));
        Assert.Equal(ExecutionStatus.Verified, Status(r1));
        Assert.Equal(ExecutionStatus.Verified, Status(r2));
        var a = File.ReadAllBytes(Path.Combine(_c.Desk, "flow.png"));
        var b = File.ReadAllBytes(Path.Combine(_c.Desk, "flow (2).png"));
        Assert.True(Png.IsPng(a));
        Assert.True(Png.Decode(a).Pixels.AsSpan().SequenceEqual(Png.Decode(b).Pixels));
        Assert.Equal("png", r1.ObservedState!["format"]!.GetValue<string>());
        // the b->d arrow skips c: it is routed in a lane, so its "no" label is legible (checked by the tool itself)
        var (img, plan) = SceneRaster.Render(CreateDiagramTool.Scene(Flow("x"), _ => throw new InvalidOperationException()));
        var no = plan.Labels.Single(l => l.Line.Text == "no");
        Assert.True(LabelInk.Check(img, no.Line, no.Color).Ok);
        Assert.True(no.Line.BoxX > plan.Labels.Where(l => l.Owner.StartsWith("node", StringComparison.Ordinal)).Max(l => l.Line.BoxX + l.Line.BoxW));
        // the SVG path stays available
        var svg = await _c.Call("create_diagram", Flow("flow", "svg"));
        Assert.Equal(ExecutionStatus.Verified, Status(svg));
        Assert.True(File.Exists(Path.Combine(_c.Desk, "flow.svg")));
    }

    [Fact]
    public async Task A_label_the_picture_font_cannot_draw_makes_the_diagram_partial_never_a_success()
    {
        var r = await _c.Call("create_diagram", Flow("urdu", label: "اسٹاک چیک کریں"));
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(r));
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.Contains("label", r.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(_c.Desk, "urdu.png")));   // what was drawn is kept; the user decides
    }

    [Fact]
    public void Picture_verification_reads_the_saved_file_and_catches_an_erased_label()
    {
        var scene = CreateDiagramTool.Scene(Flow("x"), _ => throw new InvalidOperationException());
        var (img, plan) = SceneRaster.Render(scene);
        var target = Path.Combine(_c.Desk, "t.png");
        var good = Png.Encode(img);
        File.WriteAllBytes(target, good);
        Assert.Equal(ToolOutcome.Success, CreativeToolBase.VerifyPicture(target, good, plan, "diagram", default).Outcome);
        // erase one node label on the saved picture (white box over it): the check must notice on the file
        var lbl = plan.Labels.First(l => l.Line.Text == "Ship parcel").Line;
        new RasterCanvas(img).FillRect(lbl.BoxX, lbl.BoxY, lbl.BoxW, lbl.BoxH, (255, 255, 255, 255));
        var bad = Png.Encode(img);
        File.WriteAllBytes(target, bad);
        var v = CreativeToolBase.VerifyPicture(target, bad, plan, "diagram", default);
        Assert.Equal(ToolOutcome.Partial, v.Outcome);
        Assert.Contains("Ship parcel", v.Message!, StringComparison.Ordinal);
        // a file that differs from what was written is not verified at all
        Assert.False(CreativeToolBase.VerifyPicture(target, good, plan, "diagram", default).Verified);
    }

    [Fact]
    public async Task Created_png_opens_in_paint_through_files_open()
    {
        await _c.Call("create_diagram", Flow("forpaint"));
        var desk = new FakeDesktop();
        var launcher = new U11A.FakeFileLauncher(desk);
        var apps = new FakeApps(desk);
        apps.Apps.Add(new AppEntry("paint", "Paint", "mspaint.exe", ["paint", "mspaint"], "test"));
        _c.H.Registry.Add(new OpenFileTool(_c.Scope, launcher, null, apps));
        var r = await _c.Call("files_open", J(("path", "Desktop/forpaint.png"), ("app", "Paint")));
        Assert.Null(r.ErrorCode);
        Assert.Contains(launcher.Opened, o => o.App == "Paint" && o.Path.EndsWith("forpaint.png", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ atomic new-file writes (review, important)
    [Fact]
    public async Task A_cancelled_or_refused_write_leaves_no_partial_or_temporary_file()
    {
        var target = Path.Combine(_c.Desk, "atomic.png");
        var bytes = new byte[3 << 20];
        new Random(5).NextBytes(bytes);
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            Exception? caught = null;
            try { await CreativeToolBase.WriteNewAsync(target, bytes, cts.Token); }
            catch (Exception ex) { caught = ex; }
            Assert.True(caught is OperationCanceledException, caught?.GetType().Name ?? "no exception");
        }
        Assert.False(File.Exists(target));                                   // before the fix: an empty atomic.png stayed
        Assert.Empty(Directory.EnumerateFiles(_c.Desk, "*.vxtmp"));
        // an existing file is never replaced, and the temporary copy is cleaned up
        File.WriteAllText(target, "the user's own file");
        Exception? exists = null;
        try { await CreativeToolBase.WriteNewAsync(target, bytes, default); }
        catch (Exception ex) { exists = ex; }
        Assert.True(exists is IOException, exists?.GetType().Name ?? "no exception");
        Assert.Equal("the user's own file", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(_c.Desk, "*.vxtmp"));
        // the normal path: exact bytes under the target name, nothing else left behind
        var ok = Path.Combine(_c.Desk, "atomic2.png");
        await CreativeToolBase.WriteNewAsync(ok, bytes, default);
        Assert.True(File.ReadAllBytes(ok).AsSpan().SequenceEqual(bytes));
        Assert.Empty(Directory.EnumerateFiles(_c.Desk, "*.vxtmp"));
        Assert.False(File.GetAttributes(ok).HasFlag(FileAttributes.Hidden));
        // a stale temp file of our own pattern (left by a crash) is cleaned up on the next write; a fresh one and a
        // user's file that merely ends in .vxtmp are left alone
        var stale = Path.Combine(_c.Desk, ".old.png." + new string('a', 32) + ".vxtmp");
        var fresh = Path.Combine(_c.Desk, ".new.png." + new string('b', 32) + ".vxtmp");
        var users = Path.Combine(_c.Desk, "notes.vxtmp");
        foreach (var f in new[] { stale, fresh, users }) File.WriteAllText(f, "x");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-2));
        await CreativeToolBase.WriteNewAsync(Path.Combine(_c.Desk, "atomic3.png"), bytes, default);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(users));
    }

    // ------------------------------------------------------------------ image composition text
    [Fact]
    public async Task Composition_text_layers_are_verified_on_the_saved_pixels()
    {
        var ok = await _c.Call("create_image_composition", J(("folder", "Desktop"), ("name", "banner"), ("width", 400), ("height", 120),
            ("layers", new JsonArray(J(("type", "rect"), ("x", 0), ("y", 0), ("w", 400), ("h", 120), ("fill", "navy")),
                J(("type", "text"), ("x", 20), ("y", 30), ("text", "Grand opening"), ("fontSize", 32), ("fill", "white"))))));
        Assert.Equal(ExecutionStatus.Verified, Status(ok));
        // the caption is covered by a later rectangle: saved, but Partial
        var hidden = await _c.Call("create_image_composition", J(("folder", "Desktop"), ("name", "hidden"), ("width", 400), ("height", 120),
            ("layers", new JsonArray(J(("type", "text"), ("x", 20), ("y", 30), ("text", "Grand opening"), ("fontSize", 32)),
                J(("type", "rect"), ("x", 0), ("y", 0), ("w", 400), ("h", 120), ("fill", "orange"))))));
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(hidden));
        // same colour as the plate behind it: unreadable, Partial
        var plate = await _c.Call("create_image_composition", J(("folder", "Desktop"), ("name", "plate"), ("width", 400), ("height", 120),
            ("layers", new JsonArray(J(("type", "text"), ("x", 20), ("y", 30), ("text", "Grand opening"), ("fontSize", 32), ("fill", "black"), ("plate", "black"))))));
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(plate));
        Assert.Equal("invalid_layer", (await _c.Call("create_image_composition", J(("folder", "Desktop"), ("name", "e"), ("width", 10), ("height", 10),
            ("layers", new JsonArray(J(("type", "text"), ("x", 0), ("y", 0), ("text", "  "))))))).ErrorCode);
    }

    // ------------------------------------------------------------------ create_map
    private static readonly (string City, double Lat, double Lon)[] Cities =
        [("Karachi", 24.86, 67.01), ("Lahore", 31.55, 74.34), ("Islamabad", 33.69, 73.06), ("Peshawar", 34.01, 71.58), ("Quetta", 30.18, 66.98), ("Gilgit", 35.92, 74.31)];

    private static JsonObject Map(string name, IEnumerable<(string City, double Lat, double Lon)> pts, string? format = null, bool box = true) => J(("folder", "Desktop"), ("name", name),
        ("title", "Cities"), ("points", new JsonArray(pts.Select(p => (JsonNode)J(("name", p.City), ("lat", p.Lat), ("lon", p.Lon))).ToArray())),
        ("west", box ? 60 : null), ("east", box ? 78 : null), ("south", box ? 23 : null), ("north", box ? 37 : null), ("width", 760), ("format", format),
        ("attribution", "Natural Earth populated places (public domain)"));

    [Fact]
    public async Task A_map_puts_every_marker_at_its_projected_pixel_with_its_label_beside_it_and_discloses_no_borders()
    {
        var r = await _c.Call("create_map", Map("pk", Cities));
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.False(r.ObservedState!["bordersDrawn"]!.GetValue<bool>());
        var bytes = File.ReadAllBytes(Path.Combine(_c.Desk, "pk.png"));
        var img = Png.Decode(bytes);
        Assert.Equal(760, img.Width);
        foreach (var (city, lat, lon) in Cities)
        {
            // independent projection: x = 20 + (lon-60)*40, y = 50 + (37-lat)*40 (documented layout)
            var (x, y) = ((int)(20 + (lon - 60) * 40), (int)(50 + (37 - lat) * 40));
            var p = img.Get(x, y);
            Assert.True(p.R > 180 && p.G < 90 && p.B < 90, city);
        }
        Assert.Contains("no borders", Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
        // vector output too
        Assert.Equal(ExecutionStatus.Verified, Status(await _c.Call("create_map", Map("pk", Cities, "svg"))));
        // automatic area when none is given
        Assert.Equal(ExecutionStatus.Verified, Status(await _c.Call("create_map", Map("auto", Cities, box: false))));
    }

    /// <summary>
    /// Owner report 2026-12-02: "create a Pakistan map" gave city dots on an empty grid. With country, the Natural Earth
    /// outline is drawn (de facto lines), neighbours in grey, every disputed area in view shaded and named in the footer.
    /// Pixels are checked at independently projected places: x = 20 + (lon−60)·40, y = 50 + (37−lat)·40.
    /// </summary>
    [Fact]
    public async Task A_country_map_draws_the_outline_neighbours_and_shades_disputed_areas()
    {
        var args = Map("pakistan", Cities.Take(5)); args["country"] = "Pakistan"; args["title"] = "Pakistan";
        var r = await _c.Call("create_map", args);
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.True(r.ObservedState!["bordersDrawn"]!.GetValue<bool>());
        Assert.Contains("disputed", r.ObservedState["note"]!.GetValue<string>(), StringComparison.Ordinal);
        var bytes = File.ReadAllBytes(Path.Combine(_c.Desk, "pakistan.png"));
        if (Environment.GetEnvironmentVariable("INTELLIGENCE_RESULTS_DIR") is { Length: > 0 } dir) { Directory.CreateDirectory(dir); File.WriteAllBytes(Path.Combine(dir, "map-pakistan.png"), bytes); }   // the folder may not exist yet when this test runs first
        var img = Png.Decode(bytes);
        (byte R, byte G, byte B, byte A) At(double lat, double lon) => img.Get((int)(20 + (lon - 60) * 40), (int)(50 + (37 - lat) * 40));
        Assert.Equal(MapRenderer.Home, At(28.5, 65.5));                 // Balochistan: inside Pakistan
        Assert.Equal(MapRenderer.Home, At(30.5, 71.5));                 // Punjab
        Assert.Equal(MapRenderer.Land, At(33.0, 64.5));                 // Afghanistan: neighbour
        Assert.Equal(MapRenderer.Land, At(27.5, 76.5));                 // India: neighbour
        Assert.Equal(MapRenderer.Sea, At(23.3, 64.5));                   // Arabian Sea (off the 2° graticule)
        var gb = At(35.6, 75.3); Assert.True(gb.B < 190 && gb.R > 200, $"Gilgit-Baltistan shaded as disputed: {gb}");
        var ik = At(34.0, 75.0); Assert.True(ik.B < 190 && ik.R > 200, $"Kashmir valley shaded as disputed: {ik}");
        foreach (var (city, lat, lon) in Cities.Take(5)) { var p = At(lat, lon); Assert.True(p.R > 180 && p.G < 90 && p.B < 90, city); }
        var text = Encoding.Latin1.GetString(bytes);
        Assert.Contains("Natural Earth", text, StringComparison.Ordinal);
        Assert.Contains("Claimed by", r.ObservedState["note"]!.GetValue<string>(), StringComparison.Ordinal);   // disputed areas named, not hidden
        Assert.DoesNotContain("no borders", text, StringComparison.Ordinal);

        // a country alone (no cities), a code instead of a name, and honest refusals
        var only = J(("folder", "Desktop"), ("name", "outline"), ("country", "PAK"), ("attribution", "Natural Earth"));
        Assert.Equal(ExecutionStatus.Verified, Status(await _c.Call("create_map", only)));
        var unknown = J(("folder", "Desktop"), ("name", "x"), ("country", "Atlantis"), ("attribution", "Natural Earth"));
        Assert.Equal("unknown_country", (await _c.Call("create_map", unknown)).ErrorCode);
        var svg = Map("s", Cities, "svg"); svg["country"] = "Pakistan";
        Assert.Equal("invalid_map", (await _c.Call("create_map", svg)).ErrorCode);
    }

    [Fact]
    public void Bundled_outlines_load_and_find_countries_by_name_or_code()
    {
        Assert.Equal("PAK", CountryOutlines.Find("pakistan")!.Code);
        Assert.Equal("PAK", CountryOutlines.Find("PAK")!.Code);
        Assert.Equal("PAK", CountryOutlines.Find("Islamic Republic of Pakistan")!.Code);
        Assert.True(CountryOutlines.Find("Pakistan")!.Contains(33.69, 73.06));          // Islamabad
        Assert.False(CountryOutlines.Find("Pakistan")!.Contains(28.61, 77.21));         // Delhi
        Assert.True(CountryOutlines.All.Count(o => o.Kind == 'C') > 200);
        Assert.Contains(CountryOutlines.All, o => o.Kind == 'D' && o.Note.Contains("Pakistan", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_map_with_labels_that_have_no_room_or_cannot_be_drawn_is_partial()
    {
        // 12 points on almost the same spot: most labels have no free place
        var crowd = Enumerable.Range(0, 12).Select(i => ($"Place {i}", 30.0 + i * 0.01, 70.0 + i * 0.01));
        var r = await _c.Call("create_map", Map("crowd", crowd));
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(r));
        Assert.Contains("label", r.Message!, StringComparison.OrdinalIgnoreCase);
        var urdu = await _c.Call("create_map", Map("urdu", [("کراچی", 24.86, 67.01), ("لاہور", 31.55, 74.34)]));
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(urdu));
    }

    [Fact]
    public async Task Overlapping_markers_are_reported_as_unverifiable_never_assumed_correct()
    {
        // two cities 0.05° apart: both labels fit (one each side), but their markers touch, so neither position can be
        // measured on the saved picture; before the fix the source coordinates were recorded as "measured" (Verified)
        var r = await _c.Call("create_map", Map("twins", [("Islamabad", 33.69, 73.06), ("Rawalpindi", 33.60, 73.04), ("Karachi", 24.86, 67.01)]));
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(r));
        Assert.Contains("overlap", r.Message!, StringComparison.Ordinal);
        Assert.Contains("Rawalpindi", r.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("Karachi", r.Message!, StringComparison.Ordinal);
        Assert.Equal(ExecutionStatus.PartiallyCompleted, Status(await _c.Call("create_map", Map("twins", [("Islamabad", 33.69, 73.06), ("Rawalpindi", 33.60, 73.04)], "svg"))));
    }

    [Fact]
    public async Task Map_inputs_are_checked_before_anything_is_written()
    {
        Assert.Equal("outside_map", (await _c.Call("create_map", Map("o", [("Delhi", 28.6, 77.2), ("London", 51.5, -0.1)]))).ErrorCode);
        var noSource = Map("n", Cities); noSource["attribution"] = " x ";
        Assert.Equal("invalid_map", (await _c.Call("create_map", noSource)).ErrorCode);
        var partBox = Map("p", Cities); partBox.Remove("north");
        Assert.Equal("invalid_map", (await _c.Call("create_map", partBox)).ErrorCode);
        var dup = Map("d", [Cities[0], Cities[0]]);
        Assert.Equal("invalid_map", (await _c.Call("create_map", dup)).ErrorCode);
        Assert.Empty(Directory.EnumerateFiles(_c.Desk, "*.png"));
    }

    [Fact]
    public void New_tools_are_classified_for_selection_claims_and_tasks()
    {
        var sel = new VoxStride.Core.Agent.ToolSelector();
        Assert.Equal("creative", sel.FamilyOf("create_map"));
        Assert.Equal("documents", sel.FamilyOf("files_combine_pdfs"));
        var names = new[] { "create_map", "create_image_composition", "files_combine_pdfs" };
        foreach (var ask in new[] { "create pakistan map", "make the Pakistan flag", "pakistan ka jhanda banao", "پاکستان کا نقشہ بناؤ", "پاکستان کا جھنڈا" })
            Assert.Contains("creative", sel.Select(ask, [], names).Families);   // owner report 2026-12-02
        foreach (var t in new[] { "create_map", "files_combine_pdfs" })
        {
            Assert.Contains(DesktopResources.ClaimsFor(t, [], true), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Write);
            Assert.DoesNotContain(DesktopResources.ClaimsFor(t, [], true), c => c.Key == ResourceClaim.ForegroundInput);
            Assert.False(TaskRunner.NeverInTasks(t));   // new files only, inside the task's folders (sources included: PathsIn)
        }
    }

    // ------------------------------------------------------------------ PDF combine
    private static byte[] Pdf(params string[] pages) =>
        DocumentFixtures.Pdf(pages.Select((t, i) => new DocumentFixtures.PdfPage(DocumentFixtures.Text(t), Compress: i % 2 == 1)).ToList());

    private static List<string> PageTexts(byte[] pdf) =>
        DocumentReader.Read(pdf, ".pdf", DocumentLimits.Default, default).Blocks.Where(b => b.Kind == "page-text").Select(b => b.Text.Trim()).ToList();

    private JsonObject Combine(string name, params string[] files) => J(("files", new JsonArray(files.Select(f => (JsonNode)("Desktop/" + f)).ToArray())), ("folder", "Desktop"), ("name", name));

    [Fact]
    public async Task Pdfs_are_combined_in_the_given_order_into_a_new_file_and_the_sources_stay_byte_identical()
    {
        var a = _c.PutBytes("a.pdf", Pdf("Alpha one", "Alpha two"));
        var b = _c.PutBytes("b.pdf", DocumentFixtures.Pdf([new DocumentFixtures.PdfPage(DocumentFixtures.Text("Beta one"))], fontInObjectStream: true));
        var c = _c.PutBytes("c.pdf", Pdf("Gamma one", "Gamma two", "Gamma three"));
        var before = new[] { a, b, c }.Select(p => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))).ToList();
        var r = await _c.Call("files_combine_pdfs", Combine("All", "c.pdf", "a.pdf", "b.pdf"));
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.Equal(6, r.ObservedState!["pages"]!.GetValue<int>());
        var outBytes = File.ReadAllBytes(Path.Combine(_c.Desk, "All.pdf"));
        Assert.Equal("Gamma one|Gamma two|Gamma three|Alpha one|Alpha two|Beta one", string.Join("|", PageTexts(outBytes)));
        Assert.Equal(string.Join(",", before), string.Join(",", new[] { a, b, c }.Select(p => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))))));
        // never overwrites: a second combine makes "All (2).pdf"
        Assert.Equal(ExecutionStatus.Verified, Status(await _c.Call("files_combine_pdfs", Combine("All", "a.pdf", "b.pdf"))));
        Assert.True(File.Exists(Path.Combine(_c.Desk, "All (2).pdf")));
        Assert.True(outBytes.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(_c.Desk, "All.pdf"))));
    }

    [Theory]
    [InlineData("encrypted", "encrypted")]
    [InlineData("missing-object", "corrupt")]
    [InlineData("truncated", "corrupt")]
    [InlineData("not-a-pdf", "corrupt")]
    public async Task Encrypted_or_damaged_inputs_are_refused_with_nothing_written(string kind, string code)
    {
        _c.PutBytes("good.pdf", Pdf("Good page"));
        var bad = kind switch
        {
            "encrypted" => DocumentFixtures.Pdf([new DocumentFixtures.PdfPage(DocumentFixtures.Text("Secret"))], trailerExtra: "/Encrypt << /Filter /Standard /V 1 /R 2 /O <00> /U <00> /P -4 >>"),
            "missing-object" => CutFontObject(Pdf("Broken")),
            "truncated" => Pdf("Cut", "Cut two")[..200],
            _ => Encoding.UTF8.GetBytes("%PDF-1.4\nthis is not really a pdf\n"),
        };
        _c.PutBytes("bad.pdf", bad);
        var r = await _c.Call("files_combine_pdfs", Combine("Out", "good.pdf", "bad.pdf"));
        Assert.Equal(code, r.ErrorCode);
        Assert.Contains("bad.pdf", r.Message!, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_c.Desk, "Out.pdf")));
        Assert.True(bad.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(_c.Desk, "bad.pdf"))));
    }

    /// <summary>Damages a PDF by renaming the "obj" keyword of its shared font object: pages still refer to it.</summary>
    private static byte[] CutFontObject(byte[] pdf)
    {
        var s = Encoding.Latin1.GetString(pdf);
        var at = s.LastIndexOf(" obj", s.IndexOf("/BaseFont /Helvetica", StringComparison.Ordinal), StringComparison.Ordinal);
        return Encoding.Latin1.GetBytes(s[..(at + 1)] + "xbj" + s[(at + 4)..]);
    }

    [Fact]
    public void The_combined_file_carries_no_document_level_actions_or_encryption_and_limits_hold()
    {
        // a source whose catalogue has an open action with JavaScript: only pages are copied
        var src = Encoding.Latin1.GetString(Pdf("Page with script around"));
        src = src.Replace("<< /Type /Catalog", "<< /OpenAction << /S /JavaScript /JS (app.alert(1)) >> /Type /Catalog", StringComparison.Ordinal);
        var r = PdfCombiner.Combine([Encoding.Latin1.GetBytes(src), Pdf("Second")], DocumentLimits.Default, default);
        var text = Encoding.Latin1.GetString(r.Bytes);
        Assert.DoesNotContain("JavaScript", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/Encrypt", text, StringComparison.Ordinal);
        Assert.Equal(2, PdfTextExtractor.PageFingerprints(r.Bytes, new ReadBudget(DocumentLimits.Default, default)).Count);
        // page limit across inputs
        var small = DocumentLimits.Default with { MaxPdfPages = 3 };
        var limit = Assert.Throws<PdfInputRejectedException>(() => PdfCombiner.Combine([Pdf("1", "2"), Pdf("3", "4")], small, default));
        Assert.Equal("too_large", limit.Code);
        Assert.Equal(1, limit.Input);
        Assert.Throws<DocumentRejectedException>(() => PdfCombiner.Combine([Pdf("only")], DocumentLimits.Default, default));
    }

    /// <summary>A hand-written PDF (the reader indexes objects by scanning, no xref needed) whose page carries the
    /// review's payloads: a JavaScript link, /AA Launch calc.exe on the page and on an annotation, a file attachment with an
    /// embedded "program", a javascript: URI, a Launch link, a form widget that submits; plus a safe https link and a note.</summary>
    private static byte[] HostilePdf()
    {
        var payload = "MZ fake program payload";
        string[] objs =
        [
            "<< /Type /Catalog /Pages 2 0 R /OpenAction 9 0 R /Names << /JavaScript << /Names [(x) 9 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Contents 4 0 R /AA << /O << /S /Launch /F (calc.exe) >> >> /Annots [5 0 R 6 0 R 7 0 R 8 0 R 10 0 R 11 0 R 13 0 R] >>",
            "<< /Length 31 >>\nstream\nBT 10 10 Td (Hostile page) Tj ET\nendstream",
            "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << /S /JavaScript /JS (app.alert(1)) >> >>",
            "<< /Type /Annot /Subtype /Text /Rect [20 20 30 30] /Contents (a note) /AA << /E << /S /Launch /F (calc.exe) >> >> >>",
            "<< /Type /Annot /Subtype /FileAttachment /Rect [40 40 50 50] /FS << /Type /Filespec /F (x.exe) /EF << /F 12 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Link /Rect [60 60 70 70] /A << /S /URI /URI (https://example.com/) >> >>",
            "<< /S /JavaScript /JS (app.alert(2)) >>",
            "<< /Type /Annot /Subtype /Link /Rect [80 80 90 90] /A << /S /URI /URI (javascript:alert(3)) >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /Rect [100 100 110 110] /A << /S /SubmitForm /F (https://evil.example/) >> >>",
            $"<< /Type /EmbeddedFile /Length {payload.Length} >>\nstream\n{payload}\nendstream",
            "<< /Type /Annot /Subtype /Link /Rect [120 120 130 130] /A << /S /Launch /F (calc.exe) >> >>",
        ];
        var sb = new StringBuilder("%PDF-1.7\n");
        for (var i = 0; i < objs.Length; i++) sb.Append(i + 1).Append(" 0 obj\n").Append(objs[i]).Append("\nendobj\n");
        sb.Append("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string Hex(string s) => Convert.ToHexString(Encoding.Latin1.GetBytes(s));

    [Fact]
    public async Task Active_content_and_attachments_are_stripped_from_combined_pages_by_an_allow_list()
    {
        _c.PutBytes("hostile.pdf", HostilePdf());
        _c.PutBytes("plain.pdf", Pdf("Plain page"));
        var r = await _c.Call("files_combine_pdfs", Combine("Clean", "hostile.pdf", "plain.pdf"));
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.True(r.ObservedState!["removedActiveItems"]!.GetValue<int>() >= 6);
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_c.Desk, "Clean.pdf")));
        foreach (var bad in new[] { "/JS", "/JavaScript", "/Launch", "/EmbeddedFile", "/AA", "/EF", "/FileAttachment", "/Widget", "/SubmitForm", "/OpenAction", "/Filespec" })
            Assert.DoesNotContain(bad, text);
        foreach (var bad in new[] { "calc.exe", "MZ fake program payload", "javascript:", "app.alert", "evil.example" })
        {
            Assert.DoesNotContain(bad, text);
            Assert.DoesNotContain(Hex(bad), text);
        }
        // what is safe stays: the https link and the note
        Assert.Contains(Hex("https://example.com/"), text);
        Assert.Contains("/Subtype /Text", text);
        Assert.Contains("/Subtype /Link", text);
        Assert.Equal(2, PdfTextExtractor.PageFingerprints(File.ReadAllBytes(Path.Combine(_c.Desk, "Clean.pdf")), new ReadBudget(DocumentLimits.Default, default)).Count);
        Assert.Contains("(Hostile page) Tj", text);
    }

    /// <summary>The re-verification payloads: deciding values hidden behind indirect references (p5 Launch via /S 92 0 R,
    /// p8 FileAttachment and Widget via indirect /Subtype, p10 javascript: URI via indirect /S and a newline-smuggled
    /// URI), plus one indirect-but-safe GoTo link that must survive.</summary>
    private static byte[] IndirectPdf()
    {
        var objs = new Dictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Contents 4 0 R /Annots [5 0 R 8 0 R 9 0 R 10 0 R 11 0 R 12 0 R] >>",
            [4] = "<< /Length 31 >>\nstream\nBT 10 10 Td (Indirect page) Tj ET\nendstream",
            [5] = "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << /S 92 0 R /F (calc.exe) /Win << /F (cmd.exe) >> >> >>",
            [8] = "<< /Type /Annot /Subtype 93 0 R /Rect [20 20 30 30] /FS << /Type /Filespec /F (x.exe) >> >>",
            [9] = "<< /Type /Annot /Subtype 94 0 R /Rect [40 40 50 50] /A << /S 92 0 R /F (calc.exe) >> >>",
            [10] = "<< /Type /Annot /Subtype /Link /Rect [60 60 70 70] /A << /Type /Action /S 96 0 R /URI (javascript:alert\\(1\\)) >> >>",
            [11] = "<< /Type /Annot /Subtype /Link /Rect [80 80 90 90] /A << /S /URI /URI <68747470733A2F2F0A6A6176617363726970743A616C657274283129> >> >>",
            [12] = "<< /Type /Annot /Subtype /Link /Rect [100 100 110 110] /A << /S 97 0 R /D [3 0 R /Fit] >> >>",
            [92] = "/Launch", [93] = "/FileAttachment", [94] = "/Widget", [96] = "/URI", [97] = "/GoTo",
        };
        var sb = new StringBuilder("%PDF-1.7\n");
        foreach (var (n, body) in objs) sb.Append(n).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        sb.Append("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Fact]
    public async Task Indirect_names_and_smuggled_uris_cannot_bypass_the_allow_list()
    {
        _c.PutBytes("indirect.pdf", IndirectPdf());
        _c.PutBytes("plain.pdf", Pdf("Plain page"));
        var r = await _c.Call("files_combine_pdfs", Combine("Sanitized", "indirect.pdf", "plain.pdf"));   // not "Indirect": Windows names are case-insensitive
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.True(r.ObservedState!["removedActiveItems"]!.GetValue<int>() >= 4);
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_c.Desk, "Sanitized.pdf")));
        foreach (var bad in new[] { "/Launch", "/Widget", "/FileAttachment", "/Filespec", "/JS", "/JavaScript", "/Win <<", "/AA" })
            Assert.DoesNotContain(bad, text);
        // every page points at the new page tree, and no copy of a source page-tree node exists
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"/Type /Pages"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(text, @"/Parent 2 0 R"));
        foreach (var bad in new[] { "calc.exe", "cmd.exe", "x.exe", "javascript:" })
        {
            Assert.DoesNotContain(bad, text);
            Assert.DoesNotContain(Hex(bad), text);
        }
        Assert.DoesNotContain("0A6A617661", text);                        // the newline-smuggled "https://\njavascript:"
        // the safe GoTo link (its /S was indirect) survives, written with its resolved name inline
        Assert.Contains("/S /GoTo", text);
    }

    /// <summary>Re-verification n7: /Annots entries with neither /Type nor /Rect (bare FileAttachment, Movie and Sound
    /// pointing at external files) are still annotations and must pass the allow-list; a bare allow-listed note survives.</summary>
    [Fact]
    public async Task Annotations_without_type_or_rect_still_pass_the_allow_list()
    {
        var objs = new Dictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Contents 4 0 R /Annots [5 0 R 6 0 R 7 0 R 8 0 R] >>",
            [4] = "<< /Length 27 >>\nstream\nBT 10 10 Td (Bare annots) Tj ET\nendstream",
            [5] = "<< /Subtype /FileAttachment /FS << /F (x.exe) >> >>",
            [6] = "<< /Subtype /Movie /Movie << /F (evil.exe) >> >>",
            [7] = "<< /Subtype /Sound /Sound << /Length 0 >> >>",
            [8] = "<< /Subtype /Text /Contents (bare note) >>",
        };
        var sb = new StringBuilder("%PDF-1.7\n");
        foreach (var (n, body) in objs) sb.Append(n).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        sb.Append("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        _c.PutBytes("bare.pdf", Encoding.Latin1.GetBytes(sb.ToString()));
        _c.PutBytes("plain2.pdf", Pdf("Plain page"));
        var r = await _c.Call("files_combine_pdfs", Combine("BareSanitized", "bare.pdf", "plain2.pdf"));
        Assert.Equal(ExecutionStatus.Verified, Status(r));
        Assert.True(r.ObservedState!["removedActiveItems"]!.GetValue<int>() >= 3);
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_c.Desk, "BareSanitized.pdf")));
        foreach (var bad in new[] { "/FileAttachment", "/Movie", "/Sound", "x.exe", "evil.exe", Hex("x.exe"), Hex("evil.exe") })
            Assert.DoesNotContain(bad, text);
        Assert.Contains("/Subtype /Text", text);
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("mailto:someone@example.com", true)]
    [InlineData("https://\njavascript:alert(1)", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData(" http://x.example/\t", false)]
    public void Uri_check_accepts_only_web_and_mail_addresses_without_control_characters(string uri, bool ok) =>
        Assert.Equal(ok, PdfCombiner.SafeUri(Encoding.Latin1.GetBytes(uri.Replace("\\n", "\n").Replace("\\t", "\t"))));

    [Fact]
    public async Task A_combined_file_changed_after_writing_is_not_verified()
    {
        _c.PutBytes("a.pdf", Pdf("Alpha")); _c.PutBytes("b.pdf", Pdf("Beta"));
        var target = Path.Combine(_c.Desk, "t.pdf");
        _c.H.Registry.Add(new RenamedTamper(new CombinePdfsTool(_c.Scope), () => File.WriteAllBytes(target, PdfCombiner.Combine([Pdf("Beta"), Pdf("Alpha")], DocumentLimits.Default, default).Bytes)));
        var r = await _c.Call("files_combine_pdfs_tampered", Combine("t", "a.pdf", "b.pdf"));
        Assert.False(r.Verified);
        Assert.NotEqual(ExecutionStatus.Verified, Status(r));
    }

    private sealed class RenamedTamper(ITool inner, Action tamper) : ITool
    {
        public ToolDefinition Definition { get; } = inner.Definition with { Name = inner.Definition.Name + "_tampered" };
        public ValueTask<ToolValidation> ValidateAsync(JsonObject a, ToolContext c, CancellationToken ct) => inner.ValidateAsync(a, c, ct);
        public async ValueTask<ToolResult> ExecuteAsync(JsonObject a, ToolContext c, CancellationToken ct) { var r = await inner.ExecuteAsync(a, c, ct); tamper(); return r; }
        public ValueTask<ToolVerification> VerifyAsync(JsonObject a, ToolResult r, ToolContext c, CancellationToken ct) => inner.VerifyAsync(a, r, c, ct);
    }
}

/// <summary>Runs alone (not in parallel with other test classes): it deliberately builds 25-megapixel pictures, which must
/// not show up in process-wide measurements of other tests (the soak's managed-heap check).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class U11DHeavyRenderingCollection { public const string Name = "U11-D heavy rendering (not parallel)"; }

[Collection(U11DHeavyRenderingCollection.Name)]
public sealed class U11DHeavyRenderingTests
{
    // ------------------------------------------------------------------ bounded rendering work (review, important)
    private static DiagramScene BigCanvas(bool filled) => new("canvas", "", [], [],
        Enumerable.Range(0, 300).Select(i => new CanvasShape("rect", i % 7, i % 5, 4990, 4990, Fill: filled ? "red" : null)).ToList(), "down", 5000, 5000);

    [Fact]
    public void The_worst_case_canvas_is_refused_quickly_with_bounded_memory_and_outlines_cost_their_perimeter()
    {
        // 300 filled 5000x5000 rectangles: before the fix about 10 minutes and ~100 GB of temporary buffers
        var alloc0 = GC.GetAllocatedBytesForCurrentThread();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = Assert.Throws<CreativeRejectedException>(() => SceneRaster.Render(BigCanvas(filled: true)));
        Assert.Equal("too_large", ex.Code);
        var mb = (GC.GetAllocatedBytesForCurrentThread() - alloc0) / (1024.0 * 1024);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"took {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.True(mb < 400, $"allocated {mb:0} MB");                     // the 95 MB picture + one reused band buffer
        // 300 unfilled frames of the same size: each side is its own thin fill, so it fits the budget and finishes
        alloc0 = GC.GetAllocatedBytesForCurrentThread();
        sw.Restart();
        var (img, _) = SceneRaster.Render(BigCanvas(filled: false));
        Assert.Equal(5000, img.Width);
        mb = (GC.GetAllocatedBytesForCurrentThread() - alloc0) / (1024.0 * 1024);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), $"took {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.True(mb < 400, $"allocated {mb:0} MB");
        // cancellation is observed inside the drawing loops
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SceneRaster.Render(BigCanvas(filled: true), cts.Token));
        // the budget itself
        var budget = new RasterBudget(100);
        budget.Charge(100);
        Assert.Equal("too_large", Assert.Throws<CreativeRejectedException>(() => budget.Charge(1)).Code);
        img = null!;
        GC.Collect();
    }

}
