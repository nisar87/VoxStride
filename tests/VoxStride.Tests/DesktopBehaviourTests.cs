using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>The shared desktop behaviour controller (Interactive 3D): wandering, sitting, sleeping, returning home for a
/// conversation, stationary mode, bounds, multiple monitors/DPI, and walking at the clip's own pace (no foot sliding).</summary>
public sealed class DesktopBehaviourTests
{
    private static readonly Dictionary<string, (double, double)> Clips = new()
    {
        [DesktopBehaviour.Idle] = (2.5, 0), [DesktopBehaviour.Talk] = (2.5, 0), [DesktopBehaviour.Walk] = (1.33, 1.08),
        [DesktopBehaviour.SitDown] = (1.3, 0.2), [DesktopBehaviour.Sit] = (1.67, 0), [DesktopBehaviour.SitTalk] = (2, 0),
        [DesktopBehaviour.StandUp] = (1.3, 0), [DesktopBehaviour.Dance] = (4, 0),
    };

    private static readonly DesktopMonitor Main = new(0, 0, 1920, 1040, 1);

    private static List<DesktopFrame> Run(DesktopBehaviour b, double from, double seconds, double dt = 1 / 30.0)
    {
        var frames = new List<DesktopFrame>();
        for (var t = from; t < from + seconds; t += dt) frames.Add(b.Update(t, dt));
        return frames;
    }

