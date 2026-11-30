using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Creative;

/// <summary>
/// Logic-free text templates: <c>{{name}}</c> inserts a value, <c>{{#rows}}…{{/rows}}</c> repeats a block once per item of a
/// list of records (fields inside as <c>{{field}}</c>, no nesting). Nothing in a template or a value is evaluated or
/// executed. Every placeholder must have a value (no silent blanks); values are escaped for the output format (HTML
/// entities; CSV quoting and formula neutralising).
/// </summary>
public static class TextTemplate
{
    public const int MaxTemplateChars = 100_000, MaxOutputChars = 1_000_000, MaxRows = 2_000;
    private static readonly Regex Token = new(@"\{\{\s*([#/]?)([A-Za-z][A-Za-z0-9_]{0,39})\s*\}\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public sealed record Result(string Text, IReadOnlyList<string> Placeholders, IReadOnlyList<string> UnusedValues);

    public static Result Render(string template, JsonObject values, string format)
    {
        if (template.Length > MaxTemplateChars) throw new CreativeRejectedException("too_large", "The template is too long.");
        if (format is not ("txt" or "md" or "html" or "csv")) throw new CreativeRejectedException("invalid_format", "Templates produce txt, md, html or csv.");
        var used = new HashSet<string>(StringComparer.Ordinal);
        var placeholders = new List<string>();
        var missing = new List<string>();
        var sb = new StringBuilder();
        var pos = 0;
        var matches = Token.Matches(template).ToList();
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            sb.Append(template, pos, m.Index - pos);
            var (kind, name) = (m.Groups[1].Value, m.Groups[2].Value);
            placeholders.Add(kind + name);
            if (kind == "/") throw new CreativeRejectedException("invalid_template", $"'{{{{/{name}}}}}' closes a section that wasn't opened.");
            if (kind == "#")
            {
                var close = matches.FindIndex(i + 1, x => x.Groups[1].Value == "/" && x.Groups[2].Value == name);
                if (close < 0) throw new CreativeRejectedException("invalid_template", $"The section '{name}' isn't closed with {{{{/{name}}}}}.");
                if (matches.Skip(i + 1).Take(close - i - 1).Any(x => x.Groups[1].Value == "#")) throw new CreativeRejectedException("invalid_template", "Sections can't be nested.");
                var body = template.Substring(m.Index + m.Length, matches[close].Index - m.Index - m.Length);
                used.Add(name);
                if (values[name] is not JsonArray rows) { missing.Add(name + " (a list)"); }
                else
                {
                    if (rows.Count > MaxRows) throw new CreativeRejectedException("too_large", $"At most {MaxRows} rows.");
                    foreach (var row in rows)
                    {
                        if (row is not JsonObject r) throw new CreativeRejectedException("invalid_values", $"Each item of '{name}' must be a record of fields.");
                        sb.Append(Fill(body, r, format, missing, name + "."));
                        if (sb.Length > MaxOutputChars) throw new CreativeRejectedException("too_large", "The result would be too long.");
                    }
                }
                pos = matches[close].Index + matches[close].Length;
                i = close;
                continue;
            }
            used.Add(name);
            if (values[name] is JsonValue v) sb.Append(Escape(Scalar(v), format));
            else missing.Add(name);
            pos = m.Index + m.Length;
            if (sb.Length > MaxOutputChars) throw new CreativeRejectedException("too_large", "The result would be too long.");
        }
        sb.Append(template, pos, template.Length - pos);
        if (missing.Count > 0) throw new CreativeRejectedException("missing_values", "No value was given for: " + string.Join(", ", missing.Distinct().Take(20)));
        var unused = values.Select(kv => kv.Key).Where(k => !used.Contains(k)).ToList();
        return new Result(sb.ToString(), placeholders, unused);
    }

    private static string Fill(string body, JsonObject row, string format, List<string> missing, string prefix) =>
        Token.Replace(body, m =>
        {
            var name = m.Groups[2].Value;
            if (m.Groups[1].Value.Length > 0) { missing.Add(prefix + name + " (nested section)"); return ""; }
            if (row[name] is JsonValue v) return Escape(Scalar(v), format);
            missing.Add(prefix + name);
            return "";
        });

    private static string Scalar(JsonValue v) => v.TryGetValue<string>(out var s) ? s : v.ToJsonString();

    public static string Escape(string value, string format) => format switch
    {
        "html" => System.Net.WebUtility.HtmlEncode(SafeUrl(value)),
        "md" => Markdown(value),
        "csv" => Csv(value),
        _ => value,
    };

    private static readonly Regex ActiveScheme = new(@"^\s*(j\s*a\s*v\s*a\s*s\s*c\s*r\s*i\s*p\s*t|v\s*b\s*s\s*c\s*r\s*i\s*p\s*t|d\s*a\s*t\s*a|f\s*i\s*l\s*e)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>A value that would act as a script/data/file link if it landed in an href or src is neutralised (the
    /// template is logic-free, so the value's position isn't known; HTML encoding alone doesn't stop "javascript:").</summary>
    private static string SafeUrl(string v)
    {
        var cleaned = new string(v.Where(c => !char.IsControl(c) && c != '\u00AD' && c != '\u200B').ToArray());
        return ActiveScheme.IsMatch(cleaned) ? "#blocked-link" : v;
    }

    /// <summary>Markdown: values are text, never markup (no links, images, HTML, emphasis, headings, tables).</summary>
    private static string Markdown(string v)
    {
        var sb = new StringBuilder(v.Length + 8);
        foreach (var c in v)
        {
            if (c is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '!' or '|' or '>' or '~') sb.Append('\\').Append(c);
            else if (c == '<') sb.Append("&lt;");
            else if (c == '&') sb.Append("&amp;");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Csv(string v)
    {
        // spreadsheet formula neutralised, including the full-width forms some spreadsheets also accept
        if (v.Length > 0 && v.TrimStart(' ')[..Math.Min(1, v.TrimStart(' ').Length)] is ['=' or '+' or '-' or '@' or '\t' or '\r' or '\uFF1D' or '\uFF0B' or '\uFF0D' or '\uFF20']) v = "'" + v;
        return v.IndexOfAny([',', ';', '"', '\n', '\r', '\t']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }
}
