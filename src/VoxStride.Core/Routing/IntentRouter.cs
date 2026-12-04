using System.Text.RegularExpressions;
using VoxStride.Core.Files;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Routing;

public abstract record DirectRecipe;
public sealed record FreeSpaceRecipe(string DriveLetter) : DirectRecipe;
public sealed record ListDrivesRecipe : DirectRecipe;
public sealed record LaunchAppRecipe(AppEntry App) : DirectRecipe;
public sealed record OrganizeRecipe(string Folder, IReadOnlyList<string> ExcludeCategories, IReadOnlyList<string> IncludeCategories) : DirectRecipe;
/// <summary>Undo one step. <see cref="UndoScope.Last"/> = whatever was changed last; the others name the kind of change
/// ("undo the rename"). Resolved to one concrete undo at run time (U11-D, <see cref="LocalRoutes"/>).</summary>
public sealed record UndoRecipe(UndoScope Scope = UndoScope.Last) : DirectRecipe;
public enum UndoScope { Last, Organize, Move, Rename, Edit }
public sealed record TempCleanupRecipe : DirectRecipe;

public enum RouteKind { Direct, Cloud, Clarify }

public sealed record RouteDecision(RouteKind Kind, IReadOnlyList<DirectRecipe> Recipes, string Reason, string? Question = null)
{
    public static RouteDecision Cloud(string reason) => new(RouteKind.Cloud, [], reason);
    public static RouteDecision Clarify(string q) => new(RouteKind.Clarify, [], "clarify", q);
}

