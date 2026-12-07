using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Json;

namespace VoxStride.Core.Agent;

/// <summary>
/// A group of related tools that is offered to the reasoning model together (U9). Families only decide which tool
/// definitions a provider request carries; they never grant anything: the run's authorization, the broker and every
/// approval are unchanged.
/// </summary>
public sealed record ToolFamily(string Name, string Summary, IReadOnlyList<string> Tools, IReadOnlyList<string> Keywords);

/// <summary>What the selector chose for one request, with the reasons (for logs and tests).</summary>
public sealed record ToolSelectionResult(IReadOnlyList<string> Families, IReadOnlyList<string> ToolNames, IReadOnlyList<string> Reasons);

/// <summary>
/// Deterministic choice of the tool definitions a provider request carries (U9 "relevant tool schemas per request").
/// <list type="bullet">
/// <item>Always on: a small core (drives, apps, finding files) and the <see cref="LoaderName"/> function.</item>
/// <item>Families chosen from the user's words (English, Urdu script, Roman Urdu), from tool names in the context (an
/// earlier step of a task, a recent family) and from the app state (an open task).</item>
/// <item>A tool that is registered but belongs to no family is ALWAYS offered (a new tool is never hidden by mistake).</item>
/// <item>Safe fallback: the model can call <see cref="LoaderName"/> in the same turn to load any family. Loading only
/// changes what the model sees; it cannot add a tool that isn't registered or isn't authorized for the run.</item>
/// </list>
/// </summary>
public sealed class ToolSelector
{
    public const string LoaderName = "tools_load";

    /// <summary>Always offered (cheap, very common, read-mostly).</summary>
    // companion_control (P1 2026-12-04): VoxStride's own mic and character controls are always offered, so "mute yourself"
    // or "dance" never depends on a keyword guess
    // apps_close / apps_close_all / system_power (owner report 2026-12-05): "close Chrome", "close everything", "shut down" in any
    // wording or language must always reach a tool, never depend on a keyword guess
    public static readonly IReadOnlyList<string> CoreTools = ["system_get_free_space", "system_list_drives", "apps_launch", "apps_list", "files_list", "files_search", "companion_control",
        "apps_close", "apps_close_all", "system_power"];

