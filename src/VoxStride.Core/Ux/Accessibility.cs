using VoxStride.Core.Tools;

namespace VoxStride.Core.Ux;

/// <summary>One element as an accessibility check sees it (from WPF automation peers in-process, or UI Automation).</summary>
public sealed record A11yElement(string Path, string Role, string Name, bool Interactive, bool KeyboardFocusable, bool Enabled, bool Visible);

public sealed record A11yFinding(string Path, string Role, string Rule, string Detail)
{
    public override string ToString() => $"{Rule}: {Role} at {Path} ({Detail})";
}

/// <summary>
/// Accessibility rules for VoxStride's own windows (U10): every visible, enabled interactive element has a real name
/// (not empty, not a .NET type name), can take keyboard focus and is reachable with Tab. The same rules run over WPF
/// automation peers in the app's <c>--ui-check</c> mode and over the UI Automation tree in the Windows CI tests.
/// </summary>
public static class AccessibilityAudit
{
    /// <summary>UIA actions that make an element interactive.</summary>
    private static readonly HashSet<string> Acting = new(StringComparer.Ordinal) { "invoke", "toggle", "select", "setvalue", "expand" };

    public static IReadOnlyList<A11yFinding> Check(IEnumerable<A11yElement> elements, IReadOnlySet<string>? reachedByTab = null)
    {
        var findings = new List<A11yFinding>();
        foreach (var e in elements)
        {
            if (!e.Interactive || !e.Visible || !e.Enabled) continue;
            if (string.IsNullOrWhiteSpace(e.Name)) findings.Add(new(e.Path, e.Role, "name-missing", "an interactive element needs an accessible name"));
            else if (LooksLikeTypeName(e.Name)) findings.Add(new(e.Path, e.Role, "name-is-type", e.Name));
            if (!e.KeyboardFocusable) findings.Add(new(e.Path, e.Role, "not-keyboard-focusable", "it can't take keyboard focus"));
            else if (reachedByTab is not null && !reachedByTab.Contains(e.Path)) findings.Add(new(e.Path, e.Role, "not-tab-reachable", "Tab never reaches it"));
        }
        return findings;
    }

    /// <summary>The same naming rule over a UI Automation snapshot (out of process).</summary>
    public static IReadOnlyList<A11yFinding> CheckUia(IEnumerable<UiElement> elements) =>
        Check(elements.Where(e => !IsCaptionButton(e)).Select(e => new A11yElement($"{e.Role}#{e.Id}@{e.X},{e.Y} '{e.Name}' id={e.AutomationId}", e.Role, e.Name,
            e.Actions.Any(Acting.Contains) && e.Role is not ("scrollbar" or "thumb" or "list" or "tree" or "pane" or "window"),
            e.Actions.Contains("focus"), e.Enabled, e.Width > 0 && e.Height > 0)));

    private static readonly HashSet<string> CaptionNames = new(StringComparer.OrdinalIgnoreCase) { "Minimize", "Minimise", "Maximize", "Maximise", "Restore", "Close" };

