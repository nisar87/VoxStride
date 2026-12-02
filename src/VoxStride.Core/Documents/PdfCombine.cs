using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace VoxStride.Core.Documents;

/// <summary>
/// U11-D (B31): page access for copying, built on the U5 reader and its limits (object count, page count, time budget,
/// decompression caps). Encrypted files are refused; a page that refers to an object that is missing or can't be parsed
/// makes the whole file count as damaged (nothing half-copied).
/// </summary>
public sealed partial class PdfTextExtractor
{
    /// <summary>Attributes a page inherits from its page-tree ancestors (ISO 32000-1, 7.7.3.4).</summary>
    private static readonly string[] Inheritable = ["Resources", "MediaBox", "CropBox", "Rotate"];

    /// <summary>Opens a PDF for copying its pages: every page (in order) with its inherited attributes resolved.</summary>
    internal static (PdfTextExtractor Pdf, List<(PdfDict Page, int Num)> Pages) OpenPages(byte[] bytes, ReadBudget budget)
    {
        if (bytes.Length > budget.Limits.MaxFileBytes) throw new DocumentRejectedException("too_large", "The file is larger than I read safely.");
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        if (!head.Contains("%PDF-", StringComparison.Ordinal)) throw new DocumentRejectedException("corrupt", "The file isn't a valid PDF.");
        try
        {
            var pdf = new PdfTextExtractor(bytes, budget);
            pdf.IndexObjects();
            if (pdf._offsets.Count == 0) throw new DocumentRejectedException("corrupt", "The PDF is damaged (no objects could be found).");
            var trailers = pdf.Trailers();
            if (trailers.Any(t => t.ContainsKey("Encrypt")))
                throw new DocumentRejectedException("encrypted", "The PDF is password-protected or encrypted, so I can't copy its pages. Open it, save an unprotected copy, and ask again.");
            var root = trailers.Select(t => pdf.Resolve(t.GetValueOrDefault("Root")) as PdfDict).FirstOrDefault(r => r is not null)
                       ?? pdf.FindCatalog() ?? throw new DocumentRejectedException("corrupt", "The PDF is damaged (its page catalogue is missing).");
            pdf.CopyRoot = root;
            var pages = new List<(PdfDict, int)>();
            pdf.CollectForCopy(pdf.Resolve(root.GetValueOrDefault("Pages")) as PdfDict, -1, new PdfDict(), pages, 0, new HashSet<PdfDict>(ReferenceEqualityComparer.Instance));
            if (pages.Count == 0) throw new DocumentRejectedException("corrupt", "The PDF has no readable pages.");
            return (pdf, pages);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IndexOutOfRangeException or ArgumentException
                                       or InvalidCastException or OverflowException or KeyNotFoundException or NullReferenceException)
        {
            throw new DocumentRejectedException("corrupt", "The PDF is damaged (its structure couldn't be parsed).");
        }
    }

    /// <summary>Pages in order; <c>Num</c> is the page's own object number (-1 for a direct object), so references to the
    /// page (e.g. from its annotations) can point at the copy.</summary>
    private void CollectForCopy(PdfDict? node, int num, PdfDict inherited, List<(PdfDict, int)> pages, int depth, HashSet<PdfDict> seen)
    {
        if (node is null) throw new DocumentRejectedException("corrupt", "The PDF is damaged (a part of its page tree is missing).");
        if (depth > 64 || !seen.Add(node)) throw new DocumentRejectedException("corrupt", "The PDF is damaged (its page tree loops).");
        _budget.Check();
        var inh = new PdfDict();
        foreach (var k in Inheritable) if (node.TryGetValue(k, out var v) || inherited.TryGetValue(k, out v)) inh[k] = v;
        if (Resolve(node.GetValueOrDefault("Kids")) is List<object?> kids && node.GetValueOrDefault("Type") is not PdfName { Value: "Page" })
        {
            foreach (var k in kids) CollectForCopy(Resolve(k) as PdfDict, k is PdfRef r ? r.Num : -1, inh, pages, depth + 1, seen);
            return;
        }
        if (pages.Count >= _budget.Limits.MaxPdfPages) throw new DocumentRejectedException("too_large", $"The PDF has more than {_budget.Limits.MaxPdfPages} pages.");
        var page = new PdfDict();
        foreach (var (k, v) in node) page[k] = v;
        foreach (var (k, v) in inh) page.TryAdd(k, v);
        if (Resolve(page.GetValueOrDefault("MediaBox")) is not List<object?> { Count: 4 }) throw new DocumentRejectedException("corrupt", "The PDF is damaged (a page has no size).");
        pages.Add((page, num));
    }

