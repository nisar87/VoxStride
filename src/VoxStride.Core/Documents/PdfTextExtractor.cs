using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace VoxStride.Core.Documents;

/// <summary>
/// A bounded, conservative PDF text extractor written on the .NET base library (no PDF package is available offline).
/// Supported: classic and compressed object storage (object streams), the page tree with inherited resources, content
/// streams that are uncompressed or Flate/ASCIIHex/ASCII85 encoded, Form XObjects (3 levels), and fonts whose text can be
/// mapped to Unicode (ToUnicode maps; WinAnsi, MacRoman and Standard encodings with Differences).
/// Not supported, and reported per page as partial or no_text instead of guessed: encrypted files (refused), other
/// stream filters, composite fonts without a ToUnicode map, scanned pages (no OCR), form-field and annotation text.
/// Reading order follows the content stream; layout spacing is approximate.
/// </summary>
public sealed class PdfTextExtractor
{
    private readonly byte[] _b;
    private readonly ReadBudget _budget;
    private readonly Dictionary<int, int> _offsets = new();
    private readonly Dictionary<int, object?> _cache = new();
    private readonly Dictionary<int, (int Stream, int Index)> _inStreams = new();
    private bool _objStmsLoaded;
    private int _resolveDepth;

    private PdfTextExtractor(byte[] bytes, ReadBudget budget) { _b = bytes; _budget = budget; }

    // ------------------------------------------------------------ object model
    internal sealed record PdfName(string Value) { public override string ToString() => "/" + Value; }
    internal sealed record PdfRef(int Num, int Gen);
    internal sealed record PdfOp(string Value);
    internal sealed class PdfDict : Dictionary<string, object?> { public PdfDict() : base(StringComparer.Ordinal) { } }
    internal sealed record PdfStream(PdfDict Dict, int Start, int Length, byte[]? Inline = null);

    public static void Extract(byte[] bytes, DocumentExtract x, ReadBudget budget)
    {
        if (bytes.Length > budget.Limits.MaxFileBytes) throw new DocumentRejectedException("too_large", "The file is larger than I read safely.");
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        if (!head.Contains("%PDF-", StringComparison.Ordinal)) throw new DocumentRejectedException("corrupt", "The file isn't a valid PDF.");
        new PdfTextExtractor(bytes, budget).Run(x);
    }