    public static readonly IReadOnlyList<ToolFamily> DefaultFamilies =
    [
        new("files", "Find, move, rename, copy, recycle, make folders; organize the desktop and undo it",
            ["files_list", "files_search", "files_open", "files_create_folder", "files_move", "files_rename", "files_copy", "files_recycle", "desktop_preview_organization", "desktop_apply_organization", "files_undo_organization"],
            ["file", "files", "folder", "folders", "move", "rename", "copy", "recycle", "delete", "remove", "trash", "organi[sz]e", "tidy", "sort", "desktop", "downloads", "pictures", "photos", "screenshots", "undo",
             "faail", "failen", @"hata\w*", @"mita\w*", "delete karo", "naam badlo", "naam badal", "copy karo", "move karo", "rakh do", "saaf", "tarteeb", @"dhoo?n?d\w*", @"dhund\w*", @"talash\w*",
             "فائل", "فولڈر", "ڈیسک ٹاپ", "ہٹاؤ", "ہٹا دو", "مٹاؤ", "ڈیلیٹ", "نام بدل", "ترتیب", "ڈھونڈ", "تلاش"]),
        new("documents", "Read, compare and create documents (PDF, Word, Excel, PowerPoint, CSV, text); edit workbook cells; write into an editor",
            ["files_read_document", "files_compare_documents", "files_create_document", "files_edit_workbook", "files_undo_document_edit", "editor_write_new_document", "files_combine_pdfs", "files_split_pdf"],
            ["document", "documents", "doc", "docx", "pdf", "word", "excel", "xlsx", "xls", "spreadsheet", "sheet", "workbook", "cell", "cells", "powerpoint", "pptx", "slides?", "presentation", "csv", "report", "letter", "essay", "notepad", "editor", "write", "summari[sz]e", "compare", "table", "combine", "merge", "join",
             @"likh\w*", @"parh\w*", @"padh\w*", "khat", "darkhwast", "dastavez", "report bana", "sheet bana",
             "دستاویز", "لکھو", "لکھ دو", "پڑھو", "خط", "درخواست", "ایکسل", "رپورٹ", "پی ڈی ایف", "خلاصہ", "ورڈ"]),   // finding 3: PDF, summary, Word in Urdu script
        new("apps", "Windows and on-screen control: list/focus/arrange windows, read and operate app controls, keys, scroll, drag, screenshots, workspaces",
            ["apps_list_windows", "apps_focus_window", "apps_arrange_windows", "ui_observe", "ui_invoke", "ui_set_value", "ui_type_text", "dictation_type", "ui_click", "ui_drag_path", "ui_capture_window",
             "ui_scroll", "ui_set_state", "ui_select_option", "ui_press_keys", "ui_drag", "workspace_save", "workspace_restore", "workspace_list", "screen_look", "files_check_saved"],
            ["draw", "paint", "save as", "png", "jpe?g", "bmp", "window", "windows", "screen", "click", "button", "type", "press", "keys", "shortcut", "scroll", "drag", "checkbox", "dropdown", "menu", "focus", "arrange", "side by side", "snap", "workspace", "layout", "look at", "settings dialog", "calculator", "paint", "on the left", "on the right", "left half", "right half", "next to each other",
             @"daba\w*", "click karo", "screen par", "screen pe", "screen dekho", "khidki",
             "اسکرین", "کلک", "دباؤ", "دیکھو", "ونڈو"]),
        new("browser", "The visible browser: open websites, YouTube, ChatGPT drafts, read and operate page elements, fill and submit forms",
            ["browser_open_url", "browser_youtube_play", "browser_chatgpt_draft", "browser_observe", "browser_search", "browser_click", "browser_fill", "browser_back", "browser_fill_form", "browser_submit_form"],
            ["browser", "website", "site", "web ?page", "url", "link", "youtube", "video", "chatgpt", "google", "edge", "chrome", "form", "sign ?up", "register", "submit", "tab", "https?", "www", @"[\w-]+\.(?:com|pk|org|net|io|ai|app)",
             "gaana", "gana", "song", @"chala\w*", @"laga\w*", "website kholo",
             "ویب", "سائٹ", "یوٹیوب", "گانا", "ویڈیو", "فارم"]),
        new("web", "Research the web privately with sources, compare products, extract tables across pages, check and download files",
            ["web_research", "web_extract", "web_compare", "web_download_check", "web_download"],
            ["research", "search", "look up", "find out", "news", "weather", "forecast", "price", "prices", "cost", "compare", "review", "reviews", "latest", "score", "download", "sources?", "online", "internet", "web",
             @"khab[a]?r\w*", "mausam", "qeemat", "keemat", "rate", "maloom karo", "pata karo", "download karo",
             "خبر", "موسم", "قیمت", "معلوم", "ڈاؤن لوڈ", "انٹرنیٹ"]),
        new("mail_calendar", "Open an email draft in the mail app (the user sends it); add a calendar event",
            ["mail_draft_open", "calendar_create_event"],
            ["email", "e-mail", "mail", "gmail", "outlook", "send", "reply", "calendar", "meeting", "appointment", "remind", "reminder", "schedule", "event", "invite",
             @"bhej\w*", "mulaqat", "meeting rakho", "yaad dilana",
             "ای میل", "بھیجو", "ملاقات", "کیلنڈر"]),
        new("pc", "PC health: performance, startup apps, installed apps, network, power, folder sizes, cleanup to the Recycle Bin, temp files, Settings pages, uninstall, desktop wallpaper",
            ["desktop_set_wallpaper", "desktop_get_wallpaper", "pc_check_performance", "pc_folder_sizes", "pc_list_startup_apps", "pc_list_installed_apps", "pc_check_network", "pc_power_status",
             "pc_cleanup_preview", "pc_cleanup_apply", "pc_open_settings_page", "pc_uninstall_app", "pc_check_uninstall", "cleanup_preview_temp", "cleanup_apply_temp"],
            ["slow", "fast", "lag", "performance", "cpu", "memory", "ram", "startup", "boot", "installed", "uninstall", "remove app", "program", "programs", "network", "wifi", "wi-fi", "internet", "offline", "connection", "battery", "power", "charging",
             "space", "storage", "disk", "drive", "temp", "temporary", "clean", "cleanup", "free up", "junk", "cache", "settings", "bluetooth", "display", "sound", "update",
             "wallpapers?", "background", "desktop picture", "wallpaper badlo", "wallpaper lagao", "وال پیپر",
             "ahista", "aahista", "dheema", "slow hai", "hang", "atak", "jagah", "khali", "net nahi", "internet nahi", "battery", "saaf karo", "safai",
             "سست", "آہستہ", "ہینگ", "جگہ", "بیٹری", "انٹرنیٹ", "صفائی", "سیٹنگ"]),
        // G-2: install and update free apps through the Windows Package Manager (exact package, approval, verification)
        new("packages", "Find apps to install with the Windows Package Manager (winget), install or update one exact package after approval, check an install",
            ["apps_search_packages", "apps_install_package", "apps_update_package", "apps_check_package", "apps_open_store"],
            ["install", "installer", "reinstall", "update", "upgrade", "winget", "package", "packages", "download (?:an? )?app", "free app", "newer version", "latest version",
             "install karo", "install kar do", "update karo", "update kar do", "daal do", "dal do", "nayi version", "naya version",
             "انسٹال", "اپڈیٹ", "اپ ڈیٹ"]),
        new("memory", "Remember, recall, correct or forget facts about the user; memory settings and export",
            ["memory_remember", "memory_forget", "memory_correct", "memory_recall", "memory_settings", "memory_export"],
            ["remember", "forget", "recall", "my name is", "note that", "keep in mind", "what do you know about me", "about me", "(?:your|my) memory", "memories",
             "yaad rakho", "yaad rakhna", "yaad hai", "bhool jao", "bhul jao", "یاد رکھو", "یاد رکھنا", "یاد ہے", "بھول جاؤ"]),
        // integration U7-U9: U7 code/creative/SDK tools and U8 workflow tools get families too (none is left unclassified)
        new("code", "Code projects: list, read and search source files, find build errors, propose/apply/undo patches, plan or run an isolated build check",
            ["code_list_files", "code_read_file", "code_search", "code_find_build_errors", "code_propose_patch", "code_apply_patch", "code_undo_patch", "code_build_plan", "code_build_check"],
            ["code", "coding", "source", "project", "repo", "repository", "build", "compile", "compiler", "bug", "bugs", "error", "errors", "exception", "fix", "patch", "diff", "function",
             "csproj", "sln", "dotnet", "npm", "python", "javascript", "typescript", "c#",
             "code theek", "code dekho", "error aa raha", "کوڈ"]),
        new("creative", "Make new files: diagrams and flowcharts (PNG or SVG), country or point maps, images with shapes and captions (posters, collages, flags), files filled from a template",
            ["create_diagram", "create_map", "create_image_composition", "create_from_template"],
            ["diagram", "flowchart", "maps?", "paint", "flow chart", "chart", "org chart", "mind ?map", "image", "picture", "poster", "banner", "collage", "composition", "thumbnail", "template", "invitation", "certificate", "draw", "flags?", "logo",
             "tasveer", "naqsha", "jhanda", "diagram bana", "poster bana", "تصویر", "نقشہ", "خاکہ", "پوسٹر", "جھنڈا", "پرچم"]),
        new("workflows", "Saved workflows: save a finished task as a workflow, review, run, list, manage (enable/disable/rename/export/import) and schedule reminders",
            ["workflow_save", "workflow_review", "workflow_run", "workflow_list", "workflow_manage", "workflow_schedule"],
            ["workflow", "workflows", "routine", "macro", "automate", "automation", "every day", "every morning", "every week", "daily", "weekly", "repeat", "same as last time", "replay", "remind", "reminder", "schedule",
             "roz", "har roz", "har hafte", "dobara", "phir se", "روزانہ", "ہر روز", "دوبارہ", "پھر سے"]),
        new("tasks", "Background tasks: start one, check status, pause/resume/cancel, add an instruction",
            ["task_delegate", "task_status", "task_control", "task_instruct", "routine_manage"],
            ["every day", "everyday", "each day", "daily", "every night", "every morning", "every evening", "every week", "weekly", "every month", "monthly", "weekdays", "every monday", "every tuesday", "every wednesday", "every thursday", "every friday", "every saturday", "every sunday",
             "recurring", "routine", "routines", "schedule", "scheduled", "on a schedule", "repeat", "regularly", "daily basis", "daily bases", "daily base", "todo", "to-do", "har roz", "roz", "rozana", "har din", "روزانہ", "ہر روز", "ہر دن",
             "task", "tasks", "background", "in the background", "later", "meanwhile", "while i", "keep working", "status", "progress", "pause", "resume", "continue", "cancel", "stop the task", "how far",
             "kaam", "baad mein", "peeche", "jari rakho", "jaari rakho", "ruk jao", "rok do", "kahan tak",
             "کام", "بعد میں", "جاری رکھو", "روک دو"]),
    ];

