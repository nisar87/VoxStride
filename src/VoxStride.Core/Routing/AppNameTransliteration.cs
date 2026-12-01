using System.Text;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Routing;

/// <summary>
/// Matches an app name spoken in Urdu script ("ٹیلیگرام", "پاور پوائنٹ", "وی ایل سی") against the real app catalog by a
/// general letter-level transliteration, not a per-app list. Both sides are reduced to a consonant skeleton (vowels,
/// h, w and y dropped; c/ck/q → k, ph → f, sh/ش → S, ch/چ → C; و may be a consonant v or a vowel); a name matches when its
/// skeleton equals the whole skeleton of one alias, and ONLY when exactly one app matches. Urdu letter names spell
/// acronyms ("وی ایس" → "vs"). Precision rules: at least one Urdu-script word, a skeleton of at least two consonants, the
/// whole name equal to a whole alias, and a unique app; anything else is unresolved (defer).
/// Launching an app is the only use (never a change to files or settings).
/// </summary>
public static class AppNameTransliteration
{
    private static readonly Dictionary<string, string> LetterNames = new(StringComparer.Ordinal)
    {
        ["اے"] = "a", ["بی"] = "b", ["سی"] = "c", ["ڈی"] = "d", ["ای"] = "e", ["ایف"] = "f", ["جی"] = "g", ["ایچ"] = "h",
        ["آئی"] = "i", ["جے"] = "j", ["کے"] = "k", ["ایل"] = "l", ["ایم"] = "m", ["این"] = "n", ["او"] = "o", ["پی"] = "p",
        ["کیو"] = "q", ["آر"] = "r", ["ایس"] = "s", ["ٹی"] = "t", ["یو"] = "u", ["وی"] = "v", ["ڈبلیو"] = "w", ["ایکس"] = "x",
        ["وائی"] = "y", ["زیڈ"] = "z", ["زی"] = "z",
    };

    /// <summary>True when the word contains Arabic-script letters (Urdu).</summary>
    public static bool IsUrdu(string word) => word.Any(ch => ch is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ﭐ' and <= '﻿');

    /// <summary>The one catalog app the (partly) Urdu-script name names, or null (none, or more than one).</summary>
    public static AppEntry? Resolve(IAppCatalog catalog, IReadOnlyList<string> nameWords)
    {
        if (nameWords.Count == 0 || !nameWords.Any(IsUrdu)) return null;
        var spoken = SpokenKeys(nameWords);
        if (spoken.Count == 0) return null;
        AppEntry? hit = null;
        foreach (var app in catalog.Snapshot())
        {
            var match = app.Aliases.Append(app.DisplayName).Any(alias => AliasKeys(alias).Overlaps(spoken));
            if (!match) continue;
            if (hit is not null && hit.Id != app.Id) return null;      // two apps sound alike: defer
            hit = app;
        }
        return hit;
    }

    /// <summary>Skeletons of a spoken name (several when و is ambiguous or a word is a letter name).</summary>
    public static HashSet<string> SpokenKeys(IReadOnlyList<string> words)
    {
        var acc = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (var w in words)
        {
            var options = new HashSet<string>(StringComparer.Ordinal);
            if (!IsUrdu(w))
            {
                if (w.Any(ch => !(char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch is '+' or '.' or '-' or '#'))) return [];
                options.UnionWith(LatinWordKeys(w));
                // the normalizer already turned the Urdu letter names سی and کے into the words "si" and "ke"
                if (w == "si") options.UnionWith(LatinWordKeys("c"));
                if (w == "ke") options.UnionWith(LatinWordKeys("k"));
            }
            else
            {
                if (w.Any(ch => !IsUrdu(ch.ToString()))) return [];
                if (LetterNames.TryGetValue(w, out var letter)) options.UnionWith(LatinWordKeys(letter));
                options.UnionWith(UrduWordKeys(w));
            }
            if (options.Count == 0) return [];
            var next = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in acc) foreach (var o in options) next.Add(a + o);
            if (next.Count > 256) return [];
            acc = next;
        }
        acc.RemoveWhere(k => k.Length < 2);
        return acc;
    }

