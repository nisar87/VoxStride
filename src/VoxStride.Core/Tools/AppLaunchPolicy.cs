using System.Text.RegularExpressions;

namespace VoxStride.Core.Tools;

/// <summary>
/// Apps VoxStride never launches, whatever path asks (router, model, workflow, task): command interpreters, shells and
/// terminals, script hosts and language runtimes, WSL distributions, automation/macro tools, admin consoles, and
/// installers / setup / uninstallers / updaters. A launched shell or interpreter would let typed UI text become arbitrary
/// code (A10), and an installer changes the machine. Applied by <see cref="LaunchAppTool"/> (so every broker call), by the
/// router and by the Windows catalog. Explicit deny list by executable name, plus category rules (setup/install/uninstall/
/// update words in the executable, shortcut or display name; executables under known interpreter folders).
/// </summary>
public static partial class AppLaunchPolicy
{
    private static readonly HashSet<string> DeniedExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        // shells, terminals, consoles
        "cmd", "powershell", "powershell_ise", "pwsh", "wt", "windowsterminal", "openconsole", "conhost", "bash", "sh", "zsh", "fish",
        "git-bash", "git-cmd", "mintty", "wsl", "wslg", "wslhost", "wslconfig", "ubuntu", "debian", "kali", "opensuse-leap", "alpine",
        "putty", "ssh", "telnet", "cygwin", "msys2",
        // interpreters and runtimes
        "python", "pythonw", "py", "pyw", "node", "deno", "bun", "java", "javaw", "jshell", "ruby", "rubyw", "irb", "perl", "php", "lua",
        "rscript", "r", "julia", "dotnet", "csi", "fsi", "ipython", "jupyter", "jupyter-notebook", "jupyter-lab", "idle", "pythonwin",
        // script hosts and system tools
        "wscript", "cscript", "mshta", "rundll32", "regsvr32", "regedit", "regedt32", "reg", "mmc", "taskmgr", "msconfig", "control",
        "diskpart", "format", "certutil", "bitsadmin", "schtasks", "sc", "netsh", "msiexec", "psexec",
        // automation and macro tools
        "autohotkey", "autohotkey32", "autohotkey64", "autohotkeyu32", "autohotkeyu64", "autoit3", "autoit3_x64", "nircmd", "pad.console.host", "powerautomate",
        // package managers and installers
        "winget", "choco", "scoop", "setup", "install", "installer", "uninstall", "uninst", "vs_installer", "vs_setup", "vs_installershell",
    };

    // final-perf: a set lookup, not a case-insensitive Regex built on the first call (the app catalogue calls this for
    // every Start-menu shortcut while the app starts)
    private static readonly HashSet<string> DeniedExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msc", ".hta", ".scr", ".com", ".msi", ".msp", ".ahk", ".py", ".pyw", ".sh", ".reg" };

    private static readonly HashSet<string> DeniedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "command prompt", "terminal", "windows terminal", "windows powershell", "powershell", "registry editor", "task manager",
        "python", "node.js", "git bash", "git cmd", "git cmd (deprecated)", "wsl", "autohotkey", "autoit", "power automate",
        "visual studio installer", "developer command prompt", "developer powershell",
    };

    /// <summary>True (with a plain reason) when the app must never be launched.</summary>
    public static bool IsDenied(AppEntry app, out string reason) => IsDenied(app.DisplayName, app.LaunchTarget, app.Aliases, out reason);

    public static bool IsDenied(string displayName, string? target, IEnumerable<string> aliases, out string reason)
    {
        reason = $"I don't open {displayName}: shells, interpreters, automation tools and installers are never launched by VoxStride.";
        var names = new List<string> { displayName };
        names.AddRange(aliases);
        if (!string.IsNullOrEmpty(target))
        {
            // Windows ignores trailing dots and spaces in a file name ("run.bat." and "run.bat " start run.bat)
            var file = FileName(target).TrimEnd('.', ' ');
            names.Add(file);
            if (DeniedExecutables.Contains(StripExe(file))) return true;
            if (MayBeInstallerWord(StripExe(file)) && InstallerWord().IsMatch(StripExe(file))) return true;   // OneDriveSetup.exe, unins000.exe
            if (DeniedExtensions.Contains(Path.GetExtension(file))) return true;              // ordinal, case-insensitive (invariant)
            if (InterpreterFolder().IsMatch(target.Replace('/', '\\'))) return true;
        }
        foreach (var n0 in names)
        {
            var n = n0.Trim().ToLowerInvariant();
            if (n.Length == 0) continue;
            if (DeniedNames.Contains(n) || DeniedExecutables.Contains(StripExe(n))) return true;
            if (MayBeInstallerWord(n) && InstallerWord().IsMatch(n)) return true;          // "Visual Studio Installer", "Uninstall X"
            if (DeniedPhrase().IsMatch(n)) return true;
        }
        return false;
    }

    private static string FileName(string path)
    {
        var i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        return i >= 0 ? path[(i + 1)..] : path;
    }

    /// <summary>
    /// Finding 1 (startup): every alternative of <see cref="InstallerWord"/> contains "setup", "install", "unins" or "update"
    /// (case-insensitive), so ASCII text without any of them cannot match and skips the regex. Same result, less work per
    /// Start-menu shortcut; <c>AppLaunchPolicyPrefilterTests</c> checks the equivalence.
    /// </summary>
    internal static bool MayBeInstallerWord(string s) =>
        // non-ASCII text always goes to the regex: its case folding equates some other letters with ASCII ones (e.g. U+017F
        // long s with "s", U+212A Kelvin with "k"), which an ordinal comparison would not
        !System.Text.Ascii.IsValid(s)
        || s.Contains("setup", StringComparison.OrdinalIgnoreCase) || s.Contains("install", StringComparison.OrdinalIgnoreCase)
        || s.Contains("unins", StringComparison.OrdinalIgnoreCase) || s.Contains("update", StringComparison.OrdinalIgnoreCase);

    /// <summary>The regex alone (for the equivalence test).</summary>
    internal static bool InstallerWordMatches(string s) => InstallerWord().IsMatch(s);

    private static string StripExe(string s) => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;

    [GeneratedRegex(@"(?:^|[^a-z])(?:setup|install|installer|installshield|uninstall|uninstaller|uninst\d*|updater|update|updates)(?:[^a-z]|$)|setup$|^setup|installer$|^unins\d+$|update$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerWord();

    [GeneratedRegex(@"\b(?:command prompt|powershell|terminal|bash|shell|wsl|ubuntu|debian|kali|opensuse|suse linux|alpine|fedora remix|oracle linux|arch linux|python \d|interpreter|repl|console host|autohotkey|autoit|macro recorder|power automate|registry)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeniedPhrase();

    [GeneratedRegex(@"\\(?:python\d*|python\\python\d+|pythonsoftwarefoundation[^\\]*|nodejs|git\\(?:bin|usr|cmd|mingw\d*)|msys\d*|cygwin\d*|ruby\d*|perl|strawberry|php|autohotkey|autoit3|canonicalgroup[^\\]*|thedebianproject[^\\]*|kalilinux[^\\]*|java\\[^\\]+\\bin|jdk[^\\]*\\bin|jre[^\\]*\\bin)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InterpreterFolder();
}
