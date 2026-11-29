using System;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// The acoustic classifier on synthetic speech sounds (Klatt-style formant synthesis: a glottal pulse train through
/// cascaded resonators at published formant frequencies, plus shaped noise for fricatives). No recorded audio is used.
/// </summary>
public class SpeechShapesTests
{
    private const int Rate = 24000;

    /// <summary>Synthetic vowel: pulses at f0 (with slight jitter) filtered by resonators at the given formants.</summary>
    public static float[] Vowel(double f0, double[] formants, double seconds = 0.2, double amp = 0.35, int seed = 1)
    {
        var rng = new Random(seed);
        var n = (int)(Rate * seconds);
        var src = new double[n];
        double phase = 0;
        for (var i = 0; i < n; i++)
        {
            phase += f0 * (1 + 0.01 * (rng.NextDouble() - 0.5)) / Rate;
            if (phase >= 1) { phase -= 1; src[i] = 1; }
        }
        // glottal low-pass (−12 dB/oct) then formant resonators
        double a1 = 0, a2 = 0;
        for (var i = 0; i < n; i++) { a1 = 0.97 * a1 + src[i]; a2 = 0.97 * a2 + a1; src[i] = a2; }
        var bw = new[] { 80.0, 100, 140, 200, 250 };
        for (var k = 0; k < formants.Length; k++) src = Resonate(src, formants[k], bw[Math.Min(k, bw.Length - 1)]);
        return Normalise(src, amp);
    }

    public static float[] Noise(double seconds, double amp, bool highPass, int seed = 2)
    {
        var rng = new Random(seed); var n = (int)(Rate * seconds); var s = new double[n];
        for (var i = 0; i < n; i++) s[i] = rng.NextDouble() * 2 - 1;
        if (highPass) { s = Resonate(s, 6000, 2500); for (var i = n - 1; i > 0; i--) s[i] -= s[i - 1]; }
        return Normalise(s, amp);
    }

    private static double[] Resonate(double[] x, double f, double bw)
    {
        var r = Math.Exp(-Math.PI * bw / Rate); var c = 2 * r * Math.Cos(2 * Math.PI * f / Rate); var d = -r * r; var g = 1 - c - d;
        var y = new double[x.Length]; double y1 = 0, y2 = 0;
        for (var i = 0; i < x.Length; i++) { var v = g * x[i] + c * y1 + d * y2; y2 = y1; y1 = v; y[i] = v; }
        return y;
    }

    private static float[] Normalise(double[] s, double rms)
    {
        var cur = Math.Sqrt(s.Select(v => v * v).Average());
        return s.Select(v => (float)(v / Math.Max(1e-9, cur) * rms)).ToArray();
    }

    public static byte[] Pcm(float[] s)
    {
        var b = new byte[s.Length * 2];
        for (var i = 0; i < s.Length; i++) { var v = (short)Math.Clamp(s[i] * 32767, -32768, 32767); b[2 * i] = (byte)v; b[2 * i + 1] = (byte)(v >> 8); }
        return b;
    }

    private static VoiceShape Majority(float[] s)
    {
        var (_, _, shape) = SpeechShapes.Analyse(Pcm(s), Rate);
        return shape.GroupBy(v => v).OrderByDescending(g => g.Count()).First().Key;
    }

    // Hillenbrand et al. (1995) average formants (F1, F2, F3) for adult men / women
    public static readonly (string Name, double[] Male, double[] Female, VoiceShape[] Ok)[] Vowels =
    [
        ("ɑ (father)", [768, 1333, 2522], [936, 1551, 2815], [VoiceShape.Open]),
        ("æ (cat)", [665, 1799, 2605], [860, 2050, 2850], [VoiceShape.Open]),
        ("i (see)", [342, 2322, 3000], [437, 2761, 3372], [VoiceShape.Spread]),
        ("ɪ (sit)", [427, 2034, 2684], [483, 2365, 3053], [VoiceShape.Spread, VoiceShape.Mid]),
        ("u (boot)", [378, 997, 2343], [459, 1105, 2735], [VoiceShape.Round]),
        ("o (boat)", [497, 910, 2459], [555, 1035, 2828], [VoiceShape.Round]),
        ("ɔ (law)", [652, 997, 2538], [781, 1136, 2824], [VoiceShape.Round, VoiceShape.Open]),
        ("ʌ (cut)", [623, 1200, 2550], [753, 1426, 2933], [VoiceShape.Open, VoiceShape.Mid, VoiceShape.Round]),
        ("ɛ (bed)", [580, 1799, 2605], [731, 2058, 2979], [VoiceShape.Mid, VoiceShape.Open, VoiceShape.Spread]),
    ];

    [Fact]
    public void Vowels_from_male_and_female_voices_get_the_right_mouth_class()
    {
        var wrong = new System.Collections.Generic.List<string>();
        foreach (var (name, male, female, ok) in Vowels)
        {
            var m = Majority(Vowel(115, male)); var f = Majority(Vowel(215, female));
            if (!ok.Contains(m)) wrong.Add($"{name} male → {m}");
            if (!ok.Contains(f)) wrong.Add($"{name} female → {f}");
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    [Fact]
    public void Fricatives_closures_and_silence()
    {
        Assert.Equal(VoiceShape.Teeth, Majority(Noise(0.2, 0.08, highPass: true)));      // s
        Assert.Equal(VoiceShape.Soft, Majority(Noise(0.2, 0.012, highPass: false)));      // f / th
        var murmur = Vowel(200, [250], amp: 0.025); // nasal murmur: one low resonance, the oral formants cancelled by the closed lips
        var mf = SpeechShapes.Measure(murmur.AsSpan(2400, 960), Rate, 0.08, 0.1);
        Assert.True(Majority(murmur) == VoiceShape.Closed, $"nasal murmur (m) → {Majority(murmur)}: {mf}");
        Assert.Equal(VoiceShape.Silence, Majority(new float[4800]));
    }

    [Fact]
    public void Quiet_vowels_are_not_mistaken_for_closed_lips()
    {
        foreach (var (name, _, female, ok) in Vowels)
        {
            var got = Majority(Vowel(215, female, amp: 0.03));
            Assert.True(got != VoiceShape.Closed && got != VoiceShape.Silence, $"quiet {name} → {got}");
        }
    }

    [Fact]
    public void Analysis_is_cheap_enough_to_run_on_every_queued_chunk()
    {
        var speech = Pcm(Enumerable.Range(0, 25).SelectMany(i => Vowel(180 + i, Vowels[i % Vowels.Length].Female, 0.2, seed: i)).ToArray()); // 5 s
        SpeechShapes.Analyse(speech, Rate); // warm up
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var k = 0; k < 4; k++) SpeechShapes.Analyse(speech, Rate);
        var perSecond = sw.Elapsed.TotalMilliseconds / 20;
        Assert.True(perSecond < 15, $"{perSecond:F2} ms of CPU per second of speech"); // < 1.5 % of one core (typically far less)
    }

    [Fact]
    public void Old_brightness_api_is_unchanged()
    {
        var pcm = Pcm(Vowel(200, [800, 1300, 2700]));
        var (l1, b1) = LipSync.Analyse(pcm);
        var (l2, b2, _) = SpeechShapes.Analyse(pcm, Rate);
        Assert.True(l1.SequenceEqual(l2) && b1.SequenceEqual(b2));
    }
}
