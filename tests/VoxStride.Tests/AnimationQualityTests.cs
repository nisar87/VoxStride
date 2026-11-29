using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// End-to-end animation quality bars (the same checks as tools/ArtisticQa, kept in CI): synthetic speech (generated in
/// memory, no audio files) → SpeechShapes as WaveOutStream does it (queue-time analysis, 40 ms lead) → the window's mouth
/// smoothing → CompanionMotion → ArtisticFaceDriver.
/// </summary>
public class AnimationQualityTests
{
    private const int Rate = 24000; private const double Dt = 1 / 30.0, Lead = 0.04;

    private static (float[] Audio, List<(double From, double To, VoiceShape Shape)> Labels) Phrase(bool female)
    {
        var plan = new (string Kind, double Sec)[] { ("pause", 0.4), ("a", 0.16), ("closed", 0.07), ("i", 0.15), ("teeth", 0.1), ("u", 0.16), ("pause", 0.3),
            ("o", 0.18), ("soft", 0.07), ("e", 0.14), ("closed", 0.06), ("a", 0.2), ("pause", 0.5), ("i", 0.12), ("a", 0.14), ("teeth", 0.09), ("o", 0.2), ("pause", 0.6) };
        var audio = new List<float>(); var labels = new List<(double, double, VoiceShape)>(); double t = 0;
        var f0 = female ? 210 : 115; var idx = female ? 2 : 1;
        foreach (var (kind, sec) in plan)
        {
            float[] seg; VoiceShape lab;
            switch (kind)
            {
                case "pause": seg = new float[(int)(Rate * sec)]; lab = VoiceShape.Silence; break;
                case "closed": seg = SpeechShapesTests.Vowel(f0, [250], sec, 0.02); lab = VoiceShape.Closed; break;
                case "teeth": seg = SpeechShapesTests.Noise(sec, 0.08, true); lab = VoiceShape.Teeth; break;
                case "soft": seg = SpeechShapesTests.Noise(sec, 0.012, false); lab = VoiceShape.Soft; break;
                default:
                    var v = SpeechShapesTests.Vowels.First(x => x.Name.StartsWith(kind == "a" ? "ɑ" : kind == "e" ? "ɛ" : kind));
                    seg = SpeechShapesTests.Vowel(f0, idx == 2 ? v.Female : v.Male, sec, 0.3); lab = v.Ok[0]; break;
            }
            audio.AddRange(seg); labels.Add((t, t + seg.Length / (double)Rate, lab)); t += seg.Length / (double)Rate;
        }
        return (audio.ToArray(), labels);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Speech_drives_a_synchronised_stable_mouth(bool female)
    {
        var (audio, labels) = Phrase(female);
        var (level, bright, shape) = SpeechShapes.Analyse(SpeechShapesTests.Pcm(audio), Rate);
        var end = audio.Length / (double)Rate;
        var motion = new CompanionMotion(); var face = new ArtisticFaceDriver(); motion.OnState(CompanionState.Speaking, 0);
        double mouth = 0; var shown = new List<int>(); int silent = 0, silentOpen = 0, labelled = 0, right = 0; var openAt = new List<double>(); var soundAt = new List<double>();
        var prevLevel = 0.0; int partial = 0, frames = 0;
        for (double t = 0; t < end; t += Dt)
        {
            var i = Math.Min(level.Length - 1, (int)(t / SpeechShapes.WindowSeconds));
            var j = Math.Min(level.Length - 1, (int)((t + Lead) / SpeechShapes.WindowSeconds));
            var lv = level[i];
            mouth = lv > mouth ? mouth + (lv - mouth) * 0.6 : mouth + (lv - mouth) * 0.3; if (Math.Abs(mouth - lv) < 0.02) mouth = lv;
            var p = motion.Update(t, mouth, 0, bright[i], shape[j]);
            face.Update(p, t, (float)Dt, 0, 0, 0, 1);
            if (lv >= 0.08 && prevLevel < SpeechShapes.SilenceLevel) soundAt.Add(t);
            if (face["mouthOpen"] >= 0.15 && (openAt.Count < soundAt.Count)) openAt.Add(t);
            prevLevel = lv;
            // closed within 250 ms of a pause (unless the next sound is within the lead)
            var lab = labels.FirstOrDefault(l => t >= l.From && t < l.To);
            var next = labels.FirstOrDefault(l => l.From > t && l.Shape != VoiceShape.Silence);
            if (lab != default && lab.Shape == VoiceShape.Silence && t - lab.From >= 0.25 && (next == default || next.From - t > Lead + Dt)) { silent++; if (face["mouthOpen"] > 0.05f) silentOpen++; }
            var la = labels.FirstOrDefault(l => t + Lead >= l.From && t + Lead < l.To);
            if (la != default && t + Lead > la.From + 0.03 && t + Lead < la.To - 0.03) { labelled++; if (la.Shape == shape[j] || (la.Shape, shape[j]) is (VoiceShape.Open, VoiceShape.Mid) or (VoiceShape.Teeth, VoiceShape.Spread) or (VoiceShape.Closed, VoiceShape.Silence) or (VoiceShape.Soft, VoiceShape.Silence)) right++; }
            var bi = -1; float bw = 0.3f; for (var k = 0; k < 6; k++) if (face.ShapeWeight(k) > bw) { bw = face.ShapeWeight(k); bi = k; }
            shown.Add(bi);
            // no ghosting: at most two painted mouths at once (only during a 50 ms swap), and rarely a half-visible one
            var visible = Enumerable.Range(0, 6).Count(k => face.ShapeWeight(k) > 0.01f);
            Assert.True(visible <= 2, $"{visible} mouths drawn over each other at {t:F2}s");
            var total = Enumerable.Range(0, 6).Sum(k => face.ShapeWeight(k));
            if (total > 0.02f && total < 0.98f) partial++;
            frames++;
        }
        Assert.True(partial <= frames * 0.12, $"{partial}/{frames} frames with a half-transparent mouth");
        Assert.True(silent > 10 && silentOpen == 0, $"{silentOpen}/{silent} pause frames with the mouth open");
        Assert.True(right >= labelled * 0.8, $"mouth class right in {right}/{labelled} frames");
        for (var k = 0; k < openAt.Count; k++) Assert.True(openAt[k] - soundAt[k] <= 0.07, $"mouth opened {1000 * (openAt[k] - soundAt[k]):F0} ms after the sound");
        // no painted shape shown for less than 70 ms between two different shapes
        var runs = new List<(int S, int N)>();
        foreach (var s in shown.Where(s => s >= 0)) { if (runs.Count > 0 && runs[^1].S == s) runs[^1] = (s, runs[^1].N + 1); else runs.Add((s, 1)); }
        var flicker = Enumerable.Range(1, Math.Max(0, runs.Count - 2)).Count(r => runs[r].N * Dt < 0.07 && runs[r - 1].S != runs[r].S && runs[r + 1].S != runs[r].S);
        Assert.True(flicker <= end * 1.0, $"{flicker} flickers in {end:F1} s");
    }
}
