using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Policy;

/// <summary>
/// Which changes careful mode still confirms after content someone else could have written was read (a web page, the
/// screen, a document, file names). Owner decision 2026-12-15, from the live test log of that night: careful mode asked
/// before opening Calculator, focusing Chrome and pressing Ctrl+T, so the user approved everything without reading.
/// Now it asks only for actions that send, submit, delete, close, install, type into an app the user did not name, open a
/// web address the user did not name, or save to memory (and the like: schedules, workflows, background tasks).
/// Opening or focusing apps, ordinary buttons and keys in the app the user named, and switching tabs go ahead.
/// <para>Every tool that changes something is listed here; one that isn't is always asked (a test keeps the list
/// complete). A tool's own approval card (Send, Delete, a coordinate click…) is unaffected: it is still asked, once.</para>
/// </summary>
public static partial class CarefulPolicy
{
    public enum Rule
    {
        /// <summary>Not asked in careful mode (its own card, if any, still applies).</summary>
        Harmless,
        /// <summary>Asked in careful mode.</summary>
        Ask,
        /// <summary>Harmless when the target window belongs to an app the user named, else asked.</summary>
        InNamedApp,
        /// <summary>Harmless when the user named the web address's site, else asked.</summary>
        NamedUrl,
        /// <summary>Harmless when every word of the search was the user's, else asked.</summary>
        NamedSearch,
    }

    private static readonly Dictionary<string, Rule> Rules = new(StringComparer.Ordinal)
    {
        // apps and windows
        ["apps_arrange_windows"] = Rule.Harmless, ["apps_focus_window"] = Rule.Harmless, ["apps_launch"] = Rule.Harmless,
        ["apps_open_store"] = Rule.Harmless,            // opens the Store at a search; the user presses Get
        ["workspace_restore"] = Rule.Harmless, ["workspace_save"] = Rule.Harmless,
        ["apps_close"] = Rule.Ask, ["apps_close_all"] = Rule.Ask,
        ["apps_install_package"] = Rule.Ask, ["apps_update_package"] = Rule.Ask, ["pc_uninstall_app"] = Rule.Ask,
        ["system_power"] = Rule.Ask,                    // except lock: see RuleFor
        ["pc_open_settings_page"] = Rule.Harmless, ["desktop_set_wallpaper"] = Rule.Harmless, ["companion_control"] = Rule.Harmless,
        // typing and pressing inside an app
        ["ui_invoke"] = Rule.InNamedApp, ["ui_set_state"] = Rule.InNamedApp, ["ui_select_option"] = Rule.InNamedApp,
        ["ui_press_keys"] = Rule.InNamedApp, ["ui_type_text"] = Rule.InNamedApp, ["ui_set_value"] = Rule.InNamedApp,
        ["ui_scroll"] = Rule.Harmless,
        ["ui_click"] = Rule.Ask, ["ui_drag"] = Rule.Ask, ["ui_drag_path"] = Rule.Ask,   // screen positions: always their own card
        ["dictation_type"] = Rule.InNamedApp,           // with "send": asked (see RuleFor)
        ["editor_write_new_document"] = Rule.InNamedApp,
        // browser
        ["browser_open_url"] = Rule.NamedUrl, ["browser_search"] = Rule.NamedSearch, ["browser_youtube_play"] = Rule.NamedSearch,
        ["browser_back"] = Rule.Harmless,
        ["browser_click"] = Rule.Ask,                   // a link on the page opens an address the user didn't name
        ["browser_fill"] = Rule.Ask, ["browser_fill_form"] = Rule.Ask, ["browser_chatgpt_draft"] = Rule.Ask,   // typing into a web page
        ["browser_submit_form"] = Rule.Ask, ["web_download"] = Rule.Ask,
        ["mail_draft_open"] = Rule.Ask,                 // addresses a message to someone
        // files: new things, moves and renames (undoable) go ahead; deleting and editing an existing document are asked
        ["calendar_create_event"] = Rule.Harmless, ["create_diagram"] = Rule.Harmless, ["create_from_template"] = Rule.Harmless,
        ["create_image_composition"] = Rule.Harmless, ["create_map"] = Rule.Harmless,
        ["files_combine_pdfs"] = Rule.Harmless, ["files_split_pdf"] = Rule.Harmless, ["files_copy"] = Rule.Harmless,
        ["files_create_document"] = Rule.Harmless, ["files_create_folder"] = Rule.Harmless, ["files_open"] = Rule.Harmless,
        ["files_move"] = Rule.Harmless, ["files_rename"] = Rule.Harmless, ["desktop_apply_organization"] = Rule.Harmless,
        ["files_undo_document_edit"] = Rule.Harmless, ["files_undo_organization"] = Rule.Harmless, ["code_undo_patch"] = Rule.Harmless,
        ["files_edit_workbook"] = Rule.Ask,             // writes into an existing document
        ["files_recycle"] = Rule.Ask, ["cleanup_apply_temp"] = Rule.Ask, ["pc_cleanup_apply"] = Rule.Ask,
        ["code_apply_patch"] = Rule.Ask, ["code_build_check"] = Rule.Ask,
        // memory, schedules, workflows, background tasks
        ["memory_remember"] = Rule.Ask, ["memory_correct"] = Rule.Ask, ["memory_forget"] = Rule.Ask, ["memory_settings"] = Rule.Ask,
        ["memory_export"] = Rule.Harmless,
        ["routine_manage"] = Rule.Ask,
        ["workflow_save"] = Rule.Ask, ["workflow_schedule"] = Rule.Ask, ["workflow_run"] = Rule.Ask, ["workflow_review"] = Rule.Ask,
        ["workflow_manage"] = Rule.Ask,
        ["task_delegate"] = Rule.Ask, ["task_instruct"] = Rule.Ask, ["task_control"] = Rule.Harmless,
    };

