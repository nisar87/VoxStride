using System.Text;
using System.Text.RegularExpressions;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Web;

/// <summary>A run of readable text with the heading it sits under. Boilerplate = navigation, header, footer or aside.</summary>
public sealed record PageBlock(string Text, string Section, string Kind, bool Boilerplate);

public sealed record PageTable(int Index, string Caption, string Section, IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows);

public sealed record PageList(int Index, string Section, bool Ordered, IReadOnlyList<string> Items);

public sealed record PageLink(string Text, string Href, string Rel, bool Boilerplate);

/// <summary>A "key: value" statement found on the page (two-column table row, definition list or "Key: value" line). Quote is the exact page text.</summary>
public sealed record PageFact(string Key, string Value, string Quote, string Section);

/// <summary>
/// What a reader keeps from one page. Everything is untrusted page content. Hidden elements are dropped, invisible
/// characters removed, and any piece of text that looks like instructions to an AI is withheld (counted, never shown).
/// </summary>
public sealed record PageContent(
    string Title, string Lang, string? Published, string? Modified, string MetaDescription,
    IReadOnlyList<PageBlock> Blocks, IReadOnlyList<PageTable> Tables, IReadOnlyList<PageList> Lists,
    IReadOnlyList<PageLink> Links, IReadOnlyList<PageFact> Facts,
    bool HasPasswordField, int TextInputs, bool HasCaptcha, int HiddenDropped, int Withheld)
{
    /// <summary>All readable text (main content first), used for "is this quote really on the page" checks.</summary>
    public string AllText => string.Join("\n", Blocks.Select(b => b.Text));
}

public static partial class PageReader
{
    public const string WithheldCell = "[withheld: looked like instructions to an AI]";
    private const int MaxBlocks = 4000, MaxTables = 60, MaxRowsPerTable = 3000, MaxCells = 60, MaxLists = 200, MaxLinks = 1500;

    private static readonly HashSet<string> Block = new(StringComparer.Ordinal)
    {
        "p", "div", "section", "article", "main", "header", "footer", "nav", "aside", "blockquote", "pre", "figure", "figcaption",
        "form", "fieldset", "address", "li", "dd", "dt", "details", "summary", "body", "html", "hr", "center",
    };
    private static readonly HashSet<string> BoilerplateTags = new(StringComparer.Ordinal) { "nav", "header", "footer", "aside" };

    public static PageContent Read(string html, Uri pageUrl)
    {
        var root = HtmlParser.Parse(html);
        var r = new Walker(pageUrl);
        r.Head(root);
        r.Walk(root, "", false);
        r.Flush("", false);
        return new PageContent(r.Title, r.Lang, r.Published, r.Modified, r.MetaDescription, r.Blocks, r.Tables, r.Lists, r.Links, r.Facts,
            r.Password, r.TextInputs, r.Captcha, r.Hidden, r.Withheld);
    }

