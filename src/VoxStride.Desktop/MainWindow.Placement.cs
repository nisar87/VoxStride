using System;
using System.Windows;
using System.Windows.Threading;

namespace VoxStride.Desktop;

/// <summary>
/// The main window remembers its screen, position and size (owner report 2026-12-05: after opening or updating VoxStride
/// it always came back on the primary screen, while the character kept its place: the window started "CenterScreen" and
/// <see cref="FitToScreen"/> always re-centred it). Now a saved place is restored; FitToScreen only moves it when it no
/// longer fits on the monitor it is on (a monitor was unplugged or changed), and centres it only when nothing was saved.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _placementSave;

    /// <summary>True when the window opened at a saved place (FitToScreen then keeps it if it fits).</summary>
    private bool HasSavedPlacement { get; set; }

    private void RestorePlacement()
    {
        var s = _app.Settings;
        if (s.MainLeft is { } l && s.MainTop is { } t && double.IsFinite(l) && double.IsFinite(t))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (s.MainWidth is > 400 and < 10000) Width = s.MainWidth.Value;
            if (s.MainHeight is > 300 and < 10000) Height = s.MainHeight.Value;
            Left = l; Top = t;
            HasSavedPlacement = true;
        }
        LocationChanged += (_, _) => RememberPlacement();
        SizeChanged += (_, _) => RememberPlacement();
        StateChanged += (_, _) => RememberPlacement();
    }

    private void RememberPlacement()
    {
        if (!IsLoaded || WindowState == WindowState.Minimized) return;
        var s = _app.Settings;
        var r = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
        if (r.IsEmpty || !double.IsFinite(r.Left)) return;
        s.MainLeft = r.Left; s.MainTop = r.Top; s.MainWidth = r.Width; s.MainHeight = r.Height;
        s.MainMaximized = WindowState == WindowState.Maximized;
        // saved a moment after moving stops (not on every pixel), so an update or restart reopens it right there
        _placementSave ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { _placementSave!.Stop(); _app.Settings.Save(); }, Dispatcher);
        _placementSave.Stop(); _placementSave.Start();
    }
}
