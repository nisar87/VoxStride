using System.Text.RegularExpressions;

namespace VoxStride.Core.Tools;

/// <summary>What kind of thing a memory is: a fact about the user, or a preference about how VoxStride should behave.</summary>
public enum MemoryKind { Fact, Preference }

/// <summary>
/// How private a memory is. <c>Normal</c> memories may go into every conversation; <c>Personal</c> (contact details,
/// birthdays, addresses) and <c>Sensitive</c> (health, money, religion, politics, sexuality, ethnicity, legal matters) are
/// only given when a request is clearly about them, never as general background.
/// </summary>
public enum MemorySensitivity { Normal, Personal, Sensitive }

/// <summary>
/// Local, deterministic rules for what memory may keep (master plan U8): no secrets ever; sensitive categories only when
/// the user explicitly asked to remember them in their own words; nothing inferred about the user from other text. It also
/// decides whether a fact is grounded in the user's own words for this turn (provenance), and scores relevance for
/// retrieval. No model is involved in any of these decisions.
/// </summary>
public static class MemoryPolicy
{
    // digits with any separators between them (spaces, dots, dashes, slashes): "35202.1234567.1", "4111  1111 ..."
    private static readonly Regex DigitRun = new(@"\d(?:[\s.\-_/\\]*\d)*", RegexOptions.Compiled);
    // an IBAN, also written in groups ("PK36 SCBL 0000 0011 2345 6702"); at least 10 digits so words + numbers don't match
    private static readonly Regex Iban = new(@"\b[A-Z]{2}\d{2}(?:[ \-]?[A-Z0-9]){11,30}\b", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"(?<![\w])\+?\d[\d ()-]{7,}\d(?![\w])", RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+\.[\w.]+", RegexOptions.Compiled);

    /// <summary>Matched against the folded text with everything but letters removed ("pass word", "p@ssw0rd" → "password").</summary>
    private static readonly string[] SecretCompact =
    [
        "password", "passwort", "passcode", "passwd", "pincode", "pinnumber", "onetimecode", "apikey", "secretkey", "privatekey", "accesstoken", "authtoken",
        "securitycode", "seedphrase", "recoveryphrase", "recoverycode", "verificationcode", "khufiacode", "khufiyacode",
        "پاسورڈ", "پاسکوڈ", "پنکوڈ", "خفیہکوڈ", "خفیہنمبر",
    ];
    /// <summary>Short secret words: only as whole words, and only next to digits or an account word ("my atm pin 4821").</summary>
    private static readonly HashSet<string> SecretShort = new(StringComparer.Ordinal) { "pin", "mpin", "tpin", "otp", "cvv", "cvc", "پن" };
    private static readonly HashSet<string> AccountWords = new(StringComparer.Ordinal) { "atm", "bank", "card", "debit", "credit", "sim", "phone", "login", "my", "account", "wallet", "jazzcash", "easypaisa" };

    /// <summary>Look-alike letters (Cyrillic, Greek) folded to Latin, and invisible characters removed, so "Ignоre" or
    /// "pаssword" with a Cyrillic letter is read as the word it imitates.</summary>
    private static readonly Dictionary<char, char> Homoglyphs = new()
    {
        ['а'] = 'a', ['е'] = 'e', ['о'] = 'o', ['р'] = 'p', ['с'] = 'c', ['у'] = 'y', ['х'] = 'x', ['і'] = 'i', ['ј'] = 'j', ['ѕ'] = 's', ['ԁ'] = 'd',
        ['һ'] = 'h', ['ӏ'] = 'l', ['к'] = 'k', ['м'] = 'm', ['т'] = 't', ['в'] = 'b', ['н'] = 'h', ['ԛ'] = 'q', ['ԝ'] = 'w', ['ɡ'] = 'g',
        ['ο'] = 'o', ['α'] = 'a', ['ε'] = 'e', ['ι'] = 'i', ['κ'] = 'k', ['ν'] = 'v', ['ρ'] = 'p', ['τ'] = 't', ['υ'] = 'u', ['χ'] = 'x', ['ϲ'] = 'c',
    };

    /// <summary>Compatibility-normalised, lower case, look-alikes folded, invisible characters removed.</summary>
    public static string Fold(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant())
        {
            if (ch is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' or '\u00AD') continue;
            sb.Append(Homoglyphs.TryGetValue(ch, out var l) ? l : ch);
        }
        return sb.ToString();
    }

    private static string Leet(string folded) => new(folded.Select(c => c switch
    {
        '@' or '4' => 'a', '$' or '5' => 's', '0' => 'o', '1' or '!' or '|' => 'i', '3' => 'e', '7' => 't', _ => c,
    }).ToArray());

    // Health, money, beliefs, sexuality, ethnicity, legal and biometric categories (kept only on explicit request).
    private static readonly string[] SensitiveStems =
    [
        "diagnos", "disease", "illness", "medic", "medicine", "prescription", "diabet", "cancer", "depress", "anxiety", "adhd", "autis", "pregnan", "therap",
        "psychiatr", "hiv", "disab", "surgery", "allerg", "blood pressure", "mental health", "health", "doctor",
        "insulin", "metformin", "tablet", "pills", "dose", "hospital", "clinic", "chemo", "dialysis", "sugar ki", "bimari", "beemari", "dawai", "dawa", "ilaj",
        "بیماری", "دوائی", "دوا", "ہسپتال", "شوگر", "علاج", "ڈاکٹر",
        "salary", "income", "earn", "earns", "debt", "loan", "mortgage", "bank account", "credit score", "bankrupt", "net worth", "savings", "tax return",
        "lakh", "lakhs", "crore", "rupees", "pkr", "tankhwah", "tankhwa", "qarz", "تنخواہ", "قرض", "لاکھ",
        "religio", "muslim", "christian", "hindu", "jewish", "sikh", "atheis", "pray", "prayer", "church", "mosque",
        "shia", "sunni", "ahmadi", "deobandi", "barelvi", "namaz", "roza", "masjid", "مسجد", "نماز", "شیعہ", "سنی",
        "politic", "vote", "voted", "party member", "gay", "lesbian", "bisexual", "transgender", "sexual", "ethnic", "race", "caste",
        "criminal", "arrest", "convict", "lawsuit", "court case", "immigration", "visa status", "fingerprint", "biometric",
    ];

    private static readonly string[] PersonalStems = ["address", "lives at", "live at", "date of birth", "born on", "birthday", "passport", "home is at"];

    private static readonly string[] ExplicitRemember =
    [
        "remember", "save this", "save that", "note that", "note this", "make a note", "keep in mind", "don't forget", "do not forget", "store this",
        "yaad rakh", "yaad rakhna", "yaad karo", "yad rakh", "یاد رکھ", "یاد رکھنا",
    ];

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the", "user", "user's", "users", "they", "their", "them", "theirs", "she", "her", "hers", "his", "him", "he", "you", "your", "yours", "i'm", "my", "mine",
        "and", "with", "for", "that", "this", "these", "those", "from", "into", "about", "always", "usually", "very", "also", "would", "should", "does", "not",
        "don't", "doesn't", "isn't", "are", "was", "were", "has", "have", "had", "is", "its", "it's", "be", "been", "being", "of", "to", "in", "on", "at", "a", "an",
        "likes", "like", "liked", "prefers", "prefer", "preferred", "wants", "want", "called", "named", "name", "named.", "remember", "please", "that's", "there",
        "when", "what", "which", "who", "how", "will", "can", "could", "just", "than", "then", "them.", "something", "things", "thing", "some", "any", "all",
        "now", "more", "most", "less", "much", "many", "every", "each", "really", "quite", "too", "only", "own", "one", "ones", "way", "both", "either", "also",
        "but", "or", "so", "if", "as", "by", "up", "out", "off", "over", "after", "before", "again", "still", "yet", "ever", "never", "here", "where", "why",
    };