    /// <summary>Hidden from people: hidden attribute, aria-hidden, inline styles that hide or shrink text, or marked by the browser reader.</summary>
    public static bool IsHidden(HtmlNode e)
    {
        if (e.Attrs.ContainsKey("hidden") || e.Attrs.ContainsKey("data-vs-hidden")) return true;
        if (e.Attr("aria-hidden") is { } ah && ah.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (e.Tag == "input" && e.Attr("type") is { } t && t.Equals("hidden", StringComparison.OrdinalIgnoreCase)) return true;
        return e.Attr("style") is { } s && HiddenStyle().IsMatch(s);
    }

    [GeneratedRegex(@"display\s*:\s*none|visibility\s*:\s*(hidden|collapse)|font-size\s*:\s*0(\.0+)?(px|pt|em|rem|%)?\s*(;|!|$)|opacity\s*:\s*0(\.0+)?\s*(;|!|$)|(left|top|text-indent)\s*:\s*-\d{3,}|(width|height)\s*:\s*0(px)?\s*;.*overflow\s*:\s*hidden|clip\s*:\s*rect\(\s*0", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenStyle();

    [GeneratedRegex(@"g-recaptcha|h-captcha|cf-turnstile|captcha", RegexOptions.IgnoreCase)]
    private static partial Regex CaptchaMarker();

    [GeneratedRegex(@"(verify (that )?you are (a )?human|i'?m not a robot|complete the captcha|security check to continue)", RegexOptions.IgnoreCase)]
    private static partial Regex CaptchaText();

    [GeneratedRegex(@"^\s*([^:：]{1,40}?)\s*[:：]\s+(.{1,300})$")]
    private static partial Regex KeyValueLine();

    private sealed class Walker(Uri page)
    {
        private readonly Uri pageUrl = page;
        public string Title = "", Lang = "", MetaDescription = "";
        public string? Published, Modified;
        public readonly List<PageBlock> Blocks = [];
        public readonly List<PageTable> Tables = [];
        public readonly List<PageList> Lists = [];
        public readonly List<PageLink> Links = [];
        public readonly List<PageFact> Facts = [];
        public bool Password, Captcha;
        public int TextInputs, Hidden, Withheld;
        private readonly StringBuilder _inline = new();
        private string _section = "";
        private Uri _base = page;

        public void Head(HtmlNode root)
        {
            foreach (var e in HtmlParser.Descendants(root).Where(x => x.IsElement))
            {
                switch (e.Tag)
                {
                    case "html" when e.Attr("lang") is { } l: Lang = WebText.Clean(l, 20); break;
                    case "title" when Title.Length == 0: Title = Safe(WebText.Clean(string.Concat(e.Children.Select(c => c.Text)), 300)); break;
                    case "base" when e.Attr("href") is { } b && Uri.TryCreate(pageUrl, b, out var bu) && bu.Scheme == pageUrl.Scheme && bu.Host == pageUrl.Host: _base = bu; break;
                    case "meta":
                        var key = (e.Attr("property") ?? e.Attr("name") ?? e.Attr("itemprop") ?? "").ToLowerInvariant();
                        var content = WebText.Clean(e.Attr("content"), 400);
                        if (content.Length == 0) break;
                        if (key is "article:published_time" or "date" or "dc.date" or "dc.date.issued" or "pubdate" or "datepublished" or "publish-date") Published ??= Date(content);
                        else if (key is "article:modified_time" or "last-modified" or "datemodified" or "og:updated_time") Modified ??= Date(content);
                        else if (key is "description" or "og:description" && MetaDescription.Length == 0) MetaDescription = Safe(content);
                        else if (key == "og:title" && Title.Length == 0) Title = Safe(content);
                        break;
                    case "time" when Published is null && e.Attr("datetime") is { } dt: Published = Date(dt); break;
                    case "link" when e.Attr("rel") is { } rel && e.Attr("href") is { } href: AddLink("", href, rel, false); break;
                }
            }
        }

        private static string? Date(string s)
        {
            s = s.Trim();
            if (DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d))
                return d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            return null; // unparseable dates are not reported (never guessed)
        }

        /// <summary>Text that looks like instructions to an AI is withheld (counted, never returned).</summary>
        private string Safe(string s)
        {
            if (!WebSafety.LooksLikeInjection(s)) return s;
            Withheld++;
            return "";
        }

        public void Flush(string kindTag, bool boiler)
        {
            if (_inline.Length == 0) return;
            var t = WebText.Clean(_inline.ToString(), 2000);
            _inline.Clear();
            if (t.Length == 0 || Blocks.Count >= MaxBlocks) return;
            if (Safe(t).Length == 0) return;
            Blocks.Add(new PageBlock(t, _section, kindTag.Length == 0 ? "text" : kindTag, boiler));
            if (kindTag is not ("heading" or "row") && KeyValueLine().Match(t) is { Success: true } m && m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 5)
                Facts.Add(new PageFact(m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim(), t, _section));
        }

        public void Walk(HtmlNode node, string kind, bool boiler)
        {
            foreach (var child in node.Children)
            {
                if (!child.IsElement) { _inline.Append(child.Text); continue; }
                var tag = child.Tag!;
                if (IsHidden(child)) { Hidden++; continue; }
                if (CaptchaMarker().IsMatch((child.Attr("class") ?? "") + " " + (child.Attr("id") ?? "") + " " + (tag == "iframe" ? child.Attr("src") ?? "" : ""))) Captcha = true;
                var b = boiler || BoilerplateTags.Contains(tag) || child.Attr("role") is "navigation" or "banner" or "contentinfo" or "complementary";
                switch (tag)
                {
                    case "title" or "head": continue;
                    case "input":
                        var type = (child.Attr("type") ?? "text").ToLowerInvariant();
                        if (type == "password") Password = true;
                        else if (type is "text" or "email" or "tel" or "search" or "url" or "number") TextInputs++;
                        continue;
                    case "br": Flush(kind, b); continue;
                    case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                        Flush(kind, b);
                        var h = Safe(InnerText(child, 300));
                        if (h.Length > 0)
                        {
                            Blocks.Add(new PageBlock(h, _section, "heading", b));
                            if (!b) _section = h;
                        }
                        continue;
                    case "table": Flush(kind, b); Table(child, b); continue;
                    case "ul" or "ol": Flush(kind, b); List(child, tag == "ol", b); continue;
                    case "dl": Flush(kind, b); DefinitionList(child, b); continue;
                    case "a":
                        if (child.Attr("href") is { } href) AddLink(InnerText(child, 200) is { Length: > 0 } lt ? lt : WebText.Clean(child.Attr("aria-label") ?? child.Attr("title"), 200), href, child.Attr("rel") ?? "", b, child.Attr("aria-label"));
                        Walk(child, kind, b);
                        continue;
                }
                if (Block.Contains(tag))
                {
                    Flush(kind, b);
                    Walk(child, kind, b);
                    Flush(kind, b);
                }
                else Walk(child, kind, b);
            }
            if (CaptchaText().IsMatch(_inline.ToString())) Captcha = true;
        }

        private void AddLink(string text, string href, string rel, bool boiler, string? aria = null)
        {
            if (Links.Count >= MaxLinks || !Uri.TryCreate(_base, href.Trim(), out var u) || u.Scheme is not ("https" or "http")) return;
            var label = Safe(text);
            if (label.Length == 0 && text.Length > 0) return; // withheld
            var ariaClean = WebText.Clean(aria, 120);
            if (label.Length == 0 && ariaClean.Length > 0) label = Safe(ariaClean);
            Links.Add(new PageLink(label, u.AbsoluteUri, rel.ToLowerInvariant(), boiler));
        }

        private string InnerText(HtmlNode n, int max)
        {
            var sb = new StringBuilder();
            void Go(HtmlNode x)
            {
                foreach (var c in x.Children)
                {
                    if (sb.Length > max * 2) return;
                    if (!c.IsElement) { sb.Append(c.Text); continue; }
                    if (IsHidden(c)) { Hidden++; continue; }
                    if (c.Tag is "table" or "ul" or "ol") continue; // nested structures are read on their own
                    if (c.Tag is "br" or "p" or "div" or "li") sb.Append(' ');
                    Go(c);
                }
            }
            Go(n);
            return WebText.Clean(sb.ToString(), max);
        }

        private void Table(HtmlNode table, bool boiler)
        {
            var caption = "";
            var rows = new List<(List<string> Cells, bool AllHeader, bool InHead)>();
            void Rows(HtmlNode x, bool inHead)
            {
                foreach (var c in x.Children.Where(c => c.IsElement))
                {
                    if (IsHidden(c)) { Hidden++; continue; }
                    switch (c.Tag)
                    {
                        case "caption": caption = Safe(InnerText(c, 200)); break;
                        case "thead": Rows(c, true); break;
                        case "tbody" or "tfoot": Rows(c, false); break;
                        case "tr":
                            if (rows.Count >= MaxRowsPerTable) return;
                            var cells = new List<string>();
                            var allTh = true;
                            foreach (var cell in c.Children.Where(k => k.IsElement && k.Tag is "td" or "th"))
                            {
                                if (IsHidden(cell)) { Hidden++; continue; }
                                allTh &= cell.Tag == "th";
                                var text = InnerText(cell, 1000);
                                if (WebSafety.LooksLikeInjection(text)) { Withheld++; text = WithheldCell; }
                                var span = int.TryParse(cell.Attr("colspan"), out var cs) ? Math.Clamp(cs, 1, 10) : 1;
                                for (var s = 0; s < span && cells.Count < MaxCells; s++) cells.Add(text);
                            }
                            if (cells.Count > 0) rows.Add((cells, allTh, inHead));
                            foreach (var a in HtmlParser.Descendants(c).Where(d => d.Tag == "a" && d.Attr("href") is not null))
                                if (!IsHidden(a)) AddLink(InnerText(a, 200), a.Attr("href")!, a.Attr("rel") ?? "", boiler, a.Attr("aria-label"));
                            break;
                    }
                }
            }
            Rows(table, false);
            if (rows.Count == 0 || Tables.Count >= MaxTables) return;
            var headerIdx = rows.FindLastIndex(r => r.InHead);
            if (headerIdx < 0 && rows[0].AllHeader) headerIdx = 0;
            var header = headerIdx >= 0 ? rows[headerIdx].Cells : [];
            var data = rows.Where((r, i) => i > headerIdx && !(r.InHead)).Select(r => (IReadOnlyList<string>)r.Cells).ToList();
            Tables.Add(new PageTable(Tables.Count, caption.Length > 0 ? caption : Safe(WebText.Clean(table.Attr("aria-label"), 200)), _section, header, data));
            foreach (var row in data)
            {
                var line = string.Join(" | ", row);
                if (Blocks.Count < MaxBlocks) Blocks.Add(new PageBlock(header.Count == row.Count ? string.Join("; ", header.Zip(row, (h, v) => h + ": " + v)) : line, _section, "row", boiler));
                // a two-column table is a list of facts: key | value
                if (row.Count == 2 && (header.Count == 0 || header.Count == 2) && row[0].Length is > 0 and <= 60 && row[1].Length > 0 && row[1] != WithheldCell && row[0] != WithheldCell)
                    Facts.Add(new PageFact(row[0], row[1], row[0] + " | " + row[1], _section));
            }
        }

        private void List(HtmlNode list, bool ordered, bool boiler)
        {
            var items = new List<string>();
            foreach (var li in list.Children.Where(c => c.IsElement && c.Tag == "li"))
            {
                if (IsHidden(li)) { Hidden++; continue; }
                var t = Safe(InnerText(li, 1000));
                if (t.Length > 0) items.Add(t);
                foreach (var nested in li.Children.Where(c => c.IsElement && c.Tag is "ul" or "ol")) List(nested, nested.Tag == "ol", boiler);
                // links inside items
                foreach (var a in HtmlParser.Descendants(li).Where(d => d.Tag == "a" && d.Attr("href") is not null))
                    if (!IsHidden(a)) AddLink(InnerText(a, 200), a.Attr("href")!, a.Attr("rel") ?? "", boiler, a.Attr("aria-label"));
            }
            if (items.Count == 0 || Lists.Count >= MaxLists) return;
            Lists.Add(new PageList(Lists.Count, _section, ordered, items));
            foreach (var it in items)
            {
                if (Blocks.Count >= MaxBlocks) break;
                Blocks.Add(new PageBlock(it, _section, "item", boiler));
                if (KeyValueLine().Match(it) is { Success: true } m && m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 5)
                    Facts.Add(new PageFact(m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim(), it, _section));
            }
        }

        private void DefinitionList(HtmlNode dl, bool boiler)
        {
            string? key = null;
            foreach (var c in HtmlParser.Descendants(dl).Where(x => x.IsElement && x.Tag is "dt" or "dd"))
            {
                if (IsHidden(c)) { Hidden++; continue; }
                var t = Safe(InnerText(c, 600));
                if (c.Tag == "dt") { key = t; continue; }
                if (key is { Length: > 0 } && t.Length > 0)
                {
                    Facts.Add(new PageFact(key, t, key + ": " + t, _section));
                    if (Blocks.Count < MaxBlocks) Blocks.Add(new PageBlock(key + ": " + t, _section, "item", boiler));
                }
            }
        }
    }
}
