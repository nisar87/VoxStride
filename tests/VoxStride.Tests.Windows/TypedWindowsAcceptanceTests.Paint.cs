using System.Diagnostics;
using System.Text.Json.Nodes;
using VoxStride.Core.Tools;
using VoxStride.Tests.Intelligence.U11A;
using Xunit;

namespace VoxStride.Tests.Windows;

/// <summary>
/// §9 item 1 on a real Windows desktop: "draw a house in Paint and save it as PNG" by typed command. The (scripted) plan
/// captures Paint once, draws the house in strokes with ui_drag_path (each confirmed by a fresh capture), saves through
/// Paint's own Save As dialog, and confirms the file with files_check_saved. Independently, the test decodes the saved
/// PNG and counts drawn pixels. Paint and the file are created and removed by the test only.
/// </summary>
public sealed partial class TypedWindowsAcceptanceTests
{
    /// <summary>A pure white area of at least w×h image pixels (Paint's canvas) in a capture, or null.</summary>
    private static (int X, int Y)? WhiteBox(byte[] png, int w, int h)
    {
        var img = VoxStride.Core.Creative.Png.Decode(png);
        bool White(int x, int y) { var (r, g, b, _) = img.Get(x, y); return r == 255 && g == 255 && b == 255; }
        for (var y = 0; y + h < img.Height; y += 8)
            for (var x = 0; x + w < img.Width; x += 8)
            {
                var ok = true;
                for (var yy = y; yy <= y + h && ok; yy += 5)
                    for (var xx = x; xx <= x + w && ok; xx += 5) ok = White(xx, yy);
                if (ok) return (x, y);
            }
        return null;
    }

