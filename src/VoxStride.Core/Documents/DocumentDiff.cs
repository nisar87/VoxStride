namespace VoxStride.Core.Documents;

/// <summary>One difference between two documents, anchored to references in each.</summary>
public sealed record DiffChange(string Op, string? RefA, string? RefB, string? TextA, string? TextB, string? Section);

public sealed class DiffResult
{
    public List<DiffChange> Changes { get; } = [];
    public int Unchanged { get; set; }
    public bool Complete { get; set; } = true;
    public List<string> Notes { get; } = [];
}

/// <summary>
/// Compares the text structure of two documents (paragraphs, headings, table rows, slides, sheet rows) with a longest-
/// common-subsequence alignment. A removed block followed by a similar added block is reported as "changed". Formatting,
/// images, charts and layout are not compared; that is said in the notes.
/// </summary>
public static class DocumentDiff
{
    public const int MaxAligned = 2_000;

    public static DiffResult Compare(DocumentExtract a, DocumentExtract b)
    {
        var r = new DiffResult();
        var xa = a.Blocks.Where(x => x.Text.Trim().Length > 0).ToList();
        var xb = b.Blocks.Where(x => x.Text.Trim().Length > 0).ToList();
        if (xa.Count > MaxAligned || xb.Count > MaxAligned)
        {
            r.Complete = false;
            r.Notes.Add($"The documents are long; only the first {MaxAligned} text blocks of each were compared.");
            xa = xa.Take(MaxAligned).ToList(); xb = xb.Take(MaxAligned).ToList();
        }
        var ka = xa.Select(Key).ToArray(); var kb = xb.Select(Key).ToArray();
        // LCS table (lengths of common suffixes)
        var n = ka.Length; var m = kb.Length;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                dp[i, j] = ka[i] == kb[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
        int p = 0, q = 0;
        var removed = new List<DocBlock>(); var added = new List<DocBlock>();
        void Flush()
        {
            Pair(removed, added, r);
            removed.Clear(); added.Clear();
        }
        while (p < n || q < m)
        {
            if (p < n && q < m && ka[p] == kb[q]) { Flush(); r.Unchanged++; p++; q++; }
            else if (q < m && (p == n || dp[p, q + 1] >= dp[p + 1, q])) added.Add(xb[q++]);
            else removed.Add(xa[p++]);
        }
        Flush();
        if (!a.Complete || !b.Complete) { r.Complete = false; r.Notes.Add("At least one document could only be read in part; differences in unread parts aren't shown."); }
        r.Notes.Add("Text and structure were compared; formatting, images, charts and page layout were not.");
        foreach (var flag in new[] { "tracked-changes", "comments", "embedded-objects" })
            if (a.Flags.Contains(flag) || b.Flags.Contains(flag)) r.Notes.Add($"Contains {flag.Replace('-', ' ')}, which this comparison doesn't cover.");
        return r;
    }

    private static string Key(DocBlock b) => b.Kind + "\u0001" + Normalize(b.Text);

    internal static string Normalize(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Pairs removed and added blocks in one gap: similar ones become "changed", the rest stay removed/added.</summary>
    private static void Pair(List<DocBlock> removed, List<DocBlock> added, DiffResult r)
    {
        var used = new bool[added.Count];
        var start = 0;
        foreach (var rem in removed)
        {
            var match = -1;
            for (var j = start; j < added.Count; j++)
                if (!used[j] && added[j].Kind == rem.Kind && Similarity(rem.Text, added[j].Text) >= 0.5) { match = j; break; }
            if (match < 0) { r.Changes.Add(new DiffChange("removed", rem.Ref, null, rem.Text, null, rem.Section)); continue; }
            for (var j = start; j < match; j++) if (!used[j]) { r.Changes.Add(new DiffChange("added", null, added[j].Ref, null, added[j].Text, added[j].Section)); used[j] = true; }
            used[match] = true; start = match + 1;
            r.Changes.Add(new DiffChange("changed", rem.Ref, added[match].Ref, rem.Text, added[match].Text, added[match].Section ?? rem.Section));
        }
        for (var j = 0; j < added.Count; j++) if (!used[j]) r.Changes.Add(new DiffChange("added", null, added[j].Ref, null, added[j].Text, added[j].Section));
    }

    /// <summary>Shared words over all words (Dice coefficient on word multisets).</summary>
    internal static double Similarity(string x, string y)
    {
        var wa = Normalize(x).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var wb = Normalize(y).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (wa.Length + wb.Length == 0) return 1;
        var counts = wa.GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
        var common = 0;
        foreach (var w in wb) if (counts.TryGetValue(w, out var c) && c > 0) { common++; counts[w] = c - 1; }
        return 2.0 * common / (wa.Length + wb.Length);
    }
}
