using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

/// <summary>M4 animation variety: small idle gestures (wave, stretch, look around, head tilt, celebrate, think) chosen by the
/// shared desktop behaviour in each character's own style, played by the shared procedural gesture system.</summary>
public sealed class IdleGestureTests
{
    private static readonly Dictionary<string, (double, double)> Clips = new()
    {
        [DesktopBehaviour.Idle] = (2.5, 0), [DesktopBehaviour.Talk] = (2.5, 0), [DesktopBehaviour.Walk] = (1.33, 1.08),
        [DesktopBehaviour.SitDown] = (1.3, 0.2), [DesktopBehaviour.Sit] = (1.67, 0), [DesktopBehaviour.SitTalk] = (2, 0),
        [DesktopBehaviour.StandUp] = (1.3, 0), [DesktopBehaviour.Dance] = (4, 0),
    };
    private static readonly DesktopMonitor Main = new(0, 0, 1920, 1040, 1);
    private static readonly Gesture[] Idle = [Gesture.Wave, Gesture.Stretch, Gesture.Glance, Gesture.HeadTilt, Gesture.Celebrate, Gesture.Think];

    private static DesktopBehaviourSettings For(string profile, MovementLevel level = MovementLevel.Active) => new()
    {
        Level = level, Profile = BehaviourProfile.For(profile), MoveFrequency = BehaviourProfile.Frequency(level),
        Stationary = level == MovementLevel.Stationary, HomeX = 1500, SizeDip = 300,
    };

    /// <summary>Gestures started over an hour (any number of seeds), counted while standing still (walks disabled by bounds).</summary>
    private static Dictionary<Gesture, int> Count(DesktopBehaviourSettings s, int seeds = 4, Action<DesktopBehaviour>? setup = null)
    {
        var c = new Dictionary<Gesture, int>();
        for (var seed = 1; seed <= seeds; seed++)
        {
            var b = new DesktopBehaviour(s, Clips, seed); b.SetMonitors([Main]);
            setup?.Invoke(b);
            for (var t = 0.0; t < 3600; t += 0.1)
            {
                var f = b.Update(t, 0.1);
                if (f.Gesture != Gesture.None) { Assert.Equal(DesktopActivity.Standing, f.Activity); c[f.Gesture] = c.GetValueOrDefault(f.Gesture) + 1; }
            }
        }
        return c;
    }

    [Fact]
    public void Every_idle_gesture_appears_and_each_character_has_its_own_taste()
    {
        var all = new HashSet<Gesture>();
        foreach (var p in new[] { "graceful", "playful", "confident", "energetic", "calm", "composed", "curious" }) all.UnionWith(Count(For(p)).Keys);
        Assert.True(all.SetEquals(Idle), "seen: " + string.Join(", ", all));
        int N(string p, Gesture g) => Count(For(p)).GetValueOrDefault(g);
        Assert.True(N("calm", Gesture.Think) > N("energetic", Gesture.Think), "Sage thinks more than Kai");
        Assert.True(N("energetic", Gesture.Stretch) > N("calm", Gesture.Stretch), "Kai stretches more than Sage");
        Assert.True(N("curious", Gesture.Glance) > N("playful", Gesture.Glance), "Vela looks around more than Zara");
        Assert.Equal(0, N("calm", Gesture.Celebrate));                       // Sage and Rehan never celebrate out of nowhere
        Assert.Equal(0, N("composed", Gesture.Celebrate));
    }

    [Fact]
    public void Levels_change_how_often_and_stationary_or_idle_off_means_none()
    {
        int Total(MovementLevel l) => Count(For("graceful", l)).Values.Sum();
        Assert.True(Total(MovementLevel.Energetic) > Total(MovementLevel.Active));
        Assert.True(Total(MovementLevel.Active) > Total(MovementLevel.Relaxed));
        Assert.True(Total(MovementLevel.Relaxed) > 0);
        Assert.Equal(0, Total(MovementLevel.Stationary));
        Assert.Empty(Count(For("graceful") with { IdleAnimations = false }));
    }

