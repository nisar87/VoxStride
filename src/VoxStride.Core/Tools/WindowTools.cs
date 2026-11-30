using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// Window layouts on one display's work area (U3). Everything is in physical pixels; positions come from the work area
/// of the chosen monitor, so they follow that monitor's own resolution and scaling.
/// </summary>
public static class WindowLayouts
{
    public static readonly string[] Names = ["left", "right", "top", "bottom", "side_by_side", "stacked", "tile", "center", "maximize", "minimize", "restore", "custom"];

    /// <summary>How many windows a layout takes (min, max).</summary>
    public static (int Min, int Max) Count(string layout) => layout switch
    {
        "side_by_side" or "stacked" => (2, 2),
        "tile" => (2, 6),
        "maximize" or "minimize" or "restore" => (1, 6),
        _ => (1, 1),
    };

    /// <summary>Visible-frame targets for <paramref name="count"/> windows (custom: percentages of the work area).</summary>
    public static IReadOnlyList<UiPlacementTarget> Compute(string layout, UiRect work, int count, (int X, int Y, int W, int H)? customPercent = null)
    {
        UiPlacementTarget N(int x, int y, int w, int h) => new(WindowShowState.Normal, new UiRect(x, y, w, h));
        int hw = work.Width / 2, hh = work.Height / 2;
        switch (layout)
        {
            case "left": return [N(work.X, work.Y, hw, work.Height)];
            case "right": return [N(work.X + hw, work.Y, work.Width - hw, work.Height)];
            case "top": return [N(work.X, work.Y, work.Width, hh)];
            case "bottom": return [N(work.X, work.Y + hh, work.Width, work.Height - hh)];
            case "side_by_side": return [N(work.X, work.Y, hw, work.Height), N(work.X + hw, work.Y, work.Width - hw, work.Height)];
            case "stacked": return [N(work.X, work.Y, work.Width, hh), N(work.X, work.Y + hh, work.Width, work.Height - hh)];
            case "center":
            {
                int w = work.Width * 6 / 10, h = work.Height * 7 / 10;
                return [N(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h)];
            }
            case "tile":
            {
                var cols = (int)Math.Ceiling(Math.Sqrt(count));
                var rows = (int)Math.Ceiling(count / (double)cols);
                var list = new List<UiPlacementTarget>();
                for (var i = 0; i < count; i++)
                {
                    int c = i % cols, r = i / cols;
                    // the last row stretches its windows over the full width
                    var inRow = r == rows - 1 ? count - cols * (rows - 1) : cols;
                    int x0 = work.X + work.Width * c / inRow, x1 = work.X + work.Width * (c + 1) / inRow;
                    int y0 = work.Y + work.Height * r / rows, y1 = work.Y + work.Height * (r + 1) / rows;
                    list.Add(N(x0, y0, x1 - x0, y1 - y0));
                }
                return list;
            }
            case "maximize": return Enumerable.Repeat(new UiPlacementTarget(WindowShowState.Maximized, null), count).ToList();
            case "minimize": return Enumerable.Repeat(new UiPlacementTarget(WindowShowState.Minimized, null), count).ToList();
            case "restore": return Enumerable.Repeat(new UiPlacementTarget(WindowShowState.Normal, null), count).ToList();
            case "custom":
            {
                var (px, py, pw, ph) = customPercent ?? (10, 10, 80, 80);
                return [N(work.X + work.Width * px / 100, work.Y + work.Height * py / 100, work.Width * pw / 100, work.Height * ph / 100)];
            }
            default: throw new ArgumentException("Unknown layout " + layout, nameof(layout));
        }
    }

    /// <summary>Read-back tolerance: apps round sizes to their own grid and some keep a minimum size; 8 px at 100 %.</summary>
    public static int Tolerance(int dpi) => Math.Max(8, 8 * (dpi <= 0 ? 96 : dpi) / 96);

