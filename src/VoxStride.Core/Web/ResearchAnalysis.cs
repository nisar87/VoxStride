using System.Text.RegularExpressions;

namespace VoxStride.Core.Web;

/// <summary>An exact excerpt of a page (always a prefix of one page block, so it is really on the page).</summary>
public sealed record Passage(string Quote, string Section, double Score, int Order);

/// <summary>A field value found on one source, with the exact page text it came from.</summary>
public sealed record FieldEvidence(int Source, string Value, string Quote);

/// <summary>Deterministic, model-free analysis of read pages: passages, pagination, table selection, comparison.</summary>
public static partial class ResearchAnalysis
{
    public const int MaxQuote = 600;

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "are", "was", "were", "with", "that", "this", "from", "what", "which", "who", "whom", "how", "why", "when", "where",
        "does", "did", "has", "have", "had", "can", "could", "should", "would", "will", "about", "into", "than", "then", "there", "their", "they",
        "them", "its", "it's", "you", "your", "our", "out", "not", "but", "any", "all", "more", "most", "some", "such", "only", "also", "very",
        "is", "of", "to", "in", "on", "at", "by", "or", "an", "a", "as", "be", "it", "do", "me", "my", "we", "us", "if", "so", "no",
        "tell", "find", "show", "give", "list", "please", "page", "pages", "site", "website",
    };

    public static IReadOnlyList<string> Terms(string question, IEnumerable<string>? keywords = null)
    {
        var terms = new List<string>();
        foreach (var w in WebText.Words(question).Concat((keywords ?? []).SelectMany(WebText.Words)))
            if ((w.Length >= 3 || w.Any(char.IsDigit)) && !Stop.Contains(w) && !terms.Contains(w)) terms.Add(w);
        return terms.Take(24).ToList();
    }

    private static bool WordMatches(string word, string term)
    {
        if (word == term) return true;
        var stem = term.Length >= 5 ? term[..(term.Length - 2)] : term.Length == 4 ? term[..3] : null;
        return stem is not null && word.StartsWith(stem, StringComparison.Ordinal) && Math.Abs(word.Length - term.Length) <= 3;
    }

    /// <summary>The page blocks that best match the terms, in page order. Navigation, headers and footers rank last.</summary>
    public static IReadOnlyList<Passage> FindPassages(PageContent page, IReadOnlyList<string> terms, int max)
    {
        if (terms.Count == 0) return [];
        var scored = new List<Passage>();
        for (var i = 0; i < page.Blocks.Count; i++)
        {
            var b = page.Blocks[i];
            if (b.Kind == "heading" || b.Text.Length < 12) continue;
            var words = WebText.Words(b.Text).ToList();
            var distinct = terms.Count(t => words.Any(w => WordMatches(w, t)));
            if (distinct == 0) continue;
            var total = words.Count(w => terms.Any(t => WordMatches(w, t)));
            var sectionWords = WebText.Words(b.Section).ToList();
            var score = distinct * 2.0 + Math.Min(total, 10) * 0.2 + (terms.Any(t => sectionWords.Any(w => WordMatches(w, t))) ? 0.5 : 0) - (b.Boilerplate ? 3 : 0);
            scored.Add(new Passage(b.Text.Length <= MaxQuote ? b.Text : b.Text[..MaxQuote], b.Section, score, i));
        }
        var best = scored.OrderByDescending(p => p.Score).ThenBy(p => p.Order).Take(max).ToList();
        return best.OrderBy(p => p.Order).GroupBy(p => p.Quote, StringComparer.Ordinal).Select(g => g.First()).ToList();
    }

    [GeneratedRegex(@"^(next( page)?|next\s*[›»>→]|[›»>→]|more results|older( posts| entries)?|suivant|weiter|siguiente|próxima|successivo|volgende)$", RegexOptions.IgnoreCase)]
    private static partial Regex NextText();

    /// <summary>
    /// The page's own "next page" link: rel=next first, then a link labelled Next / › / ». Only same-site https links
    /// that were not visited yet; never a guessed address.
    /// </summary>
    public static Uri? NextPage(PageContent page, Uri current, IReadOnlySet<string> visited)
    {
        Uri? Pick(Func<PageLink, bool> f)
        {
            foreach (var l in page.Links.Where(f))
            {
                if (!Uri.TryCreate(l.Href, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !WebUrlPolicy.SameOrigin(u, current)) continue;
                var key = Key(u);
                if (key == Key(current) || visited.Contains(key)) continue;
                return u;
            }
            return null;
        }
        return Pick(l => l.Rel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("next"))
            ?? Pick(l => NextText().IsMatch(l.Text.Trim()));
    }

    /// <summary>Address identity for loop detection (no fragment).</summary>
    public static string Key(Uri u) => u.GetLeftPart(UriPartial.Query);

    public static PageTable? SelectTable(PageContent page, string? match, int? index)
    {
        if (index is { } i) return page.Tables.FirstOrDefault(t => t.Index == i);
        if (!string.IsNullOrWhiteSpace(match))
        {
            var m = match.Trim();
            return page.Tables.FirstOrDefault(t => t.Caption.Contains(m, StringComparison.OrdinalIgnoreCase))
                ?? page.Tables.FirstOrDefault(t => t.Header.Any(h => h.Contains(m, StringComparison.OrdinalIgnoreCase)))
                ?? page.Tables.FirstOrDefault(t => t.Section.Contains(m, StringComparison.OrdinalIgnoreCase));
        }
        return page.Tables.OrderByDescending(t => t.Rows.Count * Math.Max(1, t.Rows.Count == 0 ? 1 : t.Rows.Max(r => r.Count))).FirstOrDefault();
    }

    public static PageList? SelectList(PageContent page, string? match, int? index)
    {
        if (index is { } i) return page.Lists.FirstOrDefault(t => t.Index == i);
        if (!string.IsNullOrWhiteSpace(match))
            return page.Lists.FirstOrDefault(l => l.Section.Contains(match.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? page.Lists.FirstOrDefault(l => l.Items.Any(it => it.Contains(match.Trim(), StringComparison.OrdinalIgnoreCase)));
        return page.Lists.Where(l => !l.Items.All(it => it.Length < 3)).OrderByDescending(l => l.Items.Count).FirstOrDefault();
    }

    private static string Norm(string s) => string.Join(' ', WebText.Words(s));

    /// <summary>
    /// Maps a row from a later page onto the first page's columns (the site may reorder columns between pages).
    /// Returns null when fewer than half of the columns can be matched by name: that is a different table.
    /// </summary>
    public static IReadOnlyList<string>? Align(IReadOnlyList<string> baseHeader, IReadOnlyList<string> header, IReadOnlyList<string> row)
    {
        if (baseHeader.Count == 0 || header.Count == 0) return baseHeader.Count == 0 || row.Count == baseHeader.Count ? row : null;
        var b = baseHeader.Select(Norm).ToList();
        var h = header.Select(Norm).ToList();
        if (b.SequenceEqual(h)) return row;
        var map = b.Select(col => h.IndexOf(col)).ToList();
        if (map.Count(x => x >= 0) * 2 < b.Count) return null;
        return map.Select(ix => ix >= 0 && ix < row.Count ? row[ix] : "").ToList();
    }

    public static string RowKey(IEnumerable<string> cells) => string.Join("\u001f", cells.Select(Norm));

    // ---------------- comparison ----------------

    private static IReadOnlyList<string> Stems(string s) => WebText.Words(s).Where(w => !Stop.Contains(w)).Select(Stem).ToList();

    private static string Stem(string w) =>
        w.Length > 5 && w.EndsWith("ing", StringComparison.Ordinal) ? w[..^3]
        : w.Length > 4 && w.EndsWith("es", StringComparison.Ordinal) ? w[..^2]
        : w.Length > 3 && w.EndsWith('s') ? w[..^1] : w;

    /// <summary>
    /// The page's statement about a field ("Price", "License"…): a fact whose key contains the field's words, preferring
    /// exact and shorter keys and main content. Null when the page doesn't say (reported as unknown, never guessed).
    /// </summary>
    public static PageFact? FindFact(PageContent page, string field)
    {
        var f = Stems(field);
        if (f.Count == 0) return null;
        return page.Facts
            .Select(x => (Fact: x, Key: Stems(x.Key)))
            .Where(x => x.Key.Count > 0 && f.All(w => x.Key.Contains(w)))
            .OrderByDescending(x => x.Key.Count == f.Count)
            .ThenBy(x => x.Key.Count)
            .Select(x => x.Fact)
            .FirstOrDefault(x => x.Value.Length > 0 && x.Value != PageReader.WithheldCell);
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)*")]
    private static partial Regex Numbers();

    /// <summary>True when two statements about the same thing disagree (different numbers, or texts that don't contain each other).</summary>
    public static bool Disagree(string a, string b)
    {
        var na = Numbers().Matches(a).Select(m => m.Value.Replace(",", "", StringComparison.Ordinal)).ToHashSet();
        var nb = Numbers().Matches(b).Select(m => m.Value.Replace(",", "", StringComparison.Ordinal)).ToHashSet();
        if (na.Count > 0 && nb.Count > 0) return !na.SetEquals(nb);
        var x = Norm(a);
        var y = Norm(b);
        return x.Length > 0 && y.Length > 0 && !x.Contains(y, StringComparison.Ordinal) && !y.Contains(x, StringComparison.Ordinal);
    }
}