    [Fact]
    public void Never_the_same_gesture_twice_running_and_never_in_a_conversation()
    {
        var b = new DesktopBehaviour(For("curious", MovementLevel.Energetic), Clips, 5); b.SetMonitors([Main]);
        var seq = new List<Gesture>();
        for (var t = 0.0; t < 3600; t += 0.1) { var g = b.Update(t, 0.1).Gesture; if (g != Gesture.None) seq.Add(g); }
        for (var i = 1; i < seq.Count; i++) Assert.NotEqual(seq[i - 1], seq[i]);

        var talk = new DesktopBehaviour(For("curious", MovementLevel.Energetic), Clips, 5); talk.SetMonitors([Main]);
        talk.SetState(CompanionState.Speaking, 0);                           // an exchange in progress: attentive, no idle gestures
        for (var t = 0.0; t < 600; t += 0.1) Assert.Equal(Gesture.None, talk.Update(t, 0.1).Gesture);
    }

    [Fact]
    public void In_a_quiet_live_conversation_idle_life_returns_and_speaking_brings_it_home()
    {
        var b = new DesktopBehaviour(For("playful", MovementLevel.Energetic), Clips, 7); b.SetMonitors([Main]);
        b.Update(0, 0.1);
        b.SetState(CompanionState.Listening, 0.1); b.SetState(CompanionState.Hearing, 1); b.SetState(CompanionState.Speaking, 3);
        b.SetState(CompanionState.Listening, 6);                            // Live between turns: listening for minutes
        var gestures = 0; var away = 0.0; var during = new List<DesktopFrame>();
        for (var t = 6.0; t < 600; t += 0.1)
        {
            var f = b.Update(t, 0.1);
            if (t < 6 + DesktopBehaviour.QuietSeconds - 0.5) during.Add(f);
            if (f.Gesture != Gesture.None) gestures++;
            away = Math.Max(away, Math.Abs(f.FeetX - b.HomeX));
        }
        Assert.All(during, f => Assert.Equal(Gesture.None, f.Gesture));     // right after a turn: still attentive
        Assert.True(gestures >= 5, $"only {gestures} idle gestures in ten quiet minutes");
        Assert.True(away > 50, "it should move about a little");
        Assert.True(away <= 1920 * 0.2 + 1, $"walked {away:F0} px from home while Live is on");
        b.SetState(CompanionState.Hearing, 600);                             // the user speaks: home, facing them
        DesktopFrame last = default;
        for (var t = 600.0; t < 640; t += 0.1) last = b.Update(t, 0.1);
        Assert.Equal(b.HomeX, last.FeetX, 0);
        Assert.Equal(0, last.FacingYawDeg, 3);
    }

    [Fact]
    public void A_requested_gesture_plays_once_standing_even_in_a_conversation()
    {
        var b = new DesktopBehaviour(For("graceful"), Clips, 2); b.SetMonitors([Main]);
        b.Update(0, 0.1); b.SetState(CompanionState.Listening, 0.1);
        b.GestureNow(Gesture.Wave, 0.2);
        Assert.Equal(Gesture.Wave, b.Update(0.3, 0.1).Gesture);
        Assert.Equal(Gesture.None, b.Update(0.4, 0.1).Gesture);              // one-shot
    }

    [Fact]
    public void The_motion_system_plays_head_tilt_and_think_with_the_usual_rules()
    {
        var m = new CompanionMotion(3); m.OnState(CompanionState.Off, 0);
        var rest = m.Update(50, 0, 0);
        Assert.True(m.PerformIdle(Gesture.Think, 100));
        var think = m.Update(101.2, 0, 0);
        Assert.Equal(Gesture.Think, think.Gesture);
        Assert.True(think.ShoulderR != rest.ShoulderR || think.ElbowR != rest.ElbowR, "Think raises a hand to the chin");
        Assert.False(m.PerformIdle(Gesture.Think, 110));                     // cooldown
        Assert.True(m.PerformIdle(Gesture.HeadTilt, 140));
        Assert.True(Math.Abs(m.Update(140.6, 0, 0).HeadTilt) > 5);

        var calm = new CompanionMotion(3) { ReducedMotion = true };
        Assert.False(calm.PerformIdle(Gesture.Wave, 10));                    // reduced motion: none
    }
}