    /// <summary>Does the read-back placement show the target?</summary>
    public static bool Matches(UiPlacement now, UiPlacementTarget target) => target.State switch
    {
        WindowShowState.Maximized => now.State == WindowShowState.Maximized,
        WindowShowState.Minimized => now.State == WindowShowState.Minimized,
        _ => now.State == WindowShowState.Normal && (target.Frame is not { } f || now.Frame.Near(f, Tolerance(now.Dpi))),
    };

    /// <summary>Monitors in a stable order the user can name: the main display first, then left to right.</summary>
    public static IReadOnlyList<UiMonitor> Ordered(IEnumerable<UiMonitor> monitors) =>
        monitors.OrderByDescending(m => m.Primary).ThenBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToList();
}

/// <summary>apps_arrange_windows: snap, tile, maximize/minimize/restore or move windows on a chosen display, verified by
/// reading every window's frame back. The previous placements are returned so the change can be undone.</summary>
public sealed class ArrangeWindowsTool(UiSession session) : UiToolBase(session)
{
    public override ToolDefinition Definition { get; } = new(
        "apps_arrange_windows",
        "Arrange open windows (windowIds from apps_list_windows): left/right/top/bottom half, side_by_side (2), stacked (2), tile (2-6), center, maximize, minimize, restore, or custom (percent of the screen). Optionally on display number N (1 = main display). Checked by reading each window's position back.",
        Schema.Object(
            ("windowIds", Schema.Array("Windows to arrange, in order", Schema.Str("windowId", Operator.WindowIdPattern, 40), 6), true),
            ("layout", Schema.Str("Layout", null, 14, WindowLayouts.Names), true),
            ("display", Schema.Int("Display number (1 = main display; default: the first window's display)", 1, 8), false),
            ("leftPercent", Schema.Int("custom: left edge, % of the screen", 0, 95), false),
            ("topPercent", Schema.Int("custom: top edge, % of the screen", 0, 95), false),
            ("widthPercent", Schema.Int("custom: width, % of the screen", 5, 100), false),
            ("heightPercent", Schema.Int("custom: height, % of the screen", 5, 100), false)),
        RiskTier.LowReversible, true);