/// <summary>
/// Conservative, anchored direct grammar (spec §13.2). A direct route requires that EVERY clause of the committed
/// instruction is understood, has no unhandled constraints/negations/corrections, and resolves uniquely.
/// Anything else goes to the cloud planner (or clarification). Clauses are never silently discarded.
/// </summary>
public sealed partial class IntentRouter(IAppCatalog? apps)
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public RouteDecision Route(string transcript) => Route(transcript, null);

    /// <summary>
    /// Routes one committed instruction. With a <paramref name="context"/> (the conversation's own runs, never a background
    /// task's planner) the U11-D intents are understood too: task status and control, running a saved workflow by name,
    /// and undo of one named kind of change. Their references ("the second task", "it", a workflow name) are only parsed
    /// here; <see cref="LocalRoutes"/> resolves them, and anything ambiguous still goes to the model.
    /// </summary>
    public RouteDecision Route(string transcript, IRouteContext? context)
    {
        var text = NormalizeText(CommandNormalizer.Canonicalize(transcript ?? ""));
        if (text.Length == 0) return RouteDecision.Clarify("I didn't get an instruction. What would you like me to do?");
        if (CorrectionMarker().IsMatch(text)) return RouteDecision.Cloud("contains a correction");
        var local = context is null ? null : MatchLocalIntent(transcript ?? "", text, context);
        // a wish ("weekly report workflow chalana hai") is never a command to change something; status reads stay local
        if (local is not null and not TaskStatusRecipe && IsDesire(text)) local = null;
        if (local is WorkflowRunRecipe) return new RouteDecision(RouteKind.Direct, [local], "direct grammar (saved workflow)");
        // task intents come after the U11-B commands: "d drive kitni bhari hui hai" is free space, not a task called "d drive"
        var grammar = RouteGrammar(transcript ?? "", text, context);
        if (local is not null && grammar.Kind != RouteKind.Direct) return new RouteDecision(RouteKind.Direct, [local], "direct grammar (task)");
        return grammar;
    }

    private RouteDecision RouteGrammar(string transcript, string text, IRouteContext? context)
    {
        if (text.Contains('"', StringComparison.Ordinal) || text.Contains('\'', StringComparison.Ordinal) && QuotedContent().IsMatch(transcript ?? "")) return RouteDecision.Cloud("contains quoted content");

        if (HardStop(text) is { } stop) return RouteDecision.Cloud(stop);

        var clauses = SplitClauses(text);
        var recipes = new List<DirectRecipe>();
        foreach (var clause in clauses)
        {
            var r = MatchClause(clause, recipes) ?? MatchLanguageClause(clause);
            if (r is null && SplitConjunction(clause) is { Count: > 1 } parts)
            {
                // A bare "and"/"aur"/comma joins two commands only when EVERY part is fully understood on its own.
                var sub = new List<DirectRecipe>();
                string? prevPart = null;
                foreach (var part in parts)
                {
                    var pr = MatchClause(part, recipes) ?? MatchLanguageClause(part);
                    // "I want to use paint, open it": "open it" is the command for the app the previous WISH named. After an
                    // explicit launch ("open spotify, open that") the pronoun may mean something else: defer (review 5).
                    if (pr is null && PronounLaunch().IsMatch(part) && sub.Count > 0 && sub[^1] is LaunchAppRecipe && prevPart is not null && IsDesire(prevPart)) { prevPart = part; continue; }
                    prevPart = part;
                    if (pr is null or ClarifyMarker) { sub = null; break; }
                    if (pr is not NoopRecipe) sub.Add(pr);
                }
                if (sub is { Count: > 0 }) { recipes.AddRange(sub); continue; }
            }
            if (r is null) return RouteDecision.Cloud($"clause not in direct grammar: '{clause}'");
            if (r is ClarifyMarker c) return RouteDecision.Clarify(c.Question);
            if (r is not NoopRecipe) recipes.Add(r);
        }
        recipes = recipes.Distinct().ToList();
        if (recipes.Count == 0) return RouteDecision.Cloud("no actionable clause");
        // A wish anywhere in the sentence ("I want to use excel and delete temp files") never authorizes a change.
        if (recipes.Any(r => r is not (FreeSpaceRecipe or ListDrivesRecipe or LaunchAppRecipe)) && IsDesire(text)) return RouteDecision.Cloud("a wish for a change, not a command");
        // a named undo (rename, move, edit) needs the conversation's undo history; without it only the legacy undo runs
        if (recipes.Any(r => r is UndoRecipe { Scope: UndoScope.Move or UndoScope.Rename or UndoScope.Edit }) && context is null) return RouteDecision.Cloud("scoped undo without undo history");
        if (recipes.OfType<UndoRecipe>().Count() > 1 || recipes.Count > 1 && recipes.Any(r => r is UndoRecipe)) return RouteDecision.Cloud("undo combined with another command");
        if (recipes.Count > 3) return RouteDecision.Cloud("too many direct clauses");
        return new RouteDecision(RouteKind.Direct, recipes, "direct grammar");
    }

    private sealed record NoopRecipe : DirectRecipe;
    internal sealed record ClarifyMarker(string Question) : DirectRecipe;

    private DirectRecipe? MatchClause(string c, List<DirectRecipe> previous)
    {
        c = LeadingFiller().Replace(c, "").Trim();
        if (c.Length == 0) return new NoopRecipe();

        // Follow-on capacity request after a free-space clause: "also tell me total capacity"
        if (TotalCapacity().IsMatch(c) && previous.OfType<FreeSpaceRecipe>().Any()) return new NoopRecipe();

        var m = FreeSpace().Match(c);
        if (m.Success && !Article(m, c) && DriveLetter(m.Groups["d"].Value) is { } letter) return new FreeSpaceRecipe(letter);
        m = CheckDrive().Match(c);
        if (m.Success && !Article(m, c) && DriveLetter(m.Groups["d"].Value) is { } l2) return new FreeSpaceRecipe(l2);
        if (ListDrives().IsMatch(c)) return new ListDrivesRecipe();
        if (Undo().IsMatch(c)) return new UndoRecipe(c.Contains("organi", StringComparison.Ordinal) ? UndoScope.Organize : c.Contains("move", StringComparison.Ordinal) ? UndoScope.Move : UndoScope.Last);
        if (TempCleanup().IsMatch(c)) return new TempCleanupRecipe();

        m = Organize().Match(c);
        if (m.Success)
        {
            var folder = m.Groups["f"].Value.ToLowerInvariant() switch { "downloads" or "download folder" => "downloads", "documents" => "documents", _ => "desktop" };
            var rest = m.Groups["rest"].Value.Trim();
            var exclude = new List<string>();
            var include = new List<string>();
            if (rest.Length > 0 && !ByType().IsMatch(rest))
            {
                var ex = Exclusion().Match(rest);
                if (!ex.Success) return null; // an unrecognized constraint → cloud
                foreach (var part in ListSplit().Split(ex.Groups["items"].Value))
                {
                    var p = part.Trim();
                    if (p.Length == 0) continue;
                    if (p is "shortcut" or "shortcuts" or "folder" or "folders" or "the folders" or "the shortcuts") continue; // always left alone
                    var cat = FileCategories.Normalize(p);
                    if (cat is null) return null;
                    exclude.Add(cat);
                }
            }
            if (ExcludesItsOwnFolder(folder, exclude)) return null;
            return new OrganizeRecipe(folder, exclude, include);
        }

        if (Negation().IsMatch(c)) return null;
        m = Launch().Match(c);
        if (m.Success && apps is not null)
        {
            var name = m.Groups["app"].Value.Trim();
            if (name.EndsWith(" plus", StringComparison.Ordinal)) return null;     // "notepad plus": Notepad or Notepad++? defer
            var res = apps.Resolve(name);
            // "open the file X" / "open drive D" are not apps; but an app whose own name has such a word ("file explorer")
            // is, when the name is exactly one of its aliases (P3 held-out miss 2026-12-04)
            if ((DriveLetter(name) is not null || name.Contains("drive", StringComparison.Ordinal) || name.Contains("folder", StringComparison.Ordinal) || name.Contains("file", StringComparison.Ordinal))
                && !(res.App is { } exact && !res.Approximate && exact.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase))) return null;
            if (res.Approximate) return null;   // P4: a close spelling is never launched by the quick router; the reasoning step names it
            if (res.App is not null) return AppLaunchPolicy.IsDenied(res.App, out _) ? null : new LaunchAppRecipe(res.App);
            if (res.Candidates.Count > 1) return new ClarifyMarker("Which app did you mean: " + string.Join(", ", res.Candidates.Take(4).Select(a => a.DisplayName)) + "?");
            return null;
        }
        return null;
    }

    /// <summary>"space on a drive": the letter slot holds the English article "a" (or "i"), not a drive written "a:".</summary>
    private static bool Article(Match m, string c) =>
        m.Groups["d"].Value is "a" or "i" && !c.Contains(m.Groups["d"].Value + ":", StringComparison.Ordinal);

    internal static string NormalizeText(string t)
    {
        t = t.Trim().ToLowerInvariant().Replace('’', '\'');
        t = Regex.Replace(t, @"[!?;]+", ".", O);
        t = Regex.Replace(t, @"\s+", " ", O);
        return t.Trim(' ', '.', ',');
    }

    internal static IReadOnlyList<string> SplitClauses(string t) =>
        ClauseSplit().Split(SequenceLead().Replace(t, "")).Select(s => s.Trim(' ', '.', ',')).Where(s => s.Length > 0).ToList();

    internal static string? DriveLetter(string spoken)
    {
        var s = spoken.Trim().TrimEnd(':').Trim();
        return s switch
        {
            "c" or "see" or "sea" or "cee" => "C",
            "d" or "dee" => "D",
            "e" => "E",
            "f" or "ef" => "F",
            "g" or "gee" => "G",
            _ when s.Length == 1 && char.IsAsciiLetter(s[0]) => s.ToUpperInvariant(),
            _ => null,
        };
    }

    [GeneratedRegex(@"^(?:please )?(?:(?:open|launch|start|run) (?:it|that)|(?:isay|usay|ise|use|isko|usko|ye|yeh|wo|woh) (?:kholo|khol do|chalao|chala do)|kholo|khol do)(?: please| for me)?$", RegexOptions.IgnoreCase)]
    private static partial Regex PronounLaunch();
    [GeneratedRegex(@"\b(actually|instead|rather|scratch that|wait|no wait|change that|on second thought)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CorrectionMarker();
    [GeneratedRegex(@"'[^']{2,}'")]
    private static partial Regex QuotedContent();
    [GeneratedRegex(@"\s*(?:\.|,?\s+and then\s+|,?\s+then\s+|,?\s+and also\s+|,?\s+also\s+|,?\s+plus\s+|,?\s+(?:aur )?phir\s+|,?\s+(?:aur )?(?:us ?ke|is ?ke) baad\s+|,?\s+after that\s+)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ClauseSplit();
    [GeneratedRegex(@"^(?:(?:ok|okay|so|please|hey|um|uh|and|also|plus|can you|could you|would you|i want you to|i'd like you to|tell me|let me know)\b\s*,?\s*)+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingFiller();
    [GeneratedRegex(@"^(?:check |show me |find out )?(?:how much|what(?:'s| is)(?: the)?|check(?: the)?|show(?: me)?(?: the)?)?\s*(?:free |available |remaining )?(?:disk )?space(?: is)?(?: left| free| available| remaining)?(?: on| in)?(?: the| my)?(?: drive)? (?<d>[a-z]{1,3})(?::)?(?: drive)?(?: please)?$", RegexOptions.IgnoreCase)]
    private static partial Regex FreeSpace();
    [GeneratedRegex(@"^(?:check|how full is|how big is|what(?:'s| is) the (?:capacity|size) of)(?: the| my)? (?:drive )?(?<d>[a-z]{1,3})(?::)?(?: drive)?(?: space| capacity)?(?: please)?$", RegexOptions.IgnoreCase)]
    private static partial Regex CheckDrive();
    [GeneratedRegex(@"^(?:what(?:'s| is) the |the |its |also )?(?:total )?(?:capacity|size|total size|total capacity)(?: of it| too| as well)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TotalCapacity();
    [GeneratedRegex(@"^(?:list|show)(?: me)?(?: all)?(?: my| the)? (?:drives|disks)(?: and their (?:free )?space)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ListDrives();
    [GeneratedRegex(@"^(?:undo|reverse|revert)(?: that| it| the last (?:organization|organisation|move|change)| what you (?:just )?did| last action)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Undo();
    [GeneratedRegex(@"^(?:clean(?: up)?|clear|delete|remove)(?: my| the| all)? (?:temp|temporary) files$", RegexOptions.IgnoreCase)]
    private static partial Regex TempCleanup();
    [GeneratedRegex(@"^(?:organi[sz]e|tidy(?: up)?|sort|clean up|arrange)(?: my| the)? (?<f>desktop|downloads|download folder|documents)(?: folder)?(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Organize();
    [GeneratedRegex(@"^,?\s*(?:by|into folders by|according to)(?: file)? (?:type|extension|kind)s?$", RegexOptions.IgnoreCase)]
    private static partial Regex ByType();
    [GeneratedRegex(@"^,?\s*(?:(?:by|into folders by)(?: file)? (?:type|extension|kind)s?,?\s*)?(?:and\s+|but\s+)?(?:leave|keep|except(?: for)?|excluding|but (?:leave|keep|not)|don't (?:move|touch)|do not (?:move|touch)|without(?: moving)?)\s+(?:the |my )?(?<items>[a-z0-9 ,&]+?)(?:\s+(?:alone|where they are|in place|untouched))?$", RegexOptions.IgnoreCase)]
    private static partial Regex Exclusion();
    [GeneratedRegex(@"\s*(?:,|\band\b|\bor\b|&)\s*(?:the |my )?", RegexOptions.IgnoreCase)]
    private static partial Regex ListSplit();
    [GeneratedRegex(@"\b(don't|do not|never|not|no|without|except)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Negation();
    [GeneratedRegex(@"^(?:open|launch|start|run|bring up|fire up|pull up|show me|go to)(?: up)?(?: the| my)? (?<app>[a-z0-9+#. \-]{1,60}?)(?: app| application| program)?(?: please)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Launch();
}
