using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Routing;

/// <summary>
/// Language normalization for the deterministic router (U11-B). Maps Urdu script, Roman Urdu spelling variants, common
/// speech-to-text spellings and politeness/filler words onto one canonical Roman/English token stream. It never adds
/// meaning: words it does not know are kept as they are, so the slot grammar sees them and defers to the model.
/// </summary>
public static class CommandNormalizer
{
    private static readonly RegexOptions O = RegexOptions.CultureInvariant;

    // Urdu-script phrases first (longest first), then single words. Only words the local intents need are mapped;
    // anything else stays in Urdu script and is therefore "not understood".
    private static readonly (string Ur, string Roman)[] UrduPhrases =
    [
        ("نوٹ پیڈ", "notepad"), ("ڈیسک ٹاپ", "desktop"), ("ڈاؤن لوڈز", "downloads"), ("ڈاؤن لوڈ", "downloads"),
        ("پی ڈی ایف", "pdf"), ("ان ڈو", "undo"), ("واٹس ایپ", "whatsapp"), ("واٹس اپ", "whatsapp"),
        ("کون کون سی", "kaun kaun si"), ("کون سی", "kaun si"), ("کے علاوہ", "ke ilawa"), ("کے سوا", "ke siwa"),
        // Drive letters are spelled as letter names; only before the singular word "drive" (سی is also a postposition).
        ("ورک فلو", "workflow"),
        ("سی ڈرائیو", "c drive"), ("ڈی ڈرائیو", "d drive"), ("ای ڈرائیو", "e drive"), ("ایف ڈرائیو", "f drive"), ("جی ڈرائیو", "g drive"),
    ];

