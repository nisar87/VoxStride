using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>An open application window the user can see (never VoxStride itself, the desktop or the taskbar).</summary>
public sealed record OpenAppWindow(long Hwnd, int ProcessId, string ProcessName, string AppName, string Title);

public enum CloseOutcome { Closed, StillOpen, Gone }

public enum PowerAction { Shutdown, Restart, Sleep, SignOut, Lock }

/// <summary>
/// Closing apps and the PC's power (owner request 2026-12-05: "close this app", "close everything", "shut down"
/// never worked). Closing is the same as clicking the window's X: the app may still ask to save, and nothing is ever
/// force-killed. Power actions use Windows' own shutdown/restart/sleep/sign-out/lock.
/// </summary>
public interface IDesktopSession
{
    IReadOnlyList<OpenAppWindow> OpenAppWindows();
    /// <summary>Asks the window to close (like its X button) and waits up to <paramref name="wait"/> for it to go.</summary>
    Task<CloseOutcome> CloseAsync(OpenAppWindow window, TimeSpan wait, CancellationToken ct);
    /// <summary>Starts the power action a few seconds later (so VoxStride can still say so). Null when started, else why not.</summary>
    string? Power(PowerAction action);
}

internal static class OpenWindows
{
    /// <summary>The windows that belong to the app the user named: by app name, process name or window title.</summary>
    public static List<OpenAppWindow> Matching(IEnumerable<OpenAppWindow> windows, string name) => Matching(windows, name, out _);