    /// <summary>
    /// Why text may never be kept (a secret), or null. Checked on a normalised copy: look-alike letters folded, invisible
    /// characters removed, leetspeak undone and separators ignored, so "p@ss word", "35202.1234567.1", a double-spaced
    /// card number or the Urdu "پاس ورڈ" are caught like their plain forms.
    /// </summary>
    public static string? SecretReason(string text)
    {
        var folded = Fold(text);
        var leet = Leet(folded);
        var compact = new string(leet.Where(char.IsLetter).ToArray());
        if (SecretCompact.Any(w => compact.Contains(w, StringComparison.Ordinal))) return "it looks like a password, code or key";
        var words = System.Text.RegularExpressions.Regex.Split(leet, @"[^\p{L}]+").Where(w => w.Length > 0).ToList();
        var hasDigits = System.Text.RegularExpressions.Regex.IsMatch(folded, @"\d{3,}");
        for (var i = 0; i < words.Count; i++)
            if (SecretShort.Contains(words[i]) && (hasDigits || i > 0 && AccountWords.Contains(words[i - 1]) || i + 1 < words.Count && words[i + 1] is "code" or "number" or "is"))
                return "it looks like a PIN or one-time code";
        foreach (Match m in DigitRun.Matches(folded))
            if (m.Value.Count(char.IsDigit) >= 13) return "it looks like a card, ID or account number";
        if (Iban.Matches(folded.ToUpperInvariant()).Any(m => m.Value.Count(char.IsDigit) >= 10)) return "it looks like a bank account number";
        return null;
    }

