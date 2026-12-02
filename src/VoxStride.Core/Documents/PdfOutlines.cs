namespace VoxStride.Core.Documents;

/// <summary>
/// Bookmarks (the document outline) for PDF combine and split (handoff item 4). Only what a bookmark needs is read: its
/// title and a destination that is a page of the same file (explicit, named via /Dests or the /Names tree, or a GoTo
/// action). Anything else a bookmark could do (web links, other files, scripts, launch) is not carried over; such a
/// bookmark stays as a plain heading. Bounded: 2,000 bookmarks per file, 16 levels, no loops.
/// </summary>
public sealed partial class PdfTextExtractor
{
    public const int MaxBookmarks = 2_000;
    public const int MaxBookmarkDepth = 16;
    public const int MaxTitleBytes = 512;

    /// <summary>The catalog of a file opened for copying (set by OpenPages).</summary>
    internal PdfDict? CopyRoot { get; set; }

    /// <summary>One bookmark: its title (PDF text-string bytes), the source page object it opens (null = a heading only),
    /// the view after the page (/XYZ left top zoom, /Fit, …), whether an action was dropped, and its children.</summary>
    internal sealed record Bookmark(byte[] Title, int? PageNum, List<object?> View, bool DroppedAction, List<Bookmark> Kids);

    /// <summary>Bookmarks in a PDF as the reader sees them (all levels), for independent verification of a written file.</summary>
    public static int CountBookmarks(byte[] pdf, ReadBudget budget)
    {
        var (x, _) = OpenPages(pdf, budget);
        static int Count(List<Bookmark> m) => m.Sum(b => 1 + Count(b.Kids));
        return Count(x.ReadBookmarks());
    }

    internal List<Bookmark> ReadBookmarks()
    {
        var result = new List<Bookmark>();
        if (CopyRoot is null || Resolve(CopyRoot.GetValueOrDefault("Outlines")) is not PdfDict outlines) return result;
        var seen = new HashSet<PdfDict>(ReferenceEqualityComparer.Instance);
        var count = 0;
        ReadLevel(Resolve(outlines.GetValueOrDefault("First")) as PdfDict, 0, result, seen, ref count);
        return result;
    }

    private void ReadLevel(PdfDict? item, int depth, List<Bookmark> into, HashSet<PdfDict> seen, ref int count)
    {
        while (item is not null && count < MaxBookmarks && seen.Add(item))
        {
            _budget.Check();
            count++;
            var title = Resolve(item.GetValueOrDefault("Title")) as byte[] ?? [];
            if (title.Length > MaxTitleBytes) title = title[..MaxTitleBytes];
            var (page, view, dropped) = Target(item);
            var kids = new List<Bookmark>();
            if (depth + 1 < MaxBookmarkDepth) ReadLevel(Resolve(item.GetValueOrDefault("First")) as PdfDict, depth + 1, kids, seen, ref count);
            into.Add(new Bookmark(title, page, view, dropped, kids));
            item = Resolve(item.GetValueOrDefault("Next")) as PdfDict;
        }
    }

    private static readonly HashSet<string> ViewNames = new(StringComparer.Ordinal) { "XYZ", "Fit", "FitH", "FitV", "FitR", "FitB", "FitBH", "FitBV" };

    private (int? Page, List<object?> View, bool DroppedAction) Target(PdfDict item)
    {
        var dest = item.GetValueOrDefault("Dest");
        var dropped = false;
        if (dest is null && Resolve(item.GetValueOrDefault("A")) is PdfDict action)
        {
            if (Resolve(action.GetValueOrDefault("S")) is PdfName { Value: "GoTo" }) dest = action.GetValueOrDefault("D");
            else dropped = true;                          // URI, GoToR, Launch, JavaScript, …: not carried over
        }
        var arr = ResolveDest(dest, 0);
        if (arr is not { Count: >= 1 } || arr[0] is not PdfRef page) return (null, [], dropped);
        var view = arr.Skip(1).Select(Resolve).ToList();
        if (view.Count == 0 || view[0] is not PdfName { } n || !ViewNames.Contains(n.Value) || view.Skip(1).Any(v => v is not (double or null)) || view.Count > 5)
            view = [new PdfName("Fit")];
        return (page.Num, view, dropped);
    }

    /// <summary>An explicit destination array, from an array, a /D dictionary or a name in /Dests or the /Names tree.</summary>
    private List<object?>? ResolveDest(object? d, int depth)
    {
        if (depth > 4) return null;
        switch (Resolve(d))
        {
            case List<object?> a: return a;
            case PdfDict dict when dict.ContainsKey("D"): return ResolveDest(dict["D"], depth + 1);
            case PdfName name when CopyRoot is not null && Resolve(CopyRoot.GetValueOrDefault("Dests")) is PdfDict dests:
                return ResolveDest(dests.GetValueOrDefault(name.Value), depth + 1);
            case byte[] key when CopyRoot is not null && Resolve(CopyRoot.GetValueOrDefault("Names")) is PdfDict names
                                 && Resolve(names.GetValueOrDefault("Dests")) is PdfDict tree:
                return ResolveDest(NameTreeLookup(tree, key, 0), depth + 1);
            default: return null;
        }
    }

    private object? NameTreeLookup(PdfDict node, byte[] key, int depth)
    {
        if (depth > 16) return null;
        _budget.Check();
        if (Resolve(node.GetValueOrDefault("Names")) is List<object?> pairs)
            for (var i = 0; i + 1 < pairs.Count && i < 20_000; i += 2)
                if (Resolve(pairs[i]) is byte[] k && k.AsSpan().SequenceEqual(key)) return pairs[i + 1];
        if (Resolve(node.GetValueOrDefault("Kids")) is List<object?> kids)
            foreach (var kid in kids.Take(1_000))
                if (Resolve(kid) is PdfDict k && NameTreeLookup(k, key, depth + 1) is { } found) return found;
        return null;
    }
}
