namespace VoxStride.Core.Tools;

/// <summary>A rectangle in physical screen pixels of the virtual desktop (VoxStride is per-monitor DPI aware).</summary>
public readonly record struct UiRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public (int X, int Y) Center => (X + Width / 2, Y + Height / 2);
    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;
    public bool Contains(UiRect r) => r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    /// <summary>Every edge within <paramref name="tolerance"/> pixels of the other rectangle's.</summary>
    public bool Near(UiRect o, int tolerance) =>
        Math.Abs(X - o.X) <= tolerance && Math.Abs(Y - o.Y) <= tolerance && Math.Abs(Right - o.Right) <= tolerance && Math.Abs(Bottom - o.Bottom) <= tolerance;
    public override string ToString() => $"{X},{Y} {Width}x{Height}";
}

/// <summary>A fresh read of one element (UI Automation), used for independent verification of an action.</summary>
public sealed record UiElementState(string Name, string? Value, bool Enabled, bool Offscreen, UiRect Bounds, string? Toggle = null, string? Expand = null, bool? Selected = null,
    double? ScrollHorizontalPercent = null, double? ScrollVerticalPercent = null, bool HasFocus = false);

public enum ScrollDirection { Up, Down, Left, Right, IntoView }

/// <summary>How far to scroll: small = one line/notch, large = one page. <see cref="Times"/> repeats it (bounded).</summary>
public sealed record UiScroll(ScrollDirection Direction, bool Large, int Times);

public enum WindowShowState { Normal, Maximized, Minimized }

/// <summary>A display: its work area (screen minus taskbar) in physical pixels and its scaling.</summary>
public sealed record UiMonitor(string Id, UiRect Bounds, UiRect WorkArea, int Dpi, bool Primary);

/// <summary>Where a window is: its visible frame (physical pixels), show state, display and that display's scaling.</summary>
public sealed record UiPlacement(string WindowId, UiRect Frame, WindowShowState State, string MonitorId, int Dpi);

/// <summary>A requested placement: either a frame for a normal window, or a show state (maximized/minimized).</summary>
public sealed record UiPlacementTarget(WindowShowState State, UiRect? Frame);
