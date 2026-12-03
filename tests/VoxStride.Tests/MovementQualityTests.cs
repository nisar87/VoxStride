using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>M7 movement defects found in the real-desktop recordings: the whole character sank into the taskbar while
/// standing and bobbed while walking (hip drop read as "sitting"), turned on the spot with planted feet (180° in 0.35 s),
/// stopped dead mid-stride, kept a side-on facing after being dragged mid-walk, and ignored a walk request while seated.</summary>
public sealed class MovementQualityTests
{
    private static readonly Dictionary<string, (double, double)> Clips = new()
    {
        [DesktopBehaviour.Idle] = (2.5, 0), [DesktopBehaviour.Talk] = (2.5, 0), [DesktopBehaviour.Walk] = (1.33, 1.08),
        [DesktopBehaviour.SitDown] = (1.3, 0.2), [DesktopBehaviour.Sit] = (1.67, 0), [DesktopBehaviour.SitTalk] = (2, 0),
        [DesktopBehaviour.StandUp] = (1.3, 0), [DesktopBehaviour.Dance] = (4, 0),
    };
    private static readonly DesktopMonitor Main = new(0, 0, 1920, 1040, 1);
    private const double Dt = 1 / 60.0;
    private static double Full => 1.08 * 300 * 0.53;

    private static DesktopBehaviour Make()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 0, HomeX = 1500, SizeDip = 300 }, Clips);
        b.SetMonitors([Main]);
        b.Update(0, 0);
        return b;
    }

    private static List<(double T, DesktopFrame F)> Run(DesktopBehaviour b, double from, double seconds)
    {
        var r = new List<(double, DesktopFrame)>();
        for (var t = from; t < from + seconds; t += Dt) r.Add((t, b.Update(t, Dt)));
        return r;
    }

    [Fact]
    public void Standing_walking_and_dancing_never_move_the_window_vertically()
    {
        // drops (metres) as the clips give them: idle knee bend 0.044–0.053, walk bob 0–0.057, dance 0.006–0.08 hip heights
        foreach (var a in new[] { DesktopActivity.Standing, DesktopActivity.Walking, DesktopActivity.Turning, DesktopActivity.Dancing })
            foreach (var drop in new[] { 0f, 0.04f, 0.05f, 0.08f, 0.2f })
                Assert.Equal(0f, DesktopBehaviour.SeatBlend(a, drop, 0.04f, 0.37f));
        Assert.Equal(0f, DesktopBehaviour.SeatBlend(DesktopActivity.SittingDown, 0.04f, 0.04f, 0.37f));   // starts exactly where standing left off
        Assert.Equal(1f, DesktopBehaviour.SeatBlend(DesktopActivity.Sitting, 0.37f, 0.04f, 0.37f));
        Assert.Equal(1f, DesktopBehaviour.SeatBlend(DesktopActivity.Sleeping, 0.37f, 0.04f, 0.37f));
        Assert.InRange(DesktopBehaviour.SeatBlend(DesktopActivity.StandingUp, 0.2f, 0.04f, 0.37f), 0.4f, 0.6f);
    }

    [Fact]
    public void A_walk_eases_in_and_out_and_stops_exactly_on_its_goal_facing_the_user()
    {
        var b = Make();
        b.WalkTo(700, 0);
        var run = Run(b, 0, 6);
        var last = run[^1].F;
        Assert.Equal(700, last.FeetX, 0);
        Assert.Equal(0, last.FacingYawDeg, 3);
        Assert.Equal(DesktopActivity.Standing, last.Activity);
        // no sudden speed changes: at most full speed gained or lost per 0.15 s (the crossfades are 0.3–0.4 s)
        for (var i = 1; i < run.Count; i++)
            Assert.True(Math.Abs(run[i].F.SpeedPx - run[i - 1].F.SpeedPx) <= Full * Dt / 0.15 + 1e-6,
                $"speed jumped {run[i - 1].F.SpeedPx:F1} -> {run[i].F.SpeedPx:F1} at {run[i].T:F2}s ({run[i].F.Activity})");
        // the window only moves while the walk clip plays (no gliding while idle)
        Assert.All(run.Where(r => r.F.SpeedPx > 1 && r.F.Activity != DesktopActivity.Turning), r => Assert.Equal(DesktopBehaviour.Walk, r.F.Clip));
    }

    [Fact]
    public void A_u_turn_slows_through_zero_instead_of_snapping_round()
    {
        var b = Make();
        b.WalkTo(300, 0);
        Run(b, 0, 2);                                                        // walking left at full pace
        b.WalkTo(1700, 2);                                                   // the user calls it back the other way
        var run = Run(b, 2, 1.2);
        var turn = run.Where(r => r.F.Activity == DesktopActivity.Turning).ToList();
        Assert.True(turn.Count * Dt >= 0.55, $"a half turn should take ~0.64 s, took {turn.Count * Dt:F2}s");
        Assert.Contains(turn, r => Math.Abs(r.F.FacingYawDeg) < 10);       // passes through facing the user
        for (var i = 1; i < run.Count; i++)
        {
            Assert.True(Math.Abs(run[i].F.FeetX - run[i - 1].F.FeetX) <= Full * Dt + 1e-6);   // never faster than walking
            Assert.True(Math.Abs(run[i].F.SpeedPx - run[i - 1].F.SpeedPx) <= Full * Dt / 0.1 + 1e-6);
        }
        Assert.Equal(1700, Run(b, 3.2, 8)[^1].F.FeetX, 0);
    }

    [Fact]
    public void Walking_side_on_moves_with_the_feet_even_during_the_turn()
    {
        var b = Make();
        b.WalkTo(700, 0);
        foreach (var (_, f) in Run(b, 0, 0.6))
            Assert.True(f.SpeedPx <= Full * Math.Abs(Math.Sin(f.FacingYawDeg * Math.PI / 180)) + 1e-6, $"faster than the feet at yaw {f.FacingYawDeg:F0}");
    }

    [Fact]
    public void Asked_to_walk_while_seated_it_stands_up_then_walks()
    {
        var b = Make();
        b.SitNow(0); Run(b, 0, 3);
        Assert.Equal(DesktopActivity.Sitting, b.Activity);
        b.WalkTo(600, 3);
        var run = Run(b, 3, 10);
        Assert.Contains(run, r => r.F.Activity == DesktopActivity.StandingUp);
        Assert.Contains(run, r => r.F.Activity == DesktopActivity.Walking);
        Assert.Equal(600, run[^1].F.FeetX, 0);
    }

    [Fact]
    public void Dropped_mid_walk_it_turns_to_face_the_user()
    {
        var b = Make();
        b.WalkTo(300, 0); Run(b, 0, 1.5);
        Assert.Equal(DesktopActivity.Walking, b.Activity);
        b.Dragged(900, 1.5, makeHome: false);
        var last = Run(b, 1.5, 1)[^1].F;
        Assert.Equal(0, last.FacingYawDeg, 3);
        Assert.Equal(900, last.FeetX, 0);
    }

    [Fact]
    public void The_pointer_stops_a_walk_within_a_step_not_on_the_spot()
    {
        var b = Make();
        b.WalkTo(300, 0); Run(b, 0, 1.5);
        var x0 = b.Update(1.5, Dt).FeetX;
        b.PointerOver(1.5);
        var run = Run(b, 1.5 + Dt, 1);
        var slid = Math.Abs(run[^1].F.FeetX - x0);
        Assert.InRange(slid, 5, Full * 0.35);                                // a short natural stop
        Assert.Equal(0, run[^1].F.FacingYawDeg, 3);
    }
}
