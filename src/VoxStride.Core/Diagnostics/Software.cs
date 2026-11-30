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

/// <summary>The exact program and arguments of an app's own uninstaller, checked before the user is asked.
/// <paramref name="Notes"/> are shown in the approval (for example an unusual registration that was normalised).</summary>
public sealed record UninstallPlan(string Executable, string Arguments, bool WindowsInstaller, string? ProductCode = null, IReadOnlyList<string>? Notes = null);

/// <summary>
/// What the parser needs to know about the machine. Everything is a function so the decision logic is testable on any
/// platform; the Windows adapter supplies real answers (long-path resolution, drive type).
/// </summary>
public sealed record UninstallEnvironment(
    string WindowsDirectory,
    string System32,
    IReadOnlyList<string> AllowedRoots,
    Func<string, bool> FileExists,
    Func<string, string?> LongPath,
    Func<string, bool> IsFixedLocalDrive)
{
    /// <summary>Program Files, Program Files (x86) and %LOCALAPPDATA%\Programs of this machine.</summary>
    public static IReadOnlyList<string> DefaultRoots()
    {
        var list = new List<string>();
        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            if (Environment.GetFolderPath(f) is { Length: > 3 } p) list.Add(p);
        if (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 3 } l) list.Add(l.TrimEnd('\\') + @"\Programs");
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>
/// Parses an app's registered uninstall command into one program plus arguments, and refuses everything that isn't
/// plainly that app's own uninstaller (review U6-1, U6-2, U6-4, U6-12):
/// <list type="bullet">
/// <item>Windows Installer: <c>MsiExec.exe /I{GUID}</c> or <c>/X{GUID}</c> only, and only when the GUID is the
/// registration's own key name and the registration says WindowsInstaller=1. Always run as
/// <c>%SystemRoot%\System32\msiexec.exe /X{GUID}</c>, never with quiet flags; an unusual msiexec folder is normalised and
/// reported.</item>
/// <item>Any other program must be an existing .exe under Program Files, Program Files (x86) or
/// %LOCALAPPDATA%\Programs on a fixed local drive, after resolving 8.3 short names; never under the Windows folder,
/// never a UNC, removable or mapped drive, never a command interpreter, script host or system tool.</item>
/// <item>Silent or unattended switches (/S, /SILENT, /VERYSILENT, /quiet, /qn, -q, …) are refused: the user must see
/// the uninstaller.</item>
/// </list>
/// VoxStride never adds switches and never elevates: if the uninstaller needs administrator rights, Windows asks the user.
/// </summary>
public static class UninstallCommandParser
{
    private static readonly Regex Msi = new(@"^\s*""?(?<dir>(?:[A-Za-z]:\\[^""]*\\)?)msiexec(?:\.exe)?""?\s+/[IX]\s*(?<guid>\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\})\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Program file names that would turn an uninstall into command, script or system-tool execution. A second
    /// line of defence: the location allow-list already excludes the Windows folder.</summary>
    public static readonly IReadOnlySet<string> Refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "powershell_ise.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "reg.exe", "regedit.exe",
        "regini.exe", "schtasks.exe", "sc.exe", "bitsadmin.exe", "certutil.exe", "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "wmic.exe",
        "explorer.exe", "conhost.exe", "bash.exe", "wsl.exe", "taskkill.exe", "net.exe", "net1.exe", "netsh.exe", "msiexec.exe", "forfiles.exe",
        "curl.exe", "ftp.exe", "hh.exe", "control.exe", "dllhost.exe", "odbcconf.exe", "pcalua.exe", "runonce.exe", "cmstp.exe", "msdt.exe",
        "vssadmin.exe", "setx.exe", "powercfg.exe", "bcdedit.exe", "fsutil.exe", "cipher.exe", "shutdown.exe", "takeown.exe", "icacls.exe", "cacls.exe",
        "pnputil.exe", "diskpart.exe", "fodhelper.exe", "computerdefaults.exe", "syncappvpublishingserver.exe", "wevtutil.exe", "bootcfg.exe", "format.com",
        "attrib.exe", "robocopy.exe", "xcopy.exe", "mountvol.exe", "wbadmin.exe", "dism.exe", "sfc.exe", "msconfig.exe", "eventvwr.exe", "sdclt.exe",
        "node.exe", "python.exe", "pythonw.exe", "py.exe", "perl.exe", "ruby.exe", "java.exe", "javaw.exe", "dotnet.exe", "git.exe", "msxsl.exe", "ieexec.exe",
    };

    private static readonly Regex Silent = new(@"^(s|silent|verysilent|quiet|q|q[nbr][+!-]?|passive|unattended|unattend|noui|nogui|suppressmsgboxes|sp-|uninstallsilent|silentuninstall|mode=unattended|mode=silent)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Plans the uninstall of one inventory entry (the command plus the registration facts that bind it).</summary>
    public static bool TryPlan(InstalledApp app, UninstallEnvironment env, out UninstallPlan plan, out string reason)
    {
        plan = new UninstallPlan("", "", false);
        reason = "";
        var cmd = app.UninstallCommand;
        if (string.IsNullOrWhiteSpace(cmd)) { reason = "This app doesn't register an uninstaller."; return false; }
        if (cmd.Length > 1024 || cmd.Any(char.IsControl) || HasBidi(cmd)) { reason = "The registered uninstall command looks malformed."; return false; }
        if (Msi.Match(cmd) is { Success: true } m)
        {
            var guid = m.Groups["guid"].Value.ToUpperInvariant();
            if (!app.WindowsInstaller || !string.Equals(app.RegistryKey, guid, StringComparison.OrdinalIgnoreCase))
            { reason = "The registered Windows Installer command names a different product than this registration, so I won't run it."; return false; }
            var notes = new List<string>();
            var dir = m.Groups["dir"].Value.TrimEnd('\\');
            if (dir.Length > 0 && !string.Equals(dir, env.System32.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(dir, env.WindowsDirectory.TrimEnd('\\') + @"\SysWOW64", StringComparison.OrdinalIgnoreCase))
                notes.Add($"The registration names msiexec in an unusual folder ({dir}); Windows' own msiexec is used instead.");
            plan = new UninstallPlan(env.System32.TrimEnd('\\') + @"\msiexec.exe", "/X" + guid, true, guid, notes);
            return true;
        }
        if (!SplitExe(cmd, out var exe, out var args, out reason)) return false;
        if (!CheckProgram(exe, env, out var resolved, out reason)) return false;
        if (SilentSwitch(args) is { } sw) { reason = $"The registered uninstall command would run silently ({sw}), so you wouldn't see what it removes."; return false; }
        plan = new UninstallPlan(resolved, args, false);
        return true;
    }

    /// <summary>Shape check only (used for the "can uninstall here" hint in listings).</summary>
    public static bool LooksSupported(InstalledApp app, UninstallEnvironment env) => TryPlan(app, env, out _, out _);

    private static bool SplitExe(string command, out string exe, out string args, out string reason)
    {
        exe = ""; args = ""; reason = "";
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
        return true;
    }

    private static bool CheckProgram(string exe, UninstallEnvironment env, out string resolved, out string reason)
    {
        resolved = ""; reason = "";
        // Windows path semantics on every platform (the command comes from the Windows registry)
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(exe, @"^[A-Za-z]:\\[^/:*?""<>|]+$", RegexOptions.CultureInvariant))
        { reason = "The registered uninstaller isn't a local program file."; return false; }
        if (exe.Split('\\').Any(seg => seg is "." or ".." || seg.Length == 0)) { reason = "The registered uninstall command looks malformed."; return false; }
        if (!env.FileExists(exe)) { reason = "The app's uninstaller file is missing, so it may already be partly removed."; return false; }
        // resolve 8.3 short names, then decide on the long path only
        var full = env.LongPath(exe) ?? exe;
        if (!Regex.IsMatch(full, @"^[A-Za-z]:\\[^/:*?""<>|]+$", RegexOptions.CultureInvariant) || full.Split('\\').Any(seg => seg is "." or ".." || seg.Contains('~')))
        { reason = "The uninstaller's location couldn't be confirmed, so I won't run it."; return false; }
        if (!env.IsFixedLocalDrive(full)) { reason = "The uninstaller isn't on a fixed local drive."; return false; }
        if (IsUnder(full, env.WindowsDirectory)) { reason = $"The registered uninstall command uses a Windows program ({FileName(full)}), which VoxStride doesn't run."; return false; }
        if (Refused.Contains(FileName(full))) { reason = $"The registered uninstall command uses {FileName(full)}, which VoxStride doesn't run."; return false; }
        if (!env.AllowedRoots.Any(r => IsUnder(full, r)))
        { reason = "The uninstaller isn't in Program Files or the user's Programs folder, so I won't run it."; return false; }
        resolved = full;
        return true;
    }

    internal static string FileName(string windowsPath) => windowsPath.Split('\\').Last();

    internal static bool IsUnder(string path, string root)
    {
        var r = root.TrimEnd('\\');
        return r.Length >= 2 && (path.Equals(r, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r + @"\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first silent/unattended switch among the arguments, or null.</summary>
    public static string? SilentSwitch(string args)
    {
        foreach (var raw in Regex.Split(args, @"\s+").Where(t => t.Length > 0))
        {
            var t = raw.Trim('"');
            if (!(t.StartsWith('/') || t.StartsWith('-'))) continue;
            var name = t.TrimStart('/', '-');
            var bare = name.Split(':', '=')[0];
            if (Silent.IsMatch(name) || Silent.IsMatch(bare)) return t;
        }
        return null;
    }

    public static bool HasBidi(string s) => s.Any(IsBidiControl);
    public static bool IsBidiControl(char c) => c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '‎' or '‏' or '؜';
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
