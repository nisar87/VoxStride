using System.Diagnostics;
using System.IO;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

namespace VoxStride.Windows;

/// <summary>
/// Hands a mail draft (mailto:) or a calendar file (.ics) to the user's default apps. Only these two kinds: never a
/// web address, program, script or other file type, and .ics files only inside the allowed folders. VoxStride does not
/// see or control the app that opens; the user reviews and sends or saves.
/// </summary>
public sealed class ShellHandoff(FileScope scope) : IExternalHandoff
{
    public Task<bool> OpenMailDraftAsync(Uri mailto, CancellationToken ct)
    {
        if (mailto.Scheme != "mailto" || mailto.OriginalString.Length > MailDraftTool.MaxMailtoLength) { Log.Warn("handoff", "refused a mail hand-off that is not a short mailto: link"); return Task.FromResult(false); }
        return Task.FromResult(Start(mailto.OriginalString, "mail draft"));
    }

    public Task<bool> OpenCalendarFileAsync(string path, CancellationToken ct)
    {
        if (!scope.TryResolve(path, out var full, out var err)) { Log.Warn("handoff", "refused to open a calendar file outside allowed folders: " + err); return Task.FromResult(false); }
        if (!string.Equals(Path.GetExtension(full), ".ics", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) { Log.Warn("handoff", "refused to open a non-.ics file as a calendar event"); return Task.FromResult(false); }
        return Task.FromResult(Start(full, "calendar file"));
    }

    private static bool Start(string target, string what)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            Log.Info("handoff", $"handed the {what} to its default app");
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("handoff", $"no default app took the {what}", ex);
            return false;
        }
    }
}
