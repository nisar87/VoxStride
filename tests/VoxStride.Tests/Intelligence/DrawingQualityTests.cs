using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Owner request 2026-12-04 (the 02:53 "Austria and Pakistan Flags.png" had no gap, was squeezed, had a tiny crescent and
/// bright green; at 04:08 the companion said it couldn't fetch images): drawing rules in the tool descriptions, layout
/// helpers that compute coordinates, look-and-fix with at most two redraws of the app's own picture, several countries on
/// one map, and "never say you can't before checking your tools".
/// </summary>
public sealed class DrawingQualityTests : IDisposable
{
    private readonly CodeHarness _c = new();
    public void Dispose() => _c.Dispose();

    private static JsonObject Flags(string name, bool revise = false, string pakGreen = "#01411C") => new()
    {
        ["folder"] = "Desktop", ["name"] = name, ["width"] = 1000, ["height"] = 500, ["background"] = "white",
        ["panels"] = new JsonObject { ["arrange"] = "row", ["count"] = 2, ["aspect"] = "3:2", ["gap"] = 40, ["margin"] = 40 },
        ["layers"] = new JsonArray(
            new JsonObject { ["type"] = "rect", ["panel"] = 1, ["fill"] = "#C8102E" },
            new JsonObject { ["type"] = "rect", ["panel"] = 1, ["box"] = new JsonArray(0, 100 / 3.0, 100, 100 / 3.0), ["fill"] = "white" },
            new JsonObject { ["type"] = "rect", ["panel"] = 2, ["fill"] = pakGreen },
            new JsonObject { ["type"] = "rect", ["panel"] = 2, ["box"] = new JsonArray(0, 0, 25, 100), ["fill"] = "white" },
            new JsonObject { ["type"] = "ellipse", ["panel"] = 2, ["box"] = new JsonArray(62.5, 50, 40), ["anchor"] = "center", ["fill"] = "white" }),
        ["revise"] = revise,
    };

    [Fact]
    public void Panels_in_a_row_keep_their_aspect_with_gaps_and_are_centred()
    {
        var p = CompositionLayout.Arrange(1000, 500, new JsonObject { ["arrange"] = "row", ["count"] = 2, ["aspect"] = "3:2", ["gap"] = 40, ["margin"] = 40 });
        Assert.Equal(2, p.Count);
        Assert.Equal(p[0].W, p[1].W);
        Assert.Equal(1.5, (double)p[0].W / p[0].H, 2);                    // never squeezed
        Assert.Equal(40, p[1].X - (p[0].X + p[0].W));                     // the gap
        Assert.True(p[0].X >= 40 && p[1].X + p[1].W <= 960);             // the margins
        Assert.InRange(500 - (p[0].Y + p[0].H) - p[0].Y, -1, 1);           // centred vertically
    }

    [Fact]
    public void A_grid_centres_its_last_short_row()
    {
        var p = CompositionLayout.Arrange(900, 900, new JsonObject { ["arrange"] = "grid", ["count"] = 3, ["columns"] = 2, ["aspect"] = "1:1" });
        Assert.Equal(p[0].Y, p[1].Y);
        Assert.True(p[2].Y > p[0].Y);
        Assert.InRange(p[2].X + p[2].W / 2.0, 449.0, 451.0);                       // the single last panel sits in the middle
    }

    [Theory]
    [InlineData("3:2", 1.5)]
    [InlineData("16/9", 16 / 9.0)]
    [InlineData("2", 2.0)]
    public void Aspect_ratios_parse(string s, double want) => Assert.Equal(want, CompositionLayout.ParseAspect(s)!.Value, 6);

    [Fact]
    public async Task Two_flags_side_by_side_get_a_clear_gap_true_proportions_and_a_centred_true_circle()
    {
        var r = await _c.Call("create_image_composition", Flags("flags"));
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        var img = IndependentImages.ReadPng(File.ReadAllBytes(Path.Combine(_c.Desk, "flags.png")));
        var panels = r.ObservedState!["panels"]!.AsArray().Select(n => (X: (int)n!["x"]!, Y: (int)n["y"]!, W: (int)n["w"]!, H: (int)n["h"]!)).ToList();
        var (a, b) = (panels[0], panels[1]);
        var gapX = (a.X + a.W + b.X) / 2;
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), IndependentImages.Px(img, gapX, a.Y + a.H / 2));     // the flags don't touch
        Assert.Equal(((byte)0xC8, (byte)0x10, (byte)0x2E, (byte)255), IndependentImages.Px(img, a.X + a.W / 2, a.Y + 5)); // Austria red band
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), IndependentImages.Px(img, a.X + a.W / 2, a.Y + a.H / 2));
        // the circle is round: 40 % of the panel's width in both directions, centred at (62.5 %, 50 %)
        double cx = b.X + 0.625 * b.W, cy = b.Y + 0.5 * b.H, rad = 0.2 * b.W;
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), IndependentImages.Px(img, (int)cx, (int)(cy + rad - 4)));
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), IndependentImages.Px(img, (int)(cx + rad - 4), (int)cy));
        Assert.Equal(((byte)0x01, (byte)0x41, (byte)0x1C, (byte)255), IndependentImages.Px(img, (int)cx, (int)(cy + rad + 6)));
    }

    [Fact]
    public async Task A_caption_is_centred_under_its_panel_and_legible()
    {
        var r = await _c.Call("create_image_composition", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "captioned", ["width"] = 800, ["height"] = 400,
            ["panels"] = new JsonObject { ["count"] = 2, ["aspect"] = "3:2", ["captionHeight"] = 50 },
            ["layers"] = new JsonArray(
                new JsonObject { ["type"] = "rect", ["panel"] = 1, ["fill"] = "#C8102E" },
                new JsonObject { ["type"] = "rect", ["panel"] = 2, ["fill"] = "#01411C" },
                new JsonObject { ["type"] = "text", ["panel"] = 1, ["text"] = "Austria", ["fontSize"] = 24 },
                new JsonObject { ["type"] = "text", ["panel"] = 2, ["text"] = "Pakistan", ["fontSize"] = 24 }),
        });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified, r.Message);                                // both captions legible on the saved file
    }

    [Fact]
    public async Task A_layer_naming_a_missing_panel_is_refused_before_anything_is_written()
    {
        var args = Flags("bad");
        ((JsonObject)args["layers"]![0]!)["panel"] = 3;
        var r = await _c.Call("create_image_composition", args);
        Assert.Equal("invalid_layout", r.ErrorCode);
        Assert.False(File.Exists(Path.Combine(_c.Desk, "bad.png")));
    }

    [Fact]
    public async Task The_model_gets_a_small_look_at_its_picture_with_review_instructions()
    {
        var r = await _c.Call("create_image_composition", Flags("look"));
        Assert.Equal(2, (int)r.ObservedState!["revisionsLeft"]!);
        Assert.Contains("revise true", (string)r.ObservedState["review"]!);
        var png = CapturedImages.Take((string)r.ObservedState["imageRef"]!);
        Assert.NotNull(png);
        var small = IndependentImages.ReadPng(png!);
        Assert.Equal((640, 320), (small.W, small.H));                      // one small image, not the full picture
    }

    [Fact]
    public async Task Revise_replaces_only_the_apps_own_unchanged_picture_at_most_twice()
    {
        var path = Path.Combine(_c.Desk, "fix.png");
        Assert.Equal(ToolOutcome.Success, (await _c.Call("create_image_composition", Flags("fix"))).Outcome);
        var first = File.ReadAllBytes(path);
        var r1 = await _c.Call("create_image_composition", Flags("fix", revise: true, pakGreen: "#115740"));
        Assert.Equal(ToolOutcome.Success, r1.Outcome);
        Assert.False(File.Exists(Path.Combine(_c.Desk, "fix (2).png")));  // replaced in place, no junk copies
        Assert.False(first.SequenceEqual(File.ReadAllBytes(path)));
        Assert.Equal(1, (int)r1.ObservedState!["revisionsLeft"]!);
        var r2 = await _c.Call("create_image_composition", Flags("fix", revise: true));
        Assert.Equal(ToolOutcome.Success, r2.Outcome);
        Assert.Null(r2.ObservedState!["imageRef"]);                         // no more fixes, so no more pictures to the model
        Assert.Equal("path_not_allowed", (await _c.Call("create_image_composition", Flags("fix", revise: true))).ErrorCode);
    }

    [Fact]
    public async Task Revise_never_replaces_a_users_file_or_a_picture_the_user_changed()
    {
        _c.PutBytes("mine.png", IndependentImages.SolidPng(10, 10, 1, 2, 3));
        Assert.Equal("path_not_allowed", (await _c.Call("create_image_composition", Flags("mine", revise: true))).ErrorCode);
        Assert.True(IndependentImages.SolidPng(10, 10, 1, 2, 3).SequenceEqual(File.ReadAllBytes(Path.Combine(_c.Desk, "mine.png"))));

        Assert.Equal(ToolOutcome.Success, (await _c.Call("create_image_composition", Flags("edited"))).Outcome);
        var p = Path.Combine(_c.Desk, "edited.png");
        File.WriteAllBytes(p, IndependentImages.SolidPng(5, 5, 9, 9, 9));   // the user edited it in Paint
        Assert.Equal("path_not_allowed", (await _c.Call("create_image_composition", Flags("edited", revise: true))).ErrorCode);
        Assert.True(IndependentImages.SolidPng(5, 5, 9, 9, 9).SequenceEqual(File.ReadAllBytes(p)));
    }

    [Fact]
    public async Task A_map_can_highlight_several_countries()
    {
        var r = await _c.Call("create_map", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "two", ["countries"] = new JsonArray("Pakistan", "Austria"), ["attribution"] = "Natural Earth",
        });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        var note = (string)r.ObservedState!["note"]!;
        Assert.Contains("Pakistan", note);
        Assert.Contains("Austria", note);
        Assert.NotNull(r.ObservedState["imageRef"]);
    }

    [Fact]
    public void Drawing_rules_and_the_no_refusal_line_reach_the_model()
    {
        var scope = _c.Scope;
        foreach (var d in new[] { new CreateImageCompositionTool(scope).Definition, new CreateDiagramTool(scope).Definition })
        {
            Assert.Contains("DRAWING RULES", d.Description);
            Assert.Contains("3:2", d.Description);
        }
        Assert.Contains("web_download", new CreateImageCompositionTool(scope).Definition.Description);
        var live = LiveCompanion.BuildInstruction(new LiveOptions());
        Assert.Contains("Never tell the user you can't do something before checking your tools", live);
        Assert.Contains("revise true", live);
    }
}
