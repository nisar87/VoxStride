using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>The desktop wallpaper through Windows' own interface (IDesktopWallpaper), per monitor or all of them.</summary>
public interface IWallpaperService
{
    /// <summary>Number of monitors Windows reports for wallpapers.</summary>
    int MonitorCount { get; }
    /// <summary>The wallpaper file of one monitor (0-based), or of all when <paramref name="monitor"/> is null and they share one;
    /// null when there is none or they differ.</summary>
    string? Get(int? monitor);
    /// <summary>Sets the wallpaper of one monitor, or all when null. Throws when Windows refuses.</summary>
    void Set(string path, int? monitor);
}

/// <summary>
/// P2 (owner report 2026-12-04: "change Windows wallpaper" did not work: there was no wallpaper capability at all).
/// Sets a picture the user chose (inside the folders VoxStride may use) as the wallpaper, checks it by reading the
/// wallpaper back, and remembers the previous one so "put my old wallpaper back" works in this session.
/// </summary>
public sealed class SetWallpaperTool(FileScope scope, IWallpaperService wallpapers) : ToolBase
{
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp"];
    public const long MaxBytes = 60L * 1024 * 1024;
    private readonly object _gate = new();
    private readonly Dictionary<int, string> _previous = [];   // per monitor (-1 = all), the wallpaper before VoxStride's first change

    public override ToolDefinition Definition { get; } = new(
        "desktop_set_wallpaper",
        "Set the desktop wallpaper to a picture file the user named (JPG, PNG or BMP inside an allowed folder such as Pictures, Desktop or Downloads), " +
        "on all monitors or one (monitor 1, 2…). restore=true puts back the wallpaper that was there before VoxStride changed it. " +
        "If the user didn't say which picture, ask (or list their pictures with files_search); never pick one yourself.",
        Schema.Object(
            ("path", Schema.Str("The picture, e.g. Pictures\\beach.jpg or a full path", null, 400), false),
            ("monitor", Schema.Int("Monitor number, 1 = first; omit for all monitors", 1, 16), false),
            ("restore", Schema.Bool("true = put back the previous wallpaper"), false)),
        RiskTier.LowReversible, true);

    private static int Key(int? monitor) => monitor ?? -1;
    private static int? Monitor(ToolContext ctx) => ctx.Items["monitor"] is int m && m >= 0 ? m : null;

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        int? monitor = args["monitor"] is JsonValue ? Int(args, "monitor", 1) - 1 : null;
        if (monitor is { } m && (m < 0 || m >= Math.Max(1, wallpapers.MonitorCount)))
            return Done(ToolValidation.Invalid("no_such_monitor", $"There is no monitor {m + 1}; I can see {wallpapers.MonitorCount}."));
        ctx.Items["monitor"] = monitor ?? -1;   // -1 = all monitors
        if (Bool(args, "restore", false))
        {
            string? old;
            lock (_gate) if (!_previous.TryGetValue(Key(monitor), out old)) _previous.TryGetValue(-1, out old);
            if (old is null || !File.Exists(old))
                return Done(ToolValidation.Invalid("nothing_to_restore", old is null
                    ? "I haven't changed the wallpaper in this session, so there's nothing of mine to undo."
                    : "The previous wallpaper's picture file is no longer there."));
            ctx.Items["path"] = old;
            return Done(ToolValidation.Valid());
        }
        var given = Str(args, "path");
        if (given.Trim().Length == 0) return Done(ToolValidation.Invalid("picture_required", "Which picture should be the wallpaper? Tell me its name or folder."));
        if (!scope.TryResolve(given, out var path, out var err)) return Done(ToolValidation.Invalid("path_not_allowed", err));
        if (!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            return Done(ToolValidation.Invalid("not_a_picture", "Wallpapers must be JPG, PNG or BMP pictures."));
        var info = new FileInfo(path);
        if (!info.Exists) return Done(ToolValidation.Invalid("file_not_found", $"I can't find {Path.GetFileName(path)}."));
        if (info.Length is 0 or > MaxBytes) return Done(ToolValidation.Invalid("bad_size", "That picture is empty or too large for a wallpaper."));
        ctx.Items["path"] = path;
        return Done(ToolValidation.Valid());
    }

    private static ValueTask<ToolValidation> Done(ToolValidation v) => ValueTask.FromResult(v);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var path = (string)ctx.Items["path"];
        var monitor = Monitor(ctx);
        var restore = Bool(args, "restore", false);
        ctx.EnsureCanWrite(ct);
        var before = wallpapers.Get(monitor);
        try { wallpapers.Set(path, monitor); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("wallpaper", "Windows refused the wallpaper change: " + ex.GetType().Name);
            return ValueTask.FromResult(ToolResult.Fail("windows_refused", "Windows didn't accept the new wallpaper (a policy may lock it)."));
        }
        if (!restore && before is { Length: > 0 })
            lock (_gate) _previous.TryAdd(Key(monitor), before);   // the first change keeps the original for undo
        var where = monitor is { } m ? $"monitor {m + 1}" : "all monitors";
        var state = new JsonObject { ["wallpaper"] = Path.GetFileName(path), ["monitors"] = where, ["previousKept"] = before is { Length: > 0 } };
        return ValueTask.FromResult(ToolResult.Ok(state, restore ? $"Your previous wallpaper is back on {where}." : $"Wallpaper set to {Path.GetFileName(path)} on {where}.", false));
    }

    /// <summary>Reads the wallpaper back from Windows; the result only counts as done when it is the picture asked for.</summary>
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var path = (string)ctx.Items["path"];
        var monitor = Monitor(ctx);
        var ok = monitor is null && wallpapers.MonitorCount > 1
            ? Enumerable.Range(0, wallpapers.MonitorCount).All(i => Same(wallpapers.Get(i), path))
            : Same(wallpapers.Get(monitor), path);
        return ValueTask.FromResult(new ToolVerification(ok, ok ? ToolOutcome.Success : ToolOutcome.Unknown, ok ? null : "Windows reports a different wallpaper than the one I set."));
    }

    private static bool Same(string? a, string b) => a is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads which picture is the wallpaper (read-only).</summary>
public sealed class GetWallpaperTool(IWallpaperService wallpapers) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "desktop_get_wallpaper", "Tell which picture file is the desktop wallpaper on each monitor.", Schema.Object(), RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var list = new JsonArray();
        for (var i = 0; i < Math.Max(1, wallpapers.MonitorCount); i++)
            list.Add(new JsonObject { ["monitor"] = i + 1, ["wallpaper"] = wallpapers.Get(i) is { Length: > 0 } p ? Path.GetFileName(p) : "(none or a solid colour)" });
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["monitors"] = list }, $"{list.Count} monitor(s).", true));
    }
}