    private readonly IReadOnlyList<ToolFamily> _families;
    private readonly Dictionary<string, string> _familyOfTool = new(StringComparer.Ordinal);
    // Final-perf (matched startup series, CI 46673282556): compiling these keyword patterns (RegexOptions.Compiled emits
    // and JITs code for every family) ran in AppHost's constructor on every start, although only provider runs select
    // tools. They are built on the first selection instead (thread-safe, once).
    private readonly Lazy<(Dictionary<string, Regex> Latin, Dictionary<string, Regex> Script)> _patterns;

    public ToolSelector(IReadOnlyList<ToolFamily>? families = null)
    {
        _families = families ?? DefaultFamilies;
        foreach (var f in _families)
            foreach (var t in f.Tools) _familyOfTool.TryAdd(t, f.Name);
        _patterns = new(BuildPatterns, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private (Dictionary<string, Regex> Latin, Dictionary<string, Regex> Script) BuildPatterns()
    {
        var latinRx = new Dictionary<string, Regex>(StringComparer.Ordinal);
        var scriptRx = new Dictionary<string, Regex>(StringComparer.Ordinal);
        foreach (var f in _families)
        {
            var latin = f.Keywords.Where(k => k.All(c => c < 0x0600)).ToList();
            var script = f.Keywords.Where(k => k.Any(c => c >= 0x0600)).ToArray();
            if (latin.Count > 0)
                latinRx[f.Name] = new Regex(@"(?<![\p{L}\p{N}_])(?:" + string.Join("|", latin) + @")(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
            // Urdu script: a keyword must start a word (suffixes like فائلیں are fine), so ونڈو never matches inside ڈھونڈو
            if (script.Length > 0)
                scriptRx[f.Name] = new Regex(@"(?<![\p{L}\p{Mn}])(?:" + string.Join("|", script.Select(Regex.Escape)) + ")", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        }
        return (latinRx, scriptRx);
    }

    /// <summary>For tests: have the keyword patterns been built (they are built on the first selection only)?</summary>
    internal bool PatternsBuilt => _patterns.IsValueCreated;

    public IReadOnlyList<ToolFamily> Families => _families;

    /// <summary>The family a tool belongs to, or null (then it is always offered).</summary>
    public string? FamilyOf(string tool) => _familyOfTool.GetValueOrDefault(tool);

    /// <summary>
    /// Chooses the tools for a request. <paramref name="request"/> is the user's own words; <paramref name="context"/> is
    /// earlier conversation lines or task evidence (it can only add families: it selects schemas, never authority).
    /// </summary>
    public ToolSelectionResult Select(string request, IEnumerable<string> context, IReadOnlyCollection<string> registered, bool openTask = false, IEnumerable<string>? extraFamilies = null)
    {
        var families = new List<string>();
        var reasons = new List<string>();
        void Add(string family, string why)
        {
            if (families.Contains(family) || _families.All(f => f.Name != family)) return;
            families.Add(family); reasons.Add(family + ": " + why);
        }
        foreach (var f in _families)
            if (Matches(f, request) is { } hit) Add(f.Name, "request \"" + hit + "\"");
        foreach (var line in context)
        {
            foreach (Match m in Mention.ToolName.Matches(line))
                if (FamilyOf(m.Value) is { } fam) Add(fam, "context mentions " + m.Value);
            foreach (var f in _families)
                if (Matches(f, line) is { } hit) Add(f.Name, "context \"" + hit + "\"");
        }
        if (openTask) Add("tasks", "a task is open");
        foreach (var e in extraFamilies ?? []) Add(e, "requested");
        return new ToolSelectionResult(families, ToolsFor(families, registered), reasons);
    }

    /// <summary>Core + the given families + every registered tool that belongs to no family, in registry order.</summary>
    public IReadOnlyList<string> ToolsFor(IEnumerable<string> families, IReadOnlyCollection<string> registered)
    {
        var want = new HashSet<string>(CoreTools, StringComparer.Ordinal);
        foreach (var name in families)
            if (_families.FirstOrDefault(f => f.Name == name) is { } f) want.UnionWith(f.Tools);
        return registered.Where(t => want.Contains(t) || FamilyOf(t) is null && !CoreTools.Contains(t)).ToList();
    }

    /// <summary>Holder class: a static field of ToolSelector itself would be compiled when the constructor first reads
    /// <see cref="DefaultFamilies"/> (all static initializers of a type run together).</summary>
    private static class Mention
    {
        public static readonly Regex ToolName = new(@"\b[a-z]+(?:_[a-z]+)+\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    private string? Matches(ToolFamily f, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var (latinRx, scriptRx) = _patterns.Value;
        if (latinRx.TryGetValue(f.Name, out var rx) && rx.Match(text) is { Success: true } m) return m.Value;
        if (scriptRx.TryGetValue(f.Name, out var sx) && sx.Match(text) is { Success: true } u) return u.Value;
        return null;
    }

    /// <summary>The loader function the model calls when a tool it needs isn't in its list (same turn, no user round-trip).</summary>
    public ToolDefinition LoaderDefinition()
    {
        var names = _families.Select(f => f.Name).Append("all").ToArray();
        var desc = "Loads more tools into this conversation. Call it when the tool you need isn't in your list, then use the tool in the next step. " +
                   "Loading changes nothing on the PC and needs no permission. Families: " + string.Join("; ", _families.Select(f => f.Name + " (" + f.Summary + ")")) + ".";
        return new ToolDefinition(LoaderName, desc,
            Schema.Object(("families", new JsonObject { ["type"] = "array", ["description"] = "Families to load", ["items"] = Schema.Str("Family", null, 32, names), ["minItems"] = 1, ["maxItems"] = names.Length }, true)),
            RiskTier.Read, false);
    }

    /// <summary>The families named in a loader call that exist ("all" = every family). Unknown names are ignored.</summary>
    public IReadOnlyList<string> ParseLoad(JsonObject args)
    {
        var asked = (args["families"] as JsonArray)?.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList() ?? [];
        if (asked.Contains("all")) return _families.Select(f => f.Name).ToList();
        return asked.Where(a => _families.Any(f => f.Name == a)).Distinct().ToList();
    }
}

/// <summary>
/// Rough, provider-neutral token estimate (about 4 characters per token for English JSON; Urdu script is denser, so
/// counted per character/2). Always labelled an estimate; provider-reported counts win when they arrive.
/// </summary>
public static class TokenEstimate
{
    public static long OfText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        long latin = 0, other = 0;
        foreach (var c in s) if (c < 0x0250) latin++; else other++;
        return (latin + 3) / 4 + (other + 1) / 2;
    }

    /// <summary>The definitions as providers send them (name, description, JSON schema).</summary>
    public static long OfTools(IEnumerable<ToolDefinition> tools) =>
        tools.Sum(t => OfText(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = t.ParametersSchema.DeepClone() }.ToJsonString()));
}