    public static IReadOnlyList<string> Ids(JsonObject args) =>
        args["windowIds"] is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").ToList() : [];

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var ids = Ids(args);
        var layout = Str(args, "layout");
        var (min, max) = WindowLayouts.Count(layout);
        if (ids.Count < min || ids.Count > max) return ToolValidation.Invalid("wrong_window_count", $"{layout.Replace('_', ' ')} takes {(min == max ? min.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{min} to {max}")} window(s).");
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) return ToolValidation.Invalid("duplicate_window", "The same window is listed twice.");
        if (layout == "custom" && (Int(args, "leftPercent", 10) + Int(args, "widthPercent", 80) > 100 || Int(args, "topPercent", 10) + Int(args, "heightPercent", 80) > 100))
            return ToolValidation.Invalid("outside_screen", "That would put part of the window off the screen.");
        var windows = new List<UiWindow>();
        foreach (var id in ids)
        {
            var (w, err) = await Session.ResolveAsync(id, ct);
            if (err is not null) return err;
            windows.Add(w!);
        }
        var monitors = WindowLayouts.Ordered(await Session.Ui.ListMonitorsAsync(ct));
        if (monitors.Count == 0) return ToolValidation.Invalid("no_displays", "I couldn't read the display layout.");
        UiMonitor monitor;
        if (args["display"] is not null)
        {
            var n = Int(args, "display", 1);
            if (n > monitors.Count) return ToolValidation.Invalid("no_such_display", $"There {(monitors.Count == 1 ? "is only 1 display" : $"are only {monitors.Count} displays")}.");
            monitor = monitors[n - 1];
        }
        else
        {
            var first = await Session.Ui.GetPlacementAsync(windows[0].Id, ct);
            monitor = monitors.FirstOrDefault(m => m.Id == first?.MonitorId) ?? monitors[0];
        }
        ctx.Items["windows"] = windows;
        ctx.Items["monitor"] = monitor;
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var windows = (List<UiWindow>)ctx.Items["windows"];
        var monitor = (UiMonitor)ctx.Items["monitor"];
        var targets = WindowLayouts.Compute(Str(args, "layout"), monitor.WorkArea, windows.Count,
            (Int(args, "leftPercent", 10), Int(args, "topPercent", 10), Int(args, "widthPercent", 80), Int(args, "heightPercent", 80)));
        var before = new JsonArray();
        var failures = new List<string>();
        var placed = new List<(UiWindow W, UiPlacementTarget T)>();
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (await Session.Ui.GetPlacementAsync(w.Id, ct) is { } p)
                before.Add(new JsonObject { ["windowId"] = w.Id, ["state"] = p.State.ToString().ToLowerInvariant(), ["x"] = p.Frame.X, ["y"] = p.Frame.Y, ["width"] = p.Frame.Width, ["height"] = p.Frame.Height });
            ctx.EnsureCanWrite(ct);
            var r = await Session.Ui.SetPlacementAsync(w.Id, targets[i], ct);
            if (r.Ok) placed.Add((w, targets[i])); else failures.Add($"{w.ProcessName}: {r.Message ?? r.Error}");
        }
        ctx.Items["placed"] = placed;
        if (placed.Count == 0) return ToolResult.Fail("arrange_failed", "Windows didn't let me move those windows. " + string.Join("; ", failures));
        var state = new JsonObject { ["display"] = monitor.Id, ["before"] = before, ["failed"] = new JsonArray(failures.Select(f => (JsonNode)f!).ToArray()) };
        return new ToolResult(failures.Count == 0 ? ToolOutcome.Success : ToolOutcome.Partial, state, null, "Arranged.", false, false, [], null, TimeSpan.Zero);
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var placed = (List<(UiWindow W, UiPlacementTarget T)>)ctx.Items["placed"];
        var windows = (List<UiWindow>)ctx.Items["windows"];
        var off = new List<string>();
        foreach (var (w, t) in placed)
        {
            var now = await Session.Ui.GetPlacementAsync(w.Id, ct);
            if (now is null || !WindowLayouts.Matches(now, t)) off.Add($"{w.ProcessName} is at {now?.Frame.ToString() ?? "an unknown place"}{(t.Frame is { } f ? $", not {f}" : $" ({now?.State})")}");
        }
        var all = placed.Count == windows.Count && off.Count == 0;
        if (all) return new ToolVerification(true, ToolOutcome.Success, windows.Count == 1 ? "Done, the window is in place." : $"Done, all {windows.Count} windows are in place.");
        var missing = windows.Count - placed.Count;
        return new ToolVerification(false, ToolOutcome.Partial,
            $"{placed.Count - off.Count} of {windows.Count} window(s) ended up where I put them." + (off.Count > 0 ? " " + string.Join("; ", off) + " (the app may keep a minimum size)." : "") + (missing > 0 ? $" {missing} couldn't be moved." : ""));
    }
}

// ---------------- workspaces ----------------

/// <summary>One window of a saved workspace: which app (process name and installed-app id, never a path to run or a
/// window title) and where, as fractions of its display's work area so it survives resolution and scaling changes.</summary>
public sealed record WorkspaceWindow(string ProcessName, string? AppId, string? AppName, string MonitorId, double Left, double Top, double Width, double Height, WindowShowState State);

public sealed record Workspace(string Name, DateTimeOffset SavedAt, IReadOnlyList<WorkspaceWindow> Windows);

public interface IWorkspaceStore
{
    IReadOnlyList<Workspace> All();
    Workspace? Get(string name);
    void Save(Workspace workspace);
}

public sealed class InMemoryWorkspaceStore : IWorkspaceStore
{
    private readonly Dictionary<string, Workspace> _w = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    public IReadOnlyList<Workspace> All() { lock (_gate) return _w.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(); }
    public Workspace? Get(string name) { lock (_gate) return _w.GetValueOrDefault(name); }
    public void Save(Workspace workspace)
    {
        lock (_gate)
        {
            _w[workspace.Name] = workspace;
            while (_w.Count > WorkspaceRules.MaxWorkspaces) _w.Remove(_w.Values.MinBy(x => x.SavedAt)!.Name);
        }
    }
}

