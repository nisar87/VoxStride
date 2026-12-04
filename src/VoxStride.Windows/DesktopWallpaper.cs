using System.Runtime.InteropServices;
using VoxStride.Core.Tools;

namespace VoxStride.Windows;

/// <summary>
/// The wallpaper through Windows' documented IDesktopWallpaper interface (shobjidl_core.h), per monitor device path.
/// https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper
/// Each call makes its own COM object and releases it; no registry writes, no SystemParametersInfo broadcast hacks.
/// </summary>
public sealed class WindowsDesktopWallpaper : IWallpaperService
{
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        // the remaining methods (GetMonitorRECT, colours, position, slideshow, Enable) are not used and not declared
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }

    private static T With<T>(Func<IDesktopWallpaper, T> f)
    {
        var w = (IDesktopWallpaper)new DesktopWallpaperClass();
        try { return f(w); }
        finally { Marshal.FinalReleaseComObject(w); }
    }

    public int MonitorCount
    {
        get { try { return (int)With(w => w.GetMonitorDevicePathCount()); } catch (COMException) { return 1; } }
    }

    public string? Get(int? monitor)
    {
        try
        {
            return With(w =>
            {
                var id = monitor is { } m ? w.GetMonitorDevicePathAt((uint)m) : null;
                var p = w.GetWallpaper(id);
                return string.IsNullOrWhiteSpace(p) ? null : p;
            });
        }
        catch (COMException) { return null; }   // e.g. monitors with different wallpapers when asked for all
    }

    public void Set(string path, int? monitor) => With(w =>
    {
        var id = monitor is { } m ? w.GetMonitorDevicePathAt((uint)m) : null;
        w.SetWallpaper(id, path);
        return 0;
    });
}
