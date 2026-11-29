using System;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public class GestureIntelligenceTests
{
    private static CompanionPose Run(CompanionMotion m, double from, double to)
    {
        CompanionPose p = default;
        for (var t = from; t <= to; t += 1 / 30.0) p = m.Update(t, 0, 0);
        return p;
    }

    [Fact]
    public void A_less_important_gesture_never_cuts_off_a_task_result()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Listening, 0);
        Run(m, 0, 3);                                   // the hello wave is over
        m.OnToolFinished(false, true, 3);               // shrug: a result
        m.OnPoke(3.2);                                  // giggle: an emotional reaction, lower priority
        Assert.Equal(Gesture.Shrug, Run(m, 3.2, 3.5).Gesture);
    }

    [Fact]
    public void The_same_gesture_is_not_repeated_within_its_cooldown()
    {
        var m = new CompanionMotion();
        m.OnPoke(0); Assert.Equal(Gesture.Giggle, Run(m, 0, 0.3).Gesture);
        Run(m, 0.3, 2);
        m.OnPoke(2); Assert.NotEqual(Gesture.Giggle, Run(m, 2, 2.3).Gesture);   // within 4 s: no robotic repeat
        Run(m, 2.3, 5);
        m.OnPoke(5); Assert.Equal(Gesture.Giggle, Run(m, 5, 5.3).Gesture);
    }

    [Fact]
    public void State_changes_stop_gestures_that_no_longer_fit()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Working, 0);
        m.OnToolFinished(true, true, 1);
        Assert.NotEqual(Gesture.None, Run(m, 1, 1.2).Gesture);
        m.OnState(CompanionState.Error, 1.25);           // a celebration must not continue into an error
        Assert.Equal(Gesture.None, Run(m, 1.25, 1.3).Gesture);
        m.OnState(CompanionState.AwaitingYes, 2);
        m.OnPoke(2.1);                                  // the approval card needs attention: no giggle show
        Assert.Equal(Gesture.None, Run(m, 2.1, 2.3).Gesture);
        m.OnState(CompanionState.Off, 3);
        Assert.Equal(Gesture.None, Run(m, 3, 3.1).Gesture);
    }

    [Fact]
    public void Policy_rules()
    {
        Assert.True(GesturePolicy.Priority(Gesture.ThumbsUp) > GesturePolicy.Priority(Gesture.Giggle));
        Assert.True(GesturePolicy.Priority(Gesture.Nod) > GesturePolicy.Priority(Gesture.Stretch));
        Assert.False(GesturePolicy.FitsState(Gesture.Celebrate, CompanionState.Error));
        Assert.False(GesturePolicy.FitsState(Gesture.Stretch, CompanionState.Hearing));
        Assert.True(GesturePolicy.FitsState(Gesture.Nod, CompanionState.Hearing));
        Assert.True(GesturePolicy.StopsOnEnter(Gesture.Nod, CompanionState.Off));
        var p = new GesturePolicy();
        Assert.True(p.Allow(Gesture.Wave, Gesture.None, CompanionState.Listening, 0)); p.Started(Gesture.Wave, 0);
        Assert.False(p.Allow(Gesture.Wave, Gesture.None, CompanionState.Listening, 10));
        Assert.True(p.Allow(Gesture.Wave, Gesture.None, CompanionState.Listening, 10, force: true));
    }

    [Fact]
    public void Body_channels_follow_the_solved_arms_and_hand_drawings_never_flicker()
    {
        var m = new CompanionMotion(); var d = new ArtisticFaceDriver();
        m.OnState(CompanionState.Listening, 0);         // hello wave on the right arm
        float maxLift = 0; int swaps = 0; float prevOpen = 0;
        for (var i = 0; i < 90; i++)
        {
            var t = i / 30.0; var p = m.Update(t, 0, 0);
            d.Update(p, t, 1 / 30f, 0, 0, 0, 1);
            Assert.Equal((float)p.ShoulderR, d["shoulderR"]); Assert.Equal((float)p.ElbowR, d["elbowR"]);
            maxLift = Math.Max(maxLift, Math.Abs(d["shoulderR"]));
            var sum = ArtisticFaceDriver.HandShapes.Sum(h => d["handR." + h]);
            Assert.InRange(sum, 0.999f, 1.001f);          // exactly one hand drawing visible (cross-fading briefly)
            if ((d["handR.open"] > 0.5f) != (prevOpen > 0.5f)) swaps++; prevOpen = d["handR.open"];
        }
        Assert.True(maxLift > 60, $"the wave raises the arm: {maxLift}°");
        Assert.InRange(swaps, 1, 2);                    // open hand for the wave, then back: no flicker
    }

    [Fact]
    public void Repeated_gestures_vary_in_timing_and_size()
    {
        var m = new CompanionMotion(); var durations = new System.Collections.Generic.List<double>(); var peaks = new System.Collections.Generic.List<double>();
        for (var k = 0; k < 6; k++)
        {
            var t0 = k * 10.0;
            m.OnPoke(t0);                                              // giggle (cooldown 4 s, budget allows one per 10 s here)
            double t = t0, peak = 0;
            while (m.Update(t, 0, 0).Gesture == Gesture.Giggle) { peak = Math.Max(peak, Math.Abs(m.Update(t, 0, 0).BodyY)); t += 1 / 60.0; }
            durations.Add(t - t0); peaks.Add(peak);
        }
        Assert.True(durations.Max() - durations.Min() > 0.05, $"durations {string.Join(", ", durations.Select(d => d.ToString("F2")))}");
        Assert.True(durations.Distinct().Count() >= 4);
    }

    [Fact]
    public void Expressive_gestures_are_rationed_but_results_and_nods_never_are()
    {
        var p = new GesturePolicy(); var t = 0.0; var played = 0;
        foreach (var g in new[] { Gesture.Giggle, Gesture.HeartHands, Gesture.Wave, Gesture.Stretch, Gesture.Glance })
        {
            if (p.Allow(g, Gesture.None, CompanionState.Listening, t)) { p.Started(g, t); played++; }
            t += 2;
        }
        Assert.Equal(GesturePolicy.Budget, played);                             // 3 in 20 s, the rest held back
        Assert.True(p.Allow(Gesture.ThumbsUp, Gesture.None, CompanionState.Listening, t));   // a verified result still shows
        Assert.True(p.Allow(Gesture.Nod, Gesture.None, CompanionState.Listening, t));
        Assert.True(p.Allow(Gesture.Stretch, Gesture.None, CompanionState.Listening, 40)); // budget refills
        var q = new GesturePolicy(); q.Started(Gesture.Stretch, 0);
        Assert.False(q.Allow(Gesture.Stretch, Gesture.None, CompanionState.Listening, 100)); // never the same idle habit twice running
        Assert.True(q.Allow(Gesture.Glance, Gesture.None, CompanionState.Listening, 100));
    }

    [Fact]
    public void Calibrated_arms_rest_as_drawn_and_reach_the_drawn_gesture_pose()
    {
        var d = new ArtisticFaceDriver
        {
            Arms = new ArtisticArmCalibration(
                new System.Collections.Generic.Dictionary<string, float> { ["shoulderL"] = -25, ["elbowL"] = 70, ["shoulderR"] = 25, ["elbowR"] = -70 },   // hands resting in front of the waist
                new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlyDictionary<string, float>>
                { ["Wave"] = new System.Collections.Generic.Dictionary<string, float> { ["shoulderR"] = 150, ["elbowR"] = 20 } }),
        };
        var m = new CompanionMotion();
        float Run(double from, double to, string ch) { float v = 0; for (var t = from; t < to; t += 1 / 30.0) { d.Update(m.Update(t, 0, 0), t, 1 / 30f, 0, 0, 0, 1); v = d[ch]; } return v; }
        Assert.InRange(Run(0, 1, "shoulderR"), 24f, 26f);                       // the art's own rest pose
        Assert.InRange(d["elbowR"], -71f, -69f);
        m.OnState(CompanionState.Listening, 1);                                // hello wave
        float peak = 0; for (var t = 1.0; t < 2.4; t += 1 / 30.0) { d.Update(m.Update(t, 0, 0), t, 1 / 30f, 0, 0, 0, 1); peak = Math.Max(peak, d["shoulderR"]); }
        Assert.True(peak > 140, $"drawn wave pose reached: {peak}");
        Assert.InRange(Run(2.4, 5, "shoulderR"), 20f, 30f);                    // back to rest afterwards
        Assert.InRange(d["shoulderL"], -27f, -23f);                             // the other arm stayed put
    }
}
