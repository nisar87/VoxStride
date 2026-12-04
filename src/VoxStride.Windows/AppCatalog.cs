using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

namespace VoxStride.Windows;

/// <summary>
/// Installed-app catalog built from Start menu shortcuts, App Paths registrations and a few built-ins.
/// No whole-disk scan. Shells and admin tools are excluded so the agent can never open a command interpreter.
/// </summary>
public sealed partial class WindowsAppCatalog : IAppCatalog
{
    /// <summary>Where Windows puts packaged apps' App Execution Aliases (%LOCALAPPDATA%\Microsoft\WindowsApps).</summary>
    public static string AliasFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");

    private volatile IReadOnlyList<AppEntry> _apps = [];
    private DateTime _builtAt = DateTime.MinValue;
    private readonly Lock _gate = new();
    public bool IsReady { get; private set; }

    private static readonly HashSet<string> BlockedExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "wt.exe", "WindowsTerminal.exe", "regedit.exe", "mmc.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "rundll32.exe", "bash.exe", "wsl.exe", "taskmgr.exe", "msconfig.exe", "gpedit.msc", "control.exe", "diskpart.exe", "format.com",
    };

    private static readonly HashSet<string> BlockedNames = new(BlockedExecutables.Select(Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase)
    { "command prompt", "terminal", "windows terminal", "windows powershell", "registry editor", "task manager" };
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".msc", ".hta", ".scr", ".com" };

    /// <summary>Shells, script hosts and admin consoles are never launchable, whatever their shortcut is called.</summary>
    internal static bool IsBlocked(string name, string target, IEnumerable<string> aliases)
    {
        if (BlockedExecutables.Contains(Path.GetFileName(target)) || BlockedExtensions.Contains(Path.GetExtension(target))) return true;
        // shared product rule (Core): shells, interpreters, WSL, automation tools, installers/setup/updaters
        if (AppLaunchPolicy.IsDenied(name, target, aliases, out _)) return true;
        var lower = name.ToLowerInvariant();
        if (BlockedNames.Contains(lower) || lower.Contains("prompt", StringComparison.Ordinal) || lower.Contains("powershell", StringComparison.Ordinal) || lower.Contains("shell", StringComparison.Ordinal) && lower.Contains("command", StringComparison.Ordinal))
            return true;
        return aliases.Any(a => BlockedNames.Contains(a));
    }

    private static readonly HashSet<string> GenericExeNames = new(StringComparer.OrdinalIgnoreCase)
    { "setup", "install", "installer", "uninstall", "launcher", "launch", "start", "run", "app", "main", "client", "update", "updater", "program", "bin", "x64", "x86" };

    private static readonly string[] NoiseNames = ["uninstall", "readme", "read me", "help", "website", "documentation", "license", "release notes", "changelog", "manual", "support"];

    /// <summary>Where the last build's time went (ms per part, plus counts), for the startup evidence (finding 1,
    /// 2026-12-02: the catalogue phase is 7–9 ms slower than baseline d133566 in every matched series).</summary>
    public IReadOnlyDictionary<string, double> BuildStats { get; private set; } = new Dictionary<string, double>();

    public Task BuildAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        long policyTicks = 0, resolveTicks = 0, enumTicks = 0, appPathsTicks = 0, addTicks = 0;
        int shortcuts = 0, appPaths = 0;
        var totalStart = Stopwatch.GetTimestamp();
        bool Blocked(string name, string target, IEnumerable<string> aliases)
        {
            var t0 = Stopwatch.GetTimestamp();
            try { return IsBlocked(name, target, aliases); }
            finally { policyTicks += Stopwatch.GetTimestamp() - t0; }
        }
        var list = new List<AppEntry>();
        void Add(string name, string target, string source, params string[] aliases)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var lower = name.ToLowerInvariant();
            if (NoiseNames.Any(n => lower.Contains(n, StringComparison.Ordinal))) return;
            var al = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { lower, Simplify(lower) };
            foreach (var a in aliases) al.Add(a.ToLowerInvariant());
            if (Blocked(name, target, al)) return;
            list.Add(new AppEntry(source + ":" + target.ToLowerInvariant(), name, target, al.Where(a => a.Length > 0).ToList(), source));
        }

        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        // P2: the first target that exists on this PC (classic program, packaged alias, or packaged identity), so Paint
        // works on Windows 11 where System32\mspaint.exe may be gone; the controller tries the rest if Windows refuses one.
        foreach (var b in BuiltinApps.All)
            if (BuiltinApps.Targets(b, sys, AliasFolder, File.Exists).FirstOrDefault() is { } first) Add(b.Name, first, "builtin", b.Aliases);
        Add("File Explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "builtin", "explorer", "file explorer", "files");

        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) })
        {
            if (string.IsNullOrEmpty(root)) continue;
            var programs = Path.Combine(root, "Programs");
            if (!Directory.Exists(programs)) continue;
            var e0 = Stopwatch.GetTimestamp();
            var links = Directory.EnumerateFiles(programs, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }).ToList();
            enumTicks += Stopwatch.GetTimestamp() - e0;
            // finding 1 (startup): shortcut targets are read by Windows' own shell-link object, in parallel (each call makes
            // its own object; 2-4 workers); results are then processed one by one in the original order, so the catalogue,
            // its ordering and every launch-policy check are exactly as before.
            var r0 = Stopwatch.GetTimestamp();
            var targets = new string?[links.Count];
            Parallel.For(0, links.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4), CancellationToken = ct },
                i => targets[i] = ShellLink.ResolveTarget(links[i]));
            resolveTicks += Stopwatch.GetTimestamp() - r0;
            for (var li = 0; li < links.Count; li++)
            {
                var lnk = links[li];
                ct.ThrowIfCancellationRequested();
                shortcuts++;
                var target = targets[li];
                var name = Path.GetFileNameWithoutExtension(lnk);
                if (target is not null && Blocked(name, target, [])) continue;
                // the target's file name becomes an alias only when it is a real name ("setup", "launcher" are not)
                var exeName = target is null ? null : Path.GetFileNameWithoutExtension(target);
                var a0 = Stopwatch.GetTimestamp();
                Add(name, lnk, "startmenu", exeName is null || GenericExeNames.Contains(exeName) ? [] : [exeName]);
                addTicks += Stopwatch.GetTimestamp() - a0;
            }
        }

        var p0 = Stopwatch.GetTimestamp();
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
            if (key is null) continue;
            foreach (var exe in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(exe);
                var path = (sub?.GetValue(null) as string)?.Trim('"');
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                var name = Path.GetFileNameWithoutExtension(exe);
                appPaths++;
                Add(name, path, "apppaths", name);
            }
        }
        appPathsTicks = Stopwatch.GetTimestamp() - p0;

        // §7: Store apps (no shortcut files) from shell:AppsFolder, opened by their AppUserModelID
        var packaged = 0;
        foreach (var (name, aumid) in PackagedApps.Filter(WindowsAppController.AppsFolderEntries()))
        {
            Add(name, @"shell:AppsFolder\" + aumid, "packaged", name.ToLowerInvariant());
            packaged++;
        }
        Log.Info("apps", $"{packaged} Store apps listed from the Apps folder");

        // Prefer Start menu entries, then App Paths, de-duplicated by display name.
        var deduped = list
            .GroupBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(a => a.Source switch { "builtin" => 0, "startmenu" => 1, _ => 2 }).First())
            .ToList();
        static double Ms(long ticks) => Math.Round(ticks * 1000.0 / Stopwatch.Frequency, 2);
        var stats = new Dictionary<string, double>
        {
            ["catalog:total"] = Ms(Stopwatch.GetTimestamp() - totalStart),
            ["catalog:startmenu-walk"] = Ms(enumTicks),
            ["catalog:shortcut-resolve"] = Ms(resolveTicks),
            ["catalog:launch-policy"] = Ms(policyTicks),
            ["catalog:add-startmenu"] = Ms(addTicks),
            ["catalog:apppaths"] = Ms(appPathsTicks),
            ["catalog:shortcuts"] = shortcuts,
            ["catalog:apppath-entries"] = appPaths,
        };
        lock (_gate) { _apps = deduped; _builtAt = DateTime.UtcNow; IsReady = true; BuildStats = stats; }
    }, ct);

    public IReadOnlyList<AppEntry> Snapshot() => _apps;

    public AppResolution Resolve(string name)
    {
        if (IsReady && DateTime.UtcNow - _builtAt > TimeSpan.FromMinutes(10)) _ = BuildAsync();
        return ResolveIn(_apps, name);
    }

    internal static AppResolution ResolveIn(IReadOnlyList<AppEntry> apps, string name) =>
        AppResolver.Resolve(apps, name, n => BlockedNames.Contains(n));

    internal static string Simplify(string s) => AppResolver.Simplify(s);

    // ---------------- P4 (owner correction 2026-12-02): when the quick catalogue misses ----------------

    private volatile IReadOnlyList<AppEntry> _extended = [];
    private DateTime _extendedAt = DateTime.MinValue;

    /// <summary>
    /// The catalogue first; when it has no match, the Desktop (user, public and a OneDrive Desktop), installed programs
    /// (Windows' uninstall list: their program file) and a folder the user named. Built on demand, never at start-up
    /// (the start-up time gate), and kept for 10 minutes.
    /// </summary>
    public AppResolution Find(string name, string? folder = null)
    {
        var quick = Resolve(name);
        if (quick.App is not null || quick.Candidates.Count > 0 && folder is null) return quick;
        if (DateTime.UtcNow - _extendedAt > TimeSpan.FromMinutes(10)) RebuildExtended();
        var pool = _apps.Concat(_extended).ToList();
        if (folder is not null && FolderRoot(folder) is { } root)
            pool.AddRange(AppDiscovery.Scan([(root, AppDiscovery.Desktop, 3)], ShellLink.ResolveTarget, IsBlocked));
        var r = ResolveIn(pool, name);
        Log.Info("apps", $"find '{Log.Text(name, 60)}' folder={(folder is null ? "-" : "given")} quick={(quick.App is null ? quick.Candidates.Count + " candidates" : "hit")} wider={(r.App is null ? r.Candidates.Count + " candidates" : r.App.Source)} approximate={r.Approximate}");
        return r;
    }

    private void RebuildExtended()
    {
        var sw = Stopwatch.StartNew();
        var roots = new List<(string, string, int)>();
        foreach (var d in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),             // follows a redirected (OneDrive) Desktop
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } od ? Path.Combine(od, "Desktop") : "",
            Environment.GetEnvironmentVariable("OneDriveConsumer") is { Length: > 0 } oc ? Path.Combine(oc, "Desktop") : "",
            Environment.GetEnvironmentVariable("OneDriveCommercial") is { Length: > 0 } ob ? Path.Combine(ob, "Desktop") : "",
        }.Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            roots.Add((d, AppDiscovery.Desktop, 1));
        var list = AppDiscovery.Scan(roots, ShellLink.ResolveTarget, IsBlocked);
        list.AddRange(InstalledPrograms());
        _extended = list;
        _extendedAt = DateTime.UtcNow;
        Log.Info("apps", $"wider app search built: {list.Count} entries ({list.Count(a => a.Source == AppDiscovery.Desktop)} desktop shortcuts, {list.Count(a => a.Source == AppDiscovery.Portable)} program files, {list.Count(a => a.Source == AppDiscovery.Installed)} installed) in {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>Installed programs from Windows' uninstall list: their display name and main program file (DisplayIcon).</summary>
    private static List<AppEntry> InstalledPrograms()
    {
        var list = new List<AppEntry>();
        foreach (var (hive, path) in new[]
        {
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        })
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var k = key.OpenSubKey(sub);
                if (k?.GetValue("DisplayName") is not string name || name.Length == 0 || k.GetValue("SystemComponent") is 1) continue;
                var icon = (k.GetValue("DisplayIcon") as string ?? "").Split(',')[0].Trim().Trim('"');
                if (!icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(icon)) continue;
                var file = Path.GetFileNameWithoutExtension(icon);
                if (file.Contains("unins", StringComparison.OrdinalIgnoreCase) || file.Contains("setup", StringComparison.OrdinalIgnoreCase) || file.Contains("install", StringComparison.OrdinalIgnoreCase)) continue;
                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name.ToLowerInvariant(), Simplify(name.ToLowerInvariant()) };
                if (!GenericExeNames.Contains(file)) aliases.Add(file.ToLowerInvariant());
                if (IsBlocked(name, icon, aliases)) continue;
                list.Add(new AppEntry(AppDiscovery.Installed + ":" + icon.ToLowerInvariant(), name, icon, aliases.ToList(), AppDiscovery.Installed));
            }
        }
        return list;
    }

    /// <summary>A folder the user named: a known folder word or an existing local path, never a system folder.</summary>
    private static string? FolderRoot(string folder)
    {
        var f = folder.Trim().Trim('"');
        var known = f.ToLowerInvariant() switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            _ => null,
        };
        var path = known ?? (Path.IsPathFullyQualified(f) ? Path.GetFullPath(f) : null);
        if (path is null || !Directory.Exists(path)) return null;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return null;
        return path;
    }
}

