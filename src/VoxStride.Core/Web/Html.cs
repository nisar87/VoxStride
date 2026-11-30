using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Web;

/// <summary>One node of a parsed page: an element (Tag set) or a text run (Text set).</summary>
public sealed class HtmlNode
{
    public string? Tag { get; init; }
    public string? Text { get; set; }
    public Dictionary<string, string> Attrs { get; } = new(StringComparer.Ordinal);
    public List<HtmlNode> Children { get; } = [];
    public HtmlNode? Parent { get; set; }

    public string? Attr(string name) => Attrs.TryGetValue(name, out var v) ? v : null;
    public bool IsElement => Tag is not null;
}

/// <summary>
/// A small, tolerant HTML parser with hard resource limits. It builds a simplified tree that is good enough for
/// reading pages (text, headings, tables, lists, links, metadata); it never runs scripts and drops script, style,
/// template, frame and other non-text content entirely. Everything it returns is untrusted page content.
/// </summary>
public static class HtmlParser
{
    public const int MaxInputChars = 3_000_000;
    public const int MaxNodes = 80_000;
    public const int MaxDepth = 200;

    private static readonly HashSet<string> Void = new(StringComparer.Ordinal)
    { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr", "param", "keygen" };

    /// <summary>Elements whose content is never page text for a reader (dropped with everything inside).</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
    { "script", "style", "noscript", "template", "iframe", "frame", "object", "svg", "math", "canvas", "select", "textarea", "audio", "video" };

    private static readonly HashSet<string> ClosesParagraph = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "blockquote", "div", "dl", "fieldset", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
        "header", "hr", "main", "nav", "ol", "p", "pre", "section", "table", "ul", "details",
    };

