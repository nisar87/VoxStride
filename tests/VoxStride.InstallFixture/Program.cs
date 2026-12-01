using System.Diagnostics;
using Microsoft.Win32;

namespace VoxStride.InstallFixture;

/// <summary>
/// Synthetic per-user app for the U11-C install/update/uninstall cases (master plan B10-B12). MIT, written for this repo.
/// <list type="bullet">
/// <item><c>/install &lt;id&gt; &lt;version&gt; [keepdata]</c>: copies this program to %LOCALAPPDATA%\Programs\FixtureNotes-&lt;id&gt; and
/// registers it under HKCU\...\Uninstall\FixtureNotes-&lt;id&gt; (DisplayName "Fixture Notes &lt;id&gt;"). With keepdata the
/// uninstaller leaves the app's data folder behind (leftover-files case).</item>
/// <item><c>/uninstall &lt;id&gt;</c>: the registered uninstaller. It copies itself to a temp folder, exits, and the copy
/// removes the registration and the program folder.</item>
/// <item><c>/version</c>: prints the version (the "does it still launch" check).</item>
/// </list>
/// Only HKCU and the user's own Programs folder are touched; nothing runs elevated.
/// </summary>
public static class Program
{
    private const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    public static string KeyName(string id) => "FixtureNotes-" + id;
    public static string InstallDir(string id) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", KeyName(id));

    public static int Main(string[] args)
    {
        if (args.Length == 0) return 2;
        // the id becomes part of a registry key and a folder name: hex only
        if (args.Length > 1 && args[0] != "/version" && !System.Text.RegularExpressions.Regex.IsMatch(args[1], "^[0-9a-f]{8,64}$")) return 3;
        switch (args[0])
        {
            case "/install": return Install(args[1], args[2], args.Length > 3 && args[3] == "keepdata");
            case "/uninstall": return StartUninstall(args[1]);
            case "/finish-uninstall": return FinishUninstall(args[1], int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
            case "/version": Console.WriteLine(File.Exists(Path.Combine(AppContext.BaseDirectory, "version.txt")) ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "version.txt")) : "unknown"); return 0;
            default: return 2;
        }
    }

    private static int Install(string id, string version, bool keepData)
    {
        var dir = InstallDir(id);
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "FixtureNotes*")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
        File.WriteAllText(Path.Combine(dir, "version.txt"), version);
        Directory.CreateDirectory(Path.Combine(dir, "data"));
        File.WriteAllText(Path.Combine(dir, "data", "notes.txt"), "synthetic notes");
        if (keepData) File.WriteAllText(Path.Combine(dir, "keepdata.flag"), "1");
        using var k = Registry.CurrentUser.CreateSubKey(UninstallRoot + KeyName(id));
        k.SetValue("DisplayName", "Fixture Notes " + id);
        k.SetValue("DisplayVersion", version);
        k.SetValue("Publisher", "Synthetic test fixture");
        k.SetValue("InstallLocation", dir);
        k.SetValue("UninstallString", $"\"{Path.Combine(dir, "FixtureNotes.exe")}\" /uninstall {id}");
        k.SetValue("EstimatedSize", 200, RegistryValueKind.DWord);
        return 0;
    }

    private static int StartUninstall(string id)
    {
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fixturenotes-uninstall-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "FixtureNotes*")) File.Copy(f, Path.Combine(temp, Path.GetFileName(f)), true);
        Process.Start(new ProcessStartInfo(Path.Combine(temp, "FixtureNotes.exe"), $"/finish-uninstall {id} {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = temp });
        return 0;
    }

    private static int FinishUninstall(string id, int parentPid)
    {
        Directory.SetCurrentDirectory(Path.GetTempPath());     // a current directory inside the app folder would keep it from being deleted
        try { Process.GetProcessById(parentPid).WaitForExit(15000); } catch (ArgumentException) { }
        var dir = InstallDir(id);
        var keep = File.Exists(Path.Combine(dir, "keepdata.flag"));
        // files first, registration last: when the app is gone from the installed list, the uninstaller has finished
        for (var i = 0; i < 40; i++)
        {
            try
            {
                if (!Directory.Exists(dir)) break;
                if (keep) { foreach (var f in Directory.GetFiles(dir)) File.Delete(f); }
                else Directory.Delete(dir, true);
                break;
            }
            catch (IOException) { Thread.Sleep(250); }
            catch (UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallRoot + KeyName(id), false);
        return 0;
    }
}
