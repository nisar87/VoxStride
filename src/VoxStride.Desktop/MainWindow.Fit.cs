using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using VoxStride.Contracts;
using VoxStride.Core.Ux;

namespace VoxStride.Desktop;

/// <summary>The Control Center is never larger than the monitor it opens on (owner report 2026-12-03: it often opened partly
/// off screen). Preferred size when it fits, otherwise as much as fits, centred; maximised on very small screens.</summary>
public partial class MainWindow
{
    private const double PreferredWidth = 1100, PreferredHeight = 760;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // a saved place (MainWindow.Placement.cs) is kept when it fits its monitor; otherwise (or first run) fitted and centred
        FitToScreen(force: !HasSavedPlacement);
        if (HasSavedPlacement && _app.Settings.MainMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Resizes/places the window onto its monitor's work area. Without <paramref name="force"/> a window that
    /// already fits keeps the size and place the user gave it.</summary>
    internal void FitToScreen(bool force = false)
    {
        try
        {
            if (WindowState == WindowState.Maximized) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref mi)) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            var work = new ScreenRect(mi.rcWork.Left / dpi.DpiScaleX, mi.rcWork.Top / dpi.DpiScaleY,
                (mi.rcWork.Right - mi.rcWork.Left) / dpi.DpiScaleX, (mi.rcWork.Bottom - mi.rcWork.Top) / dpi.DpiScaleY);
            if (!force && double.IsFinite(Left) && WindowPlacement.Inside(new ScreenRect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height), work)) return;
            var (l, t, w, h, max) = WindowPlacement.Fit(work, force ? PreferredWidth : Math.Max(Width, MinWidth), force ? PreferredHeight : Math.Max(Height, MinHeight), MinWidth, MinHeight);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l; Top = t; Width = w; Height = h;
            if (max) WindowState = WindowState.Maximized;
            Log.Info("ui", $"control center fitted to the screen: {w:0}x{h:0} at {l:0},{t:0}{(max ? " (maximised)" : "")} work {work.Width:0}x{work.Height:0} scale {dpi.DpiScaleX:0.##}");
        }
        catch (Exception ex) { Log.Warn("ui", "control center couldn't be fitted to the screen", ex); }
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    [StructLayout(LayoutKind.Sequential)] private struct FitRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public FitRect rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