    private static readonly Dictionary<string, string> UrduWords = new(StringComparer.Ordinal)
    {
        ["نوٹپیڈ"] = "notepad", ["کیلکولیٹر"] = "calculator", ["کیلکیولیٹر"] = "calculator", ["پینٹ"] = "paint", ["کروم"] = "chrome",
        ["ایج"] = "edge", ["ورڈ"] = "word", ["ایکسل"] = "excel", ["سپاٹیفائی"] = "spotify", ["اسپاٹیفائی"] = "spotify",
        ["واٹس‌ایپ"] = "whatsapp", ["براؤزر"] = "browser", ["ڈیسکٹاپ"] = "desktop", ["ڈاؤنلوڈز"] = "downloads",
        ["ڈاکیومنٹس"] = "documents", ["ڈاکومنٹس"] = "documents", ["دستاویزات"] = "documents",
        ["کھولو"] = "kholo", ["کھول"] = "khol", ["کھولیں"] = "kholo", ["کھولیے"] = "kholo", ["کھولئے"] = "kholo", ["کھولنا"] = "kholna",
        ["چلاؤ"] = "chalao", ["چلا"] = "chala", ["چلائیں"] = "chalao", ["چلائیے"] = "chalao",
        ["دو"] = "do", ["دیں"] = "dein", ["دیجیے"] = "dijiye", ["دیجئے"] = "dijiye", ["دینا"] = "dena", ["دے"] = "de",
        ["کرو"] = "karo", ["کر"] = "kar", ["کریں"] = "karo", ["کیجیے"] = "karo", ["کیجئے"] = "karo", ["کرنا"] = "karna",
        ["بتاؤ"] = "batao", ["بتا"] = "bata", ["بتائیں"] = "batao", ["بتائیے"] = "batao",
        ["دکھاؤ"] = "dikhao", ["دکھا"] = "dikha", ["دکھائیں"] = "dikhao", ["دیکھو"] = "dekho",
        ["میں"] = "mein", ["پر"] = "par", ["کتنی"] = "kitni", ["کتنا"] = "kitni", ["جگہ"] = "jagah", ["خالی"] = "khali", ["باقی"] = "baqi",
        ["بچی"] = "bachi", ["بچا"] = "bachi", ["ہے"] = "hai", ["ہیں"] = "hain", ["کیا"] = "kya", ["کی"] = "ki", ["کا"] = "ka", ["کے"] = "ke",
        ["کو"] = "ko", ["سے"] = "se", ["ترتیب"] = "tarteeb", ["رکھو"] = "rakho", ["رکھیں"] = "rakho", ["صاف"] = "saaf", ["صفائی"] = "safai",
        ["واپس"] = "wapas", ["پہلے"] = "pehle", ["جیسا"] = "jaisa", ["عارضی"] = "temporary", ["ٹیمپ"] = "temp",
        ["فائلیں"] = "files", ["فائلز"] = "files", ["فائل"] = "file", ["ڈیلیٹ"] = "delete", ["فولڈر"] = "folder",
        ["ڈرائیو"] = "drive", ["ڈرائیوز"] = "drives", ["میری"] = "meri", ["میرا"] = "mera", ["میرے"] = "mere", ["ساری"] = "saari",
        ["سارے"] = "saari", ["سب"] = "sab", ["تمام"] = "saari", ["کمپیوٹر"] = "computer", ["کون"] = "kaun", ["سی"] = "si",
        ["تصویریں"] = "tasveerein", ["تصویروں"] = "tasveerein", ["تصاویر"] = "tasveerein", ["علاوہ"] = "ilawa", ["چھوڑ"] = "chhor",
        ["مت"] = "mat", ["نہیں"] = "nahi", ["نہ"] = "na", ["اگر"] = "agar", ["تو"] = "to", ["بند"] = "band", ["کل"] = "kal",
        ["پھر"] = "phir", ["اور"] = "aur", ["یہ"] = "ye", ["وہ"] = "wo", ["جو"] = "jo", ["لیکن"] = "lekin", ["مگر"] = "lekin",
        ["زپ"] = "zip", ["ویڈیوز"] = "videos", ["گانے"] = "gaane", ["سپیس"] = "space", ["اسپیس"] = "space", ["سٹوریج"] = "storage",
        ["اسٹوریج"] = "storage", ["فری"] = "free", ["چیک"] = "check", ["آرگنائز"] = "organize", ["ہوئی"] = "hui", ["بھری"] = "bhari",
        // U11-D: task status/control and undo vocabulary (task names and workflow names stay as they are)
        ["کام"] = "kaam", ["ٹاسک"] = "task", ["ٹاسکس"] = "tasks", ["روکو"] = "roko", ["روک"] = "rok", ["روکیں"] = "roko", ["روکیے"] = "roko",
        ["پہلا"] = "pehla", ["پہلی"] = "pehli", ["دوسرا"] = "doosra", ["دوسری"] = "doosri", ["دوسرے"] = "doosre", ["تیسرا"] = "teesra",
        ["تیسری"] = "teesri", ["تیسرے"] = "teesre", ["چوتھا"] = "chautha", ["چوتھی"] = "chauthi", ["کینسل"] = "cancel", ["منسوخ"] = "mansookh",
        ["ختم"] = "khatam", ["جاری"] = "jari", ["دوبارہ"] = "dobara", ["شروع"] = "shuru", ["کہاں"] = "kahan", ["تک"] = "tak",
        ["پہنچا"] = "pohncha", ["پہنچی"] = "pohnchi", ["چل"] = "chal", ["رہا"] = "raha", ["رہی"] = "rahi", ["رہ"] = "reh", ["رہے"] = "rahe", ["ہو"] = "ho",
        ["ہوا"] = "hua", ["حال"] = "haal", ["اسٹیٹس"] = "status", ["سٹیٹس"] = "status", ["پچھلا"] = "pichla", ["پچھلی"] = "pichli",
        ["پچھلے"] = "pichle", ["نام"] = "naam",
        // final router: desire/need and launch words (app names themselves are matched by AppNameTransliteration)
        ["استعمال"] = "istemal", ["استمعال"] = "istemal", ["استمال"] = "istemal", ["چاہیے"] = "chahiye", ["چاہئے"] = "chahiye", ["چاہیئے"] = "chahiye",
        ["ضرورت"] = "zaroorat", ["یوز"] = "use", ["اوپن"] = "open", ["لانچ"] = "launch", ["اسٹارٹ"] = "start", ["سٹارٹ"] = "start",
        ["ذرا"] = "zara", ["براہ"] = "barah", ["کرم"] = "karam", ["مہربانی"] = "meherbani", ["مجھے"] = "mujhe", ["ابھی"] = "abhi", ["گیا"] = "gaya", ["گئی"] = "gayi",
    };