    private void Run(DocumentExtract x)
    {
        IndexObjects();
        if (_offsets.Count == 0) throw new DocumentRejectedException("corrupt", "The PDF is damaged (no objects could be found).");
        var trailers = Trailers();
        if (trailers.Any(t => t.ContainsKey("Encrypt")))
            throw new DocumentRejectedException("encrypted", "The PDF is password-protected or encrypted, so I can't read its text. Open it, save an unprotected copy, and ask again.");
        var root = trailers.Select(t => Resolve(t.GetValueOrDefault("Root")) as PdfDict).FirstOrDefault(r => r is not null)
                   ?? FindCatalog() ?? throw new DocumentRejectedException("corrupt", "The PDF is damaged (its page catalogue is missing).");
        var pages = new List<(PdfDict Page, PdfDict? Resources)>();
        CollectPages(Resolve(root.GetValueOrDefault("Pages")) as PdfDict, null, pages, 0, new HashSet<PdfDict>(ReferenceEqualityComparer.Instance), x);
        if (pages.Count == 0) throw new DocumentRejectedException("corrupt", "The PDF has no readable pages.");
        var n = 0;
        foreach (var (page, res) in pages)
        {
            n++;
            _budget.Check();
            var st = new PageState();
            try
            {
                var content = PageContent(page, st);
                if (content is not null) Interpret(content, res, st, 0);
            }
            catch (DocumentRejectedException) { throw; }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidCastException)
            {
                st.Problems.Add("part of this page couldn't be parsed");
            }
            var text = Tidy(st.Text.ToString());
            if (HasAnnotations(page)) st.Notes.Add("form fields and comments on this page aren't included");
            PageStatus status;
            if (text.Length == 0)
            {
                var images = st.ImageCount > 0;
                if (images) x.Flags.Add("scanned-pages");
                status = new PageStatus(n, "no_text", st.Problems.Count > 0 ? string.Join("; ", st.Problems.Distinct()) : images ? "no text layer: probably a scanned or image-only page (no OCR was done)" : "no text on this page");
            }
            else status = st.Problems.Count > 0 ? new PageStatus(n, "partial", string.Join("; ", st.Problems.Distinct())) : new PageStatus(n, "complete");
            x.Pages.Add(status);
            if (status.Status != "complete" && !(status.Status == "no_text" && st.Problems.Count == 0 && st.ImageCount == 0)) x.Complete = false;
            if (text.Length > 0) x.Add(new DocBlock($"page {n}", "page-text", text), _budget);
            foreach (var note in st.Notes.Distinct()) x.Warn($"Page {n}: {note}.");
        }
        var partial = x.Pages.Where(p => p.Status == "partial").Select(p => p.Page).ToList();
        var noText = x.Pages.Where(p => p.Status == "no_text").Select(p => p.Page).ToList();
        if (partial.Count > 0) x.Warn($"Some text couldn't be decoded on page(s) {Pages(partial)}; that text is missing.");
        if (noText.Count > 0) x.Warn($"No readable text on page(s) {Pages(noText)}" + (x.Flags.Contains("scanned-pages") ? " (they look scanned; no OCR was done)." : "."));
        x.Warn("PDF text was read by VoxStride's built-in reader: reading order and spacing may differ from the printed layout.");
    }

    private static string Pages(List<int> p) => p.Count <= 12 ? string.Join(", ", p) : string.Join(", ", p.Take(12)) + $" and {p.Count - 12} more";

    private sealed class PageState
    {
        public StringBuilder Text { get; } = new();
        public List<string> Problems { get; } = [];
        public List<string> Notes { get; } = [];
        public int ImageCount;
        public double? LastY;
    }

    // ------------------------------------------------------------ object index
    private static bool IsWs(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32;
    private static bool IsDelim(byte c) => c is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
    private static bool IsDigit(byte c) => c is >= (byte)'0' and <= (byte)'9';

    /// <summary>Finds every "n g obj" in file order (later definitions from incremental updates win).</summary>
    private void IndexObjects()
    {
        var b = _b;
        for (var i = 0; i + 3 <= b.Length; i++)
        {
            if (b[i] != 'o' || b[i + 1] != 'b' || b[i + 2] != 'j') continue;
            if (i + 3 < b.Length && !IsWs(b[i + 3]) && !IsDelim(b[i + 3])) continue;
            if ((i & 0xFFFF) == 0) _budget.Check();
            var j = i - 1;
            if (j < 0 || !IsWs(b[j])) continue;
            while (j >= 0 && IsWs(b[j])) j--;
            var genEnd = j;
            while (j >= 0 && IsDigit(b[j])) j--;
            if (j == genEnd || j < 0 || !IsWs(b[j])) continue;
            while (j >= 0 && IsWs(b[j])) j--;
            var numEnd = j;
            while (j >= 0 && IsDigit(b[j])) j--;
            if (j == numEnd || numEnd - j > 9) continue;
            if (j >= 0 && !IsWs(b[j]) && !IsDelim(b[j]) && b[j] != '>') continue;
            var num = int.Parse(Encoding.ASCII.GetString(b, j + 1, numEnd - j), CultureInfo.InvariantCulture);
            _offsets[num] = i + 3;
            if (_offsets.Count > _budget.Limits.MaxPdfObjects) throw new DocumentRejectedException("too_large", "The PDF has far more objects than a normal document, so I stopped.");
        }
    }

    private List<PdfDict> Trailers()
    {
        var list = new List<PdfDict>();
        var marker = "trailer"u8;
        var span = _b.AsSpan();
        var pos = 0;
        while (true)
        {
            var k = span[pos..].IndexOf(marker);
            if (k < 0) break;
            var p = new Parser(this, pos + k + marker.Length);
            if (p.Value(0) is PdfDict d) list.Add(d);
            pos += k + marker.Length;
        }
        // cross-reference streams carry the trailer keys in their own dictionary
        foreach (var num in _offsets.Keys.ToList())
            if (Get(num) is PdfStream s && s.Dict.GetValueOrDefault("Type") is PdfName { Value: "XRef" }) list.Add(s.Dict);
        list.Reverse(); // last update first
        return list;
    }

    private PdfDict? FindCatalog()
    {
        foreach (var num in _offsets.Keys)
            if (Get(num) is PdfDict d && d.GetValueOrDefault("Type") is PdfName { Value: "Catalog" }) return d;
        return null;
    }

    internal object? Get(int num)
    {
        if (_cache.TryGetValue(num, out var cached)) return cached;
        object? v = null;
        if (_offsets.TryGetValue(num, out var off))
        {
            _cache[num] = null; // cycle guard
            var p = new Parser(this, off);
            v = p.Value(0);
            if (v is PdfDict d && p.TryStream(d) is { } s) v = s;
        }
        else
        {
            LoadObjectStreams();
            if (_inStreams.TryGetValue(num, out var at)) v = FromObjectStream(at.Stream, at.Index);
        }
        _cache[num] = v;
        return v;
    }

    private void LoadObjectStreams()
    {
        if (_objStmsLoaded) return;
        _objStmsLoaded = true;
        foreach (var num in _offsets.Keys.ToList())
            if (Get(num) is PdfStream s && s.Dict.GetValueOrDefault("Type") is PdfName { Value: "ObjStm" } && ObjStm(num) is { } e)
                for (var i = 0; i < e.Nums.Count; i++)
                    if (!_offsets.ContainsKey(e.Nums[i])) _inStreams.TryAdd(e.Nums[i], (num, i));
    }

    private readonly Dictionary<int, (byte[] Data, int First, List<int> Nums, List<int> Offsets)?> _objStmCache = new();

    /// <summary>A compressed object stream, decoded and indexed once (decoding it again for every object inside would
    /// multiply the decompressed byte count and trip the zip-bomb budget on normal files).</summary>
    private (byte[] Data, int First, List<int> Nums, List<int> Offsets)? ObjStm(int streamNum)
    {
        if (_objStmCache.TryGetValue(streamNum, out var entry)) return entry;
        entry = null;
        if (Get(streamNum) is PdfStream s && Decode(s, out var data, out _) && data is not null)
        {
            var n = Math.Min(AsInt(s.Dict.GetValueOrDefault("N")), 100_000);
            var p = new Parser(this, 0, data);
            var nums = new List<int>(); var offsets = new List<int>();
            try
            {
                for (var i = 0; i < n; i++)
                {
                    if (p.Value(0) is not double objNum || p.Value(0) is not double off) break;
                    nums.Add((int)objNum); offsets.Add((int)off);
                }
            }
            catch (FormatException) { }
            entry = (data, AsInt(s.Dict.GetValueOrDefault("First")), nums, offsets);
        }
        _objStmCache[streamNum] = entry;
        return entry;
    }

    private object? FromObjectStream(int streamNum, int index)
    {
        if (ObjStm(streamNum) is not { } e || index >= e.Offsets.Count || e.Offsets[index] < 0 || e.First + e.Offsets[index] >= e.Data.Length) return null;
        return new Parser(this, e.First + e.Offsets[index], e.Data).Value(0);
    }

    internal object? Resolve(object? v)
    {
        if (v is not PdfRef r) return v;
        if (++_resolveDepth > 32) { _resolveDepth--; return null; }
        try { return Resolve(Get(r.Num)); }
        finally { _resolveDepth--; }
    }

    private static int AsInt(object? v) => v is double d && d is >= int.MinValue and <= int.MaxValue ? (int)d : 0;

    // ------------------------------------------------------------ pages and streams
    private void CollectPages(PdfDict? node, PdfDict? inherited, List<(PdfDict, PdfDict?)> pages, int depth, HashSet<PdfDict> seen, DocumentExtract x)
    {
        if (node is null || depth > 64 || !seen.Add(node)) return;
        _budget.Check();
        var res = Resolve(node.GetValueOrDefault("Resources")) as PdfDict ?? inherited;
        if (Resolve(node.GetValueOrDefault("Kids")) is List<object?> kids)
        {
            foreach (var k in kids) CollectPages(Resolve(k) as PdfDict, res, pages, depth + 1, seen, x);
            return;
        }
        if (pages.Count >= _budget.Limits.MaxPdfPages)
        {
            if (!x.Truncated) x.Warn($"The PDF has more than {_budget.Limits.MaxPdfPages} pages; only the first {_budget.Limits.MaxPdfPages} were read.");
            x.Truncated = true; x.Complete = false;
            return;
        }
        pages.Add((node, res));
    }

    private bool HasAnnotations(PdfDict page) =>
        Resolve(page.GetValueOrDefault("Annots")) is List<object?> a && a.Select(Resolve).OfType<PdfDict>()
            .Any(d => d.GetValueOrDefault("Subtype") is PdfName { Value: "Widget" or "FreeText" or "Text" });

    private byte[]? PageContent(PdfDict page, PageState st)
    {
        var c = page.GetValueOrDefault("Contents");
        var parts = Resolve(c) is List<object?> list ? list : [c];
        using var ms = new MemoryStream();
        foreach (var part in parts)
        {
            if (Resolve(part) is not PdfStream s) continue;
            if (!Decode(s, out var data, out var why)) { st.Problems.Add(why); continue; }
            ms.Write(data!);
            ms.WriteByte((byte)'\n');
        }
        return ms.Length == 0 ? null : ms.ToArray();
    }

    internal byte[] Raw(PdfStream s) => s.Inline ?? _b.AsSpan(s.Start, s.Length).ToArray();

    /// <summary>Decodes a stream's filters with a real output cap. False with a reason for unsupported filters.</summary>
    internal bool Decode(PdfStream s, out byte[]? data, out string why)
    {
        why = ""; data = Raw(s);
        var f = Resolve(s.Dict.GetValueOrDefault("Filter"));
        var filters = f is List<object?> l ? l.Select(Resolve).OfType<PdfName>().Select(n => n.Value).ToList() : f is PdfName n1 ? [n1.Value] : [];
        var parms = Resolve(s.Dict.GetValueOrDefault("DecodeParms"));
        foreach (var name in filters)
        {
            switch (name)
            {
                case "FlateDecode" or "Fl":
                    if ((parms is PdfDict pd && AsInt(Resolve(pd.GetValueOrDefault("Predictor"))) > 1) || (parms is List<object?> pl && pl.Select(Resolve).OfType<PdfDict>().Any(d => AsInt(Resolve(d.GetValueOrDefault("Predictor"))) > 1)))
                    { why = "a compressed part uses a predictor this reader doesn't support"; data = null; return false; }
                    data = Inflate(data!);
                    if (data is null) { why = "a compressed part is damaged"; return false; }
                    break;
                case "ASCIIHexDecode" or "AHx": data = AsciiHex(data!); break;
                case "ASCII85Decode" or "A85": data = Ascii85(data!); if (data is null) { why = "an encoded part is damaged"; return false; } break;
                default: why = $"a part uses the {name} encoding, which this reader doesn't support"; data = null; return false;
            }
        }
        return true;
    }

    private byte[]? Inflate(byte[] input)
    {
        var limit = Math.Min(_budget.Limits.MaxPartBytes, Math.Max(1L << 20, (long)input.Length * _budget.Limits.MaxCompressionRatio));
        try
        {
            // zlib header (78 xx) normally; some writers emit raw deflate
            Stream z = input.Length > 2 && input[0] == 0x78 ? new ZLibStream(new MemoryStream(input), CompressionMode.Decompress) : new DeflateStream(new MemoryStream(input), CompressionMode.Decompress);
            using (z)
            {
                using var ms = new MemoryStream();
                var buf = new byte[65536];
                long total = 0;
                int n;
                try
                {
                    while ((n = z.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += n;
                        if (total > limit) throw new DocumentRejectedException("zip_bomb", "A part of this PDF expands to far more data than normal, so I stopped reading it.");
                        _budget.Count(n);
                        ms.Write(buf, 0, n);
                    }
                }
                catch (InvalidDataException) when (ms.Length > 0) { /* truncated tail: keep what decoded */ }
                return ms.ToArray();
            }
        }
        catch (InvalidDataException) { return null; }
    }

    private static byte[] AsciiHex(byte[] d)
    {
        var o = new List<byte>(d.Length / 2);
        int hi = -1;
        foreach (var c in d)
        {
            if (c == '>') break;
            var v = HexVal(c);
            if (v < 0) continue;
            if (hi < 0) hi = v; else { o.Add((byte)(hi * 16 + v)); hi = -1; }
        }
        if (hi >= 0) o.Add((byte)(hi * 16));
        return o.ToArray();
    }

    internal static int HexVal(int c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;

    private static byte[]? Ascii85(byte[] d)
    {
        var o = new List<byte>(d.Length);
        var group = new int[5]; var n = 0;
        for (var i = 0; i < d.Length; i++)
        {
            var c = d[i];
            if (c == '~') break;
            if (IsWs(c)) continue;
            if (c == 'z' && n == 0) { o.AddRange([0, 0, 0, 0]); continue; }
            if (c < '!' || c > 'u') return null;
            group[n++] = c - '!';
            if (n == 5) { Emit(group, 4, o); n = 0; }
        }
        if (n > 0) { for (var k = n; k < 5; k++) group[k] = 84; Emit(group, n - 1, o); }
        return o.ToArray();
    }

    private static void Emit(int[] g, int count, List<byte> o)
    {
        long v = 0;
        foreach (var x in g) v = v * 85 + x;
        for (var k = 0; k < count; k++) o.Add((byte)(v >> (24 - 8 * k)));
    }

    // ------------------------------------------------------------ content interpretation
    private void Interpret(byte[] content, PdfDict? res, PageState st, int depth)
    {
        var fonts = Resolve(res?.GetValueOrDefault("Font")) as PdfDict;
        var xobjects = Resolve(res?.GetValueOrDefault("XObject")) as PdfDict;
        var p = new Parser(this, 0, content) { Content = true };
        var ops = new List<object?>();
        FontDecoder? font = null;
        var decoders = new Dictionary<string, FontDecoder>(StringComparer.Ordinal);
        var count = 0;
        while (true)
        {
            if ((++count & 0x3FF) == 0) _budget.Check();
            var t = p.Value(0, eofOk: true);
            if (t is Parser.Eof) break;
            if (t is not PdfOp op) { if (ops.Count < 64) ops.Add(t); continue; }
            switch (op.Value)
            {
                case "BT": st.LastY = null; break;
                case "Tf":
                    if (ops.Count >= 2 && ops[^2] is PdfName fn)
                    {
                        if (!decoders.TryGetValue(fn.Value, out font))
                        {
                            font = new FontDecoder(this, Resolve(fonts?.GetValueOrDefault(fn.Value)) as PdfDict);
                            decoders[fn.Value] = font;
                        }
                    }
                    break;
                case "Tj": Show(ops.LastOrDefault(), font, st); break;
                case "'": Line(st); Show(ops.LastOrDefault(), font, st); break;
                case "\"": Line(st); Show(ops.LastOrDefault(), font, st); break;
                case "TJ":
                    if (ops.LastOrDefault() is List<object?> arr)
                        foreach (var e in arr)
                        {
                            if (e is double gap) { if (gap < -200 && st.Text.Length > 0 && st.Text[^1] != ' ' && st.Text[^1] != '\n') st.Text.Append(' '); }
                            else Show(e, font, st);
                        }
                    break;
                case "T*": Line(st); break;
                case "Td" or "TD":
                    if (ops.Count >= 2 && ops[^1] is double ty && ops[^2] is double tx)
                    {
                        if (Math.Abs(ty) > 0.01) Line(st);
                        else if (tx > 0.01) Space(st);
                    }
                    break;
                case "Tm":
                    if (ops.Count >= 6 && ops[^1] is double y)
                    {
                        if (st.LastY is { } ly && Math.Abs(ly - y) > 0.5) Line(st); else if (st.LastY is not null) Space(st);
                        st.LastY = y;
                    }
                    break;
                case "ET": Space(st); break;
                case "Do":
                    if (ops.LastOrDefault() is PdfName xn && Resolve(xobjects?.GetValueOrDefault(xn.Value)) is PdfStream xs)
                    {
                        var sub = (Resolve(xs.Dict.GetValueOrDefault("Subtype")) as PdfName)?.Value;
                        if (sub == "Image") st.ImageCount++;
                        else if (sub == "Form")
                        {
                            if (depth >= 3) st.Problems.Add("text nested too deeply in the page wasn't read");
                            else if (Decode(xs, out var form, out var why) && form is not null) Interpret(form, Resolve(xs.Dict.GetValueOrDefault("Resources")) as PdfDict ?? res, st, depth + 1);
                            else st.Problems.Add(why);
                        }
                    }
                    break;
                case "BI": p.SkipInlineImage(); st.ImageCount++; break;
            }
            ops.Clear();
        }
    }

    private static void Line(PageState st) { if (st.Text.Length > 0 && st.Text[^1] != '\n') st.Text.Append('\n'); }
    private static void Space(PageState st) { if (st.Text.Length > 0 && st.Text[^1] is not (' ' or '\n')) st.Text.Append(' '); }

    private static void Show(object? s, FontDecoder? font, PageState st)
    {
        if (s is not byte[] bytes) return;
        if (font is null) { st.Problems.Add("text without a font"); return; }
        var text = font.Decode(bytes, out var ok);
        if (!ok) st.Problems.Add(font.Problem);
        st.Text.Append(text);
    }

    private static string Tidy(string s)
    {
        var lines = s.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        return string.Join("\n", lines.Where(l => l.Length > 0)).Trim();
    }

    // ------------------------------------------------------------ fonts
    private sealed class FontDecoder
    {
        private readonly Dictionary<uint, string>? _toUnicode;
        private readonly List<(uint Lo, uint Hi, int Len)> _codespace = [];
        private readonly string?[] _simple = new string?[256];
        private readonly bool _composite;
        private readonly bool _usable;
        public string Problem { get; } = "";

        public FontDecoder(PdfTextExtractor pdf, PdfDict? font)
        {
            if (font is null) { Problem = "text in a font the page doesn't define"; return; }
            var sub = (pdf.Resolve(font.GetValueOrDefault("Subtype")) as PdfName)?.Value;
            _composite = sub == "Type0";
            if (pdf.Resolve(font.GetValueOrDefault("ToUnicode")) is PdfStream tu && pdf.Decode(tu, out var cmap, out _) && cmap is not null)
                _toUnicode = ParseCMap(cmap, _codespace);
            if (_composite)
            {
                _usable = _toUnicode is { Count: > 0 };
                Problem = "text in a font without a character map (it can't be turned into letters reliably)";
                if (_codespace.Count == 0) _codespace.Add((0, 0xFFFF, 2));
                return;
            }
            // simple font: base encoding, then Differences, then ToUnicode overrides
            var enc = pdf.Resolve(font.GetValueOrDefault("Encoding"));
            var baseName = enc is PdfName en ? en.Value : enc is PdfDict ed && pdf.Resolve(ed.GetValueOrDefault("BaseEncoding")) is PdfName bn ? bn.Value : "StandardEncoding";
            for (var i = 0; i < 256; i++) _simple[i] = BaseChar(baseName, i);
            if (enc is PdfDict d && pdf.Resolve(d.GetValueOrDefault("Differences")) is List<object?> diffs)
            {
                var code = 0;
                foreach (var item in diffs.Select(pdf.Resolve))
                {
                    if (item is double c) code = (int)c;
                    else if (item is PdfName g && code is >= 0 and < 256) _simple[code++] = Glyph(g.Value);
                }
            }
            if (_toUnicode is not null) foreach (var (k, v) in _toUnicode) if (k < 256) _simple[k] = v;
            _usable = true;
            Problem = "some characters use symbols this reader can't map to letters";
        }

        public string Decode(byte[] bytes, out bool ok)
        {
            ok = _usable;
            if (!_usable) return "";
            var sb = new StringBuilder();
            if (!_composite && (_codespace.Count == 0 || _codespace.All(c => c.Len == 1)))
            {
                foreach (var b in bytes)
                {
                    var s = _simple[b];
                    if (s is null) { ok = false; continue; }
                    sb.Append(s);
                }
                return sb.ToString();
            }
            var i = 0;
            while (i < bytes.Length)
            {
                var len = 0; uint code = 0;
                foreach (var (lo, hi, l) in _codespace)
                {
                    if (i + l > bytes.Length) continue;
                    uint c = 0;
                    for (var k = 0; k < l; k++) c = (c << 8) | bytes[i + k];
                    if (c >= lo && c <= hi) { len = l; code = c; break; }
                }
                if (len == 0) { len = 1; code = bytes[i]; }
                i += len;
                if (_toUnicode is not null && _toUnicode.TryGetValue(code, out var u)) sb.Append(u);
                else if (!_composite && code < 256 && _simple[code] is { } s) sb.Append(s);
                else ok = false;
            }
            return sb.ToString();
        }

        private static Dictionary<uint, string> ParseCMap(byte[] data, List<(uint, uint, int)> codespace)
        {
            var map = new Dictionary<uint, string>();
            var text = Encoding.Latin1.GetString(data);
            var tokens = Tokens(text);
            for (var i = 0; i < tokens.Count; i++)
            {
                switch (tokens[i])
                {
                    case "begincodespacerange":
                        for (i++; i + 1 < tokens.Count && tokens[i] != "endcodespacerange"; i += 2)
                            if (Hex(tokens[i], out var lo, out var len) && Hex(tokens[i + 1], out var hi, out _)) codespace.Add((lo, hi, len));
                        break;
                    case "beginbfchar":
                        for (i++; i + 1 < tokens.Count && tokens[i] != "endbfchar"; i += 2)
                            if (Hex(tokens[i], out var src, out _)) map[src] = Utf16(tokens[i + 1]);
                        break;
                    case "beginbfrange":
                        for (i++; i + 2 < tokens.Count && tokens[i] != "endbfrange";)
                        {
                            if (!Hex(tokens[i], out var lo, out _) || !Hex(tokens[i + 1], out var hi, out _) || hi < lo || hi - lo > 65_535) { i += 3; continue; }
                            if (tokens[i + 2] == "[")
                            {
                                var j = i + 3; var c = lo;
                                while (j < tokens.Count && tokens[j] != "]") { if (c <= hi) map[c++] = Utf16(tokens[j]); j++; }
                                i = j + 1;
                            }
                            else
                            {
                                var dst = Utf16(tokens[i + 2]);
                                for (var c = lo; c <= hi; c++)
                                {
                                    if (dst.Length == 0) break;
                                    map[c] = dst[..^1] + (char)(dst[^1] + (c - lo));
                                }
                                i += 3;
                            }
                        }
                        break;
                }
                if (map.Count > 200_000) break;
            }
            return map;
        }

        private static List<string> Tokens(string s)
        {
            var list = new List<string>();
            var i = 0;
            while (i < s.Length)
            {
                var c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '%') { while (i < s.Length && s[i] is not ('\n' or '\r')) i++; continue; }
                if (c == '<') { var e = s.IndexOf('>', i); if (e < 0) break; list.Add(s[i..(e + 1)]); i = e + 1; continue; }
                if (c is '[' or ']') { list.Add(c.ToString()); i++; continue; }
                var st = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('<' or '[' or ']' or '%')) i++;
                list.Add(s[st..i]);
            }
            return list;
        }

        private static bool Hex(string t, out uint v, out int len)
        {
            v = 0; len = 0;
            if (t.Length < 3 || t[0] != '<' || t[^1] != '>') return false;
            var h = t[1..^1].Replace(" ", "", StringComparison.Ordinal);
            if (h.Length == 0 || h.Length > 8) return false;
            len = (h.Length + 1) / 2;
            return uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        }

        private static string Utf16(string t)
        {
            if (t.Length < 2 || t[0] != '<') return "";
            var h = t[1..^1].Replace(" ", "", StringComparison.Ordinal);
            if (h.Length % 4 == 2) h = "00" + h;
            var sb = new StringBuilder();
            for (var i = 0; i + 4 <= h.Length; i += 4)
                if (ushort.TryParse(h.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u)) sb.Append((char)u);
            return sb.ToString();
        }

        private static readonly string?[] WinAnsiHigh =
        [
            "€", null, "‚", "ƒ", "„", "…", "†", "‡", "ˆ", "‰", "Š", "‹", "Œ", null, "Ž", null,
            null, "‘", "’", "“", "”", "•", "–", "—", "˜", "™", "š", "›", "œ", null, "ž", "Ÿ",
        ];

        private static string? BaseChar(string encoding, int code)
        {
            if (code < 32) return code is 9 or 10 or 13 ? " " : null;
            if (encoding == "MacRomanEncoding" && code >= 128) return MacRoman(code);
            if (code < 127) return encoding == "StandardEncoding" && code == 39 ? "’" : encoding == "StandardEncoding" && code == 96 ? "‘" : ((char)code).ToString();
            if (code is >= 128 and < 160) return encoding == "WinAnsiEncoding" ? WinAnsiHigh[code - 128] : null;
            if (code == 127) return null;
            return encoding is "WinAnsiEncoding" or "PDFDocEncoding" ? ((char)code).ToString() : null;
        }

        private static string? MacRoman(int code)
        {
            const string high = "ÄÅÇÉÑÖÜáàâäãåçéèêëíìîïñóòôöõúùûü†°¢£§•¶ß®©™´¨≠ÆØ∞±≤≥¥µ∂∑∏π∫ªºΩæø¿¡¬√ƒ≈∆«»… ÀÃÕŒœ–—“”‘’÷◊ÿŸ⁄€‹›ﬁﬂ‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";
            return code - 128 < high.Length ? high[code - 128].ToString() : null;
        }

        private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
        {
            ["space"] = " ", ["exclam"] = "!", ["quotedbl"] = "\"", ["numbersign"] = "#", ["dollar"] = "$", ["percent"] = "%", ["ampersand"] = "&",
            ["quotesingle"] = "'", ["parenleft"] = "(", ["parenright"] = ")", ["asterisk"] = "*", ["plus"] = "+", ["comma"] = ",", ["hyphen"] = "-",
            ["period"] = ".", ["slash"] = "/", ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5",
            ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["colon"] = ":", ["semicolon"] = ";", ["less"] = "<", ["equal"] = "=",
            ["greater"] = ">", ["question"] = "?", ["at"] = "@", ["bracketleft"] = "[", ["backslash"] = "\\", ["bracketright"] = "]",
            ["asciicircum"] = "^", ["underscore"] = "_", ["grave"] = "`", ["braceleft"] = "{", ["bar"] = "|", ["braceright"] = "}", ["asciitilde"] = "~",
            ["bullet"] = "•", ["endash"] = "–", ["emdash"] = "—", ["quoteleft"] = "‘", ["quoteright"] = "’", ["quotedblleft"] = "“", ["quotedblright"] = "”",
            ["ellipsis"] = "…", ["fi"] = "fi", ["fl"] = "fl", ["ff"] = "ff", ["ffi"] = "ffi", ["Euro"] = "€", ["sterling"] = "£", ["copyright"] = "©",
            ["registered"] = "®", ["degree"] = "°", ["trademark"] = "™", ["minus"] = "−", ["multiply"] = "×", ["divide"] = "÷", ["section"] = "§",
            ["eacute"] = "é", ["egrave"] = "è", ["ecircumflex"] = "ê", ["agrave"] = "à", ["aacute"] = "á", ["ccedilla"] = "ç", ["udieresis"] = "ü",
            ["odieresis"] = "ö", ["adieresis"] = "ä", ["germandbls"] = "ß", ["ntilde"] = "ñ", ["Eacute"] = "É", ["nbspace"] = " ", ["periodcentered"] = "·",
        };

        private static string? Glyph(string name)
        {
            if (Names.TryGetValue(name, out var s)) return s;
            if (name.Length == 1 && char.IsLetter(name[0])) return name;
            if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length == 7 && ushort.TryParse(name.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u)) return ((char)u).ToString();
            if (name.StartsWith('u') && name.Length is 5 or 6 && int.TryParse(name.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cp) && cp < 0x110000) return char.ConvertFromUtf32(cp);
            return null;
        }
    }

    // ------------------------------------------------------------ lexer / parser
    internal sealed class Parser(PdfTextExtractor pdf, int pos, byte[]? data = null)
    {
        internal sealed class Eof { public static readonly Eof Value = new(); }
        private readonly byte[] _d = data ?? pdf._b;
        private int _p = pos;
        public bool Content { get; init; }

        private void Ws()
        {
            while (_p < _d.Length)
            {
                if (IsWs(_d[_p])) { _p++; continue; }
                if (_d[_p] == '%') { while (_p < _d.Length && _d[_p] is not ((byte)'\n' or (byte)'\r')) _p++; continue; }
                break;
            }
        }

        public object? Value(int depth, bool eofOk = false)
        {
            if (depth > 64) throw new FormatException("nesting");
            Ws();
            if (_p >= _d.Length) return eofOk ? Eof.Value : throw new FormatException("eof");
            var c = _d[_p];
            switch (c)
            {
                case (byte)'/': return new PdfName(Name());
                case (byte)'(': return Literal();
                case (byte)'<':
                    if (_p + 1 < _d.Length && _d[_p + 1] == '<') { _p += 2; return Dict(depth); }
                    return HexString();
                case (byte)'[':
                    {
                        _p++;
                        var list = new List<object?>();
                        while (true)
                        {
                            Ws();
                            if (_p >= _d.Length) throw new FormatException("eof in array");
                            if (_d[_p] == ']') { _p++; return list; }
                            var v = Value(depth + 1);
                            if (v is PdfOp { Value: "R" } && list.Count >= 2 && list[^1] is double g && list[^2] is double n)
                            { list.RemoveRange(list.Count - 2, 2); list.Add(new PdfRef((int)n, (int)g)); continue; }
                            list.Add(v);
                            if (list.Count > 1_000_000) throw new FormatException("array too large");
                        }
                    }
                case (byte)'>' or (byte)']' or (byte)')' or (byte)'{' or (byte)'}':
                    _p++;
                    return new PdfOp(((char)c).ToString());
            }
            if (IsDigit(c) || c is (byte)'+' or (byte)'-' or (byte)'.')
            {
                var start = _p++;
                while (_p < _d.Length && (IsDigit(_d[_p]) || _d[_p] == '.')) _p++;
                var s = Encoding.ASCII.GetString(_d, start, _p - start);
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) num = 0;
                if (!Content && s.All(char.IsDigit))
                {
                    // "n g R" reference?
                    var save = _p;
                    Ws();
                    var gs = _p;
                    while (_p < _d.Length && IsDigit(_d[_p])) _p++;
                    if (_p > gs && _p - gs < 7)
                    {
                        var gen = int.Parse(Encoding.ASCII.GetString(_d, gs, _p - gs), CultureInfo.InvariantCulture);
                        Ws();
                        if (_p < _d.Length && _d[_p] == 'R' && (_p + 1 >= _d.Length || IsWs(_d[_p + 1]) || IsDelim(_d[_p + 1])) && num <= int.MaxValue)
                        { _p++; return new PdfRef((int)num, gen); }
                    }
                    _p = save;
                }
                return num;
            }
            var ks = _p;
            while (_p < _d.Length && !IsWs(_d[_p]) && !IsDelim(_d[_p]) && _d[_p] is not ((byte)']' or (byte)'[')) _p++;
            if (_p == ks) { _p++; return new PdfOp(((char)c).ToString()); }
            var word = Encoding.Latin1.GetString(_d, ks, _p - ks);
            return word switch { "true" => true, "false" => false, "null" => null, _ => new PdfOp(word) };
        }

        private PdfDict Dict(int depth)
        {
            var d = new PdfDict();
            while (true)
            {
                Ws();
                if (_p >= _d.Length) throw new FormatException("eof in dict");
                if (_d[_p] == '>' && _p + 1 < _d.Length && _d[_p + 1] == '>') { _p += 2; return d; }
                if (_d[_p] != '/') { var junk = Value(depth + 1); if (junk is PdfOp { Value: ">" }) continue; continue; }
                var key = Name();
                Ws();
                if (_p < _d.Length && _d[_p] == '>' && _p + 1 < _d.Length && _d[_p + 1] == '>') { d[key] = null; continue; }
                d[key] = Value(depth + 1);
                if (d.Count > 100_000) throw new FormatException("dict too large");
            }
        }

        private string Name()
        {
            _p++; // '/'
            var sb = new StringBuilder();
            while (_p < _d.Length && !IsWs(_d[_p]) && !IsDelim(_d[_p]) && _d[_p] is not ((byte)'[' or (byte)']'))
            {
                if (_d[_p] == '#' && _p + 2 < _d.Length && HexVal(_d[_p + 1]) >= 0 && HexVal(_d[_p + 2]) >= 0)
                { sb.Append((char)(HexVal(_d[_p + 1]) * 16 + HexVal(_d[_p + 2]))); _p += 3; continue; }
                sb.Append((char)_d[_p++]);
                if (sb.Length > 1024) throw new FormatException("name too long");
            }
            return sb.ToString();
        }

        private byte[] Literal()
        {
            _p++;
            var o = new List<byte>();
            var depth = 1;
            while (_p < _d.Length)
            {
                var c = _d[_p++];
                if (c == '\\' && _p < _d.Length)
                {
                    var e = _d[_p++];
                    switch (e)
                    {
                        case (byte)'n': o.Add(10); break;
                        case (byte)'r': o.Add(13); break;
                        case (byte)'t': o.Add(9); break;
                        case (byte)'b': o.Add(8); break;
                        case (byte)'f': o.Add(12); break;
                        case (byte)'\r': if (_p < _d.Length && _d[_p] == '\n') _p++; break;
                        case (byte)'\n': break;
                        case >= (byte)'0' and <= (byte)'7':
                            {
                                var v = e - '0';
                                for (var k = 0; k < 2 && _p < _d.Length && _d[_p] is >= (byte)'0' and <= (byte)'7'; k++) v = v * 8 + (_d[_p++] - '0');
                                o.Add((byte)v);
                                break;
                            }
                        default: o.Add(e); break;
                    }
                    continue;
                }
                if (c == '(') depth++;
                else if (c == ')' && --depth == 0) break;
                o.Add(c);
            }
            return o.ToArray();
        }

        private byte[] HexString()
        {
            _p++;
            var o = new List<byte>();
            int hi = -1;
            while (_p < _d.Length && _d[_p] != '>')
            {
                var v = HexVal(_d[_p++]);
                if (v < 0) continue;
                if (hi < 0) hi = v; else { o.Add((byte)(hi * 16 + v)); hi = -1; }
            }
            _p++;
            if (hi >= 0) o.Add((byte)(hi * 16));
            return o.ToArray();
        }

        /// <summary>After an object's dictionary: "stream" + data (by /Length when it checks out, else up to "endstream").</summary>
        public PdfStream? TryStream(PdfDict d)
        {
            Ws();
            if (_p + 6 > _d.Length || !_d.AsSpan(_p, 6).SequenceEqual("stream"u8)) return null;
            _p += 6;
            if (_p < _d.Length && _d[_p] == '\r') _p++;
            if (_p < _d.Length && _d[_p] == '\n') _p++;
            var start = _p;
            var declared = pdf.Resolve(d.GetValueOrDefault("Length")) is double len ? (long)len : -1;
            if (declared >= 0 && start + declared <= _d.Length)
            {
                var after = start + (int)declared;
                var q = after;
                while (q < _d.Length && IsWs(_d[q])) q++;
                if (q + 9 <= _d.Length && _d.AsSpan(q, 9).SequenceEqual("endstream"u8)) return new PdfStream(d, start, (int)declared);
            }
            var end = _d.AsSpan(start).IndexOf("endstream"u8);
            if (end < 0) return null;
            var stop = start + end;
            while (stop > start && _d[stop - 1] is (byte)'\n' or (byte)'\r') stop--;
            return new PdfStream(d, start, stop - start);
        }

        /// <summary>Skips an inline image (BI … ID data EI) without interpreting its bytes.</summary>
        public void SkipInlineImage()
        {
            var id = _d.AsSpan(_p).IndexOf("ID"u8);
            if (id < 0) { _p = _d.Length; return; }
            _p += id + 2;
            while (_p + 2 < _d.Length)
            {
                if (_d[_p] == 'E' && _d[_p + 1] == 'I' && IsWs(_d[_p - 1]) && (_p + 2 >= _d.Length || IsWs(_d[_p + 2]))) { _p += 2; return; }
                _p++;
            }
            _p = _d.Length;
        }
    }
}
