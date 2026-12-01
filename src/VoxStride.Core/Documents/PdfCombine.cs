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
/// extras (outlines, form fields, tags, signatures, JavaScript, open actions) are NOT carried over, so nothing active from
/// a source runs in the copy. Bounded: files, pages, objects and output size; encrypted or damaged inputs are refused.
/// </summary>
public static class PdfCombiner
{
    public const int MaxFiles = 20;
    public const long MaxOutputBytes = 200L * 1024 * 1024;
    /// <summary>Page keys that tie a page to its source document's structure or run something; not copied.</summary>
    private static readonly HashSet<string> DroppedPageKeys = new(StringComparer.Ordinal) { "Parent", "B", "StructParents", "AA", "PieceInfo", "Thumb", "Metadata" };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed record Result(byte[] Bytes, int Pages, IReadOnlyList<int> PagesPerFile, bool DroppedExtras);

    public static Result Combine(IReadOnlyList<byte[]> inputs, DocumentLimits limits, CancellationToken ct)
    {
        if (inputs.Count is < 2 or > MaxFiles) throw new DocumentRejectedException("invalid", $"Give 2 to {MaxFiles} PDFs to combine.");
        var budget = new ReadBudget(limits with { TimeBudget = limits.TimeBudget * 2 }, ct);
        var objects = new List<byte[]>();              // new object n = index + 1 (1-based); slots 1 and 2 are the catalog and page tree
        objects.Add([]); objects.Add([]);
        var pageNums = new List<int>();
        var perFile = new List<int>();
        var dropped = false;
        long size = 0;
        foreach (var bytes in inputs)
        {
            var (pdf, pages) = PdfTextExtractor.OpenPages(bytes, budget);
            if (pageNums.Count + pages.Count > limits.MaxPdfPages) throw new DocumentRejectedException("too_large", $"Together the PDFs have more than {limits.MaxPdfPages} pages.");
            var map = new Dictionary<int, int>();
            var queue = new Queue<int>();
            int Map(int src)
            {
                if (map.TryGetValue(src, out var n)) return n;
                if (!pdf.Exists(src)) throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a page refers to a part that is missing).");
                objects.Add([]);
                n = objects.Count;
                if (n > limits.MaxPdfObjects) throw new DocumentRejectedException("too_large", "The PDFs have far more parts than normal documents, so I stopped.");
                map[src] = n; queue.Enqueue(src);
                return n;
            }
            // each page's own object number maps to its copy (annotations that point at their page stay correct)
            var slots = new List<int>();
            foreach (var (_, num) in pages)
            {
                objects.Add([]);
                slots.Add(objects.Count);
                if (num >= 0) map.TryAdd(num, objects.Count);
            }
            for (var pi = 0; pi < pages.Count; pi++)
            {
                var page = pages[pi].Page;
                budget.Check();
                var copy = new PdfTextExtractor.PdfDict();
                foreach (var (k, v) in page)
                    if (!DroppedPageKeys.Contains(k)) copy[k] = v;
                    else if (k != "Parent") dropped = true;
                copy["Parent"] = new PdfTextExtractor.PdfRef(2, 0);
                var sb = new StringBuilder();
                Write(sb, copy, Map);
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
                        case PdfTextExtractor.PdfStream s:
                            stream = pdf.StreamBytes(s);
                            var d = new PdfTextExtractor.PdfDict();
                            foreach (var (k, v) in s.Dict) if (k != "Length") d[k] = v;
                            d["Length"] = (double)stream.Length;
                            Write(body, d, Map);
                            break;
                        case null when !pdf.Exists(src):
                            throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a part is missing).");
                        case null:
                            // a present object that doesn't parse: damaged, unless it really is the null object
                            throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (a part couldn't be read).");
                        default:
                            Write(body, obj, Map);
                            break;
                    }
                    var head = Encoding.Latin1.GetBytes(body.ToString());
                    var full = stream is null ? head : [.. head, .. "\nstream\n"u8, .. stream, .. "\nendstream"u8];
                    objects[map[src] - 1] = full;
                    if ((size += full.Length) > MaxOutputBytes) throw new DocumentRejectedException("too_large", "The combined PDF would be too large.");
                }
            }
            perFile.Add(pages.Count);
        }
        objects[0] = Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>");
        objects[1] = Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", pageNums.Select(n => n.ToString(Inv) + " 0 R"))}] /Count {pageNums.Count.ToString(Inv)} >>");
        using var ms = new MemoryStream();
        ms.Write("%PDF-1.7\n%âãÏÓ\n"u8.Length > 0 ? Encoding.Latin1.GetBytes("%PDF-1.7\n%âãÏÓ\n") : []);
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
        return new Result(ms.ToArray(), pageNums.Count, perFile, dropped);
    }

    /// <summary>Serializes a parsed value; references are renumbered through <paramref name="map"/>.</summary>
    private static void Write(StringBuilder sb, object? v, Func<int, int> map, int depth = 0)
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
            case PdfTextExtractor.PdfRef r: sb.Append(map(r.Num).ToString(Inv)).Append(" 0 R"); break;
            case List<object?> list:
                sb.Append('[');
                for (var i = 0; i < list.Count; i++) { if (i > 0) sb.Append(' '); Write(sb, list[i], map, depth + 1); }
                sb.Append(']');
                break;
            case PdfTextExtractor.PdfDict dict:
                sb.Append("<<");
                foreach (var (k, val) in dict) { sb.Append(' '); Write(sb, new PdfTextExtractor.PdfName(k), map, depth + 1); sb.Append(' '); Write(sb, val, map, depth + 1); }
                sb.Append(" >>");
                break;
            default:
                // an operator or anything else where a value belongs: the source is damaged
                throw new DocumentRejectedException("corrupt", "One of the PDFs is damaged (unexpected content in an object).");
        }
    }
}
