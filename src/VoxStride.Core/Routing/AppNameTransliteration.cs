using VoxStride.Core.Tools;

namespace VoxStride.Core.Routing;

/// <summary>
/// Matches an app name spoken in Urdu script ("ٹیلیگرام", "پاور پوائنٹ", "وی ایل سی") against the real app catalog by a
/// general letter-level transliteration, not a per-app list. Both sides become a sequence of consonant classes with the
/// vowel gaps between them (vowel-aware: Urdu writes long vowels with ا/و/ی/ے and leaves short ones out):
/// <list type="bullet">
/// <item>consonants must agree in order (c/ck/q/ق/ک → k, ph → f, sh/ش → S, ch/چ → C, و may be v or a vowel);</item>
/// <item>a vowel written in Urdu needs a vowel in the English name; a long English vowel (ee, ea, oo, VCe "code") and a
/// word-initial vowel must be written in Urdu; a short English vowel may be left out only in names of six letters or more
/// ("discord"), never in short names ("calc"), so ordinary short words (کلک, قد, رد, کرم) do not become apps;</item>
/// <item>acronym words ("vs", "vlc") match only when spelled with Urdu letter names (وی ایس); letter names never match a
/// normal word, so "سی ڈی" (CD) is not "code";</item>
/// <item>every Latin word in a mixed name must carry a consonant (nothing vanishes: "why ٹیمز" is not Teams); a small
/// stop-list of common Urdu words never matches; the whole name must equal a whole alias; exactly one app.</item>
/// </list>
/// Launching an app is the only use (never a change to files or settings), and denied apps (AppLaunchPolicy) never match.
/// </summary>
public static class AppNameTransliteration
{
    private static readonly Dictionary<string, char> LetterNames = new(StringComparer.Ordinal)
    {
        ["اے"] = 'a', ["بی"] = 'b', ["سی"] = 'c', ["ڈی"] = 'd', ["ای"] = 'e', ["ایف"] = 'f', ["جی"] = 'g', ["ایچ"] = 'h',
        ["آئی"] = 'i', ["جے"] = 'j', ["کے"] = 'k', ["ایل"] = 'l', ["ایم"] = 'm', ["این"] = 'n', ["او"] = 'o', ["پی"] = 'p',
        ["کیو"] = 'q', ["آر"] = 'r', ["ایس"] = 's', ["ٹی"] = 't', ["یو"] = 'u', ["وی"] = 'v', ["ڈبلیو"] = 'w', ["ایکس"] = 'x',
        ["وائی"] = 'y', ["زیڈ"] = 'z', ["زی"] = 'z',
        // the normalizer has already turned these Urdu letter names into the Roman words "si" and "ke"
        ["si"] = 'c', ["ke"] = 'k',
    };