    /// <summary>True when the tool has a careful-mode rule (every tool that changes something must).</summary>
    public static bool IsClassified(string tool) => Rules.ContainsKey(tool);

    /// <summary>The rule for this call (unlisted tools: asked).</summary>
    public static Rule RuleFor(string tool, JsonObject? args)
    {
        if (tool == "system_power" && Arg(args, "action") is { } a && a.Equals("lock", StringComparison.OrdinalIgnoreCase)) return Rule.Harmless;
        if (tool == "dictation_type" && args?["send"] is JsonValue s && s.TryGetValue<bool>(out var send) && send) return Rule.Ask;
        return Rules.TryGetValue(tool, out var r) ? r : Rule.Ask;
    }

    internal static string? Arg(JsonObject? args, string name) =>
        args?[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;

    // ---------------- did the user name it? ----------------

    /// <summary>The words of a phrase: letters and digits, keeping "+" and "#" so "Notepad++" stays itself.</summary>
    public static IReadOnlyList<string> Tokens(string? text) =>
        Token().Matches((text ?? "").ToLowerInvariant()).Select(m => m.Value).ToList();

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}+#]*")]
    private static partial Regex Token();

    /// <summary>True when <paramref name="phrase"/> (one or more words) occurs in the user's words as whole words, or
    /// written together ("linked in" = "linkedin").</summary>
    public static bool Said(string? words, string phrase)
    {
        var w = Tokens(words);
        var p = Tokens(phrase);
        if (w.Count == 0 || p.Count == 0) return false;
        for (var i = 0; i + p.Count <= w.Count; i++)
            if (p.Select((t, k) => w[i + k] == t).All(x => x)) return true;
        var joined = string.Concat(p);
        for (var i = 0; i < w.Count; i++)
        {
            var acc = "";
            for (var k = i; k < w.Count && k < i + 3; k++)
            {
                acc += w[k];
                if (acc == joined) return true;
                if (acc.Length >= joined.Length) break;
            }
        }
        return false;
    }