    /// <summary>
    /// Independent fingerprint of every page as the READER sees it (used to verify a combined file against its sources):
    /// SHA-256 of the page's decoded content (raw bytes when a filter isn't supported), its media box and rotation.
    /// </summary>
    public static List<string> PageFingerprints(byte[] bytes, ReadBudget budget)
    {
        var (pdf, pages) = OpenPages(bytes, budget);
        var res = new List<string>(pages.Count);
        foreach (var (page, _) in pages)
        {
            budget.Check();
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var c = pdf.Resolve(page.GetValueOrDefault("Contents"));
            foreach (var part in c is List<object?> list ? list : [c])
                if (pdf.Resolve(part) is PdfStream s)
                    sha.AppendData(pdf.Decode(s, out var data, out _) && data is not null ? data : pdf.Raw(s));
            var box = string.Join(",", ((List<object?>)pdf.Resolve(page["MediaBox"])!).Select(v => pdf.Resolve(v) is double d ? Math.Round(d, 3).ToString(CultureInfo.InvariantCulture) : "?"));
            var rot = pdf.Resolve(page.GetValueOrDefault("Rotate")) is double r ? ((int)r % 360 + 360) % 360 : 0;
            res.Add(Convert.ToHexString(sha.GetHashAndReset())[..24] + "|" + box + "|" + rot.ToString(CultureInfo.InvariantCulture));
        }
        return res;
    }

    /// <summary>Copy access for <see cref="PdfCombiner"/>.</summary>
    internal object? Object(int num) => Get(num);
    internal bool Exists(int num) { LoadObjectStreams(); return _offsets.ContainsKey(num) || _inStreams.ContainsKey(num); }
    internal byte[] StreamBytes(PdfStream s) => Raw(s);
}

/// <summary>
/// Combines PDFs page by page, in the order given, into a NEW classic PDF (U11-D, B31): every page and everything it
/// refers to (contents, fonts, images, resources) is copied with new object numbers; stream bytes are copied exactly
/// (never decoded or re-encoded); the result has a fresh catalogue, page tree and cross-reference table. Document-level
/// extras (outlines, form fields, tags, signatures, JavaScript, open actions, embedded files) are NOT carried over.
/// Everything copied is sanitized by an allow-list (U11-D review, critical): annotations only of the subtypes in
/// <see cref="SafeAnnotations"/>; actions only GoTo and URI with an http, https or mailto address (anything else, e.g.
/// JavaScript, Launch, ImportData, GoToE/GoToR, Submit/ResetForm, Hide, Rendition, Sound, Movie, becomes null); every
/// additional-action (/AA), JavaScript, embedded-file, XFA, form and name-tree key is removed wherever it appears; streams
/// typed as embedded files or JavaScript are not copied. So nothing active from a source runs in the copy.
/// Bounded: files, pages, objects and output size; encrypted or damaged inputs are refused.
/// </summary>
/// <summary>A combine refused because of one input (its 0-based index), with the reader's code (encrypted, corrupt, …).</summary>
public sealed class PdfInputRejectedException(int input, string code, string message) : Exception(message)
{
    public int Input { get; } = input;
    public string Code { get; } = code;
}

