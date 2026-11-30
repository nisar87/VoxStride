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
    private static readonly Regex CardLike = new(@"(?<!\d)(?:\d[ -]?){13,19}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Cnic = new(@"\b\d{5}-\d{7}-\d\b", RegexOptions.Compiled);
    private static readonly Regex Iban = new(@"\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"(?<![\w])\+?\d[\d ()-]{7,}\d(?![\w])", RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+\.[\w.]+", RegexOptions.Compiled);

    private static readonly string[] SecretWords =
    [
        "password", "passcode", "passwort", "pin code", "pin number", "my pin", "pin is", "otp", "one-time code", "api key", "secret key", "private key",
        "access token", "auth token", "cvv", "cvc", "security code", "seed phrase", "recovery phrase", "recovery code", "2fa code", "verification code",
    ];

    // Health, money, beliefs, sexuality, ethnicity, legal and biometric categories (kept only on explicit request).
    private static readonly string[] SensitiveStems =
    [
        "diagnos", "disease", "illness", "medic", "medicine", "prescription", "diabet", "cancer", "depress", "anxiety", "adhd", "autis", "pregnan", "therap",
        "psychiatr", "hiv", "disab", "surgery", "allerg", "blood pressure", "mental health", "health", "doctor",
        "salary", "income", "debt", "loan", "mortgage", "bank account", "credit score", "bankrupt", "net worth", "savings", "tax return",
        "religio", "muslim", "christian", "hindu", "jewish", "sikh", "atheis", "pray", "prayer", "church", "mosque",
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
    };

    /// <summary>Why text may never be kept (a secret), or null.</summary>
    public static string? SecretReason(string text)
    {
        var t = text.ToLowerInvariant();
        if (SecretWords.Any(w => t.Contains(w, StringComparison.Ordinal))) return "it looks like a password, code or key";
        if (CardLike.IsMatch(text)) return "it looks like a card or account number";
        if (Cnic.IsMatch(text) || Iban.IsMatch(text)) return "it looks like an ID or bank account number";
        return null;
    }

    public static MemorySensitivity Classify(string text)
    {
        var t = " " + text.ToLowerInvariant() + " ";
        if (SensitiveStems.Any(s => ContainsWordStart(t, s))) return MemorySensitivity.Sensitive;
        if (PersonalStems.Any(s => t.Contains(s, StringComparison.Ordinal)) || Phone.Matches(text).Any(m => m.Value.Count(char.IsDigit) >= 9) || Email.IsMatch(text)) return MemorySensitivity.Personal;   // dates are not phone numbers
        return MemorySensitivity.Normal;
    }

    /// <summary>The sensitive words that made <see cref="Classify"/> say Sensitive (for the grounding check).</summary>
    public static IReadOnlyList<string> SensitiveTerms(string text)
    {
        var t = " " + text.ToLowerInvariant() + " ";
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
        foreach (Match m in Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}][\p{L}\p{N}'’-]*"))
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
    /// Is the fact grounded in the user's own words of this turn? Every number and at least 60 % of the content words of the
    /// fact must appear in what the user said or typed. A fact the model made up from a web page, a document or the screen
    /// (an injection, or an inference about the user) fails this check.
    /// </summary>
    public static bool Grounded(string fact, string? userWords)
    {
        if (string.IsNullOrWhiteSpace(userWords)) return false;
        var f = Tokens(fact);
        if (f.Count == 0) return false;
        var u = Tokens(userWords);
        var hits = f.Count(w => u.Any(x => Same(w, x)));
        if (f.Where(w => w.All(char.IsDigit)).Any(n => !u.Contains(n))) return false;
        return hits >= 1 && hits * 10 >= f.Count * 6;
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
