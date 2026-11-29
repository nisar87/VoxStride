using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// MEASURED comparison of the two lip-sync methods on labelled synthetic speech (formant synthesis; no recordings):
/// the earlier audio-driven method (loudness + zero-crossing brightness, LipSync.Choose) against the speech-sound
/// classification (SpeechShapes: voicing, formants, frication). Each 40 ms window is scored against the label of the
/// sound being made. Synthetic speech is cleaner than real voices, so these numbers are an upper bound for both methods;
/// real-voice accuracy has to be measured on recordings of the app's own voice (tools/ArtisticQa with a labelled WAV).
/// </summary>
public class LipSyncComparisonTests
{
    private const int Rate = 24000;

    public sealed record Condition(string Name, bool Female, double Tempo, bool Laugh = false, bool LongPauses = false, bool Cardinal = false);

    public static readonly Condition[] Conditions =
    [
        new("normal, female", true, 1.0), new("normal, male", false, 1.0),
        new("rapid speech (1.8x), female", true, 1.8), new("rapid speech (1.8x), male", false, 1.8),
        new("laughter", true, 1.0, Laugh: true), new("long pauses", true, 1.0, LongPauses: true),
        new("5-vowel inventory (i e a o u), high pitch", true, 1.2, Cardinal: true),
    ];

    public static (float[] Audio, List<(double From, double To, VoiceShape Shape)> Labels) Make(Condition c, int seed = 3)
    {
        var rng = new Random(seed);
        var f0 = c.Female ? (c.Cardinal ? 260 : 210) : 115;
        var vow = c.Cardinal ? new[] { "i", "e", "a", "o", "u" } : new[] { "a", "i", "u", "o", "e", "ae" };
        var audio = new List<float>(); var labels = new List<(double, double, VoiceShape)>(); double t = 0;
        void Add(float[] seg, VoiceShape lab) { audio.AddRange(seg); labels.Add((t, t + seg.Length / (double)Rate, lab)); t += seg.Length / (double)Rate; }
        float[] V(string k, double sec)
        {
            var name = k switch { "a" => "ɑ", "e" => c.Cardinal ? "ɛ" : "ɛ", "ae" => "æ", _ => k };
            var v = SpeechShapesTests.Vowels.First(x => x.Name.StartsWith(name));
            return SpeechShapesTests.Vowel(f0 * (0.9 + 0.2 * rng.NextDouble()), c.Female ? v.Female : v.Male, sec, 0.16 + 0.1 * rng.NextDouble(), rng.Next()); // below clipping, like the app's voice audio
        }
        VoiceShape L(string k) => SpeechShapesTests.Vowels.First(x => x.Name.StartsWith(k switch { "a" => "ɑ", "e" => "ɛ", "ae" => "æ", _ => k })).Ok[0];
        Add(new float[(int)(Rate * 0.3)], VoiceShape.Silence);
        for (var phrase = 0; phrase < 6; phrase++)
        {
            if (c.Laugh)
            {
                for (var h = 0; h < 5; h++)   // "ha-ha-ha": breathy h then an open vowel
                {
                    Add(SpeechShapesTests.Noise(0.07, 0.015, false, rng.Next()), VoiceShape.Soft);
                    Add(V("a", 0.13 + 0.04 * rng.NextDouble()), VoiceShape.Open);
                }
            }
            else
            {
                for (var syl = 0; syl < 7; syl++)
                {
                    var r = rng.NextDouble(); var d = (0.12 + 0.08 * rng.NextDouble()) / c.Tempo;
                    if (r < 0.15) Add(SpeechShapesTests.Vowel(f0, [250], 0.06 / c.Tempo, 0.02, rng.Next()), VoiceShape.Closed);
                    else if (r < 0.27) Add(SpeechShapesTests.Noise(0.09 / c.Tempo, 0.08, true, rng.Next()), VoiceShape.Teeth);
                    else if (r < 0.35) Add(SpeechShapesTests.Noise(0.07 / c.Tempo, 0.012, false, rng.Next()), VoiceShape.Soft);
                    var k = vow[rng.Next(vow.Length)]; Add(V(k, d), L(k));
                }
            }
            Add(new float[(int)(Rate * (c.LongPauses ? 1.2 + rng.NextDouble() : 0.25 + 0.2 * rng.NextDouble()))], VoiceShape.Silence);
        }
        return (audio.ToArray(), labels);
    }

    /// <summary>The mouth class the earlier method shows (its viseme mapped to the same classes).</summary>
    public static VoiceShape OldClass(Viseme v) => v switch
    {
        Viseme.A or Viseme.Big => VoiceShape.Open, Viseme.E => VoiceShape.Spread, Viseme.O => VoiceShape.Round,
        Viseme.F => VoiceShape.Soft, Viseme.M => VoiceShape.Closed, _ => VoiceShape.Silence,
    };

    public static bool Compatible(VoiceShape want, VoiceShape got) => want == got
        || (want, got) is (VoiceShape.Open, VoiceShape.Mid) or (VoiceShape.Mid, VoiceShape.Open) or (VoiceShape.Mid, VoiceShape.Spread)
            or (VoiceShape.Teeth, VoiceShape.Spread) or (VoiceShape.Spread, VoiceShape.Teeth) or (VoiceShape.Soft, VoiceShape.Silence) or (VoiceShape.Closed, VoiceShape.Silence);

    public static (double Old, double New, int Windows) Score(Condition c)
    {
        var (audio, labels) = Make(c);
        var pcm = SpeechShapesTests.Pcm(audio);
        var (level, bright, shape) = SpeechShapes.Analyse(pcm, Rate);
        int n = 0, oldRight = 0, newRight = 0; double prev = 0;
        for (var w = 0; w < level.Length; w++)
        {
            var mid = (w + 0.5) * SpeechShapes.WindowSeconds;
            var lab = labels.FirstOrDefault(l => mid >= l.From + 0.015 && mid < l.To - 0.015);
            var oldV = LipSync.Choose(level[w], bright[w], prev, 0.35); prev = level[w];
            if (lab == default) continue;
            n++;
            if (Compatible(lab.Shape, OldClass(oldV))) oldRight++;
            if (Compatible(lab.Shape, shape[w] == VoiceShape.Mid && level[w] < 0.1 ? VoiceShape.Closed : shape[w])) newRight++;
        }
        return (100.0 * oldRight / n, 100.0 * newRight / n, n);
    }

    [Fact]
    public void Speech_sound_classification_beats_the_loudness_method_in_every_condition()
    {
        var report = new List<string>(); var bad = new List<string>();
        foreach (var c in Conditions)
        {
            var (o, nw, n) = Score(c);
            report.Add($"{c.Name}: old {o:F0} %, new {nw:F0} % ({n} windows)");
            if (nw < 80 || nw <= o + 10) bad.Add(c.Name);
        }
        Assert.True(bad.Count == 0, "LIPSYNC-COMPARISON " + string.Join(" | ", report));
        Console.WriteLine("LIPSYNC-COMPARISON " + string.Join(" | ", report));
    }
}
