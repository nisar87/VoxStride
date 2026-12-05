using System.Diagnostics;
using System.Runtime.InteropServices;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

namespace VoxStride.Windows;

/// <summary>
/// Closing apps and the PC's power through Windows itself (owner request 2026-12-05). A window is closed the way its X
/// button does it (WM_SYSCOMMAND/SC_CLOSE), so the app can still ask to save; no process is ever killed. Shutdown,
/// restart and sign-out use ExitWindowsEx without "force", so apps with unsaved work can still stop it; sleep uses
/// SetSuspendState and lock LockWorkStation.
/// </summary>
public sealed partial class WindowsDesktopSession : IDesktopSession
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint SC_CLOSE = 0xF060;
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal) { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow" };
    private readonly int _ownPid = Environment.ProcessId;

    /// <summary>How long after the user's OK a shutdown/restart/sign-out/sleep starts (VoxStride says so first).</summary>
    public TimeSpan PowerDelay { get; init; } = TimeSpan.FromSeconds(4);

    public IReadOnlyList<OpenAppWindow> OpenAppWindows()
    {
        var list = new List<OpenAppWindow>();
        Native.EnumWindows((h, _) =>
        {
            if (!WindowsAppController.IsAppWindow(h) || UiNative.IsCloaked(h) || ShellClasses.Contains(Native.ClassName(h))) return true;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == 0 || pid == _ownPid) return true;
            var process = ProcessName(pid);
            if (process.Equals("VoxStride", StringComparison.OrdinalIgnoreCase)) return true;   // never VoxStride's own windows
            list.Add(new OpenAppWindow(h, (int)pid, process, AppName(h, pid, process), Native.Title(h)));
            return true;
        }, 0);
        return list;
    }

    private static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch (Exception) { return "unknown"; }
    }

    /// <summary>"Google Chrome", "Notepad", "File Explorer": the program's own description, else the process or window name.</summary>
    private static string AppName(nint h, uint pid, string process)
    {
        if (process.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
        if (process.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return Native.Title(h);   // Store apps: the title is the app
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var d = p.MainModule?.FileVersionInfo.FileDescription;
            if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
        }
        catch (Exception) { }   // elevated or protected process: fall back to its name
        return process;
    }

    public async Task<CloseOutcome> CloseAsync(OpenAppWindow window, TimeSpan wait, CancellationToken ct)
    {
        var h = (nint)window.Hwnd;
        if (!Native.IsWindow(h)) return CloseOutcome.Gone;
        Native.PostMessage(h, WM_SYSCOMMAND, SC_CLOSE, 0);   // the X button: the app decides (it may ask to save)
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < wait)
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h)) { Log.Info("apps", $"closed {window.AppName} \"{Log.Text(window.Title, 60)}\""); return CloseOutcome.Closed; }
        }
        Log.Info("apps", $"{window.AppName} still open after {wait.TotalSeconds:0} s (probably asking to save)");
        return CloseOutcome.StillOpen;
    }

    public string? Power(PowerAction action)
    {
        if (action == PowerAction.Lock)
        {
            Log.Info("power", "locking the PC");
            return LockWorkStation() ? null : "Windows didn't lock the PC.";
        }
        if (action != PowerAction.Sleep && !EnableShutdownPrivilege()) return "Windows didn't allow VoxStride to shut down or restart this PC.";
        Log.Info("power", $"{action} in {PowerDelay.TotalSeconds:0} s (asked by the user)");
        _ = Task.Run(async () =>
        {
            await Task.Delay(PowerDelay).ConfigureAwait(false);
            var ok = action switch
            {
                PowerAction.Sleep => SetSuspendState(false, false, false),
                PowerAction.Restart => ExitWindowsEx(EWX_REBOOT, ShutdownReason),
                PowerAction.SignOut => ExitWindowsEx(EWX_LOGOFF, ShutdownReason),
                _ => ExitWindowsEx(EWX_SHUTDOWN | EWX_POWEROFF, ShutdownReason),
            };
            if (!ok) Log.Warn("power", $"{action} failed: Windows error {Marshal.GetLastPInvokeError()}");
        });
        return null;
    }

    // ---- native ----
    private const uint EWX_LOGOFF = 0x0, EWX_SHUTDOWN = 0x1, EWX_REBOOT = 0x2, EWX_POWEROFF = 0x8;
    private const uint ShutdownReason = 0x00000000 | 0x80000000; // SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_FLAG_PLANNED

    private static bool EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008, out var token)) return false;   // ADJUST_PRIVILEGES | QUERY
        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) return false;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, LuidLow = luid.Low, LuidHigh = luid.High, Attributes = 0x2 };   // SE_PRIVILEGE_ENABLED
            return AdjustTokenPrivileges(token, false, ref tp, 0, 0, 0) && Marshal.GetLastPInvokeError() == 0;
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint Low; public int High; }

    // LUID_AND_ATTRIBUTES is 4-byte aligned (two 32-bit halves), so the LUID starts right after the count
    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public uint LuidLow; public int LuidHigh; public uint Attributes; }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValue(string? system, string name, out LUID luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TOKEN_PRIVILEGES state, uint len, nint prev, nint retLen);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ExitWindowsEx(uint flags, uint reason);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockWorkStation();

    [LibraryImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.Bool)] bool hibernate, [MarshalAs(UnmanagedType.Bool)] bool force, [MarshalAs(UnmanagedType.Bool)] bool disableWake);
}