    /// <summary>Skeletons of a catalog alias (each word keyed separately; a final plural "s" may be heard as z).</summary>
    public static HashSet<string> AliasKeys(string alias)
    {
        var acc = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (var w in alias.ToLowerInvariant().Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in acc) foreach (var o in LatinWordKeys(w)) next.Add(a + o);
            acc = next;
        }
        acc.RemoveWhere(k => k.Length < 2);
        return acc;
    }

    internal static HashSet<string> LatinWordKeys(string word)
    {
        var w = new string(word.ToLowerInvariant().Where(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch)).ToArray());
        if (w.Length == 0) return [""];
        // collapse doubled letters first ("google" → "gogle", "snipping" → "sniping")
        var sb = new StringBuilder();
        foreach (var ch in w) if (sb.Length == 0 || sb[^1] != ch) sb.Append(ch);
        w = sb.ToString();
        var k = new StringBuilder();
        for (var i = 0; i < w.Length; i++)
        {
            var c = w[i];
            var n = i + 1 < w.Length ? w[i + 1] : '\0';
            switch (c)
            {
                case 'p' when n == 'h': k.Append('f'); i++; break;
                case 's' when n == 'h': k.Append('S'); i++; break;
                case 'c' when n == 'h' && i + 2 < w.Length && w[i + 2] == 'r': k.Append('k'); i++; break;   // chrome, christmas
                case 'c' when n == 'h': k.Append('C'); i++; break;
                case 'c' when n == 'k': k.Append('k'); i++; break;
                case 'c' when n is 'e' or 'i' or 'y': k.Append('s'); break;
                case 'c': k.Append('k'); break;
                case 't' when n == 'h': k.Append('t'); i++; break;
                case 'k' when n == 'h': k.Append('k'); i++; break;
                case 'g' when n == 'h': k.Append('g'); i++; break;
                case 'q': k.Append('k'); if (n == 'u') i++; break;
                case 'x': k.Append("ks"); break;
                case 'a' or 'e' or 'i' or 'o' or 'u' or 'w' or 'y' or 'h': break;
                default: k.Append(c); break;
            }
        }
        var key = k.ToString();
        var keys = new HashSet<string>(StringComparer.Ordinal) { key };
        if (w.Length > 2 && w[^1] == 's' && key.EndsWith('s')) keys.Add(key[..^1] + "z");   // "teams" is said "teemz"
        return keys;
    }

    internal static HashSet<string> UrduWordKeys(string word)
    {
        var acc = new List<string> { "" };
        for (var i = 0; i < word.Length; i++)
        {
            var ch = word[i];
            if (i > 0 && word[i - 1] == ch) continue;      // the same letter written twice is one sound (as doubled Latin letters)
            string[] opts = ch switch
            {
                'ب' => ["b"], 'پ' => ["p"], 'ت' or 'ٹ' or 'ط' or 'ة' => ["t"], 'ث' or 'س' or 'ص' => ["s"], 'ج' => ["j"], 'چ' => ["C"],
                'خ' or 'ق' or 'ک' or 'ك' => ["k"], 'د' or 'ڈ' => ["d"], 'ذ' or 'ز' or 'ض' or 'ظ' or 'ژ' => ["z"], 'ر' or 'ڑ' => ["r"],
                'ش' => ["S"], 'غ' or 'گ' => ["g"], 'ف' => ["f"], 'ل' => ["l"], 'م' => ["m"], 'ن' or 'ں' => ["n"],
                'و' => ["v", ""],
                // vowels, h sounds, hamza and the aspiration mark carry no consonant in the skeleton
                'ا' or 'آ' or 'أ' or 'ع' or 'ء' or 'ئ' or 'ی' or 'ي' or 'ى' or 'ے' or 'ۓ' or 'ؤ' or 'ح' or 'ہ' or 'ھ' or 'ۃ' or 'ه' => [""],
                _ when ch is >= 'ً' and <= 'ٟ' or 'ٰ' => [""],      // diacritics
                _ => [],
            };
            if (opts.Length == 0) return [];
            acc = acc.SelectMany(a => opts.Select(o => a + o)).Distinct().ToList();
            if (acc.Count > 64) return [];
        }
        return acc.ToHashSet(StringComparer.Ordinal);
    }
}
