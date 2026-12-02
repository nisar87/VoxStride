using VoxStride.Contracts;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Owner 2026-12-03: lip-sync timing must be verified, not assumed.</summary>
public sealed class LipSyncTimingTests
{
    private static double Syllables(double t) => Math.Max(0, Math.Sin(t * 2 * Math.PI * 4.2)) * (0.6 + 0.4 * Math.Sin(t * 1.3)); // ~4 syllables/s

    [Fact]
    public void The_measurement_recovers_a_known_delay()
    {
        const double fps = 30; var voice = new List<double>(); var mouth = new List<double>();
        for (var i = 0; i < 300; i++) { voice.Add(Syllables(i / fps)); mouth.Add(i >= 3 ? Syllables((i - 3) / fps) : 0); }
        var r = LipSyncTiming.Measure(voice, mouth, fps)!;
        Assert.Equal(100, r.LagMs);
        Assert.True(r.Correlation > 0.95, $"r = {r.Correlation}");
    }

    [Fact]
    public void Silence_is_not_measured()
    {
        var zeros = Enumerable.Repeat(0.0, 300).ToList();
        Assert.Null(LipSyncTiming.Measure(zeros, zeros, 30));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void The_drawn_mouth_trails_the_voice_by_less_than_the_perceptible_limit(double fps)
    {
        var d = new ArtisticFaceDriver(); var voice = new List<double>(); var mouth = new List<double>(); var dt = (float)(1 / fps);
        for (var i = 0; i < (int)(10 * fps); i++)
        {
            var t = i / fps; var v = Syllables(t);
            var pose = new CompanionPose { Mouth = v > ArtisticFaceDriver.SilenceGate ? Viseme.A : Viseme.Rest, MouthOpen = v };
            d.Update(pose, t, dt, 0, 0, 0, 1);
            voice.Add(v); mouth.Add(d["mouthOpen"]);
        }
        var r = LipSyncTiming.Measure(voice, mouth, fps)!;
        Assert.True(r.LagMs <= LipSyncTiming.MaxLagMs, $"mouth trails the voice by {r.LagMs} ms at {fps} fps");
        Assert.True(r.Correlation > 0.8, $"mouth does not follow the voice (r = {r.Correlation})");
    }
}