    // Common Urdu words whose consonants happen to resemble app names; never treated as app names.
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "کلک", "تمیز", "کرم", "ستم", "قد", "طلاق", "دیگ", "رد", "کام", "نام", "دام", "کم", "زم", "سم", "تم", "ہم", "دم", "غم", "قلم",
        "کتاب", "کمرہ", "کمرے", "کار", "کارڈ", "سیٹ", "ٹیم", "ٹائم", "وقت", "دن", "رات", "گھر", "پانی", "کھانا", "دوست", "بات",
    };

    /// <summary>True when the word contains Arabic-script letters (Urdu).</summary>
    public static bool IsUrdu(string word) => word.Any(ch => ch is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ﭐ' and <= '﻿');

    /// <summary>The one catalog app the (partly) Urdu-script name names, or null (none, or more than one).</summary>
    public static AppEntry? Resolve(IAppCatalog catalog, IReadOnlyList<string> nameWords)
    {
        if (nameWords.Count == 0 || !nameWords.Any(IsUrdu)) return null;
        if (nameWords.Any(StopWords.Contains)) return null;
        var spoken = new List<Spoken>();
        foreach (var w in nameWords)
        {
            if (IsUrdu(w))
            {
                if (w.Any(ch => !IsUrdu(ch.ToString()))) return null;
                var units = UrduUnits(w);
                if (units.Count == 0) return null;
                spoken.Add(new Spoken(units, LetterNames.TryGetValue(w, out var l) ? l : null));
            }
            else
            {
                if (w.Any(ch => !(char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch)))) return null;
                var u = LatinUnits(w);
                if (!u.Any(x => x.IsConsonant)) return null;        // "why", "a": would vanish from the skeleton
                // a Roman word in the name is read as written: its vowels count as written
                spoken.Add(new Spoken([[.. u.Select(x => x.IsConsonant ? x : Unit.Vowel(written: true))]], LetterNames.TryGetValue(w, out var l) ? l : null));
            }
        }
        AppEntry? hit = null;
        foreach (var app in catalog.Snapshot())
        {
            if (AppLaunchPolicy.IsDenied(app, out _)) continue;
            if (!app.Aliases.Append(app.DisplayName).Any(a => Matches(spoken, a))) continue;
            if (hit is not null && hit.Id != app.Id) return null;      // two apps sound alike: defer
            hit = app;
        }
        return hit;
    }

    private sealed record Spoken(List<List<Unit>> Options, char? Letter);

    /// <summary>A consonant class, or a vowel gap marker (Latin: 1 short, 2 long; Urdu: 1 written).</summary>
    internal readonly record struct Unit(bool IsConsonant, char C, int VowelKind)
    {
        public static Unit Cons(char c) => new(true, c, 0);
        public static Unit Vowel(bool written = false, bool longV = false) => new(false, '\0', longV ? 2 : 1);
    }

    private static bool Matches(List<Spoken> spoken, string alias)
    {
        var words = alias.ToLowerInvariant().Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch)).ToArray())).Where(w => w.Length > 0).ToList();
        return words.Count > 0 && Align(spoken, 0, words, 0);
    }

    /// <summary>Spoken tokens i.. against alias words j..: acronym words by letter names, other words by joined sound.</summary>
    private static bool Align(List<Spoken> s, int i, List<string> w, int j)
    {
        if (i == s.Count && j == w.Count) return true;
        if (i == s.Count || j == w.Count) return false;
        if (IsAcronym(w[j]))
        {
            var a = w[j];
            if (i + a.Length > s.Count) return false;
            for (var k = 0; k < a.Length; k++) if (s[i + k].Letter != a[k]) return false;
            return Align(s, i + a.Length, w, j + 1);
        }
        for (var l = j + 1; l <= w.Count; l++)
        {
            if (IsAcronym(w[l - 1])) break;
            var latinJoined = string.Concat(w.Skip(j).Take(l - j));
            var latin = Gaps(LatinUnits(latinJoined));
            for (var k = i + 1; k <= s.Count; k++)
                if (SpokenMatches(s.Skip(i).Take(k - i).ToList(), latin, latinJoined.Length) && Align(s, k, w, l)) return true;
        }
        return false;
    }

    private static bool IsAcronym(string w) => w.Length is >= 2 and <= 5 && w.All(char.IsAsciiLetterLower) && !w.Any(c => c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y');

    private static bool SpokenMatches(List<Spoken> tokens, (string Cons, int[] Gap) latin, int latinLength)
    {
        IEnumerable<List<Unit>> combos = [[]];
        foreach (var t in tokens) combos = combos.SelectMany(c => t.Options.Select(o => c.Concat(o).ToList())).Take(256);
        return combos.Any(u => Compatible(Gaps(u), latin, latinLength));
    }

    /// <summary>Consonant string plus the vowel kind in each gap (before the first, between, after the last consonant).</summary>
    private static (string Cons, int[] Gap) Gaps(List<Unit> units)
    {
        var cons = new System.Text.StringBuilder();
        var gaps = new List<int> { 0 };
        foreach (var u in units)
        {
            if (u.IsConsonant)
            {
                if (cons.Length > 0 && cons[^1] == u.C && gaps[^1] == 0) continue;   // a doubled consonant is one sound
                cons.Append(u.C); gaps.Add(0);
            }
            else gaps[^1] = Math.Max(gaps[^1], u.VowelKind);
        }
        return (cons.ToString(), gaps.ToArray());
    }

    private static bool Compatible((string Cons, int[] Gap) urdu, (string Cons, int[] Gap) latin, int latinLength)
    {
        if (urdu.Cons.Length < 2 || urdu.Cons != latin.Cons) return false;
        var last = latin.Gap.Length - 1;
        for (var g = 0; g <= last; g++)
        {
            var written = urdu.Gap[g] > 0;
            var l = latin.Gap[g];         // 0 none, 1 short, 2 long
            if (written && l == 0)
            {
                // a prosthetic alef before an s-cluster ("اسٹیم" steam, "اسنیپنگ" snipping) is the only written extra vowel
                if (g == 0 && latin.Cons.Length > 1 && latin.Cons[0] == 's') continue;
                return false;
            }
            if (!written && l == 2) return false;                                   // long vowels are written in Urdu
            if (!written && l == 1 && g == 0) return false;                         // so are word-initial vowels
            if (!written && l == 1 && g != last && latinLength < 6) return false;   // short names: every vowel written
        }
        return true;
    }

    /// <summary>English spelling → consonant classes and vowel groups (short/long).</summary>
    internal static List<Unit> LatinUnits(string word)
    {
        var w = new string(word.ToLowerInvariant().Where(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch)).ToArray());
        var units = new List<Unit>();
        var i = 0;
        while (i < w.Length)
        {
            var c = w[i];
            var n = i + 1 < w.Length ? w[i + 1] : '\0';
            if (IsVowelLetter(c) || c is 'w' or 'y' && i > 0 && !IsVowelLetter(n))
            {
                var start = i;
                while (i < w.Length && (IsVowelLetter(w[i]) || w[i] is 'w' or 'y' && i > start)) i++;
                if (i == start) i++;                                                  // a lone semivowel
                var group = w[start..i];
                if (group == "e" && i == w.Length && units.Any(u => u.IsConsonant)) continue;   // silent final e
                var longV = group.Length >= 2 && !(group == "oo" && i < w.Length && w[i] == 'k')            // look, book: short
                            || group.Length == 1 && i + 2 == w.Length && !IsVowelLetter(w[i]) && w[i + 1] == 'e'   // VCe: code, chrome
                            || group.Length == 1 && i == w.Length && group is not "e" && start > 0;                // final vowel
                units.Add(Unit.Vowel(longV: longV));
                continue;
            }
            switch (c)
            {
                case 'w' or 'y': units.Add(Unit.Vowel()); i++; break;     // word-initial semivowel: Urdu writes و / ی
                case 'h': i++; break;
                case 'p' when n == 'h': units.Add(Unit.Cons('f')); i += 2; break;
                case 's' when n == 'h': units.Add(Unit.Cons('S')); i += 2; break;
                case 'c' when n == 'h' && i + 2 < w.Length && w[i + 2] == 'r': units.Add(Unit.Cons('k')); i += 2; break;
                case 'c' when n == 'h': units.Add(Unit.Cons('C')); i += 2; break;
                case 'c' when n == 'k': units.Add(Unit.Cons('k')); i += 2; break;
                case 'c' when n is 'e' or 'i' or 'y': units.Add(Unit.Cons('s')); i++; break;
                case 'c': units.Add(Unit.Cons('k')); i++; break;
                case 't' when n == 'h': units.Add(Unit.Cons('t')); i += 2; break;
                case 'k' when n == 'h': units.Add(Unit.Cons('k')); i += 2; break;
                case 'g' when n == 'h': units.Add(Unit.Cons('g')); i += 2; break;
                case 'q': units.Add(Unit.Cons('k')); i += n == 'u' ? 2 : 1; break;
                case 'x': units.Add(Unit.Cons('k')); units.Add(Unit.Cons('s')); i++; break;
                case 's' when i == w.Length - 1 && i > 0 && (IsVowelLetter(w[i - 1]) || w[i - 1] is 'm' or 'n' or 'l' or 'r' or 'd' or 'g' or 'b' or 'v'):
                    units.Add(Unit.Cons('z')); i++; break;                              // plural s after a voiced sound: "teams" = teemz
                default:
                    if (i > 0 && w[i - 1] == c) { i++; break; }                           // doubled letters: "snipping"
                    units.Add(Unit.Cons(c)); i++; break;
            }
        }
        return units;

        static bool IsVowelLetter(char ch) => ch is 'a' or 'e' or 'i' or 'o' or 'u';
    }

    /// <summary>Urdu letters → readings (و is v or a vowel; ی/ے/ا are written vowels). Empty if a letter is unknown.</summary>
    internal static List<List<Unit>> UrduUnits(string word)
    {
        var acc = new List<List<Unit>> { new() };
        for (var i = 0; i < word.Length; i++)
        {
            var ch = word[i];
            if (i > 0 && word[i - 1] == ch) continue;      // the same letter written twice is one sound
            Unit[][] opts = ch switch
            {
                'ب' => [[Unit.Cons('b')]], 'پ' => [[Unit.Cons('p')]], 'ت' or 'ٹ' or 'ط' or 'ة' => [[Unit.Cons('t')]],
                'ث' or 'س' or 'ص' => [[Unit.Cons('s')]], 'ج' => [[Unit.Cons('j')]], 'چ' => [[Unit.Cons('C')]],
                'خ' or 'ق' or 'ک' or 'ك' => [[Unit.Cons('k')]], 'د' or 'ڈ' => [[Unit.Cons('d')]],
                'ذ' or 'ز' or 'ض' or 'ظ' or 'ژ' => [[Unit.Cons('z')]], 'ر' or 'ڑ' => [[Unit.Cons('r')]], 'ش' => [[Unit.Cons('S')]],
                'غ' or 'گ' => [[Unit.Cons('g')]], 'ف' => [[Unit.Cons('f')]], 'ل' => [[Unit.Cons('l')]], 'م' => [[Unit.Cons('m')]],
                'ن' or 'ں' => [[Unit.Cons('n')]],
                'و' => [[Unit.Cons('v')], [Unit.Vowel(written: true)]],
                'ا' or 'آ' or 'أ' or 'ی' or 'ي' or 'ى' or 'ے' or 'ۓ' or 'ؤ' or 'ئ' or 'ع' => [[Unit.Vowel(written: true)]],
                'ء' or 'ح' or 'ہ' or 'ھ' or 'ۃ' or 'ه' => [[]],
                _ when ch is >= 'ً' and <= 'ٟ' or 'ٰ' => [[]],      // diacritics
                _ => [],
            };
            if (opts.Length == 0) return [];
            acc = acc.SelectMany(a => opts.Select(o => a.Concat(o).ToList())).ToList();
            if (acc.Count > 64) return [];
        }
        return acc;
    }
}
