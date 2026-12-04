using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §9 item 1 (handoff 2026-12-04): ui_drag_path draws strokes on a captured window, asks like ui_click (scopable with
/// "allow more in this app"), and is reported as drawn only when a fresh capture shows the pixels along the path changed.
/// End to end on a synthetic Paint: capture, draw a house in strokes, click Save, confirm the PNG with files_check_saved.
/// </summary>
public sealed class DragPathTests : IDisposable
{
    /// <summary>A synthetic Paint: a white canvas, a pencil that may or may not be selected, a Save button at the top left
    /// that writes the canvas as PNG. Captures are real PNGs of the canvas; strokes really change its pixels.</summary>
    private sealed class FakePaint : IUiAutomation
    {
        public UiWindow Window = new("w10-110", 0x10, 110, DateTime.UtcNow, "Untitled - Paint", "mspaint", true, 0, 0, 320, 240);
        public RgbaImage Canvas = Blank(320, 240);
        public bool Pencil = true;
        public string? SaveTo;
        public readonly List<string> Inputs = [];
        private readonly Dictionary<string, UiWindow> _capturedAt = new(StringComparer.Ordinal);

        public static RgbaImage Blank(int w, int h) { var img = new RgbaImage(w, h); Array.Fill(img.Pixels, (byte)255); return img; }

        public Task<IReadOnlyList<UiWindow>> ListWindowsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UiWindow>>([Window]);
        public Task<UiWindow?> GetWindowAsync(string id, CancellationToken ct) => Task.FromResult<UiWindow?>(id == Window.Id ? Window : null);
        public Task<UiActionResult> FocusAsync(string id, CancellationToken ct) => Task.FromResult(new UiActionResult(true, Verified: true));
        public Task<UiSnapshot?> ObserveAsync(string id, string? f, int max, CancellationToken ct) => Task.FromResult<UiSnapshot?>(null);
        public Task<UiActionResult> InvokeAsync(string w, string e, string a, CancellationToken ct) => Task.FromResult(new UiActionResult(false, "unsupported"));
        public Task<UiActionResult> SetValueAsync(string w, string e, string t, CancellationToken ct) => Task.FromResult(new UiActionResult(false, "unsupported"));
        public Task<UiActionResult> TypeTextAsync(string w, string e, string t, CancellationToken ct) => Task.FromResult(new UiActionResult(false, "unsupported"));

        public Task<UiCapture?> CaptureAsync(string id, CancellationToken ct)
        {
            var cap = new UiCapture("cap-" + Guid.NewGuid().ToString("N")[..12], id, Png.Encode(Canvas), Canvas.Width, Canvas.Height, DateTimeOffset.UtcNow);
            _capturedAt[cap.CaptureId] = Window;
            return Task.FromResult<UiCapture?>(cap);
        }

        public Task<UiActionResult> ClickAsync(string w, UiCapture c, int x, int y, CancellationToken ct)
        {
            Inputs.Add($"click {x},{y}");
            if (x < 30 && y < 20 && SaveTo is not null) File.WriteAllBytes(SaveTo, Png.Encode(Canvas));
            return Task.FromResult(new UiActionResult(true));
        }

        public Task<UiActionResult> DragPathAsync(string w, UiCapture c, IReadOnlyList<UiPoint> pts, CancellationToken ct)
        {
            if (_capturedAt.GetValueOrDefault(c.CaptureId) is not { } at || at.X != Window.X || at.Y != Window.Y || at.Width != Window.Width || at.Height != Window.Height)
                return Task.FromResult(new UiActionResult(false, "window_moved", "The window moved since the screenshot."));
            Inputs.Add("stroke " + string.Join(" ", pts.Select(p => $"{p.X},{p.Y}")));
            if (Pencil) foreach (var p in PathChange.Samples(pts, 0.5)) Ink(p.X, p.Y);
            return Task.FromResult(new UiActionResult(true, Message: "Drew the stroke."));
        }

        private void Ink(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Canvas.Width || y >= Canvas.Height) return;
            var i = (y * Canvas.Width + x) * 4;
            Canvas.Pixels[i] = Canvas.Pixels[i + 1] = Canvas.Pixels[i + 2] = 0;
        }
    }

    private readonly Harness _h = new();
    private readonly FakePaint _paint = new();
    private bool _careful;

    public DragPathTests()
    {
        var session = new UiSession(_paint, new VoxStride.Core.Policy.UserPermissions(), _h.Time);
        _h.Registry.Add(new CaptureWindowTool(session)).Add(new ClickUiTool(session)).Add(new DragPathUiTool(session))
            .Add(new SavedFileCheckTool(new FileScope(new FixedFolders(_h.Desktop.Path))));
        _broker = new ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, new NoStandingRules(), _h.Events, _h.Time)
        { AppGrants = new AppStepGrants(_h.Time), RequireConfirmation = (_, _, _) => _careful };
    }

    private readonly ToolBroker _broker;
    private int _n;
    private Task<ToolResult> Call(RunAuthorization run, string tool, JsonObject args) =>
        _broker.DispatchAsync(new ToolRequest(Guid.Empty, "d" + ++_n, Guid.NewGuid().ToString(), 1, tool, args), run, CancellationToken.None);

    public void Dispose() => _h.Dispose();

    private void ApproveForApp() => _h.Approvals.Override = r => new Approval(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, _h.Time.GetUtcNow().AddMinutes(2), "ui-click" + AppStepGrants.EvidenceSuffix);

    private static JsonObject Stroke(string cap, string target, params (int X, int Y)[] pts) => new()
    {
        ["captureId"] = cap, ["target"] = target,
        ["points"] = new JsonArray(pts.Select(p => (JsonNode)new JsonObject { ["x"] = p.X, ["y"] = p.Y }).ToArray()),
    };

    private async Task<string> Capture(RunAuthorization run)
    {
        var r = await Call(run, "ui_capture_window", new JsonObject { ["windowId"] = _paint.Window.Id, ["reason"] = "to draw" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        return r.ObservedState!["captureId"]!.GetValue<string>();
    }

    [Fact]
    public async Task AStrokeIsDrawnAndConfirmedByLookingAgain()
    {
        var run = _h.Mint();
        var cap = await Capture(run);
        var r = await Call(run, DragPathUiTool.Name, Stroke(cap, "a line", (40, 100), (200, 100)));
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.True(r.ObservedState!["changedPercent"]!.GetValue<double>() >= 90);
        var next = r.ObservedState["nextCaptureId"]!.GetValue<string>();
        Assert.NotEqual(cap, next);
        Assert.Contains(_h.Approvals.Requests, a => a.Operation == "ui.drag_path" && a.Scope == "app:mspaint" && a.Title.Contains("a line"));
        // the next stroke uses the fresh capture: no new screenshot question
        var shots = _h.Approvals.Requests.Count(a => a.Operation == "ui.capture_window");
        Assert.Equal(ToolOutcome.Success, (await Call(run, DragPathUiTool.Name, Stroke(next, "another line", (40, 150), (200, 150)))).Outcome);
        Assert.Equal(shots, _h.Approvals.Requests.Count(a => a.Operation == "ui.capture_window"));
    }

    [Fact]
    public async Task NothingChangedOnTheCanvasIsNotReportedAsDrawn()
    {
        _paint.Pencil = false;                                            // e.g. the selection tool is active
        var run = _h.Mint();
        var r = await Call(run, DragPathUiTool.Name, Stroke(await Capture(run), "a line", (40, 100), (200, 100)));
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.False(r.Verified);
        Assert.Contains("looks the same", r.Message);
        Assert.Single(_paint.Inputs);                                     // it did move, and says so honestly
    }

    [Theory]
    [InlineData(-1)]   // one point only
    [InlineData(400)]  // outside the 320x240 capture
    [InlineData(41)]   // too short to draw anything
    public async Task BadStrokesAreRefusedBeforeAnyInput(int x2)
    {
        var run = _h.Mint();
        var cap = await Capture(run);
        var args = x2 < 0 ? Stroke(cap, "a dot", (40, 100)) : Stroke(cap, "a line", (40, 100), (x2, 100));
        var r = await Call(run, DragPathUiTool.Name, args);
        Assert.Equal(ToolOutcome.Failure, r.Outcome);
        Assert.Empty(_paint.Inputs);
        Assert.DoesNotContain(_h.Approvals.Requests, a => a.Operation == "ui.drag_path");
    }

    [Fact]
    public async Task AnUnknownOrOldCaptureIsRefused()
    {
        var run = _h.Mint();
        Assert.Equal("capture_stale", (await Call(run, DragPathUiTool.Name, Stroke("cap-0123456789ab", "a line", (40, 100), (200, 100)))).ErrorCode);
        var cap = await Capture(run);
        _h.Time.Advance(UiSession.CaptureLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal("capture_stale", (await Call(run, DragPathUiTool.Name, Stroke(cap, "a line", (40, 100), (200, 100)))).ErrorCode);
        Assert.Empty(_paint.Inputs);
    }

    [Fact]
    public async Task AWindowThatMovedAfterTheCaptureIsNotDrawnOn()
    {
        var run = _h.Mint();
        var cap = await Capture(run);
        _paint.Window = _paint.Window with { X = 50 };
        var r = await Call(run, DragPathUiTool.Name, Stroke(cap, "a line", (40, 100), (200, 100)));
        Assert.Equal("window_moved", r.ErrorCode);
        Assert.Empty(_paint.Inputs);
    }

    [Fact]
    public async Task InCarefulModeEveryStrokeAsksEvenAfterAllowMore()
    {
        ApproveForApp();
        _careful = true;
        var run = _h.Mint();
        var cap = await Capture(run);
        for (var i = 0; i < 3; i++)
        {
            var r = await Call(run, DragPathUiTool.Name, Stroke(cap, "a line", (40, 60 + i * 20), (200, 60 + i * 20)));
            cap = r.ObservedState!["nextCaptureId"]!.GetValue<string>();
        }
        Assert.Equal(3, _h.Approvals.Requests.Count(a => a.Operation == "ui.drag_path"));
    }

    /// <summary>The broker wired as AppHost wires conversation runs: careful mode after any untrusted read.</summary>
    private ToolBroker ProductBroker(ConversationCarefulMode careful)
    {
        var b = new ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, new NoStandingRules(), _h.Events, _h.Time)
        { AppGrants = new AppStepGrants(_h.Time), RequireConfirmation = careful.RequiresConfirmation };
        b.Completed += careful.OnStepCompleted;
        return b;
    }

    /// <summary>Finding (2026-12-04, owner decision needed): with the product's careful mode, the screenshot a drawing needs
    /// is an untrusted read, so the run is careful and "allow more in this app" never applies: every stroke asks.</summary>
    [Fact]
    public async Task WithProductCarefulModeTheCaptureMakesEveryStrokeAsk()
    {
        ApproveForApp();
        var careful = new ConversationCarefulMode(_h.Authority, _h.Time);
        var broker = ProductBroker(careful);
        var run = _h.Mint();
        Task<ToolResult> Do(string tool, JsonObject a) => broker.DispatchAsync(new ToolRequest(Guid.Empty, "p" + ++_n, Guid.NewGuid().ToString(), 1, tool, a), run, CancellationToken.None);
        var cap = (await Do("ui_capture_window", new JsonObject { ["windowId"] = _paint.Window.Id, ["reason"] = "to draw" })).ObservedState!["captureId"]!.GetValue<string>();
        Assert.True(careful.IsCareful(run.RunId));
        for (var i = 0; i < 3; i++)
        {
            var r = await Do(DragPathUiTool.Name, Stroke(cap, "a line", (40, 60 + i * 20), (200, 60 + i * 20)));
            Assert.True(r.Verified, r.Message);
            cap = r.ObservedState!["nextCaptureId"]!.GetValue<string>();
        }
        Assert.Equal(3, _h.Approvals.Requests.Count(a => a.Operation == "ui.drag_path"));
    }

    /// <summary>The grant itself, in a run that has not read untrusted content (e.g. coordinates the user dictated).</summary>
    [Fact]
    public async Task DrawAHouseAndSaveItAsPngEndToEnd()
    {
        ApproveForApp();                                                  // the user ticks "allow more in this app" once
        var run = _h.Mint();
        var cap = await Capture(run);
        (string, (int, int)[])[] house =
        [
            ("the walls", [(100, 120), (220, 120), (220, 220), (100, 220), (100, 120)]),
            ("the roof", [(90, 125), (160, 60), (230, 125)]),
            ("the door", [(145, 220), (145, 175), (175, 175), (175, 220)]),
            ("a window", [(110, 140), (135, 140), (135, 160), (110, 160), (110, 140)]),
        ];
        foreach (var (what, pts) in house)
        {
            var r = await Call(run, DragPathUiTool.Name, Stroke(cap, what, pts));
            Assert.True(r.Outcome == ToolOutcome.Success && r.Verified, $"{what}: {r.Outcome} {r.Message}");
            cap = r.ObservedState!["nextCaptureId"]!.GetValue<string>();
        }
        Assert.Single(_h.Approvals.Requests, a => a.Operation == "ui.drag_path"); // one question for the whole house

        _paint.SaveTo = Path.Combine(_h.Desktop.Path, "house.png");
        var save = await Call(run, "ui_click", new JsonObject { ["captureId"] = cap, ["x"] = 10, ["y"] = 8, ["target"] = "the Save button" });
        Assert.NotEqual(ToolOutcome.Failure, save.Outcome);
        var check = await Call(run, SavedFileCheckTool.Name, new JsonObject { ["path"] = "Desktop/house.png", ["format"] = "png", ["savedWithinMinutes"] = 1440 });
        Assert.True(check.Outcome == ToolOutcome.Success && check.Verified, check.Message);
        Assert.False(check.ObservedState!["blank"]!.GetValue<bool>());
        Assert.Equal(4, _paint.Inputs.Count(i => i.StartsWith("stroke ", StringComparison.Ordinal)));
    }

    [Fact]
    public void StrokesAreScopableLikeClicksAndDrags()
    {
        var r = new ApprovalRequest(Guid.NewGuid(), DragPathUiTool.Name, "ui.drag_path", "d", "Draw?", [], RiskTier.Moderate, AppStepGrants.ScopeFor("mspaint"));
        Assert.True(AppStepGrants.Offers(r));
        Assert.Contains("strokes", AppStepGrants.OfferText(r));
        Assert.False(AppStepGrants.Offers(r with { AfterUntrusted = true }));
    }

    [Fact]
    public void PathChangeSamplesTheWholePolyline()
    {
        var s = PathChange.Samples([new UiPoint(0, 0), new UiPoint(9, 0), new UiPoint(9, 9)]).ToList();
        Assert.Equal(new UiPoint(0, 0), s[0]);
        Assert.Equal(new UiPoint(9, 9), s[^1]);
        Assert.Contains(new UiPoint(9, 0), s);
        Assert.Equal(18, PathChange.Length([new UiPoint(0, 0), new UiPoint(9, 0), new UiPoint(9, 9)]), 3);
    }
}

/// <summary>Windows CI finding: a standard dialog's text box (Save As "File name:") is cleared and typed into, because the
/// dialog ignores text set directly; other windows keep the direct set.</summary>
public sealed class DialogTextBoxTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly FakeUi _ui = new();

    public DialogTextBoxTests()
    {
        _ui.Windows.Add(FakeUi.Win("mspaint", "Untitled - Paint", 0x10));
        _ui.Windows.Add(FakeUi.Win("mspaint", "Save As", 0x20) with { ClassName = "#32770" });
        _ui.Elements.Add(new UiElement("e1", "edit", "File name:", "1001", "Untitled.png", true, false, ["setvalue", "focus"], 0, 0, 10, 10, 1));
        var session = new UiSession(_ui, null, _h.Time);
        _h.Registry.Add(new ObserveUiTool(session)).Add(new SetValueUiTool(session));
    }

    public void Dispose() => _h.Dispose();

    private async Task<ToolResult> SetIn(UiWindow w)
    {
        var run = _h.Mint();
        await _h.Call(run, "ui_observe", new JsonObject { ["windowId"] = w.Id });
        return await _h.Call(run, "ui_set_value", new JsonObject { ["windowId"] = w.Id, ["elementId"] = "e1", ["text"] = @"C:\Users\me\Pictures\house.png" });
    }

    [Fact]
    public async Task ADialogTextBoxIsClearedAndTypedInto()
    {
        var r = await SetIn(_ui.Windows[1]);
        var edits = _ui.Calls.Where(c => c.StartsWith("set", StringComparison.Ordinal) || c.StartsWith("type", StringComparison.Ordinal)).ToList();
        Assert.True(edits.SequenceEqual(["set e1", "type e1"]), string.Join(", ", edits));
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.ObservedState!["typed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnOrdinaryWindowKeepsTheDirectSet()
    {
        await SetIn(_ui.Windows[0]);
        Assert.DoesNotContain(_ui.Calls, c => c.StartsWith("type", StringComparison.Ordinal));
    }
}
