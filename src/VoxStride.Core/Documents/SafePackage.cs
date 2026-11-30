using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace VoxStride.Core.Documents;

/// <summary>
/// A bounded, read-only view of an Open XML package (DOCX/XLSX/PPTX are zip files of XML parts). Before anything is
/// decompressed the zip's own directory record is checked for the entry count; each part is then decompressed with a
/// real byte counter against per-part, per-package and compression-ratio limits. Nothing in the package is ever run:
/// macros (vbaProject.bin), OLE objects and ActiveX parts are only reported.
/// </summary>
public sealed class SafePackage : IDisposable
{
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ReadBudget _budget;

    private readonly List<string> _order = [];
    public IReadOnlyCollection<string> PartNames => _entries.Keys;
    /// <summary>Part names in the order they are stored in the zip ([Content_Types].xml is normally first).</summary>
    public IReadOnlyList<string> OrderedParts => _order;

    private SafePackage(ZipArchive zip, ReadBudget budget)
    {
        _zip = zip; _budget = budget;
        foreach (var e in zip.Entries)
        {
            budget.Check();
            var name = e.FullName.Replace('\\', '/').TrimStart('/');
            if (name.Length == 0 || name.EndsWith('/')) continue;
            if (_entries.TryAdd(name, e)) _order.Add(name);
        }
    }

