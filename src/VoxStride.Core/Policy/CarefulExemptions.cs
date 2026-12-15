using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Policy;

/// <summary>
/// Applies <see cref="CarefulPolicy"/> to one call in a careful-mode run, for the conversation broker
/// (<see cref="ToolBroker.CarefulExempt"/>): live and classic conversations. Background tasks keep asking for every change
/// after untrusted content. "Named by the user" is decided from the user's own words only: the words that started the
/// run, or the words with which they had an app opened or brought to the front in the last few minutes ("Open Notepad…",
/// then "Open a new tab." in it). Nothing a tool read ever counts.
/// </summary>
public sealed class CarefulExemptions(RunAuthority authority, Func<string, CancellationToken, Task<(string Process, string Title)?>>? window = null, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>How long an app the user had opened or focused counts as theirs to work in.</summary>
    public static readonly TimeSpan InUseFor = TimeSpan.FromMinutes(10);

    // process id -> the user's words when it was opened or brought to the front
    private readonly ConcurrentDictionary<int, (string Words, DateTimeOffset At)> _opened = new();

    /// <summary>True when careful mode needn't ask for this call.</summary>
    public async ValueTask<bool> IsHarmlessAsync(RunAuthorization auth, ToolRequest request, CancellationToken ct)
    {
        var words = authority.CommandOf(auth.RunId)?.FinalizedTranscript;
        var args = request.Arguments;
        switch (CarefulPolicy.RuleFor(request.ToolName, args))
        {
            case CarefulPolicy.Rule.Harmless: return true;
            case CarefulPolicy.Rule.NamedUrl: return CarefulPolicy.UrlNamed(words, CarefulPolicy.Arg(args, "url"));
            case CarefulPolicy.Rule.NamedSearch: return CarefulPolicy.SearchNamed(words, CarefulPolicy.Arg(args, "query"));
            case CarefulPolicy.Rule.InNamedApp:
                if ((CarefulPolicy.Arg(args, "editor") ?? CarefulPolicy.Arg(args, "app")) is { } app)
                    return !(TypesText(request.ToolName) && IsBrowserName(app)) && CarefulPolicy.AppNamed(words, app, null);
                if (CarefulPolicy.Arg(args, "windowId") is not { } id || window is null) return false;
                (string Process, string Title)? w;
                try { w = await window(id, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Debug("careful", $"window {id} not resolved: {ex.Message}"); return false; }
                if (w is not { } target) return false;
                // typing text into a browser is typing into a web page (the page decides where it goes), like browser_fill:
                // asked even in the browser the user named (owner fix 2026-12-15). Buttons, keys and tabs are not affected.
                if (TypesText(request.ToolName) && Tools.KeyPolicy.IsBrowser(target.Process)) return false;
                if (CarefulPolicy.AppNamed(words, target.Process, target.Title)) return true;
                // an app the user had opened or brought to the front by name a moment ago
                return PidOf(id) is { } pid && _opened.TryGetValue(pid, out var o) && _time.GetUtcNow() - o.At <= InUseFor
                       && CarefulPolicy.AppNamed(o.Words, target.Process, target.Title);
            default: return false;
        }
    }

    /// <summary>For <see cref="ToolBroker.Completed"/>: remembers apps opened or focused by the user's words.</summary>
    public void OnStepCompleted(RunAuthorization auth, ToolRequest request, ToolResult result, bool mutates)
    {
        if (result.Outcome is not (ToolOutcome.Success or ToolOutcome.Partial)) return;
        int? pid = request.ToolName switch
        {
            "apps_launch" => result.ObservedState?["processId"] is JsonValue v && v.TryGetValue<int>(out var p) ? p : null,
            "apps_focus_window" => PidOf(CarefulPolicy.Arg(request.Arguments, "windowId")),
            _ => null,
        };
        if (pid is not { } id || authority.CommandOf(auth.RunId)?.FinalizedTranscript is not { Length: > 0 } words || words.StartsWith('(')) return;
        var now = _time.GetUtcNow();
        _opened[id] = (words, now);
        if (_opened.Count > 64)
            foreach (var (k, o) in _opened)
                if (now - o.At > InUseFor) _opened.TryRemove(k, out _);
    }

    /// <summary>Tools that put text into a field (as opposed to pressing a button or a key).</summary>
    internal static bool TypesText(string tool) => tool is "ui_type_text" or "ui_set_value" or "dictation_type";

    private static bool IsBrowserName(string app) =>
        Tools.KeyPolicy.IsBrowser(app) || Tools.BrowserChoice.Normalize(app) is not null
        || CarefulPolicy.Tokens(app).Contains("browser");

    /// <summary>The process id in a window id ("w1a2b-4321": 4321).</summary>
    internal static int? PidOf(string? windowId)
    {
        var i = windowId?.LastIndexOf('-') ?? -1;
        return i > 0 && int.TryParse(windowId![(i + 1)..], out var pid) ? pid : null;
    }
}
