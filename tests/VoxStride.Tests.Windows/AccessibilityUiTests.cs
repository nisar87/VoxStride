using System.Diagnostics;
using System.Text.Json;
using VoxStride.Core.Ux;
using VoxStride.Windows;
using Xunit;
using Xunit.Abstractions;

namespace VoxStride.Tests.Windows;

/// <summary>
/// U10 accessibility gate on the real WPF windows. Runs the built app in <c>--ui-check</c> mode, which audits every Control
/// Center section, the task center (synthetic tasks, in memory), the setup wizard steps and the companion (names from
/// automation peers, Tab reachability, DPI 100/150/200 % fit and clipping). While the windows are held open this test
/// also walks the real UI Automation tree out of process and checks that every actionable element has a name.
/// Each test writes an "E2E-A11Y" line so CI logs show what actually ran.
/// </summary>
[Collection("Desktop")]
public sealed class AccessibilityUiTests(ITestOutputHelper output)
{
    private static string AppPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("repo root not found");
        var exe = Directory.GetFiles(Path.Combine(dir.FullName, "src", "VoxStride.Desktop", "bin"), "VoxStride.exe", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "publish" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        return exe ?? throw new FileNotFoundException("VoxStride.exe not built");
    }

    [Fact]
    public async Task Every_interactive_element_is_named_keyboard_reachable_and_fits_at_100_150_200_percent()
    {
        var outDir = Path.Combine(Path.GetTempPath(), "vx-ui-check-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outDir);
        var ready = Path.Combine(outDir, "ready");
        var release = Path.Combine(outDir, "release");
        using var p = Process.Start(new ProcessStartInfo(AppPath(), $"--ui-check --out \"{outDir}\" --hold \"{ready}\" \"{release}\"") { UseShellExecute = false })!;
        try
        {
            for (var i = 0; i < 1200 && !File.Exists(ready) && !p.HasExited; i++) await Task.Delay(100);
            Assert.True(File.Exists(ready), "the UI check didn't open its windows (exit " + (p.HasExited ? p.ExitCode.ToString() : "-") + ")");

            // out of process: the real UI Automation tree of every window the app shows
            using var uia = new WindowsUiAutomation();
            var windows = (await uia.ListWindowsAsync(CancellationToken.None)).Where(w => w.ProcessId == p.Id).ToList();
            Assert.NotEmpty(windows);
            var uiaFindings = new List<string>();
            var total = 0;
            foreach (var w in windows)
            {
                var snap = await uia.ObserveAsync(w.Id, null, 400, CancellationToken.None);
                if (snap is null) continue;
                total += snap.Elements.Count;
                uiaFindings.AddRange(AccessibilityAudit.CheckUia(snap.Elements).Select(f => $"{w.Title}: {f}"));
            }
            output.WriteLine($"E2E-A11Y: UIA windows={windows.Count} elements={total} findings={uiaFindings.Count}");
            foreach (var f in uiaFindings) output.WriteLine("E2E-A11Y UIA " + f);
            File.WriteAllText(release, "go");
            Assert.True(p.WaitForExit(120_000), "the UI check didn't finish");

            var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "ui-check.json"))).RootElement;
            var status = json.GetProperty("status").GetString();
            if (json.TryGetProperty("windows", out var ws))
                foreach (var w in ws.EnumerateArray())
                    output.WriteLine($"E2E-A11Y {w.GetProperty("Window").GetString()} › {w.GetProperty("Page").GetString()}: elements={w.GetProperty("Elements").GetInt32()} tabReached={w.GetProperty("TabReached").GetInt32()} findings={w.GetProperty("Findings").GetArrayLength()}");
            if (json.TryGetProperty("findings", out var fs)) foreach (var f in fs.EnumerateArray()) output.WriteLine("E2E-A11Y FINDING " + f.GetString());
            if (json.TryGetProperty("dpi", out var dpi)) foreach (var d in dpi.EnumerateArray()) output.WriteLine("E2E-A11Y DPI " + d.GetRawText());
            if (json.TryGetProperty("error", out var err)) output.WriteLine("E2E-A11Y ERROR " + err.GetString());
            Assert.Empty(uiaFindings);
            Assert.Equal("passed", status);
            Assert.Equal(0, p.ExitCode);
        }
        finally
        {
            File.WriteAllText(release, "go");
            if (!p.HasExited) { try { p.Kill(); } catch (InvalidOperationException) { } }
        }
    }
}
