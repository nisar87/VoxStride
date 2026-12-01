using System.Text.RegularExpressions;

namespace VoxStride.Core.Routing;

/// <summary>What the conversation's router may know beyond grammar (U11-D): the names of saved workflows that can run now
/// (reviewed and enabled). Background task planners route without a context, so they never get these intents.</summary>
public interface IRouteContext
{
    IReadOnlyList<string> RunnableWorkflowNames();
}

public enum TaskRefKind { All, Ordinal, It, Name }

/// <summary>Which background task the user means, as said: all of them, "the second"/"task 2", "it", or words of its goal.
/// Resolved against the real task list by <see cref="LocalRoutes"/>; anything not unique defers to the model.</summary>
public sealed record TaskRef(TaskRefKind Kind, int Ordinal = 0, string Words = "")
{
    public override string ToString() => Kind switch { TaskRefKind.All => "all", TaskRefKind.Ordinal => "#" + Ordinal, TaskRefKind.It => "it", _ => "name=" + Words };
}

public enum TaskControlAction { Pause, Resume, Cancel }

public sealed record TaskStatusRecipe(TaskRef Ref) : DirectRecipe;
public sealed record TaskControlRecipe(TaskControlAction Action, TaskRef Ref) : DirectRecipe;

/// <summary>Run a saved workflow by its exact (canonical) name, with raw values the user gave inline ("with X", "called Y").
/// Slots are keyed "with"/"called" and kept in the order spoken; mapping them to parameters happens at resolution.</summary>
public sealed record WorkflowRunRecipe(string Name, IReadOnlyList<KeyValuePair<string, string>> Slots) : DirectRecipe
{
    public bool Equals(WorkflowRunRecipe? o) => o is not null && o.Name == Name && o.Slots.SequenceEqual(Slots);
    public override int GetHashCode() => HashCode.Combine(Name, Slots.Count);
}

/// <summary>
/// U11-D local intents: task status and control (F-9), "run my &lt;workflow&gt;" and their Roman Urdu, Urdu-script and
/// mixed forms. Same precision rules as U11-B: every word must belong to the intent's vocabulary, fill a slot, or be part of
/// a task/workflow reference that resolves uniquely later; negation, conditions, schedules and "all/everything" defer.
/// </summary>
public sealed partial class IntentRouter
{
    private static readonly HashSet<string> LocalStops = new(StringComparer.Ordinal)
    {
        "not", "don't", "dont", "never", "no", "nahi", "na", "mat", "if", "agar", "unless", "when", "jab", "tomorrow", "kal", "baje",
        "minute", "minutes", "hour", "hours", "ghante", "every", "har", "daily", "roz", "later", "schedule", "tonight", "subah", "shaam",
        "raat", "before", "after", "baad", "lekin", "but", "then", "phir", "and", "aur", "also", "instead", "only", "sirf", "except",
    };
    // plural/all: one command controls one task here; "pause everything" goes to the model
    private static readonly HashSet<string> Plural = new(StringComparer.Ordinal)
    { "all", "everything", "sab", "saare", "sare", "saari", "sabhi", "tamam", "both", "dono", "every" };
    private static readonly HashSet<string> TaskNouns = new(StringComparer.Ordinal) { "task", "kaam", "kam", "job" };
    private static readonly HashSet<string> TaskNounsPlural = new(StringComparer.Ordinal) { "tasks", "kaamon", "kamon", "jobs" };
    private static readonly HashSet<string> Glue = new(StringComparer.Ordinal)
    {
        "the", "my", "a", "of", "on", "with", "about", "for", "ka", "ki", "ke", "ko", "wala", "wale", "wali", "mera", "mere", "meri", "se",
        "this", "that", "your", "in", "background",
    };
    private static readonly HashSet<string> LocalFiller = new(StringComparer.Ordinal)
    {
        "please", "kindly", "zara", "yaar", "bhai", "ji", "jee", "now", "abhi", "just", "hey", "ok", "okay", "so", "um", "uh", "voxstride",
        "acha", "achha", "for", "right", "moment", "at", "the", "can", "you", "could", "would", "will", "mujhe", "mere", "liye",
    };
    private static readonly HashSet<string> LocalAux = new(StringComparer.Ordinal) { "karo", "kar", "do", "de", "dein", "dijiye", "dena", "dain", "den", "kardo", "kariye" };

