using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>Opens an existing file with its default app, or with a named installed app (Windows: shell "open").</summary>
public interface IFileLauncher
{
    /// <summary>True when the open request was handed to Windows. <paramref name="app"/> null = the file's default app.</summary>
    Task<bool> OpenAsync(string fullPath, AppEntry? app, CancellationToken ct);
}

/// <summary>
/// files_open (U11-A, F-1): "open the right one" for an existing file. Only files inside the allowed folders
/// (<see cref="FileScope"/>: no hidden/system items, links or network paths), only document, picture, audio and video types
/// (never programs, scripts, shortcuts, web links or HTML/SVG that could run script), optionally in a named app from the
/// installed-app catalog (which never lists shells). Verified independently by finding a window that shows the file's
/// name after the request; otherwise reported as attempted, not done. Low risk: it only shows a file; it changes nothing.
/// </summary>
public sealed class OpenFileTool(FileScope scope, IFileLauncher launcher, IUiAutomation? ui, IAppCatalog? apps = null, TimeProvider? time = null) : FileOpsToolBase(scope)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>
    /// Apps a file may be opened "with" (by executable name): viewers, players and editors that show a file. Interpreters,
    /// script hosts, shells and installers (python, node, powershell, wscript, cscript, mshta, java, ruby, perl, bash, cmd,
    /// rundll32, regsvr32, msiexec, installutil, …) are not on it, so "open notes.txt with python" can't run anything.
    /// Any other app is refused; the file's default app (no app named) is always allowed. (Integration review, F-1.)
    /// Legacy Office types (.doc/.xls/.ppt) stay allowed: they open in Office, whose macros are off by default and which
    /// opens files from the internet in Protected View (decision recorded in GAP_REGISTER, low risk).
    /// </summary>
    public static readonly IReadOnlySet<string> ViewerApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "notepad", "notepad++", "wordpad", "write", "mspaint", "paint", "winword", "excel", "powerpnt", "onenote", "soffice", "swriter", "scalc", "simpress",
        "acrord32", "acrobat", "sumatrapdf", "foxitpdfreader", "foxitreader", "msedge", "chrome", "firefox", "brave", "opera",
        "vlc", "wmplayer", "mpc-hc64", "mpc-hc", "mpc-be64", "potplayermini64", "spotify", "itunes", "audacity",
        "photos", "microsoft.photos", "i_view64", "i_view32", "irfanview", "xnview", "xnviewmp", "gimp-2.10", "gimp", "paintdotnet", "krita", "inkscape",
        "code", "sublime_text", "typora", "obsidian", "notepads",
    };

    public static readonly IReadOnlySet<string> AllowedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".tsv", ".log", ".json", ".rtf", ".pdf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic",
        ".mp3", ".wav", ".m4a", ".flac", ".ogg", ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm",
    };

    public static TimeSpan WindowWait { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>Per-instance override of <see cref="WindowWait"/> (tests).</summary>
    public TimeSpan? Wait { get; init; }

    public override ToolDefinition Definition { get; } = new(
        "files_open",
        "Open an existing document, picture, audio or video file from the allowed folders so the user can see it, in its default app or a named installed app. Use files_search first to find it. Never opens programs, scripts, shortcuts or web links. Checked by finding the file's window.",
        Schema.Object(
            ("path", Schema.Str("The file, e.g. 'Documents\\\\Projects\\\\notes.txt' (from files_search)", null, 400), true),
            ("app", Schema.Str("Optional installed app to open it with, e.g. 'Notepad' (default: the file's usual app)", null, 80), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (Str(args, "path").IndexOf(':', 2) >= 0) return Invalid("path_not_allowed", "That name has a ':' in it, which isn't a normal file name.");   // alternate data streams
        if (!Scope.TryResolve(Str(args, "path"), out var path, out var err)) return Invalid("path_not_allowed", err);
        if (path.IndexOf(':', 2) >= 0) return Invalid("path_not_allowed", "That name has a ':' in it, which isn't a normal file name.");
        if (Directory.Exists(path)) return Invalid("is_folder", "That's a folder, not a file.");
        if (!File.Exists(path)) return Invalid("not_found", $"I couldn't find {Path.GetFileName(path)}.");
        if (!AllowedTypes.Contains(Path.GetExtension(path)))
            return Invalid("type_not_allowed", $"I only open documents, pictures, audio and video files, not {(Path.GetExtension(path) is { Length: > 0 } x ? x : "files without a type")} files.");
        AppEntry? app = null;
        if (Str(args, "app") is { Length: > 0 } wanted)
        {
            if (apps is null) return Invalid("app_not_found", "I can't choose a specific app here.");
            var r = apps.Resolve(wanted);
            if (r.App is null) return Invalid(r.Candidates.Count > 0 ? "ambiguous_app" : "app_not_found",
                r.Candidates.Count > 0 ? "Which one: " + string.Join(", ", r.Candidates.Take(5).Select(c => c.DisplayName)) + "?" : $"I couldn't find an app called {wanted}.");
            app = r.App;
            if (!ViewerApps.Contains(WorkspaceRules.ExeName(app.LaunchTarget)) || !app.LaunchTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return Invalid("app_not_allowed", $"I only open files in apps that show them (viewers, players and editors), not in {app.DisplayName}. I can open it in its usual app instead.");
        }
        ctx.Items["path"] = path;
        if (app is not null) ctx.Items["app"] = app;
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    private static ValueTask<ToolValidation> Invalid(string code, string message) => ValueTask.FromResult(ToolValidation.Invalid(code, message));

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var path = (string)ctx.Items["path"];
        var app = ctx.Items.TryGetValue("app", out var a) ? (AppEntry)a : null;
        if (ui is not null) ctx.Items["before"] = (await ui.ListWindowsAsync(ct)).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        ctx.EnsureCanWrite(ct);
        if (!await launcher.OpenAsync(path, app, ct)) return ToolResult.Fail("open_failed", $"Windows couldn't open {Path.GetFileName(path)}" + (app is null ? "." : $" with {app.DisplayName}."));
        return ToolResult.Ok(new JsonObject { ["path"] = path, ["app"] = app?.DisplayName }, $"Opening {Path.GetFileName(path)}" + (app is null ? "…" : $" in {app.DisplayName}…"), false);
    }

    /// <summary>A NEW window (not there before the call) whose title shows the file: its full name, or its name without the
    /// extension when that is at least 4 characters and a whole word of the title; when an app was named, the window must
    /// belong to that app. A window that was already open does not count (an already-open file is reported unverified).</summary>
    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (ui is null) return new ToolVerification(false, ToolOutcome.Unknown, "I asked Windows to open it but can't see windows here to check.");
        var path = (string)ctx.Items["path"];
        var app = ctx.Items.TryGetValue("app", out var a) ? (AppEntry)a : null;
        var before = ctx.Items.TryGetValue("before", out var b) ? (HashSet<string>)b : [];
        var full = Path.GetFileName(path);
        var deadline = _time.GetUtcNow() + (Wait ?? WindowWait);
        while (true)
        {
            var w = (await ui.ListWindowsAsync(ct)).FirstOrDefault(x => !before.Contains(x.Id) && ShowsFile(x.Title, path)
                && (app is null || string.Equals(x.ProcessName, WorkspaceRules.ExeName(app.LaunchTarget), StringComparison.OrdinalIgnoreCase)));
            if (w is not null) return new ToolVerification(true, ToolOutcome.Success, $"{full} is open in {w.ProcessName}.");
            if (_time.GetUtcNow() >= deadline) return new ToolVerification(false, ToolOutcome.Unknown, $"I asked Windows to open {full}, but no new window showing it appeared.");
            await Task.Delay(TimeSpan.FromMilliseconds(250), _time, ct);
        }
    }

    /// <summary>Does a window title show this file? Full file name, or (stem of at least 4 characters) the stem as a whole word.</summary>
    internal static bool ShowsFile(string title, string path)
    {
        var full = Path.GetFileName(path);
        if (title.Contains(full, StringComparison.OrdinalIgnoreCase)) return true;
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.Length < 4) return false;
        for (var i = title.IndexOf(stem, StringComparison.OrdinalIgnoreCase); i >= 0; i = title.IndexOf(stem, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var startOk = i == 0 || !char.IsLetterOrDigit(title[i - 1]);
            var j = i + stem.Length;
            var endOk = j == title.Length || !char.IsLetterOrDigit(title[j]);
            if (startOk && endOk) return true;
        }
        return false;
    }
}
