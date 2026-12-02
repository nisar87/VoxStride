using System.Text.RegularExpressions;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Routing;

/// <summary>
/// Final router generalization: desire/need constructions ("I want to use X", "I need X", "mujhe X chahiye",
/// "X istemal karna hai", "X mein kaam karna hai", "مجھے X استعمال کرنا ہے") and "get X open"/"get me X" frames.
/// A desire is a request only for a READ (free space, drives) or a LAUNCH; a desire for a change ("I want to delete my temp
/// files", "downloads organize karna hai") is a wish, not a command, and always goes to the model. Third persons ("my
/// friend wants", "mere bhai ko"), questions ("kya mujhe X chahiye"), past tense ("chahiye tha", "wanted"), negation and
/// conditions never match: every word must be one of the desire words below or the app name.
/// </summary>
public sealed partial class IntentRouter
{
    /// <summary>The clause expresses the speaker's own want/need (not a direct request to the assistant).</summary>
    /// Punctuation (, . ; : ? ! and Urdu ، ۔ ؟) is a clause separator, so every clause of a sentence is checked (review 1:
    /// "mujhe word chahiye, downloads organize karo" must not hide the wish behind the comma).
    internal static bool IsDesire(string clause) => DesireMarker().IsMatch(" " + PunctuationAsSpace().Replace(clause, " ") + " ");

    [GeneratedRegex(@"[,.;:?!،۔؟]+")]
    private static partial Regex PunctuationAsSpace();

    // Words a desire-to-launch may contain besides the app name (after fillers such as "please", "mujhe", "i want to"
    // and "i need to" are removed). "ko", "mere", "kya", "tha", "us" etc. are deliberately absent.
    private static readonly HashSet<string> DesireLaunchWords = new(StringComparer.Ordinal)
    {
        "i", "really", "want", "wanna", "need", "would", "like", "i'd", "id", "let", "me", "use", "using", "istemal", "work", "working",
        "in", "on", "with", "kaam", "mein", "pe", "par", "chahiye", "zaroorat", "ki", "hai", "karo", "app", "application", "program",
        "the", "my", "a", "an", "open", "launch", "start", "run",
    };
    // A desire-to-launch needs one of these (a bare "I want X" also works: "want"/"need" are here).
    private static readonly HashSet<string> DesireLaunchCue = new(StringComparer.Ordinal)
    { "use", "using", "istemal", "work", "working", "kaam", "chahiye", "zaroorat", "need", "want", "wanna", "open", "launch", "start", "run" };

    /// <summary>"I need excel", "mujhe word mein kaam karna hai", "skype ki zaroorat hai": launch the one named app.</summary>
    private DirectRecipe? MatchDesireLaunch(List<string> t)
    {
        if (apps is null || !t.Any(DesireLaunchCue.Contains)) return null;
        var nameIdx = t.Select((w, i) => (w, i)).Where(x => !DesireLaunchWords.Contains(x.w)).Select(x => x.i).ToList();
        if (nameIdx.Count == 0 || nameIdx[^1] - nameIdx[0] != nameIdx.Count - 1) return null;   // one contiguous name
        return LaunchByName(nameIdx.Select(i => t[i]).ToList());
    }

    /// <summary>"get chrome open", "get teams up", "get excel going", "get notepad up and running", "get word opened", "get me the calculator", "get me into word".</summary>
    private DirectRecipe? MatchGetLaunch(List<string> t)
    {
        if (apps is null || t.Count < 2 || t[0] != "get") return null;
        var rest = t.Skip(1).ToList();
        var me = rest.Count > 0 && rest[0] == "me";
        if (me) rest.RemoveAt(0);
        if (rest.Count > 0 && rest[0] == "into") { if (!me) return null; rest.RemoveAt(0); }
        // item 3: "get notepad up and running", "get word opened"
        if (rest.Count >= 3 && rest[^3] == "up" && rest[^2] == "and" && rest[^1] == "running") rest.RemoveRange(rest.Count - 2, 2);
        var state = rest.Count > 0 && rest[^1] is "open" or "opened" or "up" or "going" or "running" or "started";
        if (state) rest.RemoveAt(rest.Count - 1);
        if (!me && !state) return null;
        rest = rest.Where(w => w is not ("the" or "my" or "app" or "application" or "program")).ToList();
        return rest.Count == 0 ? null : LaunchByName(rest);
    }

    /// <summary>One app by its spoken name (Latin via the catalog's own resolution; Urdu script by transliteration).</summary>
    private DirectRecipe? LaunchByName(List<string> name)
    {
        if (apps is null || name.Count == 0) return null;
        if (name.Count > 1 && name[^1] == "browser") name = name[..^1];
        if (name.Count > 1 && name[^1] == "plus") return null;                  // "notepad plus": Notepad or Notepad++? defer
        var n = string.Join(' ', name);
        if (DriveLetter(n) is not null || name.Any(w => w is "drive" or "folder" or "file" or "files" or "drives" || FolderWords.ContainsKey(w))) return null;
        if (name.Any(AppNameTransliteration.IsUrdu))
            return AppNameTransliteration.Resolve(apps, name) is { } u && !AppLaunchPolicy.IsDenied(u, out _) ? new LaunchAppRecipe(u) : null;
        if (name.Any(w => Regex.IsMatch(w, @"[^a-z0-9+#.\-]"))) return null; // other scripts or symbols
        var res = apps.Resolve(n);
        if (res.Approximate) return null;   // P4: close spellings go to the reasoning step, never straight to a launch
        if (res.App is not null) return AppLaunchPolicy.IsDenied(res.App, out _) ? null : new LaunchAppRecipe(res.App);
        if (res.Candidates.Count > 1) return new ClarifyMarker("Which app did you mean: " + string.Join(", ", res.Candidates.Take(4).Select(a => a.DisplayName)) + "?");
        return null;
    }

    // English "I want/need/would like (to)", "let me"; Roman Urdu "chahiye", "zaroorat", infinitive + hai ("karna hai",
    // "kholna hai", "dena hai", "karni hain"). Not "I want you to …" (a request) and not "kitni hai" (a question word).
    [GeneratedRegex(@" (?:i|we) (?:really |just |also |kinda |)(?:want|wanna|need|would like|'d like|d like|'d love|would love|feel like)(?! you )(?! u )| (?:i'd|id) (?:like|love)(?! you )| let me (?!know )| chahiye | chahie | chahye | zaroorat | zarurat | (?!kitn)[a-z]+(?:na|ni|ne) (?:hai|hain|he|hy)[ ,.]", RegexOptions.CultureInvariant)]
    private static partial Regex DesireMarker();
}