    private static readonly Dictionary<string, int> OrdinalWords = new(StringComparer.Ordinal)
    {
        ["first"] = 1, ["pehla"] = 1, ["pehli"] = 1, ["pahla"] = 1, ["1st"] = 1,
        ["second"] = 2, ["doosra"] = 2, ["dusra"] = 2, ["doosri"] = 2, ["dusri"] = 2, ["doosre"] = 2, ["dusre"] = 2, ["2nd"] = 2,
        ["third"] = 3, ["teesra"] = 3, ["tesra"] = 3, ["teesri"] = 3, ["teesre"] = 3, ["3rd"] = 3,
        ["fourth"] = 4, ["chautha"] = 4, ["chotha"] = 4, ["chauthi"] = 4, ["4th"] = 4,
        ["fifth"] = 5, ["panchwa"] = 5, ["panchwan"] = 5, ["5th"] = 5,
    };
    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.Ordinal)
    {
        ["1"] = 1, ["2"] = 2, ["3"] = 3, ["4"] = 4, ["5"] = 5, ["6"] = 6, ["7"] = 7, ["8"] = 8, ["9"] = 9,
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["ek"] = 1, ["do"] = 2, ["teen"] = 3, ["chaar"] = 4, ["paanch"] = 5,
    };
    private static readonly HashSet<string> Pronouns = new(StringComparer.Ordinal) { "it", "usay", "isay", "use", "ise", "usko", "isko", "ye", "yeh", "wo", "woh" };

    // control verbs (a single class must be present). "roko" (hold) pauses; "stop"/"kill"/"khatam" cancel.
    private static readonly Dictionary<string, TaskControlAction> ControlVerbs = new(StringComparer.Ordinal)
    {
        ["pause"] = TaskControlAction.Pause, ["hold"] = TaskControlAction.Pause, ["roko"] = TaskControlAction.Pause, ["rok"] = TaskControlAction.Pause,
        ["rokein"] = TaskControlAction.Pause, ["rokain"] = TaskControlAction.Pause, ["rokiye"] = TaskControlAction.Pause, ["rokdo"] = TaskControlAction.Pause,
        ["suspend"] = TaskControlAction.Pause,
        ["resume"] = TaskControlAction.Resume, ["continue"] = TaskControlAction.Resume, ["unpause"] = TaskControlAction.Resume, ["jari"] = TaskControlAction.Resume,
        ["cancel"] = TaskControlAction.Cancel, ["stop"] = TaskControlAction.Cancel, ["kill"] = TaskControlAction.Cancel, ["abort"] = TaskControlAction.Cancel,
        ["mansookh"] = TaskControlAction.Cancel, ["terminate"] = TaskControlAction.Cancel,   // not "khatam" (finish or end?): defers
    };
    // words that may stand around a control verb ("dobara shuru", "jari rakho", "for now")
    private static readonly HashSet<string> ControlExtra = new(StringComparer.Ordinal) { "rakho", "rakhein", "for", "now", "dobara", "shuru", "again", "up", "off", "put", "on" };

    private static readonly HashSet<string> StatusCues = new(StringComparer.Ordinal)
    {
        "status", "update", "updates", "progress", "going", "done", "finished", "ready", "far", "along", "haal", "pohncha", "pohnchi", "hua",
        "hui", "happening", "working", "chal", "complete", "completed", "doing", "running",
    };
    private static readonly HashSet<string> StatusVocab = new(StringComparer.Ordinal)
    {
        "what", "what's", "whats", "how", "how's", "is", "are", "was", "it", "you", "on", "in", "background", "show", "me", "give", "tell",
        "batao", "bata", "dikhao", "check", "any", "with", "of", "my", "mere", "meri", "mera", "the", "a", "ka", "ki", "ke", "kya", "hai", "hain",
        "ho", "raha", "rahi", "rahe", "kar", "kahan", "tak", "kitna", "kitni", "yet", "far", "along", "doing", "abhi", "now", "right", "there",
        "get", "let", "know", "so", "got", "about", "an", "currently", "mein", "main",
    };

    private static readonly HashSet<string> WorkflowNouns = new(StringComparer.Ordinal) { "workflow", "routine" };
    private static readonly HashSet<string> WorkflowVerbs = new(StringComparer.Ordinal) { "run", "start", "do", "chalao", "chala", "chalayen", "play", "execute" };
    private static readonly HashSet<string> WorkflowExtra = new(StringComparer.Ordinal) { "my", "the", "mera", "meri", "wala", "wali", "karo", "kar", "do", "de", "dein", "now", "please", "saved" };

    /// <summary>U11-D intents for the conversation's router: one task status/control or one workflow run; null = not this.</summary>
    internal DirectRecipe? MatchLocalIntent(string original, string text, IRouteContext context)
    {
        if (MatchWorkflow(original, text, context) is { } wf) return wf;
        var words = LocalWords(text);
        if (words is null || words.Count == 0) return null;
        return MatchTaskControl(words) ?? MatchTaskStatus(words);
    }

    /// <summary>Canonical words of the whole command (no clause splitting: these intents are single commands), or null when
    /// it carries a stop word.</summary>
    internal static List<string>? LocalWords(string text, bool checkStops = true)
    {
        var c = " " + Regex.Replace(text, @"[,.?!;:]", " ") + " ";
        c = c.Replace(" phir se ", " dobara ", StringComparison.Ordinal).Replace(" for now ", " ", StringComparison.Ordinal)
             .Replace(" right now ", " ", StringComparison.Ordinal).Replace(" at the moment ", " ", StringComparison.Ordinal)
             .Replace(" kya chal raha ", " chal ", StringComparison.Ordinal).Replace(" kya ho raha ", " chal ", StringComparison.Ordinal).Replace(" kya chal rahi ", " chal ", StringComparison.Ordinal)
             .Replace(" what are you working on ", " working ", StringComparison.Ordinal);
        var w = c.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x switch { "#" => "", _ => x.TrimStart('#') }).Where(x => x.Length > 0).ToList();
        if (checkStops && w.Any(LocalStops.Contains)) return null;
        return w;
    }

    private static TaskRef? ParseRef(List<string> rest, out List<string> nameWords)
    {
        nameWords = [];
        var refs = new List<TaskRef>();
        for (var i = 0; i < rest.Count; i++)
        {
            var w = rest[i];
            if (OrdinalWords.TryGetValue(w, out var o)) { refs.Add(new TaskRef(TaskRefKind.Ordinal, o)); continue; }
            if ((TaskNouns.Contains(w) || w == "number") && i + 1 < rest.Count && NumberWords.TryGetValue(rest[i + 1], out var n))
            { refs.Add(new TaskRef(TaskRefKind.Ordinal, n)); i++; continue; }
            if (Pronouns.Contains(w)) { refs.Add(new TaskRef(TaskRefKind.It)); continue; }
            if (TaskNouns.Contains(w) || Glue.Contains(w)) continue;
            nameWords.Add(w);
        }
        if (nameWords.Count > 0) refs.Add(new TaskRef(TaskRefKind.Name, 0, string.Join(' ', nameWords)));
        // one kind of reference only ("the second report task" mixes two: defer); repeated ordinals must agree
        var kinds = refs.Select(r => r.Kind == TaskRefKind.Ordinal ? "o" + r.Ordinal : r.Kind.ToString()).Distinct().ToList();
        return kinds.Count == 1 ? refs[0] : null;
    }

    private static DirectRecipe? MatchTaskControl(List<string> words)
    {
        var verbs = words.Where(ControlVerbs.ContainsKey).Select(w => ControlVerbs[w]).Distinct().ToList();
        // "dobara shuru" / "shuru" only with "dobara" is a resume; a bare "shuru" (start) is a new task
        var restart = words.Contains("dobara") && words.Contains("shuru");
        if (restart) verbs = verbs.Append(TaskControlAction.Resume).Distinct().ToList();
        if (verbs.Count != 1) return null;
        if (words.Contains("shuru") && !restart) return null;
        if (words.Any(Plural.Contains) || words.Any(TaskNounsPlural.Contains)) return null;
        var rest = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (ControlVerbs.ContainsKey(w) || ControlExtra.Contains(w)) continue;
            // "do" is an auxiliary ("rok do") except right after a task noun, where it is the number two ("task do")
            if (w == "do" && i > 0 && TaskNouns.Contains(words[i - 1])) { rest.Add(w); continue; }
            if (LocalAux.Contains(w) || LocalFiller.Contains(w)) continue;
            rest.Add(w);
        }
        if (ParseRef(rest, out var name) is not { } r) return null;
        // a control command names its task with a task noun or "wala" ("pause the music" is not a task), unless it is
        // an ordinal or "it"
        var named = words.Any(w => TaskNouns.Contains(w) || w is "wala" or "wale" or "wali");
        if (r.Kind == TaskRefKind.Name && !named) return null;
        // review 2: cancelling is final; "stop it"/"cancel it"/"kill it" mean the current speech or action, not a task. A local
        // cancel needs the task named with a task word ("cancel task 2", "cancel the report task")
        if (verbs[0] == TaskControlAction.Cancel && (r.Kind == TaskRefKind.It || !named)) return null;
        if (r.Kind == TaskRefKind.Name && name.Count > 4) return null;
        return new TaskControlRecipe(verbs[0], r);
    }

    private static DirectRecipe? MatchTaskStatus(List<string> words)
    {
        if (words.Any(ControlVerbs.ContainsKey)) return null;
        if (!words.Any(StatusCues.Contains)) return null;
        var all = words.Any(Plural.Contains) || words.Any(TaskNounsPlural.Contains);
        var rest = words.Where(w => !StatusCues.Contains(w) && !StatusVocab.Contains(w) && !LocalFiller.Contains(w) && !Plural.Contains(w) && !TaskNounsPlural.Contains(w)).ToList();
        rest = rest.Where(w => !(w is "it" && !words.Contains("task"))).ToList();
        if (rest.Count == 0 || rest.All(w => TaskNouns.Contains(w) || Glue.Contains(w)))
        {
            // status of everything: only with a word about tasks or background work ("how are you doing" is small talk)
            var aboutTasks = all || words.Any(w => TaskNouns.Contains(w) || w is "working" or "background" or "chal");
            return aboutTasks ? new TaskStatusRecipe(new TaskRef(TaskRefKind.All)) : null;
        }
        if (all) return null;
        if (ParseRef(rest, out var name) is not { } r || r.Kind == TaskRefKind.It) return null;   // "how is it going" is small talk
        if (r.Kind == TaskRefKind.Name && name.Count > 4) return null;
        return new TaskStatusRecipe(r);
    }

    // ---------- workflows
    private static readonly Regex SlotPattern = new(@"\b(?<k>with|using|called|named|from|to|source|destination)\s+(?<v>""[^""]{1,120}""|'[^']{1,120}'|[^\s""']{1,200})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Urdu/Roman Urdu labelled places: "a.csv se Documents/Archive mein" (from ... into ...); the first must look like a file/path
    private static readonly Regex UrduFromTo = new(@"(?<f>[^\s""']+[./\\][^\s""']*)\s+se\s+(?<t>[^\s""']+)\s+(?:mein|me|main)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private DirectRecipe? MatchWorkflow(string original, string text, IRouteContext context)
    {
        var names = context.RunnableWorkflowNames();
        if (names.Count == 0) return null;
        // inline values come from the words as typed/spoken (case kept), then the rest is matched on canonical words
        var slots = new List<KeyValuePair<string, string>>();
        var urdu = UrduFromTo.Replace(original, m =>
        {
            slots.Add(new("from", m.Groups["f"].Value.TrimEnd('.', ',')));
            slots.Add(new("to", m.Groups["t"].Value.TrimEnd('.', ',')));
            return " ";
        });
        var stripped = SlotPattern.Replace(urdu, m =>
        {
            var k = m.Groups["k"].Value.ToLowerInvariant() switch { "with" or "using" => "with", "from" or "source" => "from", "to" or "destination" => "to", _ => "called" };
            slots.Add(new(k, m.Groups["v"].Value.Trim('"', '\'').Trim().TrimEnd('.', ',', '?', '!')));
            return " ";
        });
        if (slots.Any(s => s.Value.Length == 0)) return null;
        var all = LocalWords(NormalizeText(CommandNormalizer.Canonicalize(stripped)), checkStops: false);
        if (all is null || all.Count == 0) return null;
        // the name is found first (a name may hold any word, e.g. "Timesheet hours"); the words around it must then be
        // only the run verb, "workflow"/"routine" and filler, without stop words
        var found = new List<(string Name, int At, int Len)>();
        foreach (var n in names)
        {
            var key = NameKey(n).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (key.Length == 0) continue;
            for (var i = 0; i + key.Length <= all.Count; i++)
                if (all.Skip(i).Take(key.Length).SequenceEqual(key)) found.Add((n, i, key.Length));
        }
        // the longest name wins only when it contains every other hit ("weekly report" inside "weekly report draft")
        var best = found.OrderByDescending(f => f.Len).FirstOrDefault();
        if (best.Name is null || found.Any(f => f.Name != best.Name && !(f.At >= best.At && f.At + f.Len <= best.At + best.Len))) return null;
        if (found.Count(f => f.Name == best.Name) != 1) return null;
        var words = all.Take(best.At).Concat(all.Skip(best.At + best.Len)).ToList();
        if (words.Any(LocalStops.Contains)) return null;
        // "do" is a verb only first ("do my photo backup routine"); elsewhere it is the auxiliary ("chala do")
        var verbs = words.Where((w, i) => WorkflowVerbs.Contains(w) && (w != "do" || i == 0 && best.At > 0)).Count();
        if (verbs != 1) return null;
        if (words.Any(w => !WorkflowVerbs.Contains(w) && !WorkflowNouns.Contains(w) && !WorkflowExtra.Contains(w) && !LocalFiller.Contains(w))) return null;
        var said = NameKey(best.Name);
        // "run notepad" style: a name that is also an app is not decided here
        if (apps?.Resolve(said) is { App: not null } or { Candidates.Count: > 1 }) return null;
        // a bare "do X"/"start X" without the word workflow/routine is too common in speech; require it unless the verb is
        // run/chalao
        if (!words.Any(WorkflowNouns.Contains) && !words.Any(w => w is "run" or "chalao" or "chala" or "chalayen")) return null;
        return new WorkflowRunRecipe(best.Name, slots);
    }

    /// <summary>The words a workflow name is matched on: canonical, filler-free, lower case.</summary>
    public static string NameKey(string name)
    {
        var w = LocalWords(NormalizeText(CommandNormalizer.Canonicalize(name)), checkStops: false) ?? [];
        return string.Join(' ', w.Where(x => !WorkflowNouns.Contains(x) && !WorkflowExtra.Contains(x) && !LocalFiller.Contains(x)));
    }
}
