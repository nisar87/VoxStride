using System.Globalization;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// ui_drag_path (Production Intelligence §9, 2026-12-04): one stroke along points in a recent window capture, e.g. drawing
/// a line, a roof or a circle on a canvas in Paint. It asks like <c>ui_click</c> (operation <c>ui.drag_path</c>, scoped to
/// the app so the user's explicit "allow more in this app" covers the following strokes of the same request), and is
/// never reported as done on the mouse movement alone: the window is captured again (locally, never sent to the AI or
/// saved) and the pixels along the path must have changed. That fresh capture is returned as <c>nextCaptureId</c> so the
/// next stroke needs no new screenshot question.
/// </summary>
public sealed class DragPathUiTool(UiSession session) : UiToolBase(session)
{
    public const string Name = "ui_drag_path";
    public const int MaxPoints = 64;
    /// <summary>Share of the sampled path that must look different afterwards for the stroke to count as drawn.</summary>
    public const double ChangedShareNeeded = 0.6;

    public override ToolDefinition Definition { get; } = new(
        Name,
        "Draw one stroke: hold the left mouse button and move through points of a recent ui_capture_window screenshot (image pixels), joined by straight lines, " +
        "e.g. a line, a roof or a circle on a canvas in Paint (choose the tool first with ui_invoke/ui_click). 2-64 points per stroke; close a shape by repeating the first point. " +
        "The window must be unchanged and in front; the user approves each stroke. Checked by looking at the window again: returns nextCaptureId for the next stroke.",
        Schema.Object(
            ("captureId", Schema.Str("captureId from ui_capture_window or a previous ui_drag_path", "^cap-[0-9a-f]{12}$", 16), true),
            ("points", Schema.Array("Points in image pixels, in drawing order", Schema.Object(("x", Schema.Int("x", 0, 10000), true), ("y", Schema.Int("y", 0, 10000), true)), MaxPoints), true),
            ("target", Schema.Str("What you're drawing, e.g. 'the roof of the house' (shown to the user)", null, 120), true)),
        RiskTier.Moderate, true);

    public static List<UiPoint>? Points(JsonObject args)
    {
        if (args["points"] is not JsonArray a) return null;
        var list = new List<UiPoint>(a.Count);
        foreach (var n in a)
        {
            if (n is not JsonObject o || o["x"] is not JsonValue xv || o["y"] is not JsonValue yv || !xv.TryGetValue<int>(out var x) || !yv.TryGetValue<int>(out var y)) return null;
            list.Add(new UiPoint(x, y));
        }
        return list;
    }

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var cap = Session.FreshCapture(Scope(ctx), Str(args, "captureId"));
        if (cap is null) return ToolValidation.Invalid("capture_stale", "That screenshot is too old or unknown. Capture the window again.");
        var (w, err) = await Session.ResolveAsync(cap.WindowId, ct);
        if (err is not null) return err;
        var pts = Points(args);
        if (pts is null || pts.Count < 2 || pts.Count > MaxPoints) return ToolValidation.Invalid("bad_points", $"A stroke needs 2 to {MaxPoints} points.");
        if (pts.Any(p => p.X < 0 || p.Y < 0 || p.X >= cap.Width || p.Y >= cap.Height)) return ToolValidation.Invalid("outside_capture", "Part of that stroke is outside the screenshot.");
        if (PathChange.Length(pts) < 3) return ToolValidation.Invalid("too_short", "That stroke is too short to draw anything.");
        ctx.Items["capture"] = cap;
        ctx.Items["points"] = pts;
        var flat = string.Join(";", pts.Select(p => p.X.ToString(CultureInfo.InvariantCulture) + "," + p.Y.ToString(CultureInfo.InvariantCulture)));
        return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "ui.drag_path",
            InvokeUiTool.OrganizationPlannerDigest(cap.CaptureId, flat), $"Draw {Str(args, "target")} in {w!.ProcessName}?",
            [$"Window: {w.Title}", $"Stroke: {pts.Count} points from {pts[0].X}, {pts[0].Y} to {pts[^1].X}, {pts[^1].Y} in the screenshot",
             "VoxStride holds the mouse button down while it moves; moving the mouse or pressing a key yourself stops it."], RiskTier.Moderate,
            Scope: AppStepGrants.ScopeFor(w.ProcessName)));
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        ctx.EnsureCanWrite(ct);
        var cap = (UiCapture)ctx.Items["capture"];
        var pts = (List<UiPoint>)ctx.Items["points"];
        var r = await Session.Ui.DragPathAsync(cap.WindowId, cap, pts, ct);
        return Operator.Acted(r, "Drew the stroke.", new JsonObject { ["points"] = pts.Count });
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var before = (UiCapture)ctx.Items["capture"];
        var pts = (List<UiPoint>)ctx.Items["points"];
        // apps repaint asynchronously after input: look a few times before calling the stroke missing
        PathChange.Result? seen = null;
        UiCapture? after = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(150, ct);
            after = await Session.Ui.CaptureAsync(before.WindowId, ct);
            if (after is null) return new ToolVerification(false, ToolOutcome.Partial, "I drew the stroke, but I couldn't look at the window again to check it.");
            seen = PathChange.Measure(before, after, pts);
            if (seen.Comparable && seen.ChangedShare >= ChangedShareNeeded) break;
        }
        Session.Remember(Scope(ctx), after!);                       // local only: the AI never sees this capture
        if (result.ObservedState is { } state)
        {
            state["nextCaptureId"] = after!.CaptureId;
            state["changedPercent"] = Math.Round(seen!.ChangedShare * 100, 1);
        }
        if (!seen!.Comparable) return new ToolVerification(false, ToolOutcome.Partial, "I drew the stroke, but the window changed size, so I couldn't compare it with before.");
        return seen.ChangedShare >= ChangedShareNeeded
            ? new ToolVerification(true, ToolOutcome.Success, $"Drew it: the window changed along the stroke ({seen.ChangedShare:P0} of the path).")
            : new ToolVerification(false, ToolOutcome.Partial, $"I moved along the stroke, but the window looks the same there ({seen.ChangedShare:P0} of the path changed). The drawing tool may not be selected.");
    }
}

