namespace VoxStride.Core.Tools;

/// <summary>A Windows app VoxStride always knows, with every way Windows may provide it.</summary>
/// <param name="Exe">Program file name in System32 (classic) and the App Execution Alias name (packaged).</param>
/// <param name="Aumid">Packaged app identity (Application User Model ID), opened through shell:AppsFolder.</param>
/// <param name="Processes">Process names its window may belong to (a classic stub may start the packaged app).</param>
public sealed record BuiltinApp(string Name, string Exe, string? Aumid, string[] Processes, string[] Aliases);

/// <summary>
/// P2 (owner report 2026-12-04: "Open MS Paint" gave a generic technical error, "open computer settings" did nothing).
/// On Windows 11, Paint, Notepad and Calculator are packaged (Store) apps: System32\mspaint.exe may not exist, and
/// Calculator and Settings draw their windows inside ApplicationFrameHost, so a check by process name never saw them.
/// This decides, without touching Windows, which launch targets to try in order and whether a window is the app's.
/// </summary>
public static class BuiltinApps
{
    public const string FrameHost = "ApplicationFrameHost";

    public static readonly IReadOnlyList<BuiltinApp> All =
    [
        new("Notepad", "notepad.exe", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", ["notepad"], ["notepad", "note pad"]),
        new("Calculator", "calc.exe", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ["calc", "calculatorapp", "calculator"], ["calculator", "calc"]),
        new("Paint", "mspaint.exe", "Microsoft.Paint_8wekyb3d8bbwe!App", ["mspaint", "paintapp"],
            ["paint", "ms paint", "mspaint", "paint app", "drawing app", "drawing application", "drawing program"]),
        new("Settings", "", null, ["systemsettings"],
            ["settings", "windows settings", "setting"]),
    ];

    public static BuiltinApp? Find(string displayName) =>
        All.FirstOrDefault(b => b.Name.Equals(displayName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Launch targets in the order to try: the classic program, the packaged app's execution alias, its AUMID
    /// through shell:AppsFolder (Windows' documented way to start a packaged app by identity). Settings uses its URI.</summary>
    public static IReadOnlyList<string> Targets(BuiltinApp app, string system32, string? aliasFolder, Func<string, bool> exists)
    {
        if (app.Name == "Settings") return ["ms-settings:"];
        var list = new List<string>();
        var classic = Path.Combine(system32, app.Exe);
        if (exists(classic)) list.Add(classic);
        if (aliasFolder is { Length: > 0 } && Path.Combine(aliasFolder, app.Exe) is var alias && exists(alias)) list.Add(alias);
        if (app.Aumid is { } id) list.Add(@"shell:AppsFolder\" + id);
        return list;
    }

    /// <summary>Whether a top-level window (its process and title) belongs to the app. Packaged apps such as Settings and
    /// Calculator are framed by ApplicationFrameHost: their window title names the app.</summary>
    public static bool IsAppWindow(BuiltinApp app, string processName, string title)
    {
        if (app.Processes.Contains(processName, StringComparer.OrdinalIgnoreCase)) return true;
        if (!processName.Equals(FrameHost, StringComparison.OrdinalIgnoreCase)) return false;
        var t = title.Trim();
        return t.Equals(app.Name, StringComparison.OrdinalIgnoreCase)
            || t.EndsWith(" - " + app.Name, StringComparison.OrdinalIgnoreCase)
            || t.StartsWith(app.Name + " - ", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// §7 (2026-12-04): Store (packaged) apps such as Photos, WhatsApp or Spotify have no Start-menu shortcut file, so they
/// were never discovered. Windows lists every app in shell:AppsFolder with its AppUserModelID; this keeps the packaged
/// ones (an id like "Publisher.App_hash!App") and drops system entries the user never means.
/// </summary>
public static class PackagedApps
{
    private static readonly string[] Hidden = ["windows.immersivecontrolpanel", "microsoft.windows.shell", "microsoft.aad.brokerplugin", "microsoft.windows.cloudexperiencehost", "microsoft.windows.oobe", "microsoft.windowsappruntime", "microsoft.ui.xaml"];

    /// <summary>True for a packaged AUMID (family name, '!', app id) and not a path, URL or classic app id.</summary>
    public static bool IsAumid(string id) =>
        id.Length is > 3 and < 300 && id.IndexOf('!') is var bang && bang > 0 && bang < id.Length - 1
        && !id.Contains('\\') && !id.Contains('/') && !id.Contains(':') && id[..bang].Contains('_');

    /// <summary>Apps from shell:AppsFolder (display name, parsing name) worth offering: packaged, named, not hidden,
    /// one entry per display name.</summary>
    public static IReadOnlyList<(string Name, string Aumid)> Filter(IEnumerable<(string Name, string Id)> apps) =>
        apps.Where(a => !string.IsNullOrWhiteSpace(a.Name) && a.Name.Length <= 80 && IsAumid(a.Id)
                        && !Hidden.Any(h => a.Id.StartsWith(h, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(a => a.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.First().Id))
            .ToList();

    /// <summary>Whether a window framed by ApplicationFrameHost (UWP apps) belongs to an app by its title.</summary>
    public static bool FramedTitleMatches(string title, string displayName)
    {
        var t = title.Trim();
        return t.Length > 0 && (t.Equals(displayName, StringComparison.OrdinalIgnoreCase)
            || t.EndsWith(" - " + displayName, StringComparison.OrdinalIgnoreCase) || t.EndsWith(" – " + displayName, StringComparison.OrdinalIgnoreCase)
            || t.StartsWith(displayName + " - ", StringComparison.OrdinalIgnoreCase));
    }
}