    [Fact]
    public async Task Paint_typed_command_draws_a_house_and_saves_it_as_png()
    {
        var sw = Stopwatch.StartNew();
        await using var rig = new Rig(_ui);
        var name = "house-" + Guid.NewGuid().ToString("N")[..6];
        var target = Path.Combine(rig.Root, name + ".png");
        var cmd = $"Draw a house in 'Paint' and save it as PNG to '{target}'.";

        var p = Process.Start(new ProcessStartInfo("mspaint.exe") { UseShellExecute = true });
        if (p is not null) _started.Add(p);
        UiWindow? paint = null;
        for (var i = 0; i < 60 && paint is null; i++)
        {
            await Task.Delay(250);
            paint = (await _ui.ListWindowsAsync(CancellationToken.None)).FirstOrDefault(w => w.ProcessName.Equals("mspaint", StringComparison.OrdinalIgnoreCase) && w.Title.Contains("Paint", StringComparison.OrdinalIgnoreCase));
        }
        if (paint is null)
        {
            Record("Paint.house.variant.01", cmd, rig, sw, null, [("paint-started", false, "no Paint window within 15 s")], blocked: "Paint is not available on this machine");
            return;
        }
        UiWindow paintWin = paint;
        await _ui.FocusAsync(paintWin.Id, CancellationToken.None);
        await Task.Delay(800);                                            // first paint of the canvas
        var probe = await _ui.CaptureAsync(paintWin.Id, CancellationToken.None);
        var box = probe is null ? null : WhiteBox(probe.Png, 130, 120);
        if (box is not { } b)
        {
            Record("Paint.house.variant.01", cmd, rig, sw, null, [("canvas-found", false, $"capture {(probe is null ? "failed" : $"{probe.Width}x{probe.Height}")}; no white canvas area of 130x120")], blocked: "Paint's canvas is too small or hidden on this desktop");
            return;
        }
        int X(int dx) => b.X + dx; int Y(int dy) => b.Y + dy;
        JsonArray Pts(params (int X, int Y)[] pts) => new(pts.Select(q => (JsonNode)new JsonObject { ["x"] = q.X, ["y"] = q.Y }).ToArray());
        (string What, JsonArray Points)[] strokes =
        [
            ("the walls", Pts((X(15), Y(50)), (X(115), Y(50)), (X(115), Y(115)), (X(15), Y(115)), (X(15), Y(50)))),
            ("the roof", Pts((X(5), Y(55)), (X(65), Y(8)), (X(125), Y(55)))),
            ("the door", Pts((X(55), Y(115)), (X(55), Y(80)), (X(75), Y(80)), (X(75), Y(115)))),
        ];
        string Cap(PlanTurn t) => S(t.State("ui_drag_path")?["nextCaptureId"]) is { Length: > 0 } next ? next : S(t.State("ui_capture_window")?["captureId"]);
        string? SaveDialog(PlanTurn t) => (t.State("apps_list_windows")?["windows"] as JsonArray ?? []).Select(w => w!.AsObject())
            .FirstOrDefault(w => S(w["title"]).Contains("Save As", StringComparison.OrdinalIgnoreCase)) is { } d ? S(d["windowId"]) : null;
        const int Draw = 2, Keys = Draw + 3, FindDialog = Keys + 1, Observe = FindDialog + 1, Name = Observe + 1, Save = Name + 1, Check = Save + 1;
        rig.Model.BeforeRound = async (t, ct) =>
        {
            if (t.Round == FindDialog)
                for (var i = 0; i < 40 && !(await _ui.ListWindowsAsync(ct)).Any(w => w.Title.Contains("Save As", StringComparison.OrdinalIgnoreCase)); i++) await Task.Delay(250, ct);
            if (t.Round == Check)
                for (var i = 0; i < 40 && !File.Exists(target); i++) await Task.Delay(250, ct);
        };
        rig.Model.On(_ => true, t =>
        {
            var w = WindowOf(t, paintWin.Title) ?? paintWin.Id;
            return t.Round switch
            {
                0 => new CallTools("apps_list_windows", J(("titleContains", "Paint"))),
                1 => new CallTools("ui_capture_window", J(("windowId", w), ("reason", "to see the canvas before drawing"))),
                >= Draw and < Keys => new CallTools("ui_drag_path", J(("captureId", Cap(t)), ("points", strokes[t.Round - Draw].Points.DeepClone()), ("target", strokes[t.Round - Draw].What))),
                Keys => new CallTools("ui_press_keys", J(("windowId", w), ("shortcut", "ctrl+s"))),
                FindDialog => new CallTools("apps_list_windows", J(("titleContains", "Save As"))),
                Observe when SaveDialog(t) is { } d => new CallTools("ui_observe", J(("windowId", d))),
                Name when SaveDialog(t) is { } d && ElementNamed(t, "File name:", "edit") is { } box => new CallTools("ui_set_value", J(("windowId", d), ("elementId", box), ("text", target))),
                // Press the dialog's Save button through ui_invoke: UI Automation's Invoke hung here (run 47379612302, "the app
                // stopped responding", nothing saved); standard-dialog buttons are now pressed with a posted BN_CLICKED and
                // verified by the dialog closing (production-intelligence.md pass 17)
                Save when SaveDialog(t) is { } d && ElementNamed(t, "Save", "button") is { } btn => new CallTools("ui_invoke", J(("windowId", d), ("elementId", btn), ("action", "invoke"))),
                Check => new CallTools("files_check_saved", J(("path", target), ("format", "png"))),
                _ => new Reply("Done."),
            };
        });
        var s = await rig.TypeAsync(cmd, 120);

        var drawn = rig.Model.AllSeen.Where(x => x.Tool == "ui_drag_path").ToList();
        var allDrawn = drawn.Count == strokes.Length && drawn.All(x => S(x.Result["outcome"]) == "success" && x.Result["verified"]?.GetValue<bool>() == true);
        var check = rig.Model.AllSeen.LastOrDefault(x => x.Tool == "files_check_saved")?.Result;
        var confirmed = check is not null && S(check["outcome"]) == "success" && check["verified"]?.GetValue<bool>() == true;
        int dark = -1, width = 0, height = 0;
        if (File.Exists(target))
        {
            try
            {
                var img = VoxStride.Core.Creative.Png.Decode(File.ReadAllBytes(target));
                (width, height) = (img.Width, img.Height);
                dark = 0;
                for (var y = 0; y < img.Height; y++) for (var x = 0; x < img.Width; x++) { var (pr, pg, pb, _) = img.Get(x, y); if (pr + pg + pb < 200) dark++; }
            }
            catch (Exception) { dark = -2; }                                  // not a PNG we can read: the predicate below fails with -2
        }
        var strokeCards = rig.Desk.Cards.Count(c => c.Operation == "ui.drag_path");
        // diagnostics when the save didn't land: what is on screen now, and the dialog's controls with their values
        var screen = new List<string>();
        if (!File.Exists(target))
        {
            foreach (var w in (await _ui.ListWindowsAsync(CancellationToken.None)).Where(w => w.ProcessName.Equals("mspaint", StringComparison.OrdinalIgnoreCase)))
            {
                screen.Add($"[{w.ClassName}] '{w.Title}'");
                if (w.ClassName != "#32770") continue;
                var snap = await _ui.ObserveAsync(VerifyScope, w.Id, null, 80, CancellationToken.None);
                screen.AddRange((snap?.Elements ?? []).Where(e => e.Role is "edit" or "button" or "combobox" or "text").Take(25).Select(e => $"  {e.Role} '{e.Name}' = '{e.Value}'"));
            }
            var pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            screen.Add("elsewhere: " + string.Join(", ", new[] { rig.Root, pics, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) }
                .Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, name + "*", SearchOption.TopDirectoryOnly))));
        }
        var r = Record("Paint.house.variant.01", cmd, rig, sw, s, [
            ("strokes-drawn-and-verified-by-recapture", allDrawn, string.Join(" | ", drawn.Select(x => $"{S(x.Result["outcome"])} {x.Result["state"]?["changedPercent"]}% {S(x.Result["message"])}"))),
            ("every-stroke-approved", strokeCards == strokes.Length, $"ui.drag_path cards: {strokeCards} (a plain yes covers one stroke)"),
            ("saved-png-confirmed-by-product", confirmed, check?.ToJsonString() ?? "files_check_saved not called"),
            ("saved-png-has-the-drawing", dark >= 250, $"independent decode: {width}x{height}, {dark} dark pixels; screen after: {string.Join(" | ", screen)}"),
            ("run-reported-success", s.Success, s.SpokenSummary)]);
        Assert.Equal("pass", S(r["verdict"]));
    }
}
