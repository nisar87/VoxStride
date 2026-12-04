namespace VoxStride.Core.Avatar;

/// <summary>The character a spoken or typed name means: exactly one, or why not (none, or several fit).</summary>
public sealed record CharacterMatch(string? Id, string? Name, bool Ambiguous, string Message);

/// <summary>
/// "Switch to Scarlett", "be Nova", "kai scout ban jao": a name as the user says it, matched to one of the characters
/// available in the current mode. Exact full names and ids first, then a unique first name; never a guess between two.
/// </summary>
public static class CharacterNameMatch
{
    public static CharacterMatch Find(string said, IReadOnlyList<(string Id, IReadOnlyList<string> Names)> choices)
    {
        var want = Norm(said);
        if (want.Length == 0) return new(null, null, false, "Which character? " + List(choices));
        bool Exact((string Id, IReadOnlyList<string> Names) c) => c.Names.Append(c.Id).Any(n => Norm(n) == want);
        var hits = choices.Where(Exact).ToList();
        if (hits.Count == 0)
            hits = choices.Where(c => c.Names.Append(c.Id).Any(n => Norm(n).Split(' ')[0] == want || Norm(n).StartsWith(want + " ", StringComparison.Ordinal))).ToList();
        if (hits.Count == 0)
            hits = choices.Where(c => want.Split(' ').Length > 1 && c.Names.Any(n => want.Contains(Norm(n), StringComparison.Ordinal))).ToList();
        return hits.Count switch
        {
            1 => new(hits[0].Id, hits[0].Names[0], false, ""),
            0 => new(null, null, false, $"I don't have a character called \"{said.Trim()}\" here. " + List(choices)),
            _ => new(null, null, true, $"\"{said.Trim()}\" fits more than one: {string.Join(", ", hits.Select(h => h.Names[0]))}. Which one?"),
        };
    }

    private static string List(IReadOnlyList<(string Id, IReadOnlyList<string> Names)> choices) =>
        choices.Count == 0 ? "No characters are available in this mode." : "Available: " + string.Join(", ", choices.Select(c => c.Names[0])) + ".";

    private static string Norm(string s) =>
        string.Join(' ', new string(s.Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w is not ("the" or "character" or "to")));
}