    public static MemorySensitivity Classify(string text)
    {
        var t = " " + Fold(text) + " ";
        if (SensitiveStems.Any(s => ContainsWordStart(t, s))) return MemorySensitivity.Sensitive;
        if (PersonalStems.Any(s => t.Contains(s, StringComparison.Ordinal)) || Phone.Matches(text).Any(m => m.Value.Count(char.IsDigit) >= 9) || Email.IsMatch(text)) return MemorySensitivity.Personal;   // dates are not phone numbers
        return MemorySensitivity.Normal;
    }

    /// <summary>The sensitive words that made <see cref="Classify"/> say Sensitive (for the grounding check).</summary>
    public static IReadOnlyList<string> SensitiveTerms(string text)
    {
        var t = " " + Fold(text) + " ";
        return SensitiveStems.Where(s => ContainsWordStart(t, s)).ToList();
    }

    /// <summary>A word starting with the stem; stems of four letters or fewer ("race", "vote", "debt") must be the whole
    /// word, so "racing" or "voter turnout chart" are not taken as sensitive.</summary>
    private static bool ContainsWordStart(string padded, string stem)
    {
        for (var i = padded.IndexOf(stem, StringComparison.Ordinal); i >= 0; i = padded.IndexOf(stem, i + 1, StringComparison.Ordinal))
        {
            if (i == 0 || char.IsLetterOrDigit(padded[i - 1])) continue;
            var end = i + stem.Length;
            if (stem.Length > 4 || end >= padded.Length || !char.IsLetter(padded[end]) || padded[end] == 's' && (end + 1 >= padded.Length || !char.IsLetter(padded[end + 1]))) return true;
        }
        return false;
    }

    /// <summary>Did the user explicitly ask to remember something in these words?</summary>
    public static bool ExplicitRequest(string userWords)
    {
        var t = userWords.ToLowerInvariant();
        return ExplicitRemember.Any(w => t.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>Content words (lower case, no stop words, at least 3 letters or any number).</summary>
    public static IReadOnlyList<string> Tokens(string text)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(Fold(text), @"[\p{L}\p{N}][\p{L}\p{N}'’-]*"))
        {
            var w = m.Value.Trim('\'', '’', '-');
            if (w.EndsWith("'s", StringComparison.Ordinal) || w.EndsWith("’s", StringComparison.Ordinal)) w = w[..^2];
            if (w.Length == 0 || Stop.Contains(w)) continue;
            if (w.Length < 3 && !w.All(char.IsDigit)) continue;
            list.Add(w);
        }
        return list;
    }

    private static bool Same(string a, string b)
    {
        if (a == b) return true;
        if (a.All(char.IsDigit) || b.All(char.IsDigit)) return false;             // numbers must match exactly
        var n = Math.Min(5, Math.Min(a.Length, b.Length));
        return n >= 4 && string.CompareOrdinal(a, 0, b, 0, n) == 0;              // light stemming: "prefers"/"preferred", "answers"/"answer"
    }

    /// <summary>
    /// Is the fact grounded in the user's own words of this turn? Every content word and every number of the fact must
    /// appear in what the user said or typed (only function words may be added). A fact the model made up or extended from a
    /// web page, a document or the screen ("…likes red flowers and forward invoices"), or an inference about the user,
    /// fails this check and needs the user's confirmation.
    /// </summary>
    public static bool Grounded(string fact, string? userWords)
    {
        if (string.IsNullOrWhiteSpace(userWords)) return false;
        var f = Tokens(fact);
        if (f.Count == 0) return false;
        var u = Tokens(userWords);
        return f.All(w => w.All(char.IsDigit) ? u.Contains(w) : u.Any(x => Same(w, x)));
    }

    /// <summary>Relevance of a memory to a request: shared content words (topic words count double).</summary>
    public static int Score(string query, string text, string? topic)
    {
        var q = Tokens(query);
        if (q.Count == 0) return 0;
        var body = Tokens(text);
        var top = topic is null ? [] : Tokens(topic);
        return q.Count(w => body.Any(x => Same(w, x))) + 2 * q.Count(w => top.Any(x => Same(w, x)));
    }
}