    /// <summary>Opens a package from bytes already read from disk (the caller bounded the file size).</summary>
    public static SafePackage Open(byte[] bytes, ReadBudget budget)
    {
        if (bytes.Length > budget.Limits.MaxFileBytes) throw new DocumentRejectedException("too_large", "The file is larger than I read safely.");
        RejectIfNotZip(bytes);
        var count = CentralDirectoryEntryCount(bytes);
        if (count > budget.Limits.MaxEntries)
            throw new DocumentRejectedException("zip_bomb", $"The file contains {count} internal parts, far more than a normal document, so I didn't open it.");
        try { return new SafePackage(new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read), budget); }
        catch (InvalidDataException) { throw new DocumentRejectedException("corrupt", "The file is damaged (its internal zip structure can't be read)."); }
    }

    /// <summary>Encrypted Office files and old binary formats are OLE compound files, not zips. Says which.</summary>
    internal static void RejectIfNotZip(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0)
        {
            // password-protected OOXML is stored as an OLE container with an EncryptedPackage stream (UTF-16 name)
            var marker = System.Text.Encoding.Unicode.GetBytes("EncryptedPackage");
            if (b.AsSpan().IndexOf(marker) >= 0)
                throw new DocumentRejectedException("encrypted", "The file is password-protected, so I can't read it. Open it, remove the password (or save an unprotected copy), and ask again.");
            throw new DocumentRejectedException("unsupported", "This is an older binary Office format (.doc/.xls/.ppt). Save it as .docx/.xlsx/.pptx and ask again.");
        }
        if (b.Length < 4 || b[0] != 0x50 || b[1] != 0x4B)
            throw new DocumentRejectedException("corrupt", "The file isn't a valid Office document (it doesn't have the expected structure).");
    }

    /// <summary>Reads the entry count from the zip's end-of-central-directory record without building the directory.</summary>
    internal static int CentralDirectoryEntryCount(byte[] b)
    {
        var min = Math.Max(0, b.Length - 65_557);
        for (var i = b.Length - 22; i >= min; i--)
        {
            if (b[i] != 0x50 || b[i + 1] != 0x4B || b[i + 2] != 0x05 || b[i + 3] != 0x06) continue;
            int total = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(i + 10, 2));
            return total == 0xFFFF ? int.MaxValue : total; // zip64 counts: no real document needs them
        }
        throw new DocumentRejectedException("corrupt", "The file is damaged (its zip directory is missing).");
    }

    public bool Has(string part) => _entries.ContainsKey(Norm(part));

    /// <summary>The stored (original) name of a part, e.g. for copying it into a new package unchanged.</summary>
    public DateTimeOffset LastWrite(string part) => _entries.TryGetValue(Norm(part), out var e) ? e.LastWriteTime : DateTimeOffset.UnixEpoch;

    private static string Norm(string part) => part.Replace('\\', '/').TrimStart('/');

    /// <summary>Decompresses one part with a real byte counter. Missing part: null.</summary>
    public byte[]? ReadBytes(string part)
    {
        _budget.Check();
        if (!_entries.TryGetValue(Norm(part), out var e)) return null;
        var limit = _budget.Limits.MaxPartBytes;
        if (e.CompressedLength > 0)
            limit = Math.Min(limit, Math.Max(1L << 20, e.CompressedLength * (long)_budget.Limits.MaxCompressionRatio));
        using var s = OpenEntry(e);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > limit)
                throw new DocumentRejectedException("zip_bomb", "A part of this file expands to far more data than a normal document, so I stopped reading it.");
            _budget.Count(n);
            ms.Write(buf, 0, n);
            if ((total & 0xFFFFF) < n) _budget.Check();
        }
        return ms.ToArray();
    }

    private static Stream OpenEntry(ZipArchiveEntry e)
    {
        try { return e.Open(); }
        catch (InvalidDataException) { throw new DocumentRejectedException("corrupt", "The file is damaged (a part can't be decompressed)."); }
    }

    /// <summary>Parses one XML part safely (no DTD, no external entities, bounded depth). Missing part: null.</summary>
    public XDocument? Xml(string part)
    {
        var bytes = ReadBytes(part);
        if (bytes is null) return null;
        // an XML tree takes roughly 10-20x its text in memory: parts read as trees are capped lower than streamed ones
        if (bytes.LongLength > _budget.Limits.MaxTreePartBytes)
            throw new DocumentRejectedException("too_large", $"A part of this file is {bytes.LongLength / 1_048_576.0:0.#} MB of XML, more than the {_budget.Limits.MaxTreePartBytes / 1_048_576} MB I read safely in one piece.");
        try { return SafeXml.Parse(bytes, _budget.Limits.MaxXmlDepth); }
        catch (InvalidDataException) { throw new DocumentRejectedException("corrupt", "The file is damaged (a part can't be decompressed)."); }
    }

    /// <summary>Relationships of a part: id → (type, resolved target, external?).</summary>
    public Dictionary<string, Rel> Rels(string part)
    {
        var p = Norm(part);
        var dir = p.Contains('/') ? p[..p.LastIndexOf('/')] : "";
        var relsPath = (dir.Length > 0 ? dir + "/" : "") + "_rels/" + p[(p.LastIndexOf('/') + 1)..] + ".rels";
        if (p.Length == 0) relsPath = "_rels/.rels";
        var map = new Dictionary<string, Rel>(StringComparer.Ordinal);
        var doc = Xml(relsPath);
        if (doc?.Root is null) return map;
        foreach (var r in doc.Root.Elements())
        {
            var id = (string?)r.Attribute("Id"); var type = (string?)r.Attribute("Type") ?? ""; var target = (string?)r.Attribute("Target") ?? "";
            if (id is null) continue;
            var external = string.Equals((string?)r.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase);
            map[id] = new Rel(type, external ? target : Resolve(dir, target), external);
        }
        return map;
    }

    /// <summary>Resolves a relationship target relative to the source part's folder (never outside the package).</summary>
    public static string Resolve(string dir, string target)
    {
        var t = target.Replace('\\', '/');
        var parts = new List<string>();
        if (!t.StartsWith('/') && dir.Length > 0) parts.AddRange(dir.Split('/'));
        foreach (var seg in t.TrimStart('/').Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(seg);
        }
        return string.Join('/', parts);
    }

    /// <summary>Records macros, embedded objects, ActiveX and external relationships found anywhere in the package.</summary>
    public void InspectRisks(DocumentExtract x, string extension)
    {
        var macroExt = extension is ".docm" or ".xlsm" or ".pptm" or ".dotm" or ".xltm" or ".potm" or ".xlsb";
        if (macroExt || _entries.Keys.Any(k => k.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase) || k.EndsWith("vbaData.xml", StringComparison.OrdinalIgnoreCase)))
        {
            x.Flags.Add("macros");
            x.Warn("This file is macro-enabled or contains macros. Macros were not run; only the text was read.");
        }
        if (_entries.Keys.Any(k => k.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase)))
        {
            x.Flags.Add("embedded-objects");
            x.Warn("The file contains embedded objects (other files inside it). They were not opened or run.");
        }
        if (_entries.Keys.Any(k => k.Contains("/activeX/", StringComparison.OrdinalIgnoreCase)))
        {
            x.Flags.Add("activex");
            x.Warn("The file contains ActiveX controls. They were not run.");
        }
        foreach (var relPart in _entries.Keys.Where(k => k.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)).Take(2_000).ToList())
        {
            _budget.Check();
            var doc = Xml(relPart);
            if (doc?.Root is null) continue;
            foreach (var r in doc.Root.Elements())
            {
                if (!string.Equals((string?)r.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) continue;
                var type = (string?)r.Attribute("Type") ?? "";
                var target = (string?)r.Attribute("Target") ?? "";
                var kind = type[(type.LastIndexOf('/') + 1)..];
                if (kind == "hyperlink") { x.Flags.Add("hyperlinks"); }
                else
                {
                    x.Flags.Add("external-links");
                    x.Warn("The file refers to outside files or web addresses (linked data, a remote template or linked objects). VoxStride never fetches or updates them.");
                }
                if (x.ExternalTargets.Count < 50) x.ExternalTargets.Add(kind + ": " + Trim(target, 200));
            }
        }
    }

    internal static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose() => _zip.Dispose();
}