    public static HtmlNode Parse(string html)
    {
        if (html.Length > MaxInputChars) html = html[..MaxInputChars];
        var root = new HtmlNode { Tag = "#root" };
        var stack = new List<HtmlNode> { root };
        var nodes = 0;
        var i = 0;
        var n = html.Length;
        var text = new StringBuilder();

        void FlushText()
        {
            if (text.Length == 0) return;
            var top = stack[^1];
            var decoded = WebUtility.HtmlDecode(text.ToString());
            text.Clear();
            if (top.Children.Count > 0 && !top.Children[^1].IsElement) top.Children[^1].Text += decoded;
            else if (nodes++ < MaxNodes) top.Children.Add(new HtmlNode { Text = decoded, Parent = top });
        }

        void CloseUpTo(string tag, params string[] boundaries)
        {
            for (var k = stack.Count - 1; k > 0; k--)
            {
                var t = stack[k].Tag!;
                if (boundaries.Contains(t)) return;
                if (t == tag) { stack.RemoveRange(k, stack.Count - k); return; }
            }
        }

        while (i < n)
        {
            var c = html[i];
            if (c != '<' || i + 1 >= n) { text.Append(c); i++; continue; }
            var next = html[i + 1];
            if (next == '!' && string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                FlushText();
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (next is '!' or '?')
            {
                FlushText();
                var end = html.IndexOf('>', i + 2);
                i = end < 0 ? n : end + 1;
                continue;
            }
            if (next == '/')
            {
                var j = i + 2;
                var start = j;
                while (j < n && (char.IsAsciiLetterOrDigit(html[j]) || html[j] == '-')) j++;
                if (j == start) { text.Append(c); i++; continue; }
                FlushText();
                var name = html[start..j].ToLowerInvariant();
                var end = html.IndexOf('>', j);
                i = end < 0 ? n : end + 1;
                CloseUpTo(name, name is "td" or "th" ? ["tr", "table"] : name is "tr" ? ["table"] : name is "li" ? ["ul", "ol"] : []);
                continue;
            }
            if (!char.IsAsciiLetter(next)) { text.Append(c); i++; continue; }

            FlushText();
            var p = i + 1;
            while (p < n && (char.IsAsciiLetterOrDigit(html[p]) || html[p] is '-' or ':' or '_')) p++;
            var tag = html[(i + 1)..p].ToLowerInvariant();
            var el = new HtmlNode { Tag = tag };
            var selfClosing = false;
            // attributes
            while (p < n)
            {
                while (p < n && char.IsWhiteSpace(html[p])) p++;
                if (p >= n) break;
                if (html[p] == '>') { p++; break; }
                if (html[p] == '/') { selfClosing = p + 1 < n && html[p + 1] == '>'; p++; continue; }
                var a0 = p;
                while (p < n && !char.IsWhiteSpace(html[p]) && html[p] is not ('=' or '>' or '/')) p++;
                var an = html[a0..p].ToLowerInvariant();
                if (an.Length == 0) { p++; continue; }
                while (p < n && char.IsWhiteSpace(html[p])) p++;
                var av = "";
                if (p < n && html[p] == '=')
                {
                    p++;
                    while (p < n && char.IsWhiteSpace(html[p])) p++;
                    if (p < n && html[p] is '"' or '\'')
                    {
                        var q = html[p];
                        var e = html.IndexOf(q, p + 1);
                        if (e < 0) e = n;
                        av = html[(p + 1)..e];
                        p = Math.Min(n, e + 1);
                    }
                    else
                    {
                        var v0 = p;
                        while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>') p++;
                        av = html[v0..p];
                    }
                }
                if (an.Length <= 60 && !el.Attrs.ContainsKey(an) && el.Attrs.Count < 64)
                    el.Attrs[an] = WebUtility.HtmlDecode(av.Length > 4000 ? av[..4000] : av);
            }
            i = p;

            // implicit closes (tolerant subset of the HTML rules)
            if (ClosesParagraph.Contains(tag)) CloseUpTo("p", "td", "th", "li", "table", "body");
            if (tag == "li") CloseUpTo("li", "ul", "ol");
            if (tag is "td" or "th") { CloseUpTo("td", "tr", "table"); CloseUpTo("th", "tr", "table"); }
            if (tag == "tr") CloseUpTo("tr", "table");
            if (tag is "dt" or "dd") { CloseUpTo("dt", "dl"); CloseUpTo("dd", "dl"); }
            if (tag is "thead" or "tbody" or "tfoot") { CloseUpTo("thead", "table"); CloseUpTo("tbody", "table"); CloseUpTo("tfoot", "table"); }
            if (tag == "option") CloseUpTo("option", "select");

            if (Skipped.Contains(tag) || tag == "title")
            {
                // raw-text content: find the matching end tag and keep text only for <title>
                var close = IndexOfIgnoreCase(html, "</" + tag, i);
                var content = close < 0 ? html[i..] : html[i..close];
                if (tag == "title" && nodes++ < MaxNodes)
                {
                    el.Parent = stack[^1];
                    el.Children.Add(new HtmlNode { Text = WebUtility.HtmlDecode(content.Length > 2000 ? content[..2000] : content), Parent = el });
                    stack[^1].Children.Add(el);
                }
                else if (tag is not ("script" or "style") && nodes++ < MaxNodes)
                {
                    el.Parent = stack[^1];
                    stack[^1].Children.Add(el); // kept as an empty marker (e.g. a captcha iframe's attributes)
                }
                if (close < 0) i = n;
                else { var gt = html.IndexOf('>', close); i = gt < 0 ? n : gt + 1; }
                continue;
            }

            if (nodes++ >= MaxNodes) continue;
            el.Parent = stack[^1];
            stack[^1].Children.Add(el);
            if (!Void.Contains(tag) && !selfClosing && stack.Count < MaxDepth) stack.Add(el);
        }
        FlushText();
        return root;
    }

    private static int IndexOfIgnoreCase(string s, string what, int from) => s.IndexOf(what, from, StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<HtmlNode> Descendants(HtmlNode node)
    {
        var stack = new Stack<HtmlNode>();
        for (var k = node.Children.Count - 1; k >= 0; k--) stack.Push(node.Children[k]);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            yield return x;
            for (var k = x.Children.Count - 1; k >= 0; k--) stack.Push(x.Children[k]);
        }
    }
}

/// <summary>Text clean-up shared by every reader path.</summary>
public static partial class WebText
{
    /// <summary>
    /// Removes invisible format characters (zero-width spaces and joiners, bidirectional overrides, soft hyphens,
    /// BOM) and control characters, then collapses whitespace. Hidden characters are a common way to smuggle
    /// instructions past filters or to make text look different from what it is.
    /// </summary>
    public static string Clean(string? s, int max = 4000)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max + 16));
        var space = false;
        foreach (var ch in s)
        {
            var cat = char.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.Format) continue;
            if (char.IsWhiteSpace(ch) || cat == UnicodeCategory.Control) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
            if (sb.Length >= max) break;
        }
        return sb.ToString();
    }

    public static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    /// <summary>Lower-case word tokens (letters/digits), for matching.</summary>
    public static IEnumerable<string> Words(string s) => WordRe().Matches(s.ToLowerInvariant()).Select(m => m.Value);

    [GeneratedRegex(@"[\p{L}\p{Nd}]+(?:[.,'][\p{L}\p{Nd}]+)*")]
    private static partial Regex WordRe();
}
