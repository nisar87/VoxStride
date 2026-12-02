namespace VoxStride.Core.Artistic;

/// <summary>Lip-sync timing check: how far the drawn mouth opening trails the voice that drives it.
/// The lag with the highest correlation between the voice envelope and the mouth channel, searched from 3 frames early
/// to 400 ms late. People notice a mouth that trails the sound from roughly 100 ms (EBU R37 / ITU-R BT.1359 put the
/// detectability of sound arriving early at about 45 ms and of sound arriving late at about 125 ms), so the gate is 80 ms.</summary>
public static class LipSyncTiming
{
    public const int MaxLagMs = 80;

    public sealed record Result(int LagMs, double Correlation);

    /// <summary>Null when there is too little speech to measure (fewer than 30 frames with a voice).</summary>
    public static Result? Measure(IReadOnlyList<double> voice, IReadOnlyList<double> mouth, double fps)
    {
        var n = Math.Min(voice.Count, mouth.Count);
        if (n < 30 || fps <= 0 || voice.Take(n).Count(v => v > 0.035) < 30) return null;
        var maxLag = (int)Math.Ceiling(0.4 * fps);
        var best = (Lag: 0, R: double.NegativeInfinity);
        for (var k = -3; k <= maxLag; k++)
        {
            var r = Pearson(voice, mouth, n, k);
            if (r > best.R) best = (k, r);
        }
        return double.IsFinite(best.R) ? new Result((int)Math.Round(best.Lag * 1000 / fps), best.R) : null;
    }

    private static double Pearson(IReadOnlyList<double> a, IReadOnlyList<double> b, int n, int lag)
    {
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0; var m = 0;
        for (var i = Math.Max(0, -lag); i < n && i + lag < n; i++)
        {
            var x = a[i]; var y = b[i + lag];
            if (double.IsNaN(x) || double.IsNaN(y)) continue;
            sa += x; sb += y; saa += x * x; sbb += y * y; sab += x * y; m++;
        }
        if (m < 10) return double.NegativeInfinity;
        var cov = sab / m - sa / m * (sb / m); var va = saa / m - sa / m * (sa / m); var vb = sbb / m - sb / m * (sb / m);
        return va <= 1e-12 || vb <= 1e-12 ? double.NegativeInfinity : cov / Math.Sqrt(va * vb);
    }
}