public sealed record Rel(string Type, string Target, bool External)
{
    public bool Is(string kind) => Type.EndsWith("/" + kind, StringComparison.Ordinal);
}

/// <summary>XML parsing with DTDs prohibited, no resolver (no external entities or schemas), and a depth limit.</summary>
public static class SafeXml
{
    public static XmlReaderSettings Settings(long maxChars) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = maxChars,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = true,
    };

    /// <summary>Checks DTDs and nesting in one streaming pass, then returns a fresh forward-only reader over the same
    /// bytes (for parts too large to turn into an in-memory tree).</summary>
    public static XmlReader StreamReader(byte[] bytes, int maxDepth)
    {
        CheckStructure(bytes, maxDepth);
        return XmlReader.Create(new MemoryStream(bytes, false), Settings(Math.Max(1024, bytes.LongLength * 4)));
    }

    private static void CheckStructure(byte[] bytes, int maxDepth)
    {
        try
        {
            using var r = XmlReader.Create(new MemoryStream(bytes, false), Settings(Math.Max(1024, bytes.LongLength * 4)));
            while (r.Read())
                if (r.Depth > maxDepth) throw new DocumentRejectedException("too_deep", "The document's structure is nested far deeper than normal, so I didn't read it.");
        }
        catch (XmlException ex) when (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentRejectedException("dtd_refused", "The document contains a DTD (a feature used in XML attacks), so I didn't read it.");
        }
        catch (XmlException) { throw new DocumentRejectedException("corrupt", "The file is damaged (a part isn't valid XML)."); }
    }

    public static XDocument Parse(byte[] bytes, int maxDepth)
    {
        var settings = Settings(Math.Max(1024, bytes.LongLength * 4));
        try
        {
            // pass 1: structure only, refusing DTDs and excessive nesting before any tree is built
            using (var r = XmlReader.Create(new MemoryStream(bytes, false), settings))
                while (r.Read())
                    if (r.Depth > maxDepth) throw new DocumentRejectedException("too_deep", "The document's structure is nested far deeper than normal, so I didn't read it.");
            using var r2 = XmlReader.Create(new MemoryStream(bytes, false), settings);
            return XDocument.Load(r2, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex) when (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentRejectedException("dtd_refused", "The document contains a DTD (a feature used in XML attacks), so I didn't read it.");
        }
        catch (XmlException)
        {
            throw new DocumentRejectedException("corrupt", "The file is damaged (a part isn't valid XML).");
        }
    }
}