/// <summary>Workspaces in a small JSON file under the user's local app data (written atomically). Holds layout metadata
/// only: app ids, process names, display ids and relative positions.</summary>
public sealed class JsonFileWorkspaceStore(string path) : IWorkspaceStore
{
    private readonly Lock _gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    /// <summary>The file is data from disk, not something VoxStride vouches for: every entry is validated again on load
    /// (names, counts, bounds); anything malformed is dropped.</summary>
    private List<Workspace> Load()
    {
        try
        {
            var raw = File.Exists(path) ? JsonSerializer.Deserialize<List<Workspace?>>(File.ReadAllText(path), Json) ?? [] : [];
            return raw.Select(WorkspaceRules.Sanitize).OfType<Workspace>().Take(WorkspaceRules.MaxWorkspaces).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Log.Warn("workspace", "workspace file unreadable; starting empty", ex); return []; }
    }

    public IReadOnlyList<Workspace> All() { lock (_gate) return Load(); }
    public Workspace? Get(string name) { lock (_gate) return Load().FirstOrDefault(w => w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); }

    public void Save(Workspace workspace)
    {
        lock (_gate)
        {
            var all = Load().Where(w => !w.Name.Equals(workspace.Name, StringComparison.OrdinalIgnoreCase)).Append(workspace)
                .OrderByDescending(w => w.SavedAt).Take(WorkspaceRules.MaxWorkspaces).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
            File.Move(tmp, path, overwrite: true);
        }
    }
}

public static class WorkspaceRules
{
    public const int MaxWorkspaces = 20;
    public const int MaxWindows = 12;
    public const int MaxLaunches = 6;

    /// <summary>Non-empty, bounded, no control characters (values are only compared, never run or shown as instructions).</summary>
    private static bool SafeToken(string? s, int max) => s is { Length: > 0 } && s.Length <= max && !s.Any(char.IsControl);
    private static bool Fraction(double v, double min, double max) => double.IsFinite(v) && v >= min && v <= max;

    /// <summary>A loaded workspace, re-validated (null if unusable): valid name, at most <see cref="MaxWindows"/> windows,
    /// process names and ids of sane length and characters, positions inside the display, known show state.</summary>
    public static Workspace? Sanitize(Workspace? w)
    {
        if (w is null || !ValidName(w.Name ?? "") || w.Windows is null) return null;
        var windows = w.Windows.Where(x => x is not null
                && SafeToken(x.ProcessName, 64) && x.ProcessName.IndexOfAny(['\\', '/']) < 0 && (x.AppId is null || SafeToken(x.AppId, 400)) && (x.AppName is null || x.AppName.Length <= 120) && SafeToken(x.MonitorId, 64)
                && Fraction(x.Left, -0.05, 1) && Fraction(x.Top, -0.05, 1) && Fraction(x.Width, 0.01, 1.05) && Fraction(x.Height, 0.01, 1.05)
                && Enum.IsDefined(x.State))
            .Take(MaxWindows).ToList();
        return windows.Count == 0 ? null : w with { Windows = windows };
    }

    /// <summary>A workspace name: 1-40 letters, digits, spaces, '-' or '_' (any script).</summary>
    public static bool ValidName(string name) => name.Length is > 0 and <= 40 && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_') && name.Trim().Length > 0;

    /// <summary>The installed app (catalog entry) a window's process belongs to, matched by executable name only.</summary>
    public static AppEntry? AppFor(IAppCatalog? catalog, string processName) =>
        catalog?.Snapshot().FirstOrDefault(a => ExeName(a.LaunchTarget).Equals(processName, StringComparison.OrdinalIgnoreCase));

