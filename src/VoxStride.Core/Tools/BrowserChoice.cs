using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// The browser a step must run in (owner correction phase 2026-12-02, P3: "use Chrome" kept running in Edge, because the
/// automation was hard-wired to Edge and no tool could even ask for another browser). Names are normalized to stable ids.
/// </summary>
public static class BrowserChoice
{
    public const string Edge = "msedge", Chrome = "chrome", Brave = "brave", Vivaldi = "vivaldi", Opera = "opera", Firefox = "firefox";

    /// <summary>The values the tools' "browser" parameter accepts.</summary>
    public static readonly string[] Names = ["chrome", "edge", "brave", "vivaldi", "opera", "firefox"];

    /// <summary>A stable id for what the user or the model said, or null when it isn't a browser name.</summary>
    public static string? Normalize(string? name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant().Replace("google ", "", StringComparison.Ordinal).Replace("microsoft ", "", StringComparison.Ordinal).Replace("mozilla ", "", StringComparison.Ordinal);
        return n switch
        {
            "chrome" or "chrome.exe" or "کروم" => Chrome,
            "edge" or "msedge" or "msedge.exe" => Edge,
            "brave" or "brave.exe" => Brave,
            "vivaldi" or "vivaldi.exe" => Vivaldi,
            "opera" or "opera.exe" => Opera,
            "firefox" or "firefox.exe" => Firefox,
            _ => null,
        };
    }

    public static string Display(string id) => id switch
    {
        Chrome => "Google Chrome", Edge => "Microsoft Edge", Brave => "Brave", Vivaldi => "Vivaldi", Opera => "Opera", Firefox => "Firefox", _ => id,
    };

    /// <summary>The optional "browser" parameter of the tools that open pages.</summary>
    public static JsonObject Parameter() =>
        Schema.Str("The browser to use when the user named one (chrome, edge, brave, vivaldi, opera, firefox). Leave out otherwise: the browser already in use stays.", null, 10, Names);
}

/// <summary>Switches the automated browser. Implemented by the Playwright controller (Windows).</summary>
public interface IBrowserSelector
{
    /// <summary>The browser the automation window runs in now (or will start in).</summary>
    string ActiveBrowser { get; }

    /// <summary>
    /// Makes <paramref name="browser"/> the automated browser (starting it if needed). Never falls back to another browser:
    /// on failure it returns the reason (not installed, can't be automated) and the active browser stays as it was.
    /// </summary>
    Task<BrowserSwitch> UseAsync(string browser, CancellationToken ct);
}

public sealed record BrowserSwitch(bool Ok, string Browser, string? Error = null, string? Message = null);

/// <summary>Applies a step's "browser" argument before it opens anything.</summary>
public static class BrowserRequest
{
    /// <summary>
    /// Null when the step may go ahead in the requested browser (or none was named); otherwise the failure to report,
    /// which tells the AI not to switch to another browser on its own.
    /// </summary>
    public static async Task<ToolResult?> ApplyAsync(JsonObject args, WebSession? web, IBrowserSelector? selector, CancellationToken ct)
    {
        if (args["browser"] is not JsonValue v || !v.TryGetValue<string>(out var raw) || raw.Length == 0) return null;
        var want = BrowserChoice.Normalize(raw);
        if (want is null) return ToolResult.Fail("browser_unknown", $"I don't know a browser called \"{raw}\".");
        // the user's own browser through the extension, when it is that browser
        if (web?.UserBrowserName is { } ext && BrowserChoice.Normalize(ext) == want) { web.PreferDedicated = false; return null; }
        if (selector is null)
            return ToolResult.Fail("browser_unavailable", $"I can't drive {BrowserChoice.Display(want)} here. I did NOT use another browser. Ask the user which browser to use instead.");
        var s = await selector.UseAsync(want, ct).ConfigureAwait(false);
        if (!s.Ok)
        {
            Log.Warn("tool", $"browser {want} not available: {s.Error} {s.Message}");
            return ToolResult.Fail(s.Error ?? "browser_unavailable",
                (s.Message ?? $"{BrowserChoice.Display(want)} couldn't be started.") + $" I did NOT use another browser. Ask the user whether to use {BrowserChoice.Display(selector.ActiveBrowser)} instead.");
        }
        if (web is not null) web.PreferDedicated = true;   // the user named this browser: the extension's browser isn't used for it
        return null;
    }

    /// <summary>The "browser" field every page-opening result carries: what actually ran (checked against the request).</summary>
    public static string? Actual(WebSession? web, IBrowserSelector? selector) =>
        web?.Current is { } c && c is not IBrowserSelector && web.UserBrowserName is { } ext ? BrowserChoice.Normalize(ext) ?? ext : selector?.ActiveBrowser;

    /// <summary>Did the step run in the browser that was asked for? (independent check after the action)</summary>
    public static ToolVerification? Check(JsonObject args, ToolResult result)
    {
        if (args["browser"] is not JsonValue v || !v.TryGetValue<string>(out var raw) || BrowserChoice.Normalize(raw) is not { } want) return null;
        var got = result.ObservedState?["browser"]?.GetValue<string>();
        return got == want ? null : new ToolVerification(false, ToolOutcome.Failure, $"It ran in {BrowserChoice.Display(got ?? "an unknown browser")}, not {BrowserChoice.Display(want)}.");
    }
}