/// <summary>Minimal IShellLinkW interop to resolve shortcut targets (read-only).</summary>
internal static class ShellLink
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    public static string? ResolveTarget(string lnkPath)
    {
        try
        {
            var link = (IShellLinkW)new CShellLink();
            try
            {
                ((IPersistFile)link).Load(lnkPath, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, 0, 0x4 /* SLGP_RAWPATH */);
                var p = Environment.ExpandEnvironmentVariables(sb.ToString());
                return p.Length == 0 ? null : p;
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Launches catalog apps and binds the resulting window by process id, process start time and HWND.</summary>
public sealed class WindowsAppController : IAppController
{
    public async Task<WindowIdentity?> LaunchAsync(AppEntry app, TimeSpan waitForWindow, CancellationToken ct)
    {
        var before = Native.TopLevelWindows(IsAppWindow).ToHashSet();
        var hint = ProcessHint(app);
        var builtin = app.Source == "builtin" ? BuiltinApps.Find(app.DisplayName) : null;
        // P2: a builtin app is tried by every target Windows offers (classic, execution alias, packaged identity), in order,
        // so one missing or refused target is not the end; any other app has its one target.
        IReadOnlyList<string> targets = builtin is null ? new[] { app.LaunchTarget }
            : BuiltinApps.Targets(builtin, Environment.GetFolderPath(Environment.SpecialFolder.System), WindowsAppCatalog.AliasFolder, File.Exists).Prepend(app.LaunchTarget).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Process? started = null;
        string? lastError = null;
        var launched = false;
        foreach (var target in targets)
        {
            try
            {
                started = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                launched = true;
                if (!target.Equals(app.LaunchTarget, StringComparison.OrdinalIgnoreCase)) Log.Info("apps", $"{app.DisplayName}: started by its other launch target ({(target.StartsWith("shell:", StringComparison.Ordinal) ? "packaged identity" : "alias")})");
                break;
            }
            catch (System.ComponentModel.Win32Exception ex) { lastError = ex.Message; Log.Warn("apps", $"{app.DisplayName}: one launch target refused ({ex.NativeErrorCode}); trying the next"); }
        }
        if (!launched) throw new InvalidOperationException($"Windows could not start {app.DisplayName}: {lastError}");
        if (app.LaunchTarget.StartsWith("ms-settings:", StringComparison.Ordinal)) hint = "SystemSettings";

        bool Ours(nint h, int? pid) => builtin is not null ? MatchesBuiltin(h, builtin) || pid is { } p && (int)Native.ProcessIdOf(h) == p : Matches(h, hint, app.DisplayName, pid);
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < waitForWindow)
        {
            ct.ThrowIfCancellationRequested();
            var candidates = Native.TopLevelWindows(IsAppWindow).Where(h => !before.Contains(h)).ToList();
            var match = candidates.FirstOrDefault(h => Ours(h, started?.Id));
            if (match != 0) return Identity(match);
            // Single-instance apps (Settings, Calculator) bring their existing window forward instead of a new one:
            // after a short wait, that window counts (it is the app's own, checked by process and title).
            if (sw.Elapsed > TimeSpan.FromSeconds(2.5))
            {
                var again = before.FirstOrDefault(h => Native.IsWindow(h) && Ours(h, null));
                if (again != 0) { Native.ShowWindow(again, 9 /* SW_RESTORE */); Native.SetForegroundWindow(again); return Identity(again); }
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        // Single-instance apps may reuse an existing window: bind it only if it matches the app.
        var existing = Native.TopLevelWindows(IsAppWindow).FirstOrDefault(h => Ours(h, null));
        if (existing != 0) { Native.ShowWindow(existing, 9 /* SW_RESTORE */); Native.SetForegroundWindow(existing); return Identity(existing); }
        return null;
    }

    public Task<bool> IsAliveAsync(WindowIdentity w, CancellationToken ct)
    {
        if (!Native.IsWindow((nint)w.Hwnd) || Native.ProcessIdOf((nint)w.Hwnd) != (uint)w.ProcessId) return Task.FromResult(false);
        try
        {
            using var p = Process.GetProcessById(w.ProcessId);
            return Task.FromResult(!p.HasExited && p.StartTime.ToUniversalTime() == w.ProcessStartUtc);
        }
        catch (Exception) { return Task.FromResult(false); }
    }

    internal static bool IsAppWindow(nint h) => Native.IsWindowVisible(h) && Native.GetWindow(h, Native.GW_OWNER) == 0 && Native.Title(h).Length > 0;

    /// <summary>Every app Windows lists in shell:AppsFolder (name, parsing name), read through the Shell's own
    /// automation object. Read-only; an empty list when the Shell can't be asked.</summary>
    internal static List<(string Name, string Id)> AppsFolderEntries()
    {
        var result = new List<(string, string)>();
        object? shell = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return result;
            shell = Activator.CreateInstance(type);
            dynamic folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
            if (folder is null) return result;
            dynamic items = folder.Items();
            int count = items.Count;
            for (var i = 0; i < Math.Min(count, 2000); i++)
            {
                dynamic item = items.Item(i);
                string? name = item.Name, id = item.Path;
                if (name is not null && id is not null) result.Add((name, id));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidOperationException)
        {
            Log.Warn("apps", "the Apps folder couldn't be read: " + ex.GetType().Name);
        }
        finally { if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); }
        return result;
    }

    private static string? ProcessHint(AppEntry app)
    {
        if (app.LaunchTarget.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;   // packaged: matched by title
        var target = app.LaunchTarget.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShellLink.ResolveTarget(app.LaunchTarget) : app.LaunchTarget;
        return target is null ? null : Path.GetFileNameWithoutExtension(target);
    }

    private static bool MatchesBuiltin(nint h, BuiltinApp app)
    {
        try { using var proc = Process.GetProcessById((int)Native.ProcessIdOf(h)); return BuiltinApps.IsAppWindow(app, proc.ProcessName, Native.Title(h)); }
        catch (Exception) { return false; }
    }

    private static bool Matches(nint h, string? hint, string displayName, int? pid)
    {
        var wpid = (int)Native.ProcessIdOf(h);
        if (pid is { } p && wpid == p) return true;
        string pname;
        try { using var proc = Process.GetProcessById(wpid); pname = proc.ProcessName; } catch (Exception) { return false; }
        if (hint is not null && pname.Equals(hint, StringComparison.OrdinalIgnoreCase)) return true;
        // §7: UWP apps draw inside ApplicationFrameHost: the window title names the app
        if (pname.Equals(BuiltinApps.FrameHost, StringComparison.OrdinalIgnoreCase)) return PackagedApps.FramedTitleMatches(Native.Title(h), displayName);
        // Packaged app stubs (e.g. Windows 11 Notepad) start a different process with the same name.
        var first = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        return pname.Contains(first, StringComparison.OrdinalIgnoreCase);
    }

    internal static WindowIdentity? Identity(nint h)
    {
        var pid = (int)Native.ProcessIdOf(h);
        try
        {
            using var p = Process.GetProcessById(pid);
            return new WindowIdentity(pid, p.StartTime.ToUniversalTime(), h, Native.Title(h), p.ProcessName);
        }
        catch (Exception) { return null; }
    }
}