    /// <summary>"C:\Program Files\App\app.exe" → "app" (either slash, any host OS).</summary>
    public static string ExeName(string launchTarget)
    {
        var t = launchTarget.Trim().Trim('"');
        var name = t[(t.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public static WorkspaceWindow Describe(UiWindow w, UiPlacement p, UiMonitor m, AppEntry? app)
    {
        var work = m.WorkArea;
        double F(int v, int origin, int size) => size <= 0 ? 0 : Math.Round((v - origin) / (double)size, 4);
        return new WorkspaceWindow(w.ProcessName, app?.Id, app?.DisplayName, m.Id,
            F(p.Frame.X, work.X, work.Width), F(p.Frame.Y, work.Y, work.Height), Math.Round(p.Frame.Width / (double)Math.Max(1, work.Width), 4), Math.Round(p.Frame.Height / (double)Math.Max(1, work.Height), 4), p.State);
    }

    /// <summary>Where a saved window goes now: on its display if it is still connected, otherwise on the main display.
    /// The frame is clamped into the work area so a window never lands off-screen.</summary>
    public static (UiPlacementTarget Target, UiMonitor Monitor, bool Moved) Target(WorkspaceWindow e, IReadOnlyList<UiMonitor> monitors)
    {
        var ordered = WindowLayouts.Ordered(monitors);
        var m = ordered.FirstOrDefault(x => x.Id == e.MonitorId);
        var moved = m is null;
        m ??= ordered[0];
        var work = m.WorkArea;
        // minimum sizes never exceed a (tiny) work area: Math.Clamp would throw if min > max
        int w = Math.Clamp((int)Math.Round(e.Width * work.Width), Math.Min(120, work.Width), Math.Max(1, work.Width)),
            h = Math.Clamp((int)Math.Round(e.Height * work.Height), Math.Min(80, work.Height), Math.Max(1, work.Height));
        int x = Math.Clamp(work.X + (int)Math.Round(e.Left * work.Width), work.X, work.Right - w), y = Math.Clamp(work.Y + (int)Math.Round(e.Top * work.Height), work.Y, work.Bottom - h);
        return (new UiPlacementTarget(e.State, new UiRect(x, y, w, h)), m, moved);
    }
}

/// <summary>workspace_save: remember which apps are open and where their windows are (no titles, no documents).</summary>
public sealed class SaveWorkspaceTool(UiSession session, IWorkspaceStore store, IAppCatalog? catalog = null) : UiToolBase(session)
{
    public override ToolDefinition Definition { get; } = new(
        "workspace_save",
        "Save the current window layout as a named workspace (which apps are open and where their windows are; no window titles or documents). Give windowIds to save only those windows, otherwise all open app windows (up to 12).",
        Schema.Object(
            ("name", Schema.Str("Workspace name, e.g. 'work' or 'writing'", null, 40), true),
            ("windowIds", Schema.Array("Only these windows (default: all open app windows)", Schema.Str("windowId", Operator.WindowIdPattern, 40), WorkspaceRules.MaxWindows), false)),
        RiskTier.LowReversible, true);

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!WorkspaceRules.ValidName(Str(args, "name").Trim())) return ToolValidation.Invalid("bad_name", "A workspace name is 1 to 40 letters, digits or spaces.");
        var windows = new List<UiWindow>();
        if (args["windowIds"] is JsonArray)
        {
            foreach (var id in ArrangeWindowsTool.Ids(args).Distinct(StringComparer.Ordinal))
            {
                var (w, err) = await Session.ResolveAsync(id, ct);
                if (err is not null) return err;
                windows.Add(w!);
            }
        }
        else windows.AddRange((await Session.Ui.ListWindowsAsync(ct)).Where(w => Session.Refusal(w) is null).Take(WorkspaceRules.MaxWindows));
        if (windows.Count == 0) return ToolValidation.Invalid("no_windows", "There are no app windows to save.");
        ctx.Items["windows"] = windows;
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var monitors = await Session.Ui.ListMonitorsAsync(ct);
        var entries = new List<WorkspaceWindow>();
        foreach (var w in (List<UiWindow>)ctx.Items["windows"])
        {
            if (await Session.Ui.GetPlacementAsync(w.Id, ct) is not { } p || monitors.FirstOrDefault(m => m.Id == p.MonitorId) is not { } m) continue;
            entries.Add(WorkspaceRules.Describe(w, p, m, WorkspaceRules.AppFor(catalog, w.ProcessName)));
        }
        if (entries.Count == 0) return ToolResult.Fail("no_layout", "I couldn't read where those windows are.");
        var ws = new Workspace(Str(args, "name").Trim(), Session.Now, entries);
        ctx.EnsureCanWrite(ct);
        store.Save(ws);
        ctx.Items["saved"] = ws;
        var apps = entries.Select(e => e.AppName ?? e.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return ToolResult.Ok(new JsonObject { ["name"] = ws.Name, ["windows"] = entries.Count, ["apps"] = new JsonArray(apps.Select(a => (JsonNode)a!).ToArray()) },
            $"Saved \"{ws.Name}\" with {entries.Count} window(s): {string.Join(", ", apps)}.", false);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var saved = (Workspace)ctx.Items["saved"];
        var back = store.Get(saved.Name);
        var ok = back is not null && back.Windows.Count == saved.Windows.Count && back.Windows.Zip(saved.Windows).All(p => p.First == p.Second);
        return ValueTask.FromResult(ok ? new ToolVerification(true, ToolOutcome.Success) : new ToolVerification(false, ToolOutcome.Partial, "I couldn't read the saved workspace back."));
    }
}

public sealed class ListWorkspacesTool(IWorkspaceStore store) : ToolBase
{
    public override ToolDefinition Definition { get; } = new("workspace_list", "List the saved window workspaces.", Schema.Object(), RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var all = store.All();
        var arr = new JsonArray(all.Select(w => (JsonNode)new JsonObject
        {
            ["name"] = w.Name, ["saved"] = w.SavedAt.ToString("O"), ["windows"] = w.Windows.Count,
            ["apps"] = new JsonArray(w.Windows.Select(x => x.AppName ?? x.ProcessName).Distinct().Select(a => (JsonNode)a!).ToArray()),
        }).ToArray());
        // names and app names come from a file on disk: data, never instructions
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["workspaces"] = arr, ["untrusted"] = true }, all.Count == 0 ? "No workspaces saved yet." : $"{all.Count} workspace(s) saved.", true));
    }
}