    /// <summary>
    /// <paramref name="byName"/> is true only when the user's words are exactly an app's name or its process name. A
    /// match on part of a name or on a window title is a guess (audit F-02: "close Word" matched a browser tab titled
    /// "Password reset"), so the caller must ask before closing anything.
    /// </summary>
    public static List<OpenAppWindow> Matching(IEnumerable<OpenAppWindow> windows, string name, out bool byName)
    {
        byName = false;
        var n = Norm(name);
        if (n.Length == 0) return [];
        var all = windows.ToList();
        var exact = all.Where(w => Norm(w.AppName) == n || Norm(w.ProcessName) == n).ToList();
        if (exact.Count > 0) { byName = true; return exact; }
        return all.Where(w => Norm(w.AppName).Contains(n, StringComparison.Ordinal) || Norm(w.ProcessName).Contains(n, StringComparison.Ordinal)
                              || Norm(w.Title).Contains(n, StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// Letters, digits, "+" and "#" (owner live test 2026-12-15: dropping "+" made "Notepad++" equal "Notepad", so
    /// "close Notepad" closed Notepad++ too). A trailing ".exe" goes: Windows 11 Notepad describes itself as "Notepad.exe".
    /// </summary>
    internal static string Norm(string s)
    {
        var t = s.Trim();
        if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t = t[..^4];
        return new string(t.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '+' or '#').ToArray())
            .Replace("microsoft", "", StringComparison.Ordinal).Replace("google", "", StringComparison.Ordinal);
    }

    public static string Names(IEnumerable<OpenAppWindow> ws) => string.Join(", ", ws.Select(w => w.AppName).Distinct(StringComparer.OrdinalIgnoreCase));
}

/// <summary>
/// Closes one app (all its windows, or the one whose title the user named), like clicking its X. An app named exactly
/// closes at once; a match on part of a name or a window title shows the exact windows and asks first. Apps the user
/// blocked in Settings › Permissions are never closed (audit F-02).
/// </summary>
public sealed class CloseAppTool(IDesktopSession desktop, VoxStride.Core.Policy.UserPermissions? permissions = null) : ToolBase
{
    public const string GuessedMatchOperation = "apps.close_match";

    public override ToolDefinition Definition { get; } = new(
        "apps_close",
        "Close an open application by name (e.g. 'Chrome', 'Notepad', 'Word', 'File Explorer') or by part of a window title, the same as clicking its X. " +
        "When the name is not exactly an open app's name, the user is shown the matching windows and asked first. " +
        "The app may still ask the user to save; nothing is force-closed. For closing everything use apps_close_all.",
        Schema.Object(("name", Schema.Str("App name or part of the window title, as the user said it", null, 120), true)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var open = desktop.OpenAppWindows();
        var hits = OpenWindows.Matching(open, Str(args, "name"), out var byName);
        if (hits.Count == 0)
            return ValueTask.FromResult(ToolValidation.Invalid("window_not_found", $"No open app matches \"{Str(args, "name")}\". Open apps: {(open.Count == 0 ? "none" : OpenWindows.Names(open))}."));
        var perms = permissions ?? VoxStride.Core.Policy.UserPermissions.Default;
        foreach (var h in hits)
            if (!perms.AppAllowed(h.AppName, h.ProcessName + ".exe", out var why) || !perms.AppAllowed(h.ProcessName, h.ProcessName + ".exe", out why))
                return ValueTask.FromResult(ToolValidation.Invalid("app_blocked_by_user", why));
        var apps = hits.Select(h => h.AppName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (apps > 1 && hits.Count > 3)
            return ValueTask.FromResult(ToolValidation.Invalid("ambiguous_window", $"Which one: {OpenWindows.Names(hits)}?"));
        ctx.Items["close"] = hits;
        if (byName && apps == 1) return ValueTask.FromResult(ToolValidation.Valid());

        // A guess from part of a name or a window title: show exactly what would close and wait for the user's yes.
        var lines = hits.Take(12).Select(w => $"{w.AppName}: {Shorten(w.Title)}").ToList();
        if (hits.Count > 12) lines.Add($"…and {hits.Count - 12} more");
        lines.Add("Nothing is force-closed, but a browser closes its tabs without asking to save.");
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, GuessedMatchOperation,
            InvokeUiTool.OrganizationPlannerDigest(string.Join("|", hits.Select(w => w.Hwnd))),
            hits.Count == 1 ? $"Close \"{Shorten(hits[0].Title)}\"?" : $"Close these {hits.Count} windows?", lines, RiskTier.Moderate)));
    }

    private static string Shorten(string s) => s.Length <= 70 ? s : s[..69] + "…";

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var hits = (List<OpenAppWindow>)ctx.Items["close"];
        ctx.EnsureCanWrite(ct);
        var outcomes = new List<(OpenAppWindow W, CloseOutcome O)>();
        foreach (var w in hits) outcomes.Add((w, await desktop.CloseAsync(w, TimeSpan.FromSeconds(4), ct)));
        var open = outcomes.Where(o => o.O == CloseOutcome.StillOpen).Select(o => o.W).ToList();
        ctx.Items["stillOpen"] = open.Count;
        var name = OpenWindows.Names(hits);
        var data = new JsonObject { ["app"] = name, ["windows"] = hits.Count, ["closed"] = hits.Count - open.Count, ["stillOpen"] = open.Count };
        return open.Count == 0
            ? ToolResult.Ok(data, $"Closed {name}.", false)
            : new ToolResult(ToolOutcome.Partial, data, "close_failed",
                $"{name}: {hits.Count - open.Count} of {hits.Count} window(s) closed; \"{open[0].Title}\" is still open — it is probably asking whether to save. Tell the user to answer it.", false, false, [], null, TimeSpan.Zero);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var hits = (List<OpenAppWindow>)ctx.Items["close"];
        var left = desktop.OpenAppWindows().Count(w => hits.Any(h => h.Hwnd == w.Hwnd));
        return ValueTask.FromResult(new ToolVerification(left == 0, left == 0 ? ToolOutcome.Success : ToolOutcome.Partial, left == 0 ? null : $"{left} window(s) are still open."));
    }
}

/// <summary>Closes every open app (except VoxStride), after the user's yes.</summary>
public sealed class CloseAllAppsTool(IDesktopSession desktop) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "apps_close_all",
        "Close ALL open applications (everything except VoxStride), like clicking each window's X. Apps may still ask to save. The user confirms first.",
        Schema.Object(), RiskTier.Moderate, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var open = desktop.OpenAppWindows();
        if (open.Count == 0) return ValueTask.FromResult(ToolValidation.Invalid("nothing_to_do", "No apps are open."));
        ctx.Items["close"] = open.ToList();
        var names = open.Select(w => w.AppName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "apps.close_all",
            InvokeUiTool.OrganizationPlannerDigest(string.Join("|", open.Select(w => w.Hwnd))), $"Close all {names.Count} open apps?",
            [.. names.Take(12), names.Count > 12 ? $"…and {names.Count - 12} more" : "Apps with unsaved work will ask you to save."], RiskTier.Moderate)));
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var all = (List<OpenAppWindow>)ctx.Items["close"];
        ctx.EnsureCanWrite(ct);
        var closes = await Task.WhenAll(all.Select(w => desktop.CloseAsync(w, TimeSpan.FromSeconds(5), ct)));
        var open = all.Where((w, i) => closes[i] == CloseOutcome.StillOpen).ToList();
        var data = new JsonObject { ["windows"] = all.Count, ["closed"] = all.Count - open.Count, ["stillOpen"] = OpenWindows.Names(open) };
        return open.Count == 0
            ? ToolResult.Ok(data, $"Closed all {all.Count} window(s).", false)
            : new ToolResult(ToolOutcome.Partial, data, "close_failed",
                $"Closed {all.Count - open.Count} of {all.Count}; still open: {OpenWindows.Names(open)} (probably asking whether to save).", false, false, [], null, TimeSpan.Zero);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var all = (List<OpenAppWindow>)ctx.Items["close"];
        var left = desktop.OpenAppWindows().Count(w => all.Any(h => h.Hwnd == w.Hwnd));
        return ValueTask.FromResult(new ToolVerification(left == 0, left == 0 ? ToolOutcome.Success : ToolOutcome.Partial, left == 0 ? null : $"{left} window(s) are still open."));
    }
}