public static class PdfCombiner
{
    public const int MaxFiles = 20;
    public const long MaxOutputBytes = 200L * 1024 * 1024;
    /// <summary>Page keys that tie a page to its source document's structure or run something; not copied.</summary>
    private static readonly HashSet<string> DroppedPageKeys = new(StringComparer.Ordinal) { "Parent", "B", "StructParents", "AA", "PieceInfo", "Thumb", "Metadata" };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    /// <summary>Annotation subtypes that are copied (markup and links); everything else (Widget, FileAttachment, Screen,
    /// Movie, Sound, RichMedia, 3D, …) is dropped.</summary>
    public static readonly IReadOnlySet<string> SafeAnnotations = new HashSet<string>(StringComparer.Ordinal)
        { "Link", "Text", "Highlight", "Underline", "StrikeOut", "Squiggly", "Square", "Circle", "Line", "Polygon", "PolyLine", "Ink", "FreeText", "Popup" };
    /// <summary>Keys removed from every dictionary that is copied.</summary>
    private static readonly HashSet<string> DroppedKeys = new(StringComparer.Ordinal)
        { "AA", "OpenAction", "JS", "JavaScript", "EmbeddedFiles", "EF", "RF", "XFA", "AcroForm", "Names", "Next", "RichMediaContent", "RichMediaSettings", "3DD" };
    /// <summary>Every action type of ISO 32000-2 (so an /S that names one marks the dictionary as an action).</summary>
    private static readonly HashSet<string> ActionTypes = new(StringComparer.Ordinal)
        { "GoTo", "GoToR", "GoToE", "GoToDp", "Launch", "Thread", "URI", "Sound", "Movie", "Hide", "Named", "SubmitForm", "ResetForm", "ImportData", "JavaScript", "SetOCGState", "Rendition", "Trans", "GoTo3DView", "RichMediaExecute" };

    /// <summary>Counts what the sanitizer removed (reported to the user).</summary>
    public sealed class Removed { public int Items; }

    /// <summary>Keys whose value decides the allow-list: always judged (and written) by their RESOLVED value, so an
    /// indirect reference can't hide a Launch action or a Widget (U11-D re-verification, critical).</summary>
    internal static readonly IReadOnlySet<string> DecidingKeys = new HashSet<string>(StringComparer.Ordinal) { "Type", "Subtype", "S", "FT", "URI" };

    /// <summary>
    /// True for a dictionary that must not be copied: a form field, a non-allow-listed annotation, an action other than
    /// GoTo or a web/mail URI, or an embedded-file / JavaScript object. Every deciding value is resolved first (bounded by
    /// the reader's reference depth); a deciding key whose value doesn't resolve to the expected kind (a name; a string
    /// for /URI) makes the dictionary unsafe, never safe.
    /// </summary>
    internal static bool Unsafe(PdfTextExtractor.PdfDict d, Func<object?, object?> resolve)
    {
        bool NameOf(string key, out string? name)
        {
            name = null;
            if (!d.TryGetValue(key, out var raw)) return true;                    // absent: fine
            if (resolve(raw) is PdfTextExtractor.PdfName n) { name = n.Value; return true; }
            return false;                                                         // present but not a name: unsafe
        }
        if (!NameOf("Type", out var type) || !NameOf("Subtype", out var sub) || !NameOf("S", out var s)) return true;
        if (d.ContainsKey("FT")) return true;                                     // form fields are not carried over
        if (type == "Action" && s is null) return true;                          // an action of no stated type
        if (type is "EmbeddedFile" or "Filespec" || sub is "JavaScript") return true;
        if (type == "Annot" || d.ContainsKey("Rect") && d.ContainsKey("Subtype"))
            if (sub is null || !SafeAnnotations.Contains(sub)) return true;
        if (s is not null && (type == "Action" || ActionTypes.Contains(s)))
        {
            if (s == "GoTo") return false;
            if (s != "URI") return true;
            return resolve(d.GetValueOrDefault("URI")) is not byte[] uri || !SafeUri(uri);
        }
        if (d.ContainsKey("URI")) return resolve(d["URI"]) is not byte[] u2 || !SafeUri(u2);
        return false;
    }

