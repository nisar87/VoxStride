using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Agent;

/// <summary>
/// What the user's words require of the WHOLE assignment (owner correction phase 2026-12-02, P2 and P5): the output
/// format(s), how many separate deliverables, the items each one is for, the browser, the destination folder. A tool call
/// that succeeded is not a finished task; these requirements are what "finished" is checked against. Read from the
/// user's own words with general patterns (formats, counts, lists, browsers, folders), never from fixed example phrases.
/// </summary>
public sealed record TaskRequirements(
    IReadOnlyList<string> Formats,
    int? Count,
    int MinCount,
    bool Separate,
    IReadOnlyList<string> Items,
    string? Browser,
    string? Folder)
{
    public static readonly TaskRequirements None = new([], null, 0, false, [], null, null);

    /// <summary>
    /// The user means their own browser that is already open ("my Chrome", "my existing Chrome", "my browser", "the tab
    /// where it says…"): page steps go to it through the VoxStride extension, never to a new VoxStride window (owner fix
    /// 2026-12-15: "open my Chrome LinkedIn tab" started a separate, signed-out Chrome).
    /// </summary>
    public bool OwnBrowser { get; init; }

    /// <summary>True when anything checkable was asked (a format, a number, separate items, a browser or a folder).</summary>
    public bool Any => Formats.Count > 0 || Count is not null || MinCount > 1 || Separate || Browser is not null || Folder is not null || OwnBrowser;

    /// <summary>How many deliverables the request needs at least (0 when no number follows from it).</summary>
    public int Needed => Count ?? (Separate && Items.Count >= 2 ? Items.Count : MinCount);

    /// <summary>One plain sentence of what was asked, for the AI and for the user.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        var what = Formats.Count == 0 ? "file" : string.Join(" + ", Formats.Select(FormatName));
        if (Needed > 1) parts.Add($"{Needed} separate {what}{(Formats.Count == 1 ? "s" : " files")}");
        else if (Formats.Count > 0) parts.Add(what);
        if (Separate && Items.Count >= 2) parts.Add("one for each of: " + string.Join(", ", Items));
        else if (Separate) parts.Add("each with its own content");
        if (Folder is not null) parts.Add("saved in " + Folder);
        if (Browser is not null) parts.Add("using " + (OwnBrowser ? "your own " : "") + BrowserName(Browser));
        else if (OwnBrowser) parts.Add("in your own browser");
        return string.Join("; ", parts);
    }

    public static string FormatName(string f) => f switch { "png" or "jpg" or "bmp" or "gif" => f.ToUpperInvariant() + " picture", "pdf" => "PDF", "docx" => "Word document", "xlsx" => "Excel sheet", "pptx" => "PowerPoint deck", _ => f.ToUpperInvariant() + " file" };
    public static string BrowserName(string b) => b switch { "chrome" => "Google Chrome", "msedge" => "Microsoft Edge", "firefox" => "Firefox", "brave" => "Brave", "opera" => "Opera", _ => b };

    // ---------------- reading the user's words ----------------

    private static readonly (string Format, Regex Pattern)[] FormatPatterns =
    [
        ("pdf", new(@"\bpdfs?\b|پی\s*ڈی\s*ایف", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("docx", new(@"\bdocx\b|\bms\s*word\b|\bword\s+(?:files?|documents?|docs?|format)\b|\bin\s+word\b|\bورڈ\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("xlsx", new(@"\bxlsx\b|\bexcel\b|\bspread\s?sheets?\b|ایکسل", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("pptx", new(@"\bpptx\b|\bpower\s?point\b|\bpresentations?\b|\bslide\s?(?:deck|show)s?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("csv", new(@"\bcsv\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("txt", new(@"\btxt\b|\b(?:plain\s+)?text\s+files?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("md", new(@"\bmarkdown\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("html", new(@"\bhtml\b|\bweb\s?pages?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        // §9: pictures saved from an app (Paint), checked by files_check_saved
        ("png", new(@"\bpng\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("jpg", new(@"\bjpe?g\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("bmp", new(@"\bbmp\b|\bbitmap\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
    ];

    /// <summary>A format named as the output without a creation verb: "as a PDF", "in Excel", "PDF mein".</summary>
    private static readonly Regex FormatAsOutput = new(@"\b(?:as|in|into|to)\s+(?:an?\s+)?(?:pdf|word|docx|excel|xlsx|csv|powerpoint|pptx|spreadsheet|text\s+file|png|jpe?g|bmp|bitmap)\b|\b(?:pdf|word|excel)\s+(?:mein|main|me)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OwnBrowserPattern = new(
        @"\b(?:my|mera|meri|mere|existing|already\s+open(?:ed)?)\s+(?:own\s+|existing\s+)?(?:google\s+chrome|chrome|microsoft\s+edge|edge|browser|brave|opera|vivaldi)\b" +
        @"|\b(?:the|that|my|existing|already\s+open(?:ed)?)\s+tabs?\s+(?:where|that|which|with|called|named|titled|of|for)\b|\b(?:existing|already\s+open(?:ed)?|my)\s+tabs?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex BrowserPattern = new(@"\b(?<b>google\s+chrome|chrome|microsoft\s+edge|edge|firefox|brave|opera)\b|(?<u>کروم)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FolderPattern = new(@"\b(?:on|to|in|into|inside|par|mein|main)\s+(?:my\s+|the\s+)?(?<f>desktop|documents|downloads|pictures|music|videos)\b(?!\s+(?:app|application))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const string Deliverable = @"(?:files?|pdfs?|documents?|docs?|docx|sheets?|spreadsheets?|workbooks?|presentations?|decks?|reports?|copies|pages?|csvs?|letters?)";
    private static readonly Regex SeparatePattern = new(@"\b(?:separate|separately|individual|each|every|per|alag(?:\s+alag)?|har\s+(?:ek|aik)|one\s+for\s+each)\b|الگ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PluralDeliverable = new(@"\b(?:pdfs|(?:pdf|word|excel|text|csv|powerpoint)\s+(?:files|documents|docs|sheets)|files|documents|docs|spreadsheets|workbooks|presentations|decks|reports)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PathPattern = new(@"(?:\b[A-Za-z]:[\\/]|\\\\|(?<![\w.:/])~?/)[^\s'""<>|]+", RegexOptions.CultureInvariant);
    private static string PathTail(string path) => path.TrimEnd('\\', '/', '.', ',', ';', ')').Split('\\', '/').LastOrDefault(x => x.Length > 0) ?? "";
    private static readonly Regex FileName = new(@"[\p{L}\p{Nd}_\-()\[\]]+\.(?:pdf|docx?|xlsx?|csv|pptx?|txt|md|html?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Asking for something new to be produced (counts and "separate files" only mean deliverables then).</summary>
    private static readonly Regex CreateVerb = new(@"\b(?:create|make|generate|write|save|export|prepare|produce|draft|build|put|convert|turn|banao|banayein|banaen|bana\s+do|likho|tayyar|tayar)\b|بناؤ|بنائیں|لکھو"
        // "I want / need / give me two separate PDFs": asking for outputs, only when a count or "separate" follows (a P5
        // held-out miss, 2026-12-04); "I need the pdf in Documents" stays a reference to an existing file
        + @"|\b(?:want|need|give\s+me|chahiye|chahye)\b(?=.{0,30}?\b(?:\d{1,2}|two|three|four|five|six|seven|eight|nine|ten|separate|alag|do|teen|char|chaar)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CountPattern = new(@"\b(?<n>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|do|teen|char|chaar|paanch|panch|chay|chhe)\s+(?:(?:separate|different|individual|new|alag|pdf|word|excel|text|csv|powerpoint|small|short)\s+){0,3}" + Deliverable + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> NotItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "my", "your", "our", "their", "this", "that", "these", "those", "it", "them", "me", "us", "i", "you", "and", "aur", "or", "&",
        "for", "of", "about", "on", "in", "to", "into", "with", "from", "by", "at", "as", "per", "each", "every", "separate", "separately", "different",
        "individual", "new", "all", "both", "some", "ke", "ki", "ka", "liye", "lie", "liay", "mein", "main", "par", "se", "ko", "alag", "har", "ek", "aik",
        "please", "plz", "then", "also", "too", "just", "only", "now", "today", "tomorrow", "current", "latest",
        "create", "make", "write", "save", "put", "open", "generate", "build", "prepare", "export", "send", "give", "show", "get", "find", "search",
        "banao", "bana", "banana", "likho", "save karo", "karo", "kar", "do", "dein", "dena", "chahiye", "is", "are", "be", "will", "can", "should",
        "png", "jpg", "jpeg", "bmp", "picture", "image", "pdf", "pdfs", "word", "docx", "excel", "xlsx", "csv", "txt", "html", "markdown", "powerpoint", "pptx", "file", "files", "document", "documents",
        "doc", "docs", "sheet", "sheets", "spreadsheet", "spreadsheets", "workbook", "presentation", "presentations", "deck", "decks", "report", "reports",
        "copy", "copies", "page", "pages", "format", "folder", "desktop", "downloads", "chrome", "edge", "firefox", "browser", "one", "two", "three",
        "four", "five", "six", "seven", "eight", "nine", "ten", "city", "cities", "country", "countries", "information", "info", "data", "details",
    };

    public static TaskRequirements Extract(string? words)
    {
        if (string.IsNullOrWhiteSpace(words)) return None;
        // a file name the user mentions ("from sales-w47.csv", "open notes.pdf") is an input, not the requested output format
        // a folder path is not request words: "…\Documents\house.png" asked for one picture, not "documents" (Windows CI
        // finding 2026-12-04); a path counts only by its file name, which the rules below already handle
        var w = FileName.Replace(PathPattern.Replace(words.Trim(), m => " " + PathTail(m.Value) + " "), " ");
        var formats = FormatPatterns.Where(p => p.Pattern.IsMatch(w)).Select(p => p.Format).ToList();
        var creating = CreateVerb.IsMatch(w);
        int? count = null;
        if (creating && CountPattern.Match(w) is { Success: true } cm && Number(cm.Groups["n"].Value) is { } n and >= 1 and <= 50) count = n;
        var separate = creating && SeparatePattern.IsMatch(w);
        if (!creating) formats = formats.Count > 0 && FormatAsOutput.IsMatch(w) ? formats : [];
        var items = LongestList(w);
        var min = creating && count is null && (separate || PluralDeliverable.IsMatch(w)) && (formats.Count > 0 || separate) ? 2 : 0;
        if (count is null && separate && items.Count >= 2) count = items.Count;
        if (!separate && count is { } c && items.Count == c) separate = true; // "3 PDFs for Lahore, Karachi and Quetta"
        string? browser = null;
        if (BrowserPattern.Match(w) is { Success: true } bm)
            browser = bm.Groups["u"].Success ? "chrome" : bm.Groups["b"].Value.ToLowerInvariant() switch
            {
                var x when x.Contains("chrome") => "chrome",
                var x when x.Contains("edge") => "msedge",
                var x => x,
            };
        var folder = creating && FolderPattern.Match(w) is { Success: true } fm ? char.ToUpperInvariant(fm.Groups["f"].Value[0]) + fm.Groups["f"].Value[1..].ToLowerInvariant() : null;
        var own = OwnBrowserPattern.IsMatch(w);
        if (formats.Count == 0 && count is null && min < 2 && !separate && browser is null && folder is null && !own) return None;
        return new TaskRequirements(formats, count, min, separate, separate ? items : [], browser, folder) { OwnBrowser = own };
    }

    private static int? Number(string s) => int.TryParse(s, out var n) ? n : s.ToLowerInvariant() switch
    {
        "one" => 1, "two" or "do" => 2, "three" or "teen" => 3, "four" or "char" or "chaar" => 4, "five" or "paanch" or "panch" => 5, "six" or "chay" or "chhe" => 6,
        "seven" => 7, "eight" => 8, "nine" => 9, "ten" => 10, "eleven" => 11, "twelve" => 12, _ => null,
    };

    /// <summary>The longest "A, B and C" / "A aur B" list of short names in the words (each item 1–3 words).</summary>
    internal static List<string> LongestList(string text)
    {
        var tokens = Regex.Matches(text, @"[\p{L}\p{M}][\p{L}\p{M}\p{Nd}'’.\-]*|,|&|،").Select(m => m.Value.TrimEnd('.')).ToList();
        List<string> best = [];
        for (var start = 0; start < tokens.Count; start++)
        {
            var items = new List<string>();
            var i = start;
            var sawAnd = false;
            while (i < tokens.Count)
            {
                var item = new List<string>();
                while (i < tokens.Count && item.Count < 3 && !IsSeparator(tokens[i]) && (!NotItems.Contains(tokens[i]) || NamePrefix(tokens, i))) item.Add(tokens[i++]);
                if (item.Count == 0) break;
                items.Add(string.Join(' ', item));
                if (i >= tokens.Count || !IsSeparator(tokens[i])) break;
                var sepStart = i;
                while (i < tokens.Count && IsSeparator(tokens[i])) { if (tokens[i] is not ("," or "،")) sawAnd = true; i++; }
                if (i >= tokens.Count) { i = sepStart; break; }
            }
            if (items.Count >= 2 && sawAnd && items.Count > best.Count) best = items;
        }
        // "Lahore, Karachi and Islamabad weather": a lowercase topic word after the last name belongs to the whole list
        if (best.Count >= 2 && best.Take(best.Count - 1).All(x => x.Split(' ').All(Capitalized)))
        {
            var last = best[^1].Split(' ').ToList();
            while (last.Count > 1 && !Capitalized(last[^1])) last.RemoveAt(last.Count - 1);
            best[^1] = string.Join(' ', last);
        }
        return best.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"New York", "San Diego", "The Hague": a capitalized prefix word followed by a capitalized name.</summary>
    private static bool NamePrefix(List<string> t, int i) =>
        t[i] is "New" or "San" or "Santa" or "Saint" or "St" or "Los" or "Las" or "Le" or "La" or "El" or "Al" or "The"
        && i + 1 < t.Count && Capitalized(t[i + 1]) && !NotItems.Contains(t[i + 1]) && !IsSeparator(t[i + 1]);

    private static bool Capitalized(string w) => w.Length > 0 && (char.IsUpper(w[0]) || !char.IsLower(w[0]) && !char.IsUpper(w[0])); // scripts without case count

    private static bool IsSeparator(string t) => t is "," or "،" or "&" || t.Equals("and", StringComparison.OrdinalIgnoreCase) || t.Equals("aur", StringComparison.OrdinalIgnoreCase) || t.Equals("or", StringComparison.OrdinalIgnoreCase) || t == "اور";
}

/// <summary>The task-level verdict (P5): a successful tool call is not a finished task.</summary>
public enum TaskVerdict { InProgress, Verified, Partial, Unverified, Failed, Blocked, Cancelled }

/// <summary>How far one assignment is from its requirements, after each step.</summary>
public sealed record TaskProgress(TaskVerdict Verdict, IReadOnlyList<string> Done, IReadOnlyList<string> Missing, IReadOnlyList<string> Problems)
{
    public bool Finished => Missing.Count == 0 && Problems.Count == 0;
}

/// <summary>
/// Records the steps of one assignment and checks them against its <see cref="TaskRequirements"/>: documents in the
/// requested format, the requested number, one per requested item, no two with the same content, in the requested
/// folder, browser steps in the requested browser. The same ledger serves the live companion (its progress goes back to
/// the AI inside the same turn, so it continues instead of stopping after one file) and the end-of-turn report to the user.
/// </summary>
public sealed class TaskLedger(TaskRequirements requirements)
{
    /// <summary>A file a step produced. <paramref name="Body"/> is null when the content isn't known (combine, split, convert):
    /// then only its format, name and folder are checked.</summary>
    private sealed record Doc(string Format, string Path, string Name, string Title, string? Body, bool Verified, string? FolderArg);
    private readonly List<Doc> _docs = [];
    private readonly List<string> _blocked = [];
    private readonly List<string> _wrongBrowser = [];
    private readonly List<string> _failed = [];
    private int _cancelled, _unverified, _steps;

    public TaskRequirements Requirements { get; private set; } = requirements;
    public int Steps => _steps;

    /// <summary>Is the user's own browser connected through the extension? (null: not known here; the tools decide)</summary>
    public Func<bool>? UserBrowserConnected { get; init; }

    /// <summary>Page tools that work in whatever browser is current and take no "browser" argument.</summary>
    private static readonly HashSet<string> CurrentPageTools = new(StringComparer.Ordinal)
    { "browser_observe", "browser_click", "browser_fill", "browser_fill_form", "browser_submit_form", "browser_back" };

    /// <summary>More words of the same turn arrived: requirements are read again from the fuller words.</summary>
    public void Update(TaskRequirements fuller) { if (fuller.Any) Requirements = fuller; }

    /// <summary>
    /// P3: the user's named browser holds for every step of the assignment. A step that can take a browser and names none
    /// gets the user's; a step that names a different one is refused (the AI must not switch on its own). Returns the
    /// arguments to use (a copy when changed) or a refusal.
    /// </summary>
    public JsonObject Enforce(ToolDefinition def, JsonObject args, out ToolResult? refusal)
    {
        refusal = null;
        // P5: no repeated identical actions: a change that already succeeded isn't made twice (a second identical file),
        // and the same failing call isn't retried a third time (it would only fail again and cost calls)
        var sig = def.Name + "|" + args.ToJsonString();
        if (def.Mutates && CreatesSomething(def.Name) && _succeeded.Contains(sig))
        {
            refusal = ToolResult.Fail("already_done", "This exact step already succeeded in this task, so I didn't do it again. Continue with what is still missing, or tell the user it's done.");
            return args;
        }
        // §14 recovery (handoff item 4): when the action itself failed, the same call fails the same way: no identical
        // retry at all. One materially different method may follow; once that has failed too, the tools that failed
        // this way are not tried again in this assignment, so the assistant stops and reports instead of spiralling.
        if (_actionFailed.Contains(sig))
        {
            refusal = ToolResult.Fail("repeated_failure", "This exact step already failed (the action itself failed), so repeating it would fail the same way. "
                + (_actionFailedCount >= 2 ? "A different method failed too: stop and tell the user what was tried and the specific errors." : "Try one materially different method (another tool or app, the menu instead of a shortcut), or tell the user the specific error."));
            return args;
        }
        if (_actionFailedCount >= 2 && _actionFailedTools.Contains(def.Name))
        {
            refusal = ToolResult.Fail("repeated_failure", $"{def.Name} already failed in this task and a different method failed too, so I didn't try it again. Tell the user what was tried and the specific errors.");
            return args;
        }
        if (_failures.TryGetValue(sig, out var n) && n >= 2)
        {
            refusal = ToolResult.Fail("repeated_failure", "This exact step already failed twice with the same input. Don't repeat it: try a different way, or tell the user what didn't work.");
            return args;
        }
        if (Requirements.OwnBrowser)
        {
            // the user's own, already-open browser: through the extension or not at all
            if (UserBrowserConnected?.Invoke() == false && (CurrentPageTools.Contains(def.Name) || def.ParametersSchema["properties"]?["browser"] is not null))
            {
                refusal = ToolResult.Fail("extension_not_connected", Tools.BrowserChoice.ConnectExtensionHelp);
                return args;
            }
            if (def.ParametersSchema["properties"]?["browser"] is not null)
            {
                var named = args["browser"] is JsonValue nv && nv.TryGetValue<string>(out var nb) ? Tools.BrowserChoice.Normalize(nb) : null;
                if (named is not null && named != Tools.BrowserChoice.Mine && Requirements.Browser is { } said && named != said)
                {
                    refusal = ToolResult.Fail("wrong_browser", $"The user asked for their own {TaskRequirements.BrowserName(said)}, not {TaskRequirements.BrowserName(named)}. Use browser 'mine'.");
                    return args;
                }
                if (named == Tools.BrowserChoice.Mine) return args;
                var mine = (JsonObject)args.DeepClone();
                mine["browser"] = Tools.BrowserChoice.Mine;
                Log.Info("run", $"{def.Name}: the user's own browser applied (they said 'my …' or named an open tab)");
                return mine;
            }
            return args;
        }
        if (Requirements.Browser is not { } want || def.ParametersSchema["properties"]?["browser"] is null) return args;
        var asked = args["browser"] is JsonValue v && v.TryGetValue<string>(out var b) ? Tools.BrowserChoice.Normalize(b) : null;
        if (asked == want) return args;
        if (asked is not null)
        {
            refusal = ToolResult.Fail("wrong_browser", $"The user asked for {TaskRequirements.BrowserName(want)}, not {TaskRequirements.BrowserName(asked)}. Use browser '{(want == "msedge" ? "edge" : want)}', or ask the user before using another browser.");
            return args;
        }
        var copy = (JsonObject)args.DeepClone();
        copy["browser"] = want == "msedge" ? "edge" : want;
        Log.Info("run", $"{def.Name}: the user's browser {want} applied (the model named none)");
        return copy;
    }

    /// <summary>Steps whose repeat makes a duplicate (a second file, event, download…); scrolling or "back" may repeat.</summary>
    public static bool CreatesSomething(string tool) =>
        tool.StartsWith("create_", StringComparison.Ordinal) || tool is "files_create_document" or "files_create_folder" or "files_copy" or "files_combine_pdfs"
            or "files_split_pdf" or "memory_remember" or "calendar_create_event" or "mail_draft_open" or "web_download" or "apps_install_package" or "workflow_save";

    private readonly HashSet<string> _succeeded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _actionFailed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _actionFailedTools = new(StringComparer.Ordinal);
    private int _actionFailedCount;

    /// <summary>The next step after a failure, from its kind; after "the action itself failed" it also says whether the
    /// one different method is still open or was already used (§14 recovery).</summary>
    public string NextStepAfter(ToolResult r)
    {
        var kind = FailureKinds.Classify(r.ErrorCode);
        if (kind != FailureKind.ActionFailed) return FailureKinds.NextStep(kind);
        return _actionFailedCount >= 2
            ? "The action failed again with a different method. Don't try more variations: tell the user what was tried and the specific errors."
            : FailureKinds.NextStep(kind) + " Don't repeat the same call.";
    }

    public void Record(string tool, JsonObject args, ToolResult r, bool mutates)
    {
        _steps++;
        var sig = tool + "|" + args.ToJsonString();
        if (r.Outcome == ToolOutcome.Success && r.Verified) _succeeded.Add(sig);
        else if (r.Outcome == ToolOutcome.Failure && r.ErrorCode is not ("already_done" or "repeated_failure" or "approval_declined" or "cancelled"))
        {
            _failures[sig] = _failures.GetValueOrDefault(sig) + 1;
            if (FailureKinds.Classify(r.ErrorCode) == FailureKind.ActionFailed && _actionFailed.Add(sig)) { _actionFailedCount++; _actionFailedTools.Add(tool); }
        }
        if (r.ErrorCode is "already_done" or "repeated_failure") return;   // a refused repeat changes nothing
        var status = ExecutionStatuses.Classify(r, mutates);
        if (status == ExecutionStatus.Cancelled) { _cancelled++; return; }
        if (r.Outcome == ToolOutcome.Failure)
        {
            if (Blocking(r.ErrorCode)) _blocked.Add($"{tool}: {r.Message ?? r.ErrorCode}");
            else _failed.Add($"{tool}: {r.Message ?? r.ErrorCode}");
            return;
        }
        if (mutates && status == ExecutionStatus.Unverified) _unverified++;
        if (Requirements.Browser is { } want && BrowserUsed(args, r) is { } used && used != want) _wrongBrowser.Add(TaskRequirements.BrowserName(used));
        // §9: a file another app saved (Paint "Save as PNG"), confirmed from its own bytes, is a delivered output
        if (tool == VoxStride.Core.Tools.SavedFileCheckTool.Name)
        {
            if (r.Outcome == ToolOutcome.Success && r.Verified && r.ObservedState?["path"] is JsonValue sp && sp.TryGetValue<string>(out var saved)
                && _docs.All(d => !string.Equals(d.Path, saved, StringComparison.OrdinalIgnoreCase)))
                _docs.Add(new Doc(r.ObservedState["format"]?.GetValue<string>() ?? "", saved, System.IO.Path.GetFileNameWithoutExtension(saved), "", null, true,
                    // "Pictures\\sun.png" names its known folder; a full path doesn't say which one (not checked then)
                    args["path"] is JsonValue ap && ap.TryGetValue<string>(out var given) && !System.IO.Path.IsPathRooted(given) ? given : null));
            return;
        }
        if (!mutates || r.Outcome is not (ToolOutcome.Success or ToolOutcome.Partial)) return;
        var folderArg = (args["folder"] ?? args["destination"] ?? args["to"]) is JsonValue fv && fv.TryGetValue<string>(out var fa) && fa.Length > 0 ? fa
            : tool == "files_create_document" ? "Documents" : null;   // the create tool's own default; other tools: unknown
        if (tool == "files_create_document" && r.ObservedState?["path"] is JsonValue pv && pv.TryGetValue<string>(out var path))
        {
            var format = args["format"]?.GetValue<string>() ?? System.IO.Path.GetExtension(path).TrimStart('.');
            var body = args["text"]?.GetValue<string>()
                ?? (args["rows"] ?? args["sheets"] ?? args["slides"])?.ToJsonString() ?? "";
            _docs.Add(new Doc(format.ToLowerInvariant(), path, System.IO.Path.GetFileNameWithoutExtension(path), args["title"]?.GetValue<string>() ?? "", body, r.Verified, folderArg));
            return;
        }
        // any other step that produced files (combine or split PDFs, exports, copies): each new file is a deliverable too
        var made = new List<string>();
        if (r.ObservedState?["path"] is JsonValue op && op.TryGetValue<string>(out var one)) made.Add(one);
        if (r.ObservedState?["outputs"] is JsonArray outs) made.AddRange(outs.Select(o => o is JsonValue v && v.TryGetValue<string>(out var x) ? x : o?["path"]?.GetValue<string>()).OfType<string>());
        if (made.Count == 0) made.AddRange(r.ChangedResources);
        foreach (var f in made.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => System.IO.Path.GetExtension(f).Length > 1))
            _docs.Add(new Doc(System.IO.Path.GetExtension(f).TrimStart('.').ToLowerInvariant(), f, System.IO.Path.GetFileNameWithoutExtension(f), "", null, r.Verified, folderArg));
    }

    private static bool Blocking(string? code) => code is "pdf_script_unsupported" or "browser_unavailable" or "browser_not_installed" or "path_not_allowed"
        or "not_requested" or "needs_confirmation" or "context_only" or "app_not_found" or "blocked" or "policy_denied" or "not_allowed" or "elevation_required";

    private static string? BrowserUsed(JsonObject args, ToolResult r)
    {
        if (r.ObservedState?["browser"] is JsonValue bv && bv.TryGetValue<string>(out var b) && b.Length > 0) return b.ToLowerInvariant();
        return null;
    }

    public TaskProgress Progress()
    {
        var req = Requirements;
        var done = new List<string>();
        var missing = new List<string>();
        var problems = new List<string>();
        var good = _docs.Where(d => d.Verified).ToList();
        var inFormat = req.Formats.Count == 0 ? good : good.Where(d => req.Formats.Contains(d.Format)).ToList();
        done.AddRange(inFormat.Select(d => System.IO.Path.GetFileName(d.Path)));

        foreach (var d in good.Where(d => req.Formats.Count > 0 && !req.Formats.Contains(d.Format)))
            problems.Add($"{System.IO.Path.GetFileName(d.Path)} is a {TaskRequirements.FormatName(d.Format)}, but the user asked for {string.Join(" or ", req.Formats.Select(TaskRequirements.FormatName))}");
        foreach (var f in req.Formats.Where(f => inFormat.All(d => d.Format != f)))
            if (req.Formats.Count > 1 || req.Needed <= 1) missing.Add($"a {TaskRequirements.FormatName(f)}");

        if (req.Separate && req.Items.Count >= 2)
        {
            foreach (var item in req.Items)
                if (!inFormat.Any(d => Mentions(d.Name, item) || Mentions(d.Title, item)))
                    missing.Add($"the {(req.Formats.Count == 1 ? TaskRequirements.FormatName(req.Formats[0]) : "file")} for {item}");
                else if (inFormat.First(d => Mentions(d.Name, item) || Mentions(d.Title, item)) is var mine && mine.Body is not null && !Mentions(mine.Body, item) && !Mentions(mine.Title, item))
                    problems.Add($"{System.IO.Path.GetFileName(mine.Path)} doesn't mention {item} in its content");
        }
        else if (req.Needed > inFormat.Count)
            missing.Add($"{req.Needed - inFormat.Count} more {(req.Formats.Count == 1 ? TaskRequirements.FormatName(req.Formats[0]) : "file")}{(req.Needed - inFormat.Count > 1 ? "s" : "")} ({inFormat.Count} of {req.Needed} made)");

        // the same information in two "different" deliverables (the owner's Islamabad file repeated the first one)
        if (inFormat.Count >= 2)
        {
            var names = req.Items.Concat(inFormat.Select(d => d.Name)).ToList();
            foreach (var g in inFormat.Where(d => d.Body is not null).GroupBy(d => ContentKey(d.Body!, names)).Where(g => g.Count() > 1 && g.Key.Length > 0))
                problems.Add($"{string.Join(" and ", g.Select(d => System.IO.Path.GetFileName(d.Path)))} have the same content; each should have its own information");
        }
        if (req.Folder is { } folder)
            // the known folder the tool resolved ("Desktop", "Desktop\\Reports") or, failing that, a folder of that name in the path
            foreach (var d in good.Where(d => d.FolderArg is not null && !string.Equals(d.FolderArg.Replace('\\', '/').Split('/')[0].Trim(), folder, StringComparison.OrdinalIgnoreCase)
                                              && !d.Path.Replace('\\', '/').Split('/').Contains(folder, StringComparer.OrdinalIgnoreCase)))
                problems.Add($"{System.IO.Path.GetFileName(d.Path)} was saved outside {folder}");
        foreach (var b in _wrongBrowser.Distinct()) problems.Add($"a step ran in {b}, but the user asked for {TaskRequirements.BrowserName(req.Browser!)}");
        foreach (var d in _docs.Where(d => !d.Verified)) problems.Add($"{System.IO.Path.GetFileName(d.Path)} could not be verified");

        var finished = missing.Count == 0 && problems.Count == 0;
        var verdict = finished && _steps > 0 ? (_unverified > 0 ? TaskVerdict.Unverified : TaskVerdict.Verified)
            : _blocked.Count > 0 && done.Count == 0 ? TaskVerdict.Blocked
            : _cancelled > 0 && done.Count == 0 ? TaskVerdict.Cancelled
            : done.Count > 0 ? TaskVerdict.Partial
            : _failed.Count > 0 ? TaskVerdict.Failed
            : TaskVerdict.InProgress;
        if (_blocked.Count > 0) problems.AddRange(_blocked.Take(2).Select(b => "blocked: " + b));
        return new TaskProgress(verdict, done, missing, problems);
    }

    /// <summary>The progress for the AI, attached to each tool result of the turn.</summary>
    public JsonObject ToJson()
    {
        var p = Progress();
        var o = new JsonObject
        {
            ["asked"] = Requirements.Describe(),
            ["finished"] = p.Finished,
            ["done"] = new JsonArray(p.Done.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray()),
        };
        if (p.Missing.Count > 0) o["stillMissing"] = new JsonArray(p.Missing.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());
        if (p.Problems.Count > 0) o["problems"] = new JsonArray(p.Problems.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());
        o["instruction"] = p.Finished
            ? "Everything the user asked for is done and verified. Tell them briefly."
            : p.Verdict == TaskVerdict.Blocked
                ? "This can't be done the way the user asked. Explain the limitation plainly and ask how they want to continue; don't switch format, browser or app on your own."
                : "NOT finished yet. Continue with the missing parts now (one tool call per file, each with its own content). If something can't be done, tell the user exactly what is missing. Never say it's all done.";
        return o;
    }

    /// <summary>One line for the user when a turn ends without everything done (null when finished or nothing checkable).</summary>
    public string? UserSummary()
    {
        if (!Requirements.Any || _steps == 0) return null;
        var p = Progress();
        if (p.Finished) return null;
        var head = p.Verdict switch
        {
            TaskVerdict.Blocked => "Couldn't do this as asked",
            TaskVerdict.Cancelled => "Stopped",
            TaskVerdict.Failed => "Not done",
            _ => "Only partly done",
        };
        var parts = new List<string>();
        if (p.Done.Count > 0) parts.Add("made " + string.Join(", ", p.Done));
        if (p.Missing.Count > 0) parts.Add("still missing " + string.Join(", ", p.Missing));
        if (p.Problems.Count > 0) parts.Add(string.Join("; ", p.Problems.Take(2)));
        return $"{head}: {string.Join(". ", parts)}.";
    }

    private static bool Mentions(string text, string item) =>
        text.Length > 0 && Regex.IsMatch(text, @"(?<![\p{L}\p{Nd}])" + Regex.Escape(item) + @"(?![\p{L}\p{Nd}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string ContentKey(string body, IEnumerable<string> names)
    {
        var s = body;
        foreach (var n in names.Where(n => n.Length > 0).OrderByDescending(n => n.Length))
            s = Regex.Replace(s, Regex.Escape(n), "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        s = Regex.Replace(s, @"\s+", " ").Trim().ToLowerInvariant();
        return s.Length < 20 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    }
}
