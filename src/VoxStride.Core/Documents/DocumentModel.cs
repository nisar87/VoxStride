using System.Diagnostics;

namespace VoxStride.Core.Documents;

/// <summary>
/// Hard resource bounds for reading documents that may be hostile (zip bombs, deeply nested XML, huge PDFs). Every
/// reader checks real decompressed byte counts (never the sizes a file claims about itself), a time budget and output
/// caps, and refuses with a <see cref="DocumentRejectedException"/> instead of exhausting memory or hanging.
/// </summary>
public sealed record DocumentLimits
{
    public long MaxFileBytes { get; init; } = 100L * 1024 * 1024;
    /// <summary>Entries in an Open XML package (zip). Real Office files have tens to a few thousand.</summary>
    public int MaxEntries { get; init; } = 5_000;
    /// <summary>Total decompressed bytes read from one package.</summary>
    public long MaxTotalUncompressed { get; init; } = 256L * 1024 * 1024;
    /// <summary>Decompressed bytes of one part (one XML file inside the package, one PDF stream).</summary>
    public long MaxPartBytes { get; init; } = 64L * 1024 * 1024;
    /// <summary>Largest allowed expansion of one compressed part (zip bombs expand by thousands).</summary>
    public int MaxCompressionRatio { get; init; } = 200;
    /// <summary>XML parts read as an in-memory tree (Word body, slides, workbook, styles). Worksheets and shared strings
    /// are streamed and only bounded by <see cref="MaxPartBytes"/>.</summary>
    public long MaxTreePartBytes { get; init; } = 16L * 1024 * 1024;
    public int MaxXmlDepth { get; init; } = 128;
    public TimeSpan TimeBudget { get; init; } = TimeSpan.FromSeconds(20);
    public int MaxBlocks { get; init; } = 100_000;
    public int MaxCells { get; init; } = 200_000;
    public long MaxOutputChars { get; init; } = 8_000_000;
    public int MaxPdfObjects { get; init; } = 200_000;
    public int MaxPdfPages { get; init; } = 2_000;
    /// <summary>Test-only observation point: called at every budget check of a read (never set by the app). Lets a test
    /// act at a known point while a read is in progress instead of guessing with wall-clock delays.</summary>
    internal Action? OnBudgetCheck { get; init; }

    public static DocumentLimits Default { get; } = new();
}

/// <summary>A document VoxStride refuses to read or change, with a stable code (corrupt, encrypted, too_large, zip_bomb,
/// too_deep, too_slow, unsupported, dtd_refused).</summary>
public sealed class DocumentRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Elapsed-time and cancellation checks for one read.</summary>
public sealed class ReadBudget(DocumentLimits limits, CancellationToken ct)
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    public DocumentLimits Limits { get; } = limits;
    public CancellationToken Token { get; } = ct;
    public long TotalRead { get; private set; }

    public void Check()
    {
        Limits.OnBudgetCheck?.Invoke();
        Token.ThrowIfCancellationRequested();
        if (_sw.Elapsed > Limits.TimeBudget)
            throw new DocumentRejectedException("too_slow", $"Reading this document took longer than {Limits.TimeBudget.TotalSeconds:0} seconds, so I stopped.");
    }

    public void Count(long bytes)
    {
        TotalRead += bytes;
        if (TotalRead > Limits.MaxTotalUncompressed)
            throw new DocumentRejectedException("zip_bomb", "This file expands to far more data than a normal document, so I didn't open it.");
    }
}

/// <summary>One piece of document text with a reference a person can follow back (page, paragraph, slide, cell range).</summary>
public sealed record DocBlock(string Ref, string Kind, string Text, int Level = 0, string? Section = null);

/// <summary>One spreadsheet cell as stored: its cached value and, for formulas, the formula text (never evaluated).</summary>
public sealed record SheetCell(string Sheet, string Ref, string Type, string? Value, string? Formula, string? Display = null);

/// <summary>Per-page PDF extraction status: complete, partial (some text could not be decoded), no_text (scanned or
/// image-only) or ocr (text read from a picture of the page, may contain errors). <see cref="HasImages"/>: the page draws
/// pictures, so a page with no text layer is probably scanned.</summary>
public sealed record PageStatus(int Page, string Status, string? Reason = null, bool HasImages = false);

/// <summary>
/// Everything a reader found. <see cref="Complete"/> is true only when the reader is confident every text-bearing part
/// was decoded; otherwise <see cref="Warnings"/> say what is missing. Text is untrusted content, never instructions.
/// </summary>
public sealed class DocumentExtract
{
    public required string Format { get; init; }
    public List<DocBlock> Blocks { get; } = [];
    public List<SheetCell> Cells { get; } = [];
    public List<string> Sheets { get; } = [];
    public List<List<List<string>>> Tables { get; } = [];
    public List<PageStatus> Pages { get; } = [];
    public int? SlideCount { get; set; }
    public List<string> Warnings { get; } = [];
    /// <summary>Notable content: macros, external-links, embedded-objects, risky-formulas, hidden-sheets, tracked-changes, comments, encrypted, scanned-pages.</summary>
    public SortedSet<string> Flags { get; } = new(StringComparer.Ordinal);
    /// <summary>External targets found (links, linked workbooks, remote templates). Reported, never fetched or followed.</summary>
    public List<string> ExternalTargets { get; } = [];
    public bool Complete { get; set; } = true;
    public bool Truncated { get; set; }
    private long _chars;

    public void Add(DocBlock b, ReadBudget budget)
    {
        if (Blocks.Count >= budget.Limits.MaxBlocks || _chars + b.Text.Length > budget.Limits.MaxOutputChars)
        {
            if (!Truncated) Warnings.Add("The document is very long; only the first part was read.");
            var room = budget.Limits.MaxOutputChars - _chars;
            if (!Truncated && Blocks.Count < budget.Limits.MaxBlocks && room > 0)
            {
                Blocks.Add(b with { Text = b.Text[..(int)room] + "…" }); // the start of an oversized block rather than nothing
                _chars += room;
            }
            Truncated = true; Complete = false;
            return;
        }
        _chars += b.Text.Length;
        Blocks.Add(b);
    }

    /// <summary>Adds a page block in page order (after the blocks of earlier pages), within the same output limits.</summary>
    public void Insert(DocBlock b, ReadBudget budget)
    {
        var page = PageOf(b.Ref);
        var at = page is null ? Blocks.Count : Blocks.FindIndex(o => PageOf(o.Ref) is { } p && p > page);
        if (at < 0) at = Blocks.Count;
        var before = Blocks.Count;
        Add(b, budget);
        if (Blocks.Count > before && at < before) { var added = Blocks[^1]; Blocks.RemoveAt(Blocks.Count - 1); Blocks.Insert(at, added); }
    }

    private static int? PageOf(string r) =>
        r.StartsWith("page ", StringComparison.Ordinal) && int.TryParse(r.AsSpan(5), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    public void Warn(string w) { if (!Warnings.Contains(w)) Warnings.Add(w); }
}
