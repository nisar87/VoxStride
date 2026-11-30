using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Diagnostics;

/// <summary>The only Windows Settings pages VoxStride opens (fixed URIs; the model picks a key, never a URI).</summary>
public static class SettingsPages
{
    public static readonly IReadOnlyDictionary<string, (string Uri, string Title)> Pages = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["startup_apps"] = ("ms-settings:startupapps", "Settings › Apps › Startup"),
        ["installed_apps"] = ("ms-settings:appsfeatures", "Settings › Apps › Installed apps"),
        ["storage"] = ("ms-settings:storagesense", "Settings › System › Storage"),
        ["power"] = ("ms-settings:powersleep", "Settings › System › Power & battery"),
        ["battery_saver"] = ("ms-settings:batterysaver", "Settings › System › Power & battery › Battery saver"),
        ["network_status"] = ("ms-settings:network-status", "Settings › Network & internet"),
        ["wifi"] = ("ms-settings:network-wifi", "Settings › Network & internet › Wi-Fi"),
        ["windows_update"] = ("ms-settings:windowsupdate", "Settings › Windows Update"),
        ["default_apps"] = ("ms-settings:defaultapps", "Settings › Apps › Default apps"),
        ["about"] = ("ms-settings:about", "Settings › System › About"),
    };

    public static string[] Keys => Pages.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
}

/// <summary>Stable ids for installed apps, so the model refers to an inventory entry and never supplies a command.</summary>
public static class InstalledAppIds
{
    public static string For(string hive, string view, string subKey) =>
        "app-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hive + "|" + view + "|" + subKey.ToUpperInvariant())))[..12].ToLowerInvariant();
}

/// <summary>The exact program and arguments of an app's own uninstaller, checked before the user is asked.</summary>
public sealed record UninstallPlan(string Executable, string Arguments, bool WindowsInstaller);

/// <summary>
/// Parses an app's registered uninstall command into one program plus arguments. Only two shapes are accepted:
/// Windows Installer (<c>MsiExec.exe /I{GUID}</c> or <c>/X{GUID}</c>, always run as <c>msiexec.exe /X{GUID}</c> with
/// no quiet flags, so the normal uninstall window appears) and a plain .exe uninstaller that exists on disk.
/// Command interpreters, script hosts and system tools are refused (that would be arbitrary execution), and so is
/// anything else; the user is then pointed to Settings › Apps. VoxStride never adds silent flags and never elevates:
/// if the uninstaller needs administrator rights, Windows asks the user (human hand-off).
/// </summary>
public static class UninstallCommandParser
{
    private static readonly Regex Msi = new(@"^\s*""?(?:[A-Za-z]:\\[^""]*\\)?msiexec(?:\.exe)?""?\s+/[IiXx]\s*(\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\})\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Program file names that would turn an uninstall into arbitrary command, script or system-tool execution.</summary>
    public static readonly IReadOnlySet<string> Refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "reg.exe", "regedit.exe",
        "schtasks.exe", "sc.exe", "bitsadmin.exe", "certutil.exe", "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "wmic.exe",
        "explorer.exe", "conhost.exe", "bash.exe", "wsl.exe", "taskkill.exe", "net.exe", "net1.exe", "netsh.exe", "msiexec.exe", "forfiles.exe",
        "curl.exe", "ftp.exe", "hh.exe", "control.exe", "dllhost.exe", "odbcconf.exe", "pcalua.exe", "runonce.exe", "cmstp.exe", "msdt.exe",
    };

    public static bool TryParse(string? command, Func<string, bool> fileExists, string system32, out UninstallPlan plan, out string reason)
    {
        plan = new UninstallPlan("", "", false);
        reason = "";
        if (string.IsNullOrWhiteSpace(command)) { reason = "This app doesn't register an uninstaller."; return false; }
        if (command.Length > 1024 || command.Any(char.IsControl)) { reason = "The registered uninstall command looks malformed."; return false; }
        if (Msi.Match(command) is { Success: true } m)
        {
            plan = new UninstallPlan(system32.TrimEnd('\\') + @"\msiexec.exe", "/X" + m.Groups[1].Value.ToUpperInvariant(), true);
            return true;
        }
        string exe, args;
        var s = command.Trim();
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end < 0) { reason = "The registered uninstall command looks malformed."; return false; }
            exe = s[1..end]; args = s[(end + 1)..].Trim();
        }
        else
        {
            var at = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (at < 0) { reason = "The registered uninstall command isn't a program VoxStride can start safely."; return false; }
            exe = s[..(at + 4)]; args = s[(at + 4)..].Trim();
            if (args.Length > 0 && !char.IsWhiteSpace(s[at + 4])) { reason = "The registered uninstall command looks malformed."; return false; }
        }
        // Windows path semantics on every platform (the command comes from the Windows registry)
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(exe, @"^[A-Za-z]:\\[^/:*?""<>|]+$", RegexOptions.CultureInvariant))
        { reason = "The registered uninstaller isn't a local program file."; return false; }
        if (exe.Split('\\', '/').Contains("..")) { reason = "The registered uninstall command looks malformed."; return false; }
        var fileName = exe.Split('\\').Last();
        if (Refused.Contains(fileName)) { reason = $"The registered uninstall command uses {fileName}, which VoxStride doesn't run."; return false; }
        if (!fileExists(exe)) { reason = "The app's uninstaller file is missing, so it may already be partly removed."; return false; }
        plan = new UninstallPlan(exe, args, false);
        return true;
    }
}

/// <summary>Finds the program file in a registered command line (Run keys): a quoted path, or the text up to ".exe".
/// Environment variables are expanded by the caller-supplied function. Returns null when no program file is named.</summary>
public static class CommandLines
{
    public static string? Executable(string? command, Func<string, string>? expand = null)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = (expand ?? (x => x))(command.Trim());
        string exe;
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end < 0) return null;
            exe = s[1..end];
        }
        else
        {
            var at = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            exe = s[..(at + 4)];
        }
        exe = exe.Trim();
        return exe.Length > 4 && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(exe, @"^[A-Za-z]:\\", RegexOptions.CultureInvariant) ? exe : null;
    }
}
