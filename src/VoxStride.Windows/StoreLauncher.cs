using System.ComponentModel;
using System.Diagnostics;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Packages;

namespace VoxStride.Windows;

/// <summary>Opens Windows' Microsoft Store app at a search (handoff item 4). Only links <see cref="StoreLink"/> builds are
/// opened; the user installs in the Store.</summary>
public sealed class WindowsStoreLauncher : IStoreLauncher
{
    public bool Open(string storeUri)
    {
        if (!StoreLink.IsSearchUri(storeUri)) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(storeUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Warn("packages", "Microsoft Store did not open", ex); return false; }
    }

    /// <summary>A Store process ("WinStore.App") that started at or after the request (waits up to 4 s), else whether one ran.</summary>
    public async Task<SettingsWindowCheck> CheckAsync(DateTime launchedUtc, CancellationToken ct)
    {
        var until = Stopwatch.StartNew();
        while (true)
        {
            var ps = Process.GetProcessesByName("WinStore.App");
            var fresh = false;
            foreach (var p in ps)
            {
                try { if (p.StartTime.ToUniversalTime() >= launchedUtc - TimeSpan.FromSeconds(1)) fresh = true; } catch (Exception) { }
                p.Dispose();
            }
            if (fresh) return SettingsWindowCheck.OpenedNow;
            if (until.Elapsed > TimeSpan.FromSeconds(4)) return ps.Length > 0 ? SettingsWindowCheck.AlreadyOpen : SettingsWindowCheck.NotRunning;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }
}