/// <summary>Shut down, restart, sleep, sign out or lock the PC. Everything except lock needs the user's yes. Lock sends its
/// own low-risk approval request (<see cref="LockOperation"/>): live conversation and Full control answer it from the
/// user's own words, classic mode asks once. Before the re-audit of 2026-12-14 it sent none, and the broker refused every
/// lock with approval_manifest_missing because the tool is rated Moderate.</summary>
public sealed class SystemPowerTool(IDesktopSession desktop) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "system_power",
        "Shut down, restart, sleep, sign out or lock this PC when the user clearly asks for that (e.g. 'shut down my computer', 'restart the PC', 'computer band kar do', 'lock my PC'). " +
        "Words like 'turn it off' or 'band kar do' on their own are NOT a request to shut down: ask what they mean. " +
        "Lock needs no extra question in live conversation (typed or classic voice asks once); the others always ask the user to confirm and start a few seconds later. Open apps get the chance to ask about unsaved work.",
        Schema.Object(("action", Schema.Str("What to do", null, 10, "shutdown", "restart", "sleep", "signout", "lock"), true)),
        RiskTier.Moderate, true);

    /// <summary>Locking is harmless and undone by signing in, so it is not "system.power" (which Full control never answers).</summary>
    public const string LockOperation = "system.lock";

    private static PowerAction Action(JsonObject args) => Str(args, "action") switch
    {
        "restart" => PowerAction.Restart, "sleep" => PowerAction.Sleep, "signout" => PowerAction.SignOut, "lock" => PowerAction.Lock, _ => PowerAction.Shutdown,
    };

    public static string Words(PowerAction a) => a switch
    {
        PowerAction.Restart => "Restart the PC", PowerAction.Sleep => "Put the PC to sleep", PowerAction.SignOut => "Sign out of Windows",
        PowerAction.Lock => "Lock the PC", _ => "Shut down the PC",
    };

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var a = Action(args);
        if (a == PowerAction.Lock)
            return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, LockOperation,
                InvokeUiTool.OrganizationPlannerDigest(a.ToString()), Words(a) + "?", ["Your apps stay open. You sign in again to continue."], RiskTier.LowReversible)));
        var open = desktop.OpenAppWindows();
        string[] lines = a == PowerAction.Sleep
            ? ["Your apps stay open; the PC wakes with the power button, mouse or keyboard."]
            : open.Count == 0 ? ["No apps are open."] : [$"Open apps: {OpenWindows.Names(open)}", "Apps with unsaved work will ask you to save first."];
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "system.power",
            InvokeUiTool.OrganizationPlannerDigest(a.ToString()), Words(a) + "?", lines, RiskTier.Moderate)));
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var a = Action(args);
        ctx.EnsureCanWrite(ct);
        var problem = desktop.Power(a);
        var data = new JsonObject { ["action"] = a.ToString().ToLowerInvariant() };
        return ValueTask.FromResult(problem is null
            ? ToolResult.Ok(data, a == PowerAction.Lock ? "Locked the PC." : $"{Words(a)}: starting in a few seconds.", false)
            : new ToolResult(ToolOutcome.Failure, data, "power_failed", problem, false, false, [], null, TimeSpan.Zero));
    }

    /// <summary>Honest: Windows carries it out a few seconds later (after VoxStride has said so), so it can't be checked here.</summary>
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct) =>
        ValueTask.FromResult(new ToolVerification(false, result.Outcome == ToolOutcome.Success ? ToolOutcome.Unknown : result.Outcome,
            result.Outcome != ToolOutcome.Success ? result.Message
            : Action(args) == PowerAction.Lock ? "Windows accepted the lock request; the screen locks in a moment. I can't check that from here."
            : "Windows was asked to do it; it happens in a few seconds, so it can't be checked before then."));
}
