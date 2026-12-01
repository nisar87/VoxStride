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
public sealed class OpenFileTool(FileScope scope, IFileLauncher launcher, IUiAutomation? ui, IAppCatalog? apps = null) : FileOpsToolBase(scope)
{
    public static readonly IReadOnlySet<string> AllowedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".tsv", ".log", ".json", ".rtf", ".pdf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic",
        ".mp3", ".wav", ".m4a", ".flac", ".ogg", ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm",
    };

    public static TimeSpan WindowWait { get; set; } = TimeSpan.FromSeconds(10);

    public override ToolDefinition Definition { get; } = new(
        "files_open",
        "Open an existing document, picture, audio or video file from the allowed folders so the user can see it, in its default app or a named installed app. Use files_search first to find it. Never opens programs, scripts, shortcuts or web links. Checked by finding the file's window.",
        Schema.Object(
            ("path", Schema.Str("The file, e.g. 'Documents\\\\Projects\\\\notes.txt' (from files_search)", null, 400), true),
            ("app", Schema.Str("Optional installed app to open it with, e.g. 'Notepad' (default: the file's usual app)", null, 80), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!Scope.TryResolve(Str(args, "path"), out var path, out var err)) return Invalid("path_not_allowed", err);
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

    /// <summary>A window showing the file's name appeared (new, or brought to the front if it was already open).</summary>
    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (ui is null) return new ToolVerification(false, ToolOutcome.Unknown, "I asked Windows to open it but can't see windows here to check.");
        var path = (string)ctx.Items["path"];
        var before = ctx.Items.TryGetValue("before", out var b) ? (HashSet<string>)b : [];
        string full = Path.GetFileName(path), stem = Path.GetFileNameWithoutExtension(path);
        var deadline = DateTime.UtcNow + WindowWait;
        while (true)
        {
            var w = (await ui.ListWindowsAsync(ct)).FirstOrDefault(x =>
                (x.Title.Contains(full, StringComparison.OrdinalIgnoreCase) || x.Title.Contains(stem, StringComparison.OrdinalIgnoreCase)) && (!before.Contains(x.Id) || x.Foreground));
            if (w is not null) return new ToolVerification(true, ToolOutcome.Success, $"{full} is open in {w.ProcessName}.");
            if (DateTime.UtcNow >= deadline) return new ToolVerification(false, ToolOutcome.Unknown, $"I asked Windows to open {full}, but no window showing it appeared.");
            await Task.Delay(250, ct);
        }
    }
}