    /// <summary>http, https or mailto only; no control characters anywhere (so "https://\njavascript:" is refused), no
    /// UTF-16 text strings.</summary>
    internal static bool SafeUri(byte[] uri)
    {
        if (uri.Length is 0 or > 4096 || uri.Length >= 2 && (uri[0] == 0xFE && uri[1] == 0xFF || uri[0] == 0xFF && uri[1] == 0xFE)) return false;
        if (uri.Any(b => b < 0x20 || b == 0x7F || b > 0x7E)) return false;
        var u = Encoding.ASCII.GetString(uri).Trim(' ');
        return u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
    }

    public sealed record Result(byte[] Bytes, int Pages, IReadOnlyList<int> PagesPerFile, bool DroppedExtras, int RemovedActiveItems = 0, int Bookmarks = 0);

    public static Result Combine(IReadOnlyList<byte[]> inputs, DocumentLimits limits, CancellationToken ct)
    {
        if (inputs.Count is < 2 or > MaxFiles) throw new DocumentRejectedException("invalid", $"Give 2 to {MaxFiles} PDFs to combine.");
        return Build(inputs.Select(b => (b, (IReadOnlyList<int>?)null)).ToList(), limits, ct);
    }

    /// <summary>
    /// A NEW PDF with only the given 1-based pages of one PDF, in the given order (PDF split, handoff item 4). Same safe
    /// copying as <see cref="Combine"/>. References to pages that are left out (e.g. a link to page 9 from page 2) are
    /// written as null, so no left-out page or its content is carried into the new file.
    /// </summary>
    public static Result Extract(byte[] input, IReadOnlyList<int> pages, DocumentLimits limits, CancellationToken ct)
    {
        if (pages.Count == 0) throw new DocumentRejectedException("invalid", "Say which pages to keep.");
        try { return Build([(input, pages)], limits, ct); }
        catch (PdfInputRejectedException ex) { throw new DocumentRejectedException(ex.Code, ex.Message); }
    }