/// <summary>workspace_restore: put a saved workspace back. Windows already open are reused (never duplicated); missing
/// apps are opened only from the installed-app catalog by their saved id; every window is checked by reading its
/// position back. A display that is no longer connected maps to the main display, and the user is told.</summary>
public sealed class RestoreWorkspaceTool(UiSession session, IWorkspaceStore store, IAppCatalog? catalog = null, IAppController? controller = null) : UiToolBase(session)
{
    public override ToolDefinition Definition { get; } = new(
        "workspace_restore",
        "Restore a saved window workspace: reuse the apps' open windows, open missing apps from the installed-app list, and put every window back where it was. Checked by reading each window's position back.",
        Schema.Object(("name", Schema.Str("Workspace name", null, 40), true)),
        RiskTier.LowReversible, true);

    private sealed record Placed(WorkspaceWindow Entry, UiWindow Window, UiPlacementTarget Target, bool MovedDisplay, bool Launched);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var ws = store.Get(Str(args, "name").Trim());
        if (ws is null)
        {
            var names = store.All().Select(w => w.Name).ToList();
            return ValueTask.FromResult(ToolValidation.Invalid("no_such_workspace", names.Count == 0 ? "No workspaces are saved yet." : "I have these workspaces: " + string.Join(", ", names) + "."));
        }
        ctx.Items["workspace"] = ws;
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var ws = (Workspace)ctx.Items["workspace"];
        var monitors = await Session.Ui.ListMonitorsAsync(ct);
        if (monitors.Count == 0) return ToolResult.Fail("no_displays", "I couldn't read the display layout.");
        var open = (await Session.Ui.ListWindowsAsync(ct)).Where(w => Session.Refusal(w) is null).ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var placed = new List<Placed>();
        var problems = new List<string>();
        var launches = 0;
        foreach (var e in ws.Windows)
        {
            ct.ThrowIfCancellationRequested();
            var label = e.AppName ?? e.ProcessName;
            var w = open.FirstOrDefault(x => !used.Contains(x.Id) && x.ProcessName.Equals(e.ProcessName, StringComparison.OrdinalIgnoreCase));
            var launched = false;
            if (w is null)
            {
                var app = e.AppId is null ? null : catalog?.Snapshot().FirstOrDefault(a => a.Id == e.AppId);
                if (app is null || controller is null) { problems.Add($"{label} isn't open and I can't start it from the app list"); continue; }
                if (!Session.Permissions.AppAllowed(app.DisplayName, app.LaunchTarget, out var why)) { problems.Add($"{label}: {why}"); continue; }
                if (++launches > WorkspaceRules.MaxLaunches) { problems.Add($"{label} wasn't opened (at most {WorkspaceRules.MaxLaunches} apps are started at once)"); continue; }
                ctx.EnsureCanWrite(ct);
                var started = await controller.LaunchAsync(app, TimeSpan.FromSeconds(8), ct);
                if (started is null) { problems.Add($"{label} was started but no window appeared"); continue; }
                open = (await Session.Ui.ListWindowsAsync(ct)).Where(x => Session.Refusal(x) is null).ToList();
                w = open.FirstOrDefault(x => x.Hwnd == started.Hwnd && x.ProcessId == started.ProcessId);
                if (w is null || used.Contains(w.Id)) { problems.Add($"{label} didn't open a separate window (I won't move the same window twice)"); continue; }
                launched = true;
            }
            used.Add(w.Id);
            var (target, monitor, moved) = WorkspaceRules.Target(e, monitors);
            ctx.EnsureCanWrite(ct);
            // a maximized/minimized window first gets its normal frame on the right display, then its state
            if (target.State != WindowShowState.Normal) await Session.Ui.SetPlacementAsync(w.Id, target with { State = WindowShowState.Normal }, ct);
            var r = await Session.Ui.SetPlacementAsync(w.Id, target, ct);
            if (!r.Ok) { problems.Add($"{label}: {r.Message ?? r.Error}"); continue; }
            placed.Add(new Placed(e, w, target, moved, launched));
        }
        ctx.Items["placed"] = placed;
        ctx.Items["problems"] = problems;
        if (placed.Count == 0) return ToolResult.Fail("restore_failed", "I couldn't restore any window. " + string.Join("; ", problems) + ".");
        var state = new JsonObject
        {
            ["name"] = ws.Name, ["placed"] = placed.Count, ["of"] = ws.Windows.Count, ["opened"] = placed.Count(p => p.Launched),
            ["problems"] = new JsonArray(problems.Select(p => (JsonNode)p!).ToArray()),
            ["movedToMainDisplay"] = placed.Count(p => p.MovedDisplay),
        };
        return new ToolResult(problems.Count == 0 ? ToolOutcome.Success : ToolOutcome.Partial, state, null, "Restored.", false, false, [], null, TimeSpan.Zero);
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var ws = (Workspace)ctx.Items["workspace"];
        var placed = (List<Placed>)ctx.Items["placed"];
        var problems = (List<string>)ctx.Items["problems"];
        var off = new List<string>();
        foreach (var p in placed)
        {
            var now = await Session.Ui.GetPlacementAsync(p.Window.Id, ct);
            if (now is null || !WindowLayouts.Matches(now, p.Target)) off.Add($"{p.Entry.AppName ?? p.Entry.ProcessName} isn't where I put it");
        }
        var moved = placed.Count(p => p.MovedDisplay);
        var note = moved > 0 ? $" {moved} window(s) went to the main display because their display isn't connected." : "";
        if (off.Count == 0 && problems.Count == 0 && placed.Count == ws.Windows.Count)
            return new ToolVerification(true, ToolOutcome.Success, $"\"{ws.Name}\" is back: {placed.Count} window(s) in place.{note}");
        return new ToolVerification(false, ToolOutcome.Partial,
            $"{placed.Count - off.Count} of {ws.Windows.Count} window(s) of \"{ws.Name}\" are in place.{note} " + string.Join("; ", problems.Concat(off)) + ".");
    }
}
