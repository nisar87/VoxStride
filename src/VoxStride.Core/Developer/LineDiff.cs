using System.Text;

namespace VoxStride.Core.Developer;

/// <summary>One line-level edit script entry: ' ' keep, '-' remove (from A), '+' add (from B).</summary>
public readonly record struct DiffLine(char Op, string Text, int LineA, int LineB);

/// <summary>
/// Line diff (Myers O(ND), bounded) and unified-diff rendering, so the user reviews exactly what a patch changes.
/// Beyond the edit budget the result is one honest whole-range replacement, never a wrong minimal diff.
/// </summary>
public static class LineDiff
{
    public static List<DiffLine> Compute(IReadOnlyList<string> a, IReadOnlyList<string> b, int maxEdits, out bool exact)
    {
        exact = true;
        // trim the common head and tail first (most patches are small)
        int head = 0;
        while (head < a.Count && head < b.Count && a[head] == b[head]) head++;
        int tail = 0;
        while (tail < a.Count - head && tail < b.Count - head && a[a.Count - 1 - tail] == b[b.Count - 1 - tail]) tail++;
        var result = new List<DiffLine>(a.Count + 8);
        for (var i = 0; i < head; i++) result.Add(new DiffLine(' ', a[i], i + 1, i + 1));
        var midA = a.Skip(head).Take(a.Count - head - tail).ToArray();
        var midB = b.Skip(head).Take(b.Count - head - tail).ToArray();
        var mid = Myers(midA, midB, maxEdits);
        if (mid is null)
        {
            exact = false;
            for (var i = 0; i < midA.Length; i++) result.Add(new DiffLine('-', midA[i], head + i + 1, 0));
            for (var j = 0; j < midB.Length; j++) result.Add(new DiffLine('+', midB[j], 0, head + j + 1));
        }
        else
            foreach (var d in mid)
                result.Add(d with { LineA = d.LineA == 0 ? 0 : d.LineA + head, LineB = d.LineB == 0 ? 0 : d.LineB + head });
        for (var i = 0; i < tail; i++)
        {
            var ia = a.Count - tail + i; var ib = b.Count - tail + i;
            result.Add(new DiffLine(' ', a[ia], ia + 1, ib + 1));
        }
        return result;
    }

    /// <summary>Classic Myers forward search with stored V arrays for backtracking; null when D exceeds the budget.</summary>
    private static List<DiffLine>? Myers(string[] a, string[] b, int maxD)
    {
        int n = a.Length, m = b.Length, max = n + m;
        if (max == 0) return [];
        var limit = Math.Min(max, maxD);
        var offset = limit + 1;
        var v = new int[2 * limit + 3];
        // only the band k ∈ [-d-1, d+1] that backtracking can read is kept per step: memory ~ D², not D·(N+M)
        var trace = new List<int[]>();
        for (var d = 0; d <= limit; d++)
        {
            trace.Add(v.AsSpan(offset - d - 1, 2 * d + 3).ToArray());
            for (var k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[x] == b[y]) { x++; y++; }
                v[offset + k] = x;
                if (x >= n && y >= m) return Backtrack(trace, a, b, d);
            }
        }
        return null;
    }

    private static List<DiffLine> Backtrack(List<int[]> trace, string[] a, string[] b, int dFinal)
    {
        var ops = new List<DiffLine>();
        int x = a.Length, y = b.Length;
        for (var d = dFinal; d > 0; d--)
        {
            var v = trace[d];
            var band = d + 1;                                  // index of k = 0 in this step's band
            var k = x - y;
            var prevK = k == -d || (k != d && v[band + k - 1] < v[band + k + 1]) ? k + 1 : k - 1;
            var prevX = v[band + prevK];
            var prevY = prevX - prevK;
            while (x > prevX && y > prevY) { ops.Add(new DiffLine(' ', a[x - 1], x, y)); x--; y--; }
            if (x == prevX) ops.Add(new DiffLine('+', b[y - 1], 0, y));
            else ops.Add(new DiffLine('-', a[x - 1], x, 0));
            x = prevX; y = prevY;
        }
        while (x > 0 && y > 0) { ops.Add(new DiffLine(' ', a[x - 1], x, y)); x--; y--; }
        ops.Reverse();
        return ops;
    }

    /// <summary>Renders a unified diff ("--- a/x", "+++ b/x", "@@ -l,n +l,n @@") with <paramref name="context"/> lines.</summary>
    public static string Unified(string pathA, string pathB, IReadOnlyList<DiffLine> lines, int context = 3)
    {
        var sb = new StringBuilder();
        sb.Append("--- ").Append(pathA).Append('\n').Append("+++ ").Append(pathB).Append('\n');
        var changed = new List<int>();
        for (var i = 0; i < lines.Count; i++) if (lines[i].Op != ' ') changed.Add(i);
        var ci = 0;
        while (ci < changed.Count)
        {
            var start = Math.Max(0, changed[ci] - context);
            var end = Math.Min(lines.Count - 1, changed[ci] + context);
            while (ci + 1 < changed.Count && changed[ci + 1] - context <= end + 1) { ci++; end = Math.Min(lines.Count - 1, changed[ci] + context); }
            ci++;
            int aStart = 0, bStart = 0, aCount = 0, bCount = 0;
            // line numbers before the hunk
            int aBefore = 0, bBefore = 0;
            for (var i = 0; i < start; i++) { if (lines[i].Op != '+') aBefore++; if (lines[i].Op != '-') bBefore++; }
            for (var i = start; i <= end; i++) { if (lines[i].Op != '+') aCount++; if (lines[i].Op != '-') bCount++; }
            aStart = aCount == 0 ? aBefore : aBefore + 1;
            bStart = bCount == 0 ? bBefore : bBefore + 1;
            sb.Append("@@ -").Append(aStart).Append(',').Append(aCount).Append(" +").Append(bStart).Append(',').Append(bCount).Append(" @@\n");
            for (var i = start; i <= end; i++) sb.Append(lines[i].Op).Append(lines[i].Text).Append('\n');
        }
        return sb.ToString();
    }
}