    [Fact]
    public void Walking_moves_at_the_clips_own_pace_so_feet_do_not_slide()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 1, HomeX = 1600, SizeDip = 300 }, Clips, seed: 3);
        b.SetMonitors([Main]);
        var frames = Run(b, 0, 400);
        var walking = frames.Where(f => f.Activity == DesktopActivity.Walking && f.SpeedPx > 0).ToList();
        Assert.NotEmpty(walking);
        var full = 1.08 * 300 * 0.53;                                        // clip speed × on-screen hip height
        Assert.All(walking, f => Assert.True(f.SpeedPx <= full + 1e-6));
        Assert.Contains(walking, f => Math.Abs(f.SpeedPx - full) < 1e-6);
        for (var i = 1; i < frames.Count; i++)                              // the window moves exactly as far as the feet do
            if (frames[i].Activity == DesktopActivity.Walking && frames[i - 1].Activity == DesktopActivity.Walking)
                Assert.True(Math.Abs(frames[i].FeetX - frames[i - 1].FeetX) <= frames[i].SpeedPx / 30.0 + 1e-6);
        Assert.All(walking, f => Assert.Equal(90, Math.Abs(f.FacingYawDeg), 3)); // walks side-on, turned toward where it goes
        Assert.All(walking, f => Assert.True(f.ArmsProcedural < 0.9f || f.SpeedPx < full));
    }

    [Fact]
    public void A_conversation_brings_the_character_home_facing_the_user()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { HomeX = 1600, SizeDip = 300 }, Clips);
        b.SetMonitors([Main]);
        b.Update(0, 0); b.Dragged(400, 0, makeHome: false);                 // somewhere else
        b.SetState(CompanionState.Listening, 1);
        var frames = Run(b, 1, 15);
        var last = frames[^1];
        Assert.Equal(1600, last.FeetX, 0);
        Assert.Equal(DesktopActivity.Standing, last.Activity);
        Assert.Equal(0, last.FacingYawDeg, 3);
        Assert.Equal(DesktopBehaviour.Talk, last.Clip);
        Assert.Contains(frames, f => f.Activity == DesktopActivity.Walking);
    }

    [Fact]
    public void Stationary_and_non_interactive_characters_never_walk()
    {
        foreach (var s in new[] { new DesktopBehaviourSettings { Stationary = true, MoveFrequency = 1, HomeX = 1000 }, new DesktopBehaviourSettings { Interactive = false, MoveFrequency = 1, HomeX = 1000 } })
        {
            var b = new DesktopBehaviour(s, Clips, seed: 5); b.SetMonitors([Main]);
            var frames = Run(b, 0, 600);
            Assert.DoesNotContain(frames, f => f.Activity is DesktopActivity.Walking or DesktopActivity.Turning);
            Assert.All(frames, f => Assert.Equal(1000, f.FeetX, 3));
            b.SetState(CompanionState.Speaking, 600);
            Assert.All(Run(b, 600, 10), f => Assert.Equal(1000, f.FeetX, 3));
        }
    }

    [Fact]
    public void User_bounds_and_the_work_area_are_never_left()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 1, HomeX = 900, Bounds = (600, 1200), SizeDip = 300 }, Clips, seed: 7);
        b.SetMonitors([Main]);
        var frames = Run(b, 0, 900);
        Assert.Contains(frames, f => f.Activity == DesktopActivity.Walking);
        Assert.All(frames, f => Assert.InRange(f.FeetX, 600, 1200));
        Assert.All(frames, f => Assert.Equal(1040, f.FeetY, 3));             // stands on the taskbar (work-area bottom)
    }

    [Fact]
    public void Second_monitor_with_higher_DPI_scales_size_and_pace_and_never_walks_across()
    {
        var second = new DesktopMonitor(1920, 0, 2560, 1380, 1.5);
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 1, HomeX = 3000, SizeDip = 300 }, Clips, seed: 9);
        b.SetMonitors([Main, second]);
        var frames = Run(b, 0, 600);
        Assert.All(frames, f => Assert.InRange(f.FeetX, 1920, 4480));
        Assert.All(frames, f => Assert.Equal(1380, f.FeetY, 3));
        var w = frames.Where(f => f.Activity == DesktopActivity.Walking).Max(f => f.SpeedPx);
        Assert.Equal(1.08 * 300 * 1.5 * 0.53, w, 3);
        b.Dragged(1000, 600, makeHome: true);                                // dropped on the main monitor: new home there
        b.SetState(CompanionState.Speaking, 601);
        Assert.Equal(1040, Run(b, 601, 5)[^1].FeetY, 3);
    }

    [Fact]
    public void Sits_then_sleeps_after_a_quiet_time_and_wakes_for_a_conversation()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 1, HomeX = 1000, SleepAfterSeconds = 120, Stationary = true }, Clips, seed: 11);
        b.SetMonitors([Main]);
        var frames = Run(b, 0, 400);
        Assert.Contains(frames, f => f.Activity == DesktopActivity.Sleeping && f.Sleepy);
        b.SetState(CompanionState.Listening, 400);
        var wake = Run(b, 400, 5);
        Assert.Contains(wake, f => f.Activity == DesktopActivity.StandingUp);
        Assert.Equal(DesktopActivity.Standing, wake[^1].Activity);
    }

    [Fact]
    public void Direct_requests_walk_sit_stand_dance_and_sleep()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 0, HomeX = 1500, SizeDip = 300 }, Clips);
        b.SetMonitors([Main]);
        Run(b, 0, 1);
        b.WalkTo(500, 1);
        var walk = Run(b, 1, 12);
        Assert.Contains(walk, f => f.Activity == DesktopActivity.Walking && f.FacingYawDeg < -89);   // turned toward the left
        Assert.Equal(500, walk[^1].FeetX, 0);
        b.SitNow(13); var sit = Run(b, 13, 3);
        Assert.Equal(DesktopActivity.Sitting, sit[^1].Activity);
        Assert.Equal(DesktopBehaviour.Sit, sit[^1].Clip);
        b.SleepNow(16); Assert.True(Run(b, 16, 1)[^1].Sleepy);
        b.StandNow(17); Assert.Equal(DesktopActivity.Standing, Run(b, 17, 3)[^1].Activity);
        b.DanceNow(20); Assert.Equal(DesktopBehaviour.Dance, Run(b, 20, 1)[^1].Clip);
        Assert.Equal(DesktopActivity.Standing, Run(b, 21, 9)[^1].Activity);    // a dance ends by itself
    }

    [Fact]
    public void Never_wandering_means_no_spontaneous_sitting_or_walking_after_a_requested_sit()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 0, HomeX = 1000, SleepAfterSeconds = 10000 }, Clips, seed: 21);
        b.SetMonitors([Main]);
        Run(b, 0, 1); b.SitNow(1); Run(b, 1, 3); b.StandNow(4);
        var after = Run(b, 4, 600);
        Assert.DoesNotContain(after.Skip(60), f => f.Activity is DesktopActivity.SittingDown or DesktopActivity.Walking or DesktopActivity.Dancing);
    }

    [Fact]
    public void Busy_user_and_pointer_stop_wandering_and_dancing()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 1, HomeX = 1000, SleepAfterSeconds = 5000 }, Clips, seed: 13);
        b.SetMonitors([Main]); b.SetUserBusy(true);
        Assert.DoesNotContain(Run(b, 0, 600), f => f.Activity is DesktopActivity.Walking or DesktopActivity.Dancing or DesktopActivity.SittingDown);
        b.SetUserBusy(false);
        var frames = Run(b, 600, 600);
        var i = frames.FindIndex(f => f.Activity == DesktopActivity.Walking);
        Assert.True(i >= 0);
        b.PointerOver(600 + i / 30.0);
        var after = Run(b, 600 + i / 30.0 + 0.01, 2);
        Assert.Equal(DesktopActivity.Standing, after[^1].Activity);
        Assert.Equal(0, after[^1].FacingYawDeg, 3);
    }
}