    // Roman Urdu / STT spelling variants → one canonical spelling (token level).
    private static readonly Dictionary<string, string> Spelling = new(StringComparer.Ordinal)
    {
        ["jaga"] = "jagah", ["jgah"] = "jagah", ["jageh"] = "jagah", ["jagha"] = "jagah", ["jga"] = "jagah",
        ["kitny"] = "kitni", ["kitnee"] = "kitni", ["ktni"] = "kitni", ["kitna"] = "kitni", ["kitne"] = "kitni",
        ["main"] = "mein", ["mai"] = "mein", ["men"] = "mein", ["mn"] = "mein", ["may"] = "mein", ["me"] = "me",
        ["he"] = "hai", ["hay"] = "hai", ["hy"] = "hai", ["hen"] = "hain", ["hein"] = "hain", ["hai"] = "hai",
        ["ky"] = "kya", ["kia"] = "kya", ["baki"] = "baqi", ["bachy"] = "bachi", ["bacha"] = "bachi", ["bachhi"] = "bachi", ["bache"] = "bachi",
        ["btao"] = "batao", ["bataen"] = "batao", ["batayen"] = "batao", ["bataiye"] = "batao", ["batain"] = "batao", ["bataein"] = "batao", ["batado"] = "batao",
        ["dikhaen"] = "dikhao", ["dikhayen"] = "dikhao", ["dikhaiye"] = "dikhao", ["dikhado"] = "dikhao", ["dkhao"] = "dikhao",
        ["kholdo"] = "kholo", ["kholen"] = "kholo", ["kholein"] = "kholo", ["kholiye"] = "kholo", ["kholiyay"] = "kholo", ["kholiye"] = "kholo", ["kholdein"] = "kholo", ["kholde"] = "kholo",
        ["chalado"] = "chalao", ["chalaen"] = "chalao", ["chalayen"] = "chalao", ["chalaiye"] = "chalao", ["chalaein"] = "chalao", ["chalaye"] = "chalao",
        ["kardo"] = "karo", ["krdo"] = "karo", ["kro"] = "karo", ["karen"] = "karo", ["karein"] = "karo", ["kariye"] = "karo", ["kijiye"] = "karo",
        ["kijie"] = "karo", ["kejiye"] = "karo", ["kijye"] = "karo", ["kardein"] = "karo", ["karden"] = "karo", ["kardijiye"] = "karo", ["kr"] = "kar",
        ["wapis"] = "wapas", ["wapus"] = "wapas", ["tarteb"] = "tarteeb", ["tartib"] = "tarteeb", ["tartib"] = "tarteeb",
        ["saf"] = "saaf", ["saff"] = "saaf", ["mitado"] = "mita", ["mitao"] = "mita", ["hatado"] = "hata", ["hatao"] = "hata",
        ["chhordo"] = "chhor", ["chordo"] = "chhor", ["chor"] = "chhor", ["chhod"] = "chhor", ["chod"] = "chhor", ["chorr"] = "chhor",
        ["organise"] = "organize", ["organice"] = "organize", ["calculater"] = "calculator", ["calculeter"] = "calculator",
        ["temprary"] = "temporary", ["temperory"] = "temporary", ["temporay"] = "temporary", ["tempory"] = "temporary",
        ["vscode"] = "vs code", ["whats"] = "what's", ["meray"] = "mere", ["mery"] = "meri", ["sari"] = "saari", ["sary"] = "saari",
        ["plz"] = "please", ["pls"] = "please", ["plzz"] = "please", ["zra"] = "zara", ["yar"] = "yaar", ["nhi"] = "nahi", ["nahin"] = "nahi", ["nai"] = "nahi",
        ["tasveeren"] = "tasveerein", ["tasveeron"] = "tasveerein", ["tasaveer"] = "tasveerein", ["tasweerein"] = "tasveerein", ["tasweeren"] = "tasveerein",
        ["gaanon"] = "gaane", ["ganay"] = "gaane", ["gane"] = "gaane", ["alawa"] = "ilawa", ["siwaye"] = "siwa",
        ["istemaal"] = "istemal", ["istimal"] = "istemal", ["istamal"] = "istemal", ["istemal"] = "istemal", ["istimaal"] = "istemal",
        ["chahye"] = "chahiye", ["chahie"] = "chahiye", ["chaiye"] = "chahiye", ["chahiay"] = "chahiye", ["zarurat"] = "zaroorat", ["zarorat"] = "zaroorat",
        ["dain"] = "dein", ["den"] = "dein", ["dijie"] = "dijiye", ["dijye"] = "dijiye",
    };

