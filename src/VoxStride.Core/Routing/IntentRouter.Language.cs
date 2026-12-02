using System.Text.RegularExpressions;
using VoxStride.Core.Files;

namespace VoxStride.Core.Routing;

/// <summary>
/// U11-B slot grammar for the same deterministic intents in ordinary English, Roman Urdu, Urdu script (after
/// <see cref="CommandNormalizer"/>) and code-mixed speech. Word order is free (Urdu is verb-final), but precision rules hold:
/// every word of a clause must belong to the intent's vocabulary or fill a slot, slots must resolve uniquely, exactly one
/// intent may match, and negation, conditions, schedules, corrections and "only" never route locally.
/// </summary>
public sealed partial class IntentRouter
{
    // Whole-command stops: anything conditional, negated, scheduled, corrected or restricted goes to the model.
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "not", "don't", "dont", "never", "no", "nahi", "na", "if", "agar", "when", "jab", "unless", "until", "tak", "after",
        "baad", "before", "tomorrow", "kal", "subah", "shaam", "raat", "baje", "minute", "minutes", "min", "mins", "hour", "hours",
        "ghante", "ghanta", "every", "har", "daily", "roz", "rozana", "schedule", "later", "only", "sirf", "actually", "instead",
        "wait", "rather", "matlab", "otherwise", "warna", "unless",
    };

    /// <summary>Returns a reason when the whole command contains a stop word outside an organize exclusion.</summary>
    internal static string? HardStop(string text)
    {
        // "mat"/"don't" inside an organize exclusion ("pdfs ko mat chhedna", "don't touch the zips") is handled by the
        // exclusion grammar, which removes the span before it checks for stops itself; legacy English handles its own.
        var words = Words(text).ToList();
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w == "every" && EveryDrive(words, i)) continue;   // item 3: "list every drive" names drives, not a schedule
            if (w is "if" or "agar" or "unless" or "until" or "tomorrow" or "kal" or "baje" or "every" or "daily" or "schedule" or "later" or "only" or "sirf" or "warna" or "otherwise")
                return "contains a condition, schedule or restriction";
        }
        return null;
    }

    /// <summary>"every" directly before drive(s)/disk(s) (optionally "hard"): "list every drive", not "every day".</summary>
    private static bool EveryDrive(IReadOnlyList<string> w, int i) =>
        i + 1 < w.Count && (w[i + 1] is "drive" or "drives" or "disk" or "disks" ||
                            w[i + 1] == "hard" && i + 2 < w.Count && w[i + 2] is "drive" or "drives" or "disk" or "disks");

    private static IEnumerable<string> Words(string s) => Regex.Split(s, @"[\s,.]+").Where(w => w.Length > 0);

    // ---------- canonical verbs
    private static readonly Dictionary<string, string> UrduVerbs = new(StringComparer.Ordinal)
    {
        ["khol"] = "open", ["kholo"] = "open", ["kholna"] = "open", ["chala"] = "open", ["chalao"] = "open", ["chalana"] = "open",
        ["bata"] = "tell", ["batao"] = "tell", ["dikha"] = "show", ["dikhao"] = "show", ["dekho"] = "see",
        ["mita"] = "delete", ["hata"] = "remove", ["saaf"] = "clean", ["safai"] = "clean", ["wapas"] = "undo",
    };
    private static readonly HashSet<string> Stems = new(StringComparer.Ordinal)
    { "khol", "kar", "chala", "bata", "dikha", "mita", "hata", "chhor", "laga", "rakh", "tarteeb", "wapas", "saaf", "de", "khatam", "ura", "undo", "delete", "open" };
    private static readonly HashSet<string> Aux = new(StringComparer.Ordinal) { "do", "de", "dein", "dijiye", "dena" };
    private static readonly HashSet<string> EnglishVerbs = new(StringComparer.Ordinal)
    {
        "open", "launch", "start", "run", "organize", "arrange", "sort", "tidy", "clean", "clear", "delete", "remove", "undo", "revert",
        "reverse", "show", "list", "check", "wipe", "empty", "group", "tell", "see", "tarteeb", "khatam", "leave",
    };

    private static readonly string[] FillerPhrases =
    [
        "could you please", "can you please", "would you please", "can you", "could you", "would you", "will you", "can u", "could u",
        "i want you to", "i'd like you to", "i would like you to", "i want to", "i'd like to", "i would like to", "id like to", "i need to",
        "i wanna", "go ahead and", "let's", "for me", "mere liye", "meherbani karke", "meherbani kar ke", "barah e karam", "barah karam", "real quick",
        "right now", "let me know", "thank you", "thanks a lot",
    ];
    private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal)
    {
        "please", "kindly", "zara", "yaar", "bhai", "ji", "jee", "jaldi", "quickly", "now", "abhi", "just", "hey", "ok", "okay", "so",
        "um", "uh", "voxstride", "acha", "achha", "mujhe", "yo", "thanks", "shukriya", "shukria",
    };

    /// <summary>Canonical token list for one clause, or null when the clause has a stop word.</summary>
    internal static List<string>? Tokens(string clause, bool checkStops = true)
    {
        var c = " " + clause.Replace(",", " , ") + " ";
        foreach (var f in FillerPhrases) c = c.Replace(" " + f + " ", " ", StringComparison.Ordinal);
        c = Regex.Replace(c, @" (?:kholna|chalana) hai ", " kholo ");
        c = Regex.Replace(c, @" (\w+) karna hai ", " $1 karo ");
        c = Regex.Replace(c, @" pehle? (?:jaisa|jaise|jesa)(?: (?:tha|thi))?(?: (?:waisa|wesa))? ", " undo ");
        c = Regex.Replace(c, @" jaisa (?:tha|thi) (?:waisa|wesa) ", " undo ");
        c = Regex.Replace(c, @" do not ", " don't ");
        var raw = c.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w != ",").ToList();
        // finding 2 (speech robustness, dev-u14): a word repeated by speech-to-text ("open open notepad") counts once
        raw = raw.Where((w, i) => i == 0 || !string.Equals(w.Trim('.', '?', '!', ';'), raw[i - 1].Trim('.', '?', '!', ';'), StringComparison.Ordinal)).ToList();
        // the Roman Urdu softener "na" at the very end after a verb ("khol do na" = please open) is not the negation
        // "na kholo" (which stays a stop word)
        if (raw.Count >= 3 && raw[^1] == "na" && raw[^2] is "do" or "dein" or "de" or "dijiye" or "karo" or "kar" or "kardo") raw.RemoveAt(raw.Count - 1);
        // "X on kar do" / "X on karo" = open X ("off kar do" is not a launch and stays unknown)
        for (var i = 0; i + 1 < raw.Count; i++) if (raw[i] == "on" && raw[i + 1] is "kar" or "karo" or "kardo") raw[i] = "open";
        var t = new List<string>();
        foreach (var w0 in raw)
        {
            var w = w0.Trim('.', '?', '!', ';');
            if (w.Length == 0 || FillerWords.Contains(w)) continue;
            // Roman Urdu auxiliaries after a verb stem: "khol do", "kar dein", "mita dijiye".
            if (Aux.Contains(w) && t.Count > 0 && (Stems.Contains(t[^1]) || UrduVerbs.ContainsKey(t[^1]) || EnglishVerbs.Contains(t[^1]))) continue;
            if (w is "kar" or "karo")
            {
                // "<verb> karo" / "<verb> up karo" → the verb. A bare "karo" after a non-verb ("jagah khali karo") stays.
                if (t.Count > 0 && (EnglishVerbs.Contains(t[^1]) || UrduVerbs.ContainsKey(t[^1]))) continue;
                if (t.Count > 1 && t[^1] is "up" or "out" && EnglishVerbs.Contains(t[^2])) continue;
                t.Add("karo");
                continue;
            }
            t.Add(UrduVerbs.TryGetValue(w, out var v) ? v : w);
        }
        for (var i = 0; i < t.Count; i++)
            if (t[i] == "every" && EveryDrive(t, i))
            {
                // item 3: "list every (hard) drive" = "list all drives"
                t[i] = "all";
                var n = t[i + 1] == "hard" ? i + 2 : i + 1;
                t[n] = t[n] is "drive" or "drives" ? "drives" : "disks";
            }
        if (checkStops && t.Any(StopWords.Contains)) return null;
        if (checkStops && t.Contains("mat")) return null;
        return t;
    }

    // ---------- slots
    internal static (string? Letter, List<string> Remaining, int Count) TakeDriveLetter(List<string> t)
    {
        var letters = new HashSet<string>(StringComparer.Ordinal);
        var rest = new List<string>();
        for (var i = 0; i < t.Count; i++)
        {
            var w = t[i];
            var nearDrive = i + 1 < t.Count && t[i + 1] == "drive" || i > 0 && t[i - 1] == "drive";
            string? l = null;
            if (Regex.IsMatch(w, "^[a-z]:$")) l = w[..1].ToUpperInvariant();
            // "a" and "i" are words ("space on a drive"); as drive letters they must be written "a:" / "i:"
            else if (w.Length == 1 && char.IsAsciiLetterLower(w[0]) && w is not ("a" or "i")) l = w.ToUpperInvariant();
            else if (nearDrive && w is "see" or "sea" or "cee" or "dee" or "ee" or "ef" or "gee") l = DriveLetter(w);
            // item 3: Urdu "سی میں کتنی جگہ" (normalized "si mein ...") = C, only as the first word before mein/par/pe
            // ("kaun si" never starts a sentence with "si")
            else if (w == "si" && i == 0 && i + 1 < t.Count && t[i + 1] is "mein" or "main" or "par" or "pe") l = "C";
            if (l is not null) { letters.Add(l); continue; }
            if (w is "drive" or "disk" && (i + 1 < t.Count && t[i + 1].Length <= 2 || i > 0 && t[i - 1].Length <= 2)) continue;
            rest.Add(w);
        }
        return (letters.Count == 1 ? letters.First() : null, rest, letters.Count);
    }

    private static readonly Dictionary<string, string> FolderWords = new(StringComparer.Ordinal)
    { ["desktop"] = "desktop", ["downloads"] = "downloads", ["download"] = "downloads", ["documents"] = "documents" };

    // ---------- intents
    private static readonly HashSet<string> SpaceCue = new(StringComparer.Ordinal)
    { "space", "room", "storage", "jagah", "capacity", "size", "full", "bhari", "bhar", "khali", "free", "available", "remaining", "left", "baqi", "bachi", "big", "check", "see",
      "remains", "remain", "spare", "unused" };
    private static readonly HashSet<string> FreeVocab = new(StringComparer.Ordinal)
    {
        "how", "much", "what", "what's", "is", "the", "my", "on", "in", "of", "for", "disk", "hard", "drive", "free", "space", "room", "storage",
        "left", "remaining", "available", "do", "i", "have", "got", "there", "there's", "check", "show", "me", "tell", "get", "see", "find",
        "out", "total", "capacity", "size", "big", "full", "mein", "main", "pe", "par", "ki", "ka", "ke", "kitni", "jagah", "khali", "baqi",
        "bachi", "hai", "kya", "reh", "rahi", "gayi", "gaya", "gai", "hui", "hua", "bhari", "bhar", "how's", "it", "its", "currently",
        // final router: synonyms of "remaining" and of "tell me / I want to know"
        // item 3: "how much space is still left on c"
        "still",
        "remains", "remain", "spare", "unused", "hain", "gb", "gbs", "gigs", "gigabytes", "know", "raha", "janna", "janni", "dekhna", "dekhni", "pata",
    };
    private static readonly HashSet<string> DrivesVocab = new(StringComparer.Ordinal)
    {
        "list", "show", "display", "what", "which", "are", "there", "do", "i", "have", "all", "my", "the", "me", "how", "many", "much", "is",
        "on", "this", "pc", "computer", "laptop", "system", "with", "and", "their", "free", "space", "mein", "kaun", "si", "kitni", "hain",
        "hai", "saari", "sab", "meri", "ki", "tell", "of", "available", "see", "got", "every", "hard", "connected", "kya", "storage", "jagah",
        "drives", "disks", "partitions", "left", "in", "mere", "mera", "attached", "plugged", "present", "kon", "konsi", "kaunsi", "know",
    };
    private static readonly HashSet<string> UndoCue = new(StringComparer.Ordinal) { "undo", "revert", "reverse" };
    private static readonly HashSet<string> UndoVocab = new(StringComparer.Ordinal)
    {
        "that", "it", "this", "ye", "yeh", "wo", "woh", "the", "last", "change", "changes", "action", "thing", "organization", "organisation",
        "move", "moves", "what", "you", "just", "did", "done", "have", "jo", "kiya", "kya", "hai", "back", "put", "my",   // no "everything"/"sab": one undo step only
        "command", "step", "can", "was", "how", "tha", "it's",
    };
    private static readonly HashSet<string> TempCue = new(StringComparer.Ordinal) { "temp", "temporary", "tmp" };
    private static readonly HashSet<string> TempVerb = new(StringComparer.Ordinal)
    { "clean", "clear", "delete", "remove", "rid", "wipe", "empty", "purge", "erase", "khatam", "ura" };
    private static readonly HashSet<string> TempVocab = new(StringComparer.Ordinal)
    { "files", "file", "folder", "folders", "data", "stuff", "my", "the", "all", "up", "out", "get", "of", "sab", "saari", "ko", "wali", "ki" };
    private static readonly HashSet<string> OrganizeVerb = new(StringComparer.Ordinal)
    { "organize", "tidy", "sort", "arrange", "group", "tarteeb", "order" };   // not "clean"/"saaf"/"safai": could mean delete (review)
    private static readonly HashSet<string> OrganizeVocab = new(StringComparer.Ordinal)
    {
        "my", "the", "folder", "files", "file", "up", "out", "it", "all", "put", "in", "by", "type", "types", "kind", "extension", "according",
        "to", "into", "folders", "se", "ke", "ki", "ka", "ko", "mera", "meri", "mere", "wala", "wali", "hisaab", "hisab", "lehaz", "laga",
        "rakho", "rakh", "mein", "sab", "saari", "do",
    };
    private static readonly HashSet<string> LaunchVerb = new(StringComparer.Ordinal) { "open", "launch", "start", "run" };
    private static readonly HashSet<string> LaunchExtra = new(StringComparer.Ordinal) { "the", "my", "app", "application", "program", "up", "ko", "chahiye", "wala" };

    /// <summary>Slot grammar for one clause; null = not understood (defer).</summary>
    internal DirectRecipe? MatchLanguageClause(string clause)
    {
        var all = Tokens(clause, checkStops: false);
        if (all is null || all.Count == 0) return null;

        // Organize exclusions are removed (with their own "mat"/"don't") before stop words are checked.
        List<string>? excluded = null;
        var work = all;
        if (all.Any(FolderWords.ContainsKey) && all.Any(OrganizeVerb.Contains))
        {
            var ex = ExtractExclusions(all);
            if (ex is null) return null;
            (work, excluded) = ex.Value;
        }
        if (work.Any(StopWords.Contains) || work.Contains("mat")) return null;

        var found = new List<DirectRecipe>();
        if (MatchFree(work) is { } f) found.Add(f);
        if (MatchDrives(work) is { } d) found.Add(d);
        if (MatchUndo(work) is { } u) found.Add(u);
        if (MatchTemp(work) is { } tc) found.Add(tc);
        if (MatchOrganize(work, excluded ?? []) is { } o) found.Add(o);
        // A wish ("I want to delete my temp files", "downloads organize karna hai") is a command only for a read or a launch.
        var desire = IsDesire(clause);
        if (desire && found.Any(r => r is not (FreeSpaceRecipe or ListDrivesRecipe))) return null;
        if (found.Count == 0 && MatchLaunch(work) is { } l) found.Add(l);
        if (found.Count == 0 && MatchGetLaunch(work) is { } g) found.Add(g);
        if (found.Count == 0 && desire && MatchDesireLaunch(work) is { } dl) found.Add(dl);
        return found.Count == 1 ? found[0] : null;
    }

    private static DirectRecipe? MatchFree(List<string> t)
    {
        var (letter, rest, count) = TakeDriveLetter(t);
        if (count != 1 || letter is null) return null;
        if (!rest.Any(SpaceCue.Contains)) return null;
        return rest.All(FreeVocab.Contains) ? new FreeSpaceRecipe(letter) : null;
    }

    private static DirectRecipe? MatchDrives(List<string> t)
    {
        if (TakeDriveLetter(t).Count != 0) return null;
        if (!t.Any(w => w is "drives" or "disks" or "partitions")) return null;
        return t.All(DrivesVocab.Contains) ? new ListDrivesRecipe() : null;
    }

    // U11-D: words that name WHICH change to undo (one kind only; several kinds or anything else defers)
    private static readonly Dictionary<string, UndoScope> UndoScopeWords = new(StringComparer.Ordinal)
    {
        ["organize"] = UndoScope.Organize, ["organizing"] = UndoScope.Organize, ["organization"] = UndoScope.Organize, ["organisation"] = UndoScope.Organize,
        ["organized"] = UndoScope.Organize, ["tidy"] = UndoScope.Organize, ["tidying"] = UndoScope.Organize, ["sort"] = UndoScope.Organize,
        ["sorting"] = UndoScope.Organize, ["sorted"] = UndoScope.Organize, ["arrange"] = UndoScope.Organize, ["arranging"] = UndoScope.Organize,
        ["tarteeb"] = UndoScope.Organize, ["desktop"] = UndoScope.Organize, ["downloads"] = UndoScope.Organize, ["download"] = UndoScope.Organize,
        ["documents"] = UndoScope.Organize,
        ["move"] = UndoScope.Move, ["moves"] = UndoScope.Move, ["moved"] = UndoScope.Move, ["moving"] = UndoScope.Move,
        ["rename"] = UndoScope.Rename, ["renaming"] = UndoScope.Rename, ["renamed"] = UndoScope.Rename, ["name"] = UndoScope.Rename, ["naam"] = UndoScope.Rename,
        ["edit"] = UndoScope.Edit, ["edits"] = UndoScope.Edit, ["edited"] = UndoScope.Edit, ["editing"] = UndoScope.Edit, ["spreadsheet"] = UndoScope.Edit,
        ["workbook"] = UndoScope.Edit, ["excel"] = UndoScope.Edit, ["sheet"] = UndoScope.Edit, ["cells"] = UndoScope.Edit, ["cell"] = UndoScope.Edit,
    };
    private static readonly HashSet<string> UndoExtra = new(StringComparer.Ordinal)
    {
        "pichla", "pichle", "pichli", "kaam", "kam", "wala", "wali", "wale", "usay", "isay", "use", "ise", "usko", "isko", "abhi", "made", "to", "of",
        "you", "your", "ki", "ka", "ke", "ko", "file", "previous", "recent", "most", "the", "a", "up",
    };
    private static readonly HashSet<string> BackVerbs = new(StringComparer.Ordinal) { "put", "change", "set", "turn" };

    private static DirectRecipe? MatchUndo(List<string> t)
    {
        // "wapas pehle jaisa": both words mean undo; the cue is the meaning, so repeats count once
        var cue = t.Where(UndoCue.Contains).Distinct().Count() > 0 ? 1 : 0;
        var putBack = t.Contains("back") && t.Any(BackVerbs.Contains);
        if (cue + (putBack ? 1 : 0) != 1) return null;
        var scopes = new HashSet<UndoScope>();
        foreach (var w in t)
        {
            // the kind of change first: "move"/"organization" are also in the U11-B vocabulary, where they named no kind
            if (UndoScopeWords.TryGetValue(w, out var sc)) { scopes.Add(sc); continue; }
            if (UndoCue.Contains(w) || UndoVocab.Contains(w) || UndoExtra.Contains(w) || putBack && BackVerbs.Contains(w)) continue;
            return null;
        }
        if (scopes.Count > 1) return null;
        return new UndoRecipe(scopes.Count == 0 ? UndoScope.Last : scopes.First());
    }

    private static DirectRecipe? MatchTemp(List<string> t)
    {
        if (!t.Any(TempCue.Contains) || !t.Any(TempVerb.Contains)) return null;
        return t.All(w => TempCue.Contains(w) || TempVerb.Contains(w) || TempVocab.Contains(w)) ? new TempCleanupRecipe() : null;
    }

    private static DirectRecipe? MatchOrganize(List<string> t, List<string> excluded)
    {
        var folders = t.Where(FolderWords.ContainsKey).Select(w => FolderWords[w]).Distinct().ToList();
        if (folders.Count != 1 || !t.Any(OrganizeVerb.Contains)) return null;
        if (t.Contains("order") && !t.Contains("put") && !t.Contains("in")) return null;
        foreach (var w in t)
            if (!FolderWords.ContainsKey(w) && !OrganizeVerb.Contains(w) && !OrganizeVocab.Contains(w)) return null;
        // "by"/"according to" must name the type: "by date"/"by project" already failed the vocabulary above.
        if (ExcludesItsOwnFolder(folders[0], excluded)) return null;
        return new OrganizeRecipe(folders[0], excluded.Distinct().ToList(), []);
    }

    private DirectRecipe? MatchLaunch(List<string> t)
    {
        if (apps is null) return null;
        // item 3: "chrome (please) open it" — the app named first, then the verb and "it" referring to that app
        if (t.Count >= 3 && t[^1] == "it" && LaunchVerb.Contains(t[^2]) && !LaunchVerb.Contains(t[0])) t = t[..^1];
        // "pull up X", "fire up X", "bring up X", and item 3: "bring paint up", "pull spotify up" (the particle at the end)
        var verbIdx = t.Select((w, i) => (w, i)).Where(x => LaunchVerb.Contains(x.w) || x.w is "pull" or "fire" or "bring" && x.i + 1 < t.Count && (t[x.i + 1] == "up" || x.i == 0 && t[^1] == "up")).Select(x => x.i).ToList();
        if (verbIdx.Count != 1) return null;
        var name = new List<string>();
        var gaps = 0;
        var inName = false;
        for (var i = 0; i < t.Count; i++)
        {
            var w = t[i];
            var isExtra = i == verbIdx[0] || LaunchExtra.Contains(w) || i == verbIdx[0] + 1 && w == "up";
            if (isExtra) { if (inName) { inName = false; } continue; }
            if (!inName && name.Count > 0) gaps++;
            inName = true;
            name.Add(w);
        }
        if (gaps > 0 || name.Count == 0) return null;
        return LaunchByName(name);   // Latin names via the catalog; Urdu-script names by transliteration against the catalog
    }

    /// <summary>"organize documents except documents": the folder and the excluded category are the same word (defer).</summary>
    internal static bool ExcludesItsOwnFolder(string folder, IReadOnlyCollection<string> excluded) =>
        folder == "documents" && excluded.Contains("Documents");

    // ---------- organize exclusions
    private static readonly string[][] PrefixMarkers =
    [
        ["don't", "move"], ["don't", "touch"], ["without", "moving"], ["without", "touching"], ["except", "for"], ["apart", "from"],
        ["other", "than"], ["but", "not"], ["leave"], ["keep"], ["skip"], ["ignore"], ["except"], ["excluding"], ["without"], ["siwa"],
    ];
    private static readonly string[][] Trailers =
    [
        ["where", "they", "are"], ["as", "they", "are"], ["where", "it", "is"], ["in", "place"], ["as", "is"], ["alone"], ["untouched"], ["out"],
        ["ko", "leave", "karo"], ["ko", "chhor"], ["chhor"],
    ];
    private static readonly string[][] PostfixMarkers =
    [
        ["ko", "chhor", "karke"], ["ko", "chhor", "kar"], ["ko", "chhor", "karo"], ["ko", "chhor", "ke"], ["ko", "chhor"],
        ["chhor", "karke"], ["chhor", "kar"], ["chhor", "karo"], ["chhor", "ke"], ["chhor"],
        ["ke", "ilawa"], ["ke", "siwa"], ["ilawa"], ["siwa"], ["ko", "leave", "karo"], ["ko", "leave"], ["leave", "karo"],
        ["ko", "rehne"], ["rehne"],
        ["ko", "mat", "chhedna"], ["ko", "mat", "chhedo"], ["ko", "mat", "chhuo"], ["ko", "mat", "hilao"], ["ko", "mat", "hilana"], ["ko", "mat", "chherna"],
        ["mat", "chhedna"], ["mat", "chhedo"], ["mat", "chhuo"], ["mat", "hilao"], ["mat", "hilana"], ["mat", "chherna"], ["mat", "chedna"], ["mat", "chedo"],
    ];
    private static readonly HashSet<string> Joiners = new(StringComparer.Ordinal) { "but", "lekin", "and", "aur" };
    private static readonly HashSet<string> ItemGlue = new(StringComparer.Ordinal) { "and", "or", "aur", "ya", "the", "my", "all", "sab", "saari", "&" };

    private static readonly Dictionary<string, string> UrduCategories = new(StringComparer.Ordinal)
    { ["tasveerein"] = "Images", ["tasveer"] = "Images", ["gaane"] = "Audio", ["pics"] = "Images", ["pdfs"] = "PDFs" };

    private static (string? Category, int Length) CategoryAt(List<string> t, int i)
    {
        if (i >= t.Count) return (null, 0);
        if (i + 1 < t.Count && t[i + 1] is "files" or "file" && Cat(t[i] + " file") is { } c2) return (c2, 2);
        if (UrduCategories.TryGetValue(t[i], out var u)) return (u, 1);
        if (t[i] is "shortcuts" or "shortcut" or "folders") return ("", 1); // always left alone by the organizer
        if (FolderWords.ContainsKey(t[i]) && t[i] != "documents") return (null, 0);
        return (Cat(t[i]), 1);
        static string? Cat(string s) => s is "files" or "file" or "it" or "them" ? null : FileCategories.Normalize(s);
    }

    /// <summary>Scans a list of categories starting at i (forwards); returns the categories and the index after the list.</summary>
    private static (List<string> Cats, int End)? ItemsForward(List<string> t, int i)
    {
        var cats = new List<string>();
        var lastWasCat = false;
        while (i < t.Count)
        {
            var (c, len) = CategoryAt(t, i);
            if (c is not null) { if (c.Length > 0) cats.Add(c); i += len; lastWasCat = true; continue; }
            if (ItemGlue.Contains(t[i]) && (!lastWasCat || i + 1 < t.Count && CategoryAt(t, i + 1).Category is not null || t[i] is "the" or "my" or "all")) { i++; if (t[i - 1] is "and" or "or" or "aur" or "ya" or "&") lastWasCat = false; continue; }
            break;
        }
        return lastWasCat ? (cats, i) : null;
    }

    /// <summary>Scans backwards from end (exclusive) for a category list; returns categories and the start index.</summary>
    private static (List<string> Cats, int Start)? ItemsBackward(List<string> t, int end)
    {
        for (var start = 0; start < end; start++)
        {
            if (start > 0 && !Joiners.Contains(t[start - 1]) && CategoryAt(t, start - 1).Category is not null) continue;
            var f = ItemsForward(t, start);
            if (f is { } r && r.End == end) return (r.Cats, start);
        }
        return null;
    }

    /// <summary>Removes exclusion phrases; null if an exclusion is present but not fully understood.</summary>
    internal static (List<string> Remaining, List<string> Excluded)? ExtractExclusions(List<string> t)
    {
        var excluded = new List<string>();
        var work = new List<string>(t);
        for (var guard = 0; guard < 4; guard++)
        {
            var done = true;
            for (var i = 0; i < work.Count && done; i++)
            {
                foreach (var m in PrefixMarkers)
                {
                    if (!At(work, i, m)) continue;
                    var items = ItemsForward(work, i + m.Length);
                    if (items is null) return null;
                    var end = items.Value.End;
                    foreach (var tr in Trailers) if (At(work, end, tr)) { end += tr.Length; if (end < work.Count && Aux.Contains(work[end])) end++; break; }
                    var start = i > 0 && Joiners.Contains(work[i - 1]) ? i - 1 : i;
                    excluded.AddRange(items.Value.Cats);
                    work.RemoveRange(start, end - start);
                    done = false;
                    break;
                }
                if (!done) break;
                foreach (var m in PostfixMarkers)
                {
                    if (!At(work, i, m)) continue;
                    var items = ItemsBackward(work, i);
                    if (items is null) return null;
                    var end = i + m.Length;
                    if (end < work.Count && Aux.Contains(work[end])) end++;
                    var start = items.Value.Start > 0 && Joiners.Contains(work[items.Value.Start - 1]) ? items.Value.Start - 1 : items.Value.Start;
                    excluded.AddRange(items.Value.Cats);
                    work.RemoveRange(start, end - start);
                    done = false;
                    break;
                }
            }
            if (done) break;
        }
        return (work, excluded);
    }

    private static bool At(List<string> t, int i, string[] seq)
    {
        if (i + seq.Length > t.Count) return false;
        for (var k = 0; k < seq.Length; k++) if (t[i + k] != seq[k]) return false;
        return true;
    }

    /// <summary>Splits a clause on bare "and"/"aur"/commas (used only when the whole clause is not understood).</summary>
    internal static IReadOnlyList<string> SplitConjunction(string clause) =>
        Regex.Split(clause, @"\s*(?:,|\band\b|\baur\b)\s*").Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    [GeneratedRegex(@"^(?:first|pehle|sab se pehle)\s+(?=.*\b(?:then|phir|after that)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex SequenceLead();
}
