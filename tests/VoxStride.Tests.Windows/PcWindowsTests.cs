using VoxStride.Core.Diagnostics;
using VoxStride.Core.Files;
using VoxStride.Windows;
using Xunit;

namespace VoxStride.Tests.Windows;

/// <summary>U6 review fixes against the real Windows APIs (synthetic data only; nothing is uninstalled or deleted permanently).</summary>
public sealed class PcWindowsTests
{
    [Fact]
    public void Recycle_refuses_what_would_be_deleted_permanently()
    {
        var r = new WindowsFileRemover();
        var temp = Path.Combine(Path.GetTempPath(), "voxstride-u6-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        File.WriteAllText(temp, "synthetic");
        try
        {
            Assert.True(r.CanRecycle(temp, 9, out _));
            Assert.False(r.CanRecycle(temp, long.MaxValue / 2, out var why));             // bigger than any Recycle Bin
            Assert.Contains("bigger than the Recycle Bin", why);
            Assert.False(r.CanRecycle(@"\\localhost\c$\x.txt", 1, out _));                // network location: no bin
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    [Fact]
    public void Real_uninstall_environment_refuses_system_tools_and_resolves_paths()
    {
        var env = WindowsUninstallEnvironment.Create();
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var app = new InstalledApp("app-000000000001", "x", null, null, null, null, "current user", $"\"{ps}\" -c x", null, false, "x");
        Assert.False(UninstallCommandParser.TryPlan(app, env, out _, out _));
        var shortPs = ShortPath(ps);
        if (shortPs is not null && shortPs != ps)
        {
            Assert.Equal(ps, WindowsUninstallEnvironment.LongPath(shortPs), StringComparer.OrdinalIgnoreCase);
            Assert.False(UninstallCommandParser.TryPlan(app with { UninstallCommand = shortPs + " -c x" }, env, out _, out _));
        }
        Assert.True(WindowsUninstallEnvironment.IsFixedLocalDrive(Environment.SystemDirectory));
        Assert.Null(WindowsUninstallEnvironment.MsiProductName("{00000000-0000-0000-0000-000000000000}"));
    }

    private static string? ShortPath(string path)
    {
        var sb = new System.Text.StringBuilder(1024);
        return GetShortPathName(path, sb, sb.Capacity) > 0 ? sb.ToString() : null;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetShortPathName(string longPath, System.Text.StringBuilder shortPath, int length);
}