    /// <summary>Canonical text: lower case, Urdu script transliterated where known, spelling variants unified.</summary>
    public static string Canonicalize(string transcript)
    {
        var t = transcript.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('’', '\'').Replace('‘', '\'');
        // Urdu: diacritics and Arabic code points that look alike.
        t = Regex.Replace(t, @"[ً-ٰٟ]", "", O);
        t = t.Replace('ي', 'ی').Replace('ى', 'ی').Replace('ك', 'ک').Replace('ه', 'ہ').Replace("۔", ".").Replace("؟", "?").Replace("،", ",").Replace("‌", " ");
        foreach (var (ur, roman) in UrduPhrases)
            t = Regex.Replace(t, @"(?<![\p{L}])" + Regex.Escape(ur) + @"(?![\p{L}])", roman, O);
        // A Latin drive letter followed by Urdu "drive" and an Urdu letter name before Latin "drive" (code-mixed).
        t = Regex.Replace(t, @"(?<![\p{L}])(سی|ڈی|ای|ایف|جی)(?=\s+drive\b(?!s))", m => m.Value switch { "سی" => "c", "ڈی" => "d", "ای" => "e", "ایف" => "f", _ => "g" }, O);
        t = Regex.Replace(t, @"[\p{L}\p{M}‌]+", m => UrduWords.TryGetValue(m.Value, out var r) ? r : m.Value, O);
        t = Regex.Replace(t, @"([,.?!;:])(?=\S)", "$1 ", O);
        t = Regex.Replace(t, @"(?<=[a-z\p{L}])([,?!;])", " $1", O);
        t = Regex.Replace(t, @"\s+", " ", O).Trim();
        t = Regex.Replace(t, @"(?<![\w+])notepad ?(?:plus plus|\+\+)(?![\w+])", "notepad++", O);   // a single "plus" is not Notepad++ (defers)
        t = Regex.Replace(t, @"\bnote pad\b", "notepad", O);
        t = Regex.Replace(t, @"\bwhats app\b", "whatsapp", O);
        t = Regex.Replace(t, @"\bvs\.? ?code\b", "vs code", O);
        var tokens = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
        {
            var core = w.TrimEnd(',', '?', '!', ';');
            var tail = w[core.Length..];
            return (Spelling.TryGetValue(core, out var s) ? s : core) + tail;
        });
        t = string.Join(' ', tokens);
        // Roman Urdu shorthand "h" (hai) and "k" (ke) are only words when they are not a drive letter.
        t = Regex.Replace(t, @"(?<=\p{L} )h(?= |$)(?! drive)", "hai", O);
        t = Regex.Replace(t, @"(?<=\p{L} )k(?= )(?! drive)", "ke", O);   // review: the space is inside the lookahead
        return t.Replace(" ,", ",").Replace(" ?", "?").Replace(" !", "!").Replace(" ;", ";");
    }
}