    private static Result Build(IReadOnlyList<(byte[] Bytes, IReadOnlyList<int>? Pages)> inputs, DocumentLimits limits, CancellationToken ct)
    {
        var budget = new ReadBudget(limits with { TimeBudget = limits.TimeBudget * 2 }, ct);
        var objects = new List<byte[]>();              // new object n = index + 1 (1-based); slots 1 and 2 are the catalog and page tree
        objects.Add([]); objects.Add([]);
        var pageNums = new List<int>();
        var perFile = new List<int>();
        var dropped = false;
        var removed = new Removed();
        var outline = new List<OutNode>();             // bookmarks of every input, in order (handoff item 4)
        long size = 0;
        for (var fi = 0; fi < inputs.Count; fi++)
        {
          try
          {
            var (pdf, allPages) = PdfTextExtractor.OpenPages(inputs[fi].Bytes, budget);
            var pages = allPages;
            if (inputs[fi].Pages is { } wanted)
            {
                var bad = wanted.FirstOrDefault(p => p < 1 || p > allPages.Count);
                if (bad != 0 || wanted.Contains(0)) throw new DocumentRejectedException("invalid", $"The PDF has {allPages.Count} page(s); page {(bad != 0 ? bad : 0)} isn't one of them.");
                pages = wanted.Select(p => allPages[p - 1]).ToList();
            }
            // source page objects that are not copied: references to them become null (nothing of theirs is carried over)
            var leftOut = new HashSet<int>(allPages.Where(p => p.Num >= 0).Select(p => p.Num));
            leftOut.ExceptWith(pages.Where(p => p.Num >= 0).Select(p => p.Num));
            if (pageNums.Count + pages.Count > limits.MaxPdfPages) throw new DocumentRejectedException("too_large", $"Together the PDFs have more than {limits.MaxPdfPages} pages.");
            var map = new Dictionary<int, int>();
            var queue = new Queue<int>();
            int Map(int src)
            {
                if (map.TryGetValue(src, out var n)) return n;
                if (leftOut.Contains(src)) return 0;
                if (!pdf.Exists(src)) throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a page refers to a part that is missing).");
                objects.Add([]);
                n = objects.Count;
                if (n > limits.MaxPdfObjects) throw new DocumentRejectedException("too_large", "The PDFs have far more parts than normal documents, so I stopped.");
                map[src] = n; queue.Enqueue(src);
                return n;
            }
            // each page's own object number maps to its copy (annotations that point at their page stay correct)
            var slots = new List<int>();
            var pageSlot = new Dictionary<int, int>();   // source page object → its copy (first copy when a page repeats)
            foreach (var (_, num) in pages)
            {
                // the same page asked for twice gets its own copy each time (a page object is in the tree once)
                if (num >= 0 && map.ContainsKey(num)) { objects.Add([]); slots.Add(objects.Count); continue; }
                objects.Add([]);
                slots.Add(objects.Count);
                if (num >= 0) { map.TryAdd(num, objects.Count); pageSlot.TryAdd(num, objects.Count); }
            }
            for (var pi = 0; pi < pages.Count; pi++)
            {
                var page = pages[pi].Page;
                budget.Check();
                var copy = new PdfTextExtractor.PdfDict();
                foreach (var (k, v) in page)
                    if (!DroppedPageKeys.Contains(k)) copy[k] = v;
                    else if (k != "Parent") dropped = true;
                // annotations: only allow-listed ones are referenced from the copy at all (the others are never copied)
                if (pdf.Resolve(copy.GetValueOrDefault("Annots")) is List<object?> annots)
                {
                    // every /Annots entry IS an annotation, whatever it declares: its resolved /Subtype must be present and
                    // allow-listed even without /Type or /Rect (re-verification n7: bare FileAttachment/Movie/Sound)
                    var keep = annots.Where(a => pdf.Resolve(a) is PdfTextExtractor.PdfDict ad
                                                 && pdf.Resolve(ad.GetValueOrDefault("Subtype")) is PdfTextExtractor.PdfName st
                                                 && SafeAnnotations.Contains(st.Value)
                                                 && !Unsafe(ad, pdf.Resolve)).ToList();
                    removed.Items += annots.Count - keep.Count;
                    if (keep.Count > 0) copy["Annots"] = keep; else copy.Remove("Annots");
                }
                var sb = new StringBuilder();
                Write(sb, copy, Map, removed, pdf.Resolve);
                // the parent is the NEW page tree (object 2), written as is: a reference written through Map would point
                // at a copy of the source's own page-tree node (review of the re-verification)
                if (sb.Length < 3 || sb[^1] != '>' || sb[^2] != '>') throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a page couldn't be copied).");
                sb.Length -= 2;
                sb.Append("/Parent 2 0 R >>");
                objects[slots[pi] - 1] = Encoding.Latin1.GetBytes(sb.ToString());
                pageNums.Add(slots[pi]);
                // drain the objects this page needs before the next page (keeps object order close to page order)
                while (queue.Count > 0)
                {
                    budget.Check();
                    var src = queue.Dequeue();
                    var obj = pdf.Object(src);
                    var body = new StringBuilder();
                    byte[]? stream = null;
                    switch (obj)
                    {
                        case PdfTextExtractor.PdfStream s when Unsafe(s.Dict, pdf.Resolve):
                            removed.Items++;
                            body.Append("null");      // an embedded file or script stream: its bytes are not copied
                            break;
                        case PdfTextExtractor.PdfStream s:
                            stream = pdf.StreamBytes(s);
                            var d = new PdfTextExtractor.PdfDict();
                            foreach (var (k, v) in s.Dict) if (k != "Length") d[k] = v;
                            d["Length"] = (double)stream.Length;
                            Write(body, d, Map, removed, pdf.Resolve);
                            break;
                        case null when !pdf.Exists(src):
                            throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a part is missing).");
                        case null:
                            // a present object that doesn't parse: damaged, unless it really is the null object
                            throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a part couldn't be read).");
                        default:
                            Write(body, obj, Map, removed, pdf.Resolve);
                            break;
                    }
                    var head = Encoding.Latin1.GetBytes(body.ToString());
                    var full = stream is null ? head : [.. head, .. "\nstream\n"u8, .. stream, .. "\nendstream"u8];
                    objects[map[src] - 1] = full;
                    if ((size += full.Length) > MaxOutputBytes) throw new DocumentRejectedException("too_large", "The combined PDF would be too large.");
                }
            }
            perFile.Add(pages.Count);
            outline.AddRange(Keep(pdf.ReadBookmarks(), pageSlot, removed));
          }
          // the input that failed is named by its index (one pass, one shared budget; nothing is re-read to find it)
          catch (DocumentRejectedException ex) { throw new PdfInputRejectedException(fi, ex.Code, ex.Message); }
        }
        var bookmarks = WriteOutline(outline, objects);
        objects[0] = Encoding.ASCII.GetBytes(bookmarks.Root is { } outlineRoot
            ? $"<< /Type /Catalog /Pages 2 0 R /Outlines {outlineRoot.ToString(Inv)} 0 R >>"
            : "<< /Type /Catalog /Pages 2 0 R >>");
        objects[1] = Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", pageNums.Select(n => n.ToString(Inv) + " 0 R"))}] /Count {pageNums.Count.ToString(Inv)} >>");
        using var ms = new MemoryStream();
        ms.Write(Encoding.Latin1.GetBytes("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n"));
        var offsets = new long[objects.Count];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i] = ms.Position;
            ms.Write(Encoding.ASCII.GetBytes($"{(i + 1).ToString(Inv)} 0 obj\n"));
            ms.Write(objects[i]);
            ms.Write("\nendobj\n"u8);
        }
        var xref = ms.Position;
        var x = new StringBuilder();
        x.Append("xref\n0 ").Append((objects.Count + 1).ToString(Inv)).Append('\n').Append("0000000000 65535 f \n");
        foreach (var o in offsets) x.Append(o.ToString("D10", Inv)).Append(" 00000 n \n");
        var id = Convert.ToHexString(SHA256.HashData(ms.GetBuffer().AsSpan(0, (int)ms.Length)))[..32];
        x.Append($"trailer\n<< /Size {(objects.Count + 1).ToString(Inv)} /Root 1 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xref.ToString(Inv)}\n%%EOF\n");
        ms.Write(Encoding.ASCII.GetBytes(x.ToString()));
        return new Result(ms.ToArray(), pageNums.Count, perFile, dropped, removed.Items, bookmarks.Count);
    }

    private sealed record OutNode(byte[] Title, int? Page, List<object?> View, List<OutNode> Kids);

    /// <summary>Bookmarks whose page was copied (pointed at the copy); a bookmark to a page that wasn't copied is dropped and
    /// its children move up; a heading without a page is kept only while it still has children.</summary>
    private static List<OutNode> Keep(List<PdfTextExtractor.Bookmark> marks, Dictionary<int, int> pageSlot, Removed removed)
    {
        var kept = new List<OutNode>();
        foreach (var m in marks)
        {
            if (m.DroppedAction) removed.Items++;
            var kids = Keep(m.Kids, pageSlot, removed);
            int? page = m.PageNum is { } n && pageSlot.TryGetValue(n, out var slot) ? slot : null;
            if (page is null && m.PageNum is not null) { kept.AddRange(kids); continue; }   // its page was left out
            if (page is null && kids.Count == 0) continue;                                   // an empty heading
            kept.Add(new OutNode(m.Title, page, m.View, kids));
        }
        return kept;
    }

    /// <summary>Writes the outline objects (all items open); returns the /Outlines object number (null when empty) and the count.</summary>
    private static (int? Root, int Count) WriteOutline(List<OutNode> top, List<byte[]> objects)
    {
        if (top.Count == 0) return (null, 0);
        objects.Add([]);
        var root = objects.Count;
        var total = 0;
        (int First, int Last, int Count) Level(List<OutNode> nodes, int parent)
        {
            var nums = new List<int>();
            foreach (var _ in nodes) { objects.Add([]); nums.Add(objects.Count); }
            var count = nodes.Count;
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                total++;
                var sb = new StringBuilder("<< /Title ");
                Write(sb, node.Title, _ => 0, new Removed(), v => v);
                sb.Append(" /Parent ").Append(parent.ToString(Inv)).Append(" 0 R");
                if (i > 0) sb.Append(" /Prev ").Append(nums[i - 1].ToString(Inv)).Append(" 0 R");
                if (i + 1 < nodes.Count) sb.Append(" /Next ").Append(nums[i + 1].ToString(Inv)).Append(" 0 R");
                if (node.Kids.Count > 0)
                {
                    var (f, l, c) = Level(node.Kids, nums[i]);
                    sb.Append(" /First ").Append(f.ToString(Inv)).Append(" 0 R /Last ").Append(l.ToString(Inv)).Append(" 0 R /Count ").Append(c.ToString(Inv));
                    count += c;
                }
                if (node.Page is { } pg)
                {
                    sb.Append(" /Dest [").Append(pg.ToString(Inv)).Append(" 0 R");
                    foreach (var v in node.View) { sb.Append(' '); Write(sb, v, _ => 0, new Removed(), x => x); }
                    sb.Append(']');
                }
                sb.Append(" >>");
                objects[nums[i] - 1] = Encoding.Latin1.GetBytes(sb.ToString());
            }
            return (nums[0], nums[^1], count);
        }
        var (first, last, all) = Level(top, root);
        objects[root - 1] = Encoding.ASCII.GetBytes($"<< /Type /Outlines /First {first.ToString(Inv)} 0 R /Last {last.ToString(Inv)} 0 R /Count {all.ToString(Inv)} >>");
        return (root, total);
    }

    /// <summary>Serializes a parsed value; references are renumbered through <paramref name="map"/>.</summary>
    private static void Write(StringBuilder sb, object? v, Func<int, int> map, Removed removed, Func<object?, object?> resolve, int depth = 0)
    {
        if (depth > 64) throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (nested too deeply).");
        switch (v)
        {
            case null: sb.Append("null"); break;
            case bool b: sb.Append(b ? "true" : "false"); break;
            case double d:
                if (double.IsNaN(d) || double.IsInfinity(d)) throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a bad number).");
                if (Math.Abs(d) < 1e15 && d == Math.Floor(d)) sb.Append(((long)d).ToString(Inv));
                else sb.Append(Math.Round(d, 6).ToString("0.######", Inv));
                break;
            case byte[] s:
                sb.Append('<').Append(Convert.ToHexString(s)).Append('>');
                break;
            case PdfTextExtractor.PdfName n:
                sb.Append('/');
                foreach (var ch in n.Value)
                {
                    if (ch > 0xFF) throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a bad name).");
                    if (ch is <= ' ' or >= '\u007f' or '#' or '/' or '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '%') sb.Append('#').Append(((int)ch).ToString("X2", Inv));
                    else sb.Append(ch);
                }
                break;
            case PdfTextExtractor.PdfRef r:
                var to = map(r.Num);
                if (to == 0) sb.Append("null");          // a page that was left out (split)
                else sb.Append(to.ToString(Inv)).Append(" 0 R");
                break;
            case List<object?> list:
                sb.Append('[');
                for (var i = 0; i < list.Count; i++) { if (i > 0) sb.Append(' '); Write(sb, list[i], map, removed, resolve, depth + 1); }
                sb.Append(']');
                break;
            case PdfTextExtractor.PdfDict dict:
                if (Unsafe(dict, resolve)) { removed.Items++; sb.Append("null"); break; }
                sb.Append("<<");
                foreach (var (k, val) in dict)
                {
                    if (DroppedKeys.Contains(k)) { removed.Items++; continue; }
                    // deciding values are written resolved (inline), exactly as they were judged
                    sb.Append(' '); Write(sb, new PdfTextExtractor.PdfName(k), map, removed, resolve, depth + 1); sb.Append(' '); Write(sb, DecidingKeys.Contains(k) ? resolve(val) : val, map, removed, resolve, depth + 1);
                }
                sb.Append(" >>");
                break;
            default:
                // an operator or anything else where a value belongs: the source is damaged
                throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (unexpected content in an object).");
        }
    }
}
