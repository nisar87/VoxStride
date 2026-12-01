using System.Diagnostics;
using System.IO;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

namespace VoxStride.Windows;

/// <summary>
/// Opens a document with its default app (Excel for .xlsx, Notepad for .txt…). Only document types, only inside the
/// user's allowed folders: never executables, scripts or shortcuts.
/// </summary>
public sealed class ShellFileOpener(FileScope scope) : IFileOpener, IFileLauncher
{
    public static readonly HashSet<string> DocumentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xlsx", ".xls", ".csv", ".docx", ".doc", ".pptx", ".pdf", ".txt", ".md", ".html", ".htm", ".png", ".jpg", ".jpeg", ".gif", ".mp3", ".mp4",
    };

    public Task<bool> OpenAsync(string path, CancellationToken ct)
    {
        if (!scope.TryResolve(path, out var full, out var err)) { Log.Warn("files", "refused to open outside allowed folders: " + err); return Task.FromResult(false); }
        if (!DocumentTypes.Contains(Path.GetExtension(full)) || !File.Exists(full)) { Log.Warn("files", $"refused to open {Path.GetExtension(full)} file"); return Task.FromResult(false); }
        try
        {
            using var p = Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
            Log.Info("files", $"opened {Path.GetFileName(full)} with its default app");
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("files", $"no app could open {Path.GetFileName(full)}", ex);
            return Task.FromResult(false);
        }
    }

    /// <summary>files_open (U11-A): the file's default app, or an installed viewer/editor given by the catalog (an .exe on
    /// <see cref="OpenFileTool.ViewerApps"/>: never an interpreter or script host). The tool has already checked scope, type
    /// and app; all are re-checked here.</summary>
    public Task<bool> OpenAsync(string fullPath, AppEntry? app, CancellationToken ct)
    {
        if (!scope.TryResolve(fullPath, out var full, out _) || full.IndexOf(':', 2) >= 0 || !OpenFileTool.AllowedTypes.Contains(Path.GetExtension(full)) || !File.Exists(full)) return Task.FromResult(false);
        if (app is not null && !OpenFileTool.ViewerApps.Contains(WorkspaceRules.ExeName(app.LaunchTarget))) { Log.Warn("files", $"refused to open a file with {app.DisplayName}: not a viewer/editor"); return Task.FromResult(false); }
        try
        {
            ProcessStartInfo psi;
            if (app is null) psi = new ProcessStartInfo(full) { UseShellExecute = true };
            else if (app.LaunchTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) psi = new ProcessStartInfo(app.LaunchTarget) { UseShellExecute = false, ArgumentList = { full } };
            else return Task.FromResult(false);
            using var p = Process.Start(psi);
            Log.Info("files", $"opened {Path.GetFileName(full)} with {(app is null ? "its default app" : app.DisplayName)}");
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("files", $"no app could open {Path.GetFileName(full)}", ex);
            return Task.FromResult(false);
        }
    }
}