    /// <summary>What people call an app, by its process name (lower case).</summary>
    private static readonly Dictionary<string, string[]> SpokenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["winword"] = ["word", "ms word", "microsoft word"], ["excel"] = ["excel"], ["powerpnt"] = ["powerpoint"],
        ["outlook"] = ["outlook", "mail"], ["olk"] = ["outlook", "mail"], ["onenote"] = ["onenote", "one note"],
        ["chrome"] = ["chrome", "google chrome", "browser"], ["msedge"] = ["edge", "microsoft edge", "browser"],
        ["firefox"] = ["firefox", "browser"], ["brave"] = ["brave", "browser"], ["opera"] = ["opera", "browser"], ["vivaldi"] = ["vivaldi", "browser"],
        ["notepad"] = ["notepad"], ["notepad++"] = ["notepad++", "notepad plus plus"],
        ["explorer"] = ["file explorer", "explorer", "folder", "files"], ["mspaint"] = ["paint"],
        ["calculatorapp"] = ["calculator", "calc"], ["calculator"] = ["calculator", "calc"],
        ["code"] = ["vs code", "vscode", "visual studio code"], ["devenv"] = ["visual studio"],
        ["ms-teams"] = ["teams"], ["teams"] = ["teams"], ["whatsapp"] = ["whatsapp"], ["spotify"] = ["spotify"], ["vlc"] = ["vlc"],
        ["acrobat"] = ["acrobat", "pdf"], ["acrord32"] = ["acrobat", "pdf"], ["wordpad"] = ["wordpad"], ["photos"] = ["photos"],
    };

    /// <summary>Hosts of Store apps, whose window title is the app's own name ("Calculator").</summary>
    private static readonly HashSet<string> StoreHosts = new(StringComparer.OrdinalIgnoreCase) { "ApplicationFrameHost" };

    /// <summary>
    /// Is this window part of an app the user named? Matched on the process name, what people call it, and the part of
    /// the title the APP writes (after the last " - ", e.g. "Notepad" in "notes - Notepad"; the page or document part of a
    /// title is never used, since a web page chooses its own title). A Store app's title is its name.
    /// </summary>
    public static bool AppNamed(string? words, string? processName, string? title)
    {
        if (string.IsNullOrWhiteSpace(words)) return false;
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(processName))
        {
            names.Add(processName);
            if (SpokenNames.TryGetValue(processName, out var spoken)) names.AddRange(spoken);
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            if (processName is not null && StoreHosts.Contains(processName)) names.Add(title);
            else
            {
                var i = title.LastIndexOf(" - ", StringComparison.Ordinal);
                if (i >= 0 && i + 3 < title.Length) names.Add(title[(i + 3)..]);
            }
        }
        return names.Any(n => Tokens(n).Count > 0 && Said(words, n));
    }

    /// <summary>Second-level names that are part of a country's public suffix ("co" in example.co.uk, "com" in
    /// example.com.pk). Under a two-letter country code these never name a site.</summary>
    private static readonly HashSet<string> CountrySecondLevels = new(StringComparer.OrdinalIgnoreCase)
    { "com", "co", "org", "net", "gov", "edu", "ac", "or", "ne", "go", "gob", "nic", "mil", "biz", "info", "web", "ltd", "plc", "nom", "res" };

    /// <summary>
    /// The site's own name: the label just before the public suffix ("linkedin" in www.linkedin.com and
    /// linkedin.co.uk; "evil" in linkedin.evil.com). Null when the host has no such label (an IP address, a bare suffix).
    /// A compact rule instead of the full public suffix list: a one-label suffix, or "com/co/org/…" under a two-letter
    /// country code. A host this misreads is asked about, never let through on a subdomain (owner fix 2026-12-15).
    /// </summary>
    public static string? SiteName(string host)
    {
        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _)) return null;
        var labels = host.TrimEnd('.').ToLowerInvariant().Split('.');
        if (labels.Length < 2 || labels.Any(l => l.Length == 0)) return null;
        var suffix = labels[^1].Length == 2 && labels.Length >= 3 && CountrySecondLevels.Contains(labels[^2]) ? 2 : 1;
        return labels.Length > suffix ? labels[^(suffix + 1)] : null;
    }

    /// <summary>Did the user name this address's site ("LinkedIn" for www.linkedin.com)? Only the site's own name
    /// counts, never a subdomain: linkedin.evil.com is "evil", so it is asked.</summary>
    public static bool UrlNamed(string? words, string? url)
    {
        if (string.IsNullOrWhiteSpace(words) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        return SiteName(u.Host) is { Length: >= 2 } site && Said(words, site);
    }

    private static readonly HashSet<string> SearchNoise = new(StringComparer.OrdinalIgnoreCase)
    { "the", "and", "for", "with", "from", "how", "what", "who", "where", "when", "why", "about", "near", "best", "official", "site", "page", "video", "videos" };

    /// <summary>Is every meaningful word of the search the user's own?</summary>
    public static bool SearchNamed(string? words, string? query)
    {
        var q = Tokens(query).Where(t => t.Length >= 3 && !SearchNoise.Contains(t)).ToList();
        return q.Count > 0 && q.All(t => Said(words, t));
    }
}
