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
        "html" => System.Net.WebUtility.HtmlEncode(value),
        "csv" => Csv(value),
        _ => value,
    };

    private static string Csv(string v)
    {
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r') v = "'" + v; // spreadsheet formula neutralised
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }
}