/// <summary>Compares two captures of the same window along a stroke's path: did the pixels there change?</summary>
public static class PathChange
{
    public sealed record Result(bool Comparable, double ChangedShare, int Samples);

    /// <summary>Total length of the polyline in pixels.</summary>
    public static double Length(IReadOnlyList<UiPoint> pts)
    {
        double len = 0;
        for (var i = 1; i < pts.Count; i++) len += Math.Sqrt(Math.Pow(pts[i].X - pts[i - 1].X, 2) + Math.Pow(pts[i].Y - pts[i - 1].Y, 2));
        return len;
    }

    /// <summary>Points every <paramref name="step"/> pixels along the polyline (both ends included).</summary>
    public static IEnumerable<UiPoint> Samples(IReadOnlyList<UiPoint> pts, double step = 3)
    {
        yield return pts[0];
        for (var i = 1; i < pts.Count; i++)
        {
            var (a, b) = (pts[i - 1], pts[i]);
            var d = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
            var n = Math.Max(1, (int)Math.Ceiling(d / step));
            for (var k = 1; k <= n; k++) yield return new UiPoint((int)Math.Round(a.X + (b.X - a.X) * (double)k / n), (int)Math.Round(a.Y + (b.Y - a.Y) * (double)k / n));
        }
    }

    public static Result Measure(UiCapture before, UiCapture after, IReadOnlyList<UiPoint> pts)
    {
        if (before.Width != after.Width || before.Height != after.Height) return new Result(false, 0, 0);
        RgbaImage a, b;
        try { a = Png.Decode(before.Png); b = Png.Decode(after.Png); }
        catch (CreativeRejectedException) { return new Result(false, 0, 0); }
        if (a.Width != b.Width || a.Height != b.Height) return new Result(false, 0, 0);
        int total = 0, changed = 0;
        foreach (var p in Samples(pts))
        {
            total++;
            // a thin line drawn a pixel off the requested point (rounding, scaling) still counts: look at the 3x3 around it
            var hit = false;
            for (var dy = -1; dy <= 1 && !hit; dy++)
                for (var dx = -1; dx <= 1 && !hit; dx++)
                {
                    int x = p.X + dx, y = p.Y + dy;
                    if (x < 0 || y < 0 || x >= a.Width || y >= a.Height) continue;
                    var (r1, g1, b1, _) = a.Get(x, y);
                    var (r2, g2, b2, _) = b.Get(x, y);
                    if (Math.Abs(r1 - r2) + Math.Abs(g1 - g2) + Math.Abs(b1 - b2) > 48) hit = true;
                }
            if (hit) changed++;
        }
        return new Result(true, total == 0 ? 0 : (double)changed / total, total);
    }
}