    /// <summary>The window's own title-bar buttons (system chrome): mouse targets by design; the keyboard uses Alt+Space
    /// and Alt+F4 for the same actions, so they are not expected to take focus.</summary>
    public static bool IsCaptionButton(UiElement e) =>
        e.Role == "button" && (CaptionNames.Contains(e.Name) || (e.AutomationId is { } id && (CaptionNames.Contains(id) || id.Contains("Minimize", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Maximize", StringComparison.OrdinalIgnoreCase) || id.Contains("Close", StringComparison.OrdinalIgnoreCase) || id.Contains("Restore", StringComparison.OrdinalIgnoreCase))));

    public static bool LooksLikeTypeName(string name) =>
        name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("VoxStride.", StringComparison.Ordinal) || name.StartsWith("MS.Internal", StringComparison.Ordinal)
        || (name.Contains(" { ", StringComparison.Ordinal) && name.Contains(" = ", StringComparison.Ordinal));   // a record's ToString()

    /// <summary>
    /// Does a window with this minimum size fit on a monitor of <paramref name="pixelsWide"/> x <paramref name="pixelsHigh"/>
    /// at a display scale (1.0 = 100 %), leaving room for the taskbar? WPF sizes are in device-independent units.
    /// </summary>
    public static (bool Fits, double WorkWidth, double WorkHeight) FitsAtScale(double minWidth, double minHeight, int pixelsWide, int pixelsHigh, double scale, int taskbarPixels = 48)
    {
        var w = pixelsWide / scale;
        var h = (pixelsHigh - taskbarPixels) / scale;
        return (minWidth <= w && minHeight <= h, w, h);
    }
}

/// <summary>A rectangle in one coordinate space (the caller keeps units consistent).</summary>
public readonly record struct ScreenRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double OverlapArea(ScreenRect o) => Math.Max(0, Math.Min(Right, o.Right) - Math.Max(X, o.X)) * Math.Max(0, Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y));
}

/// <summary>
/// Multi-monitor placement for the companion (U10). A saved position is kept only if enough of the window is on a monitor
/// that exists now (monitors are unplugged, rearranged or change scale); then it is pulled fully inside that monitor's work
/// area. Otherwise the window goes to the bottom-right of the primary work area.
/// </summary>
public static class WindowPlacement
{
    public static (double Left, double Top) Place(double? savedLeft, double? savedTop, double width, double height, IReadOnlyList<ScreenRect> workAreas, ScreenRect primary)
    {
        if (savedLeft is { } l && savedTop is { } t && double.IsFinite(l) && double.IsFinite(t) && workAreas.Count > 0)
        {
            var win = new ScreenRect(l, t, width, height);
            var best = workAreas.MaxBy(a => a.OverlapArea(win));
            var needed = Math.Min(width, 80) * Math.Min(height, 80);
            if (best.OverlapArea(win) >= needed) return Clamp(win, best);
        }
        return BottomRight(width, height, primary);
    }

    /// <summary>The next monitor (in left-to-right, top-to-bottom order) after the one holding most of the window.</summary>
    public static (double Left, double Top)? NextMonitor(ScreenRect window, IReadOnlyList<ScreenRect> workAreas)
    {
        if (workAreas.Count < 2) return null;
        var ordered = workAreas.OrderBy(a => a.X).ThenBy(a => a.Y).ToList();
        var current = ordered.IndexOf(ordered.MaxBy(a => a.OverlapArea(window)));
        return BottomRight(window.Width, window.Height, ordered[(current + 1) % ordered.Count]);
    }

    /// <summary>
    /// Size and place a large window (the Control Center) so it is never bigger than the monitor it opens on: the preferred
    /// size if it fits with a small margin, otherwise as much as fits, centred; maximised when even its minimum size doesn't fit.
    /// </summary>
    public static (double Left, double Top, double Width, double Height, bool Maximize) Fit(ScreenRect work, double width, double height, double minWidth, double minHeight, double margin = 16)
    {
        var availW = work.Width - 2 * margin; var availH = work.Height - 2 * margin;
        if (availW < minWidth || availH < minHeight) return (work.X, work.Y, work.Width, work.Height, true);
        var w = Math.Min(width, availW); var h = Math.Min(height, availH);
        return (work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h, false);
    }

    /// <summary>True when the window lies completely inside the work area (a little tolerance for rounding).</summary>
    public static bool Inside(ScreenRect win, ScreenRect area) =>
        win.X >= area.X - 2 && win.Y >= area.Y - 2 && win.Right <= area.Right + 2 && win.Bottom <= area.Bottom + 2;

    public static (double Left, double Top) Clamp(ScreenRect win, ScreenRect area)
    {
        var left = Math.Min(Math.Max(win.X, area.X), Math.Max(area.X, area.Right - win.Width));
        var top = Math.Min(Math.Max(win.Y, area.Y), Math.Max(area.Y, area.Bottom - win.Height));
        return (left, top);
    }

    private static (double, double) BottomRight(double w, double h, ScreenRect a) => (Math.Max(a.X, a.Right - w - 12), Math.Max(a.Y, a.Bottom - h));
}
