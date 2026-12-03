using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Movement levels (Stationary / Relaxed / Active / Energetic) and per-character behaviour profiles on the one
/// shared desktop behaviour engine.</summary>
public sealed class MovementLevelTests
{
    private static readonly Dictionary<string, (double, double)> Clips = new()
    {
        [DesktopBehaviour.Idle] = (2.5, 0), [DesktopBehaviour.Talk] = (2.5, 0), [DesktopBehaviour.Walk] = (1.33, 1.08),
        [DesktopBehaviour.SitDown] = (1.3, 0.2), [DesktopBehaviour.Sit] = (1.67, 0), [DesktopBehaviour.SitTalk] = (2, 0),
        [DesktopBehaviour.StandUp] = (1.3, 0), [DesktopBehaviour.Dance] = (4, 0),
    };
    private static readonly DesktopMonitor Main = new(0, 0, 1920, 1040, 1);

    private static DesktopBehaviourSettings For(MovementLevel level, string? profile = null) => new()
    {
        Level = level, Stationary = level == MovementLevel.Stationary, MoveFrequency = BehaviourProfile.Frequency(level),
        Profile = BehaviourProfile.For(profile), HomeX = 1200, SizeDip = 300, SleepAfterSeconds = 1e9,
    };

    /// <summary>Counts how often each activity starts during a long quiet stretch.</summary>
    private static Dictionary<DesktopActivity, int> Starts(DesktopBehaviourSettings s, double seconds, int seed)
    {
        var b = new DesktopBehaviour(s, Clips, seed); b.SetMonitors([Main]);
        var counts = new Dictionary<DesktopActivity, int>();
        var last = DesktopActivity.Standing;
        for (var t = 0.0; t < seconds; t += 0.1)
        {
            var a = b.Update(t, 0.1).Activity;
            if (a != last) counts[a] = counts.GetValueOrDefault(a) + 1;
            last = a;
        }
        return counts;
    }

    [Fact]
    public void Stationary_never_moves_on_its_own()
    {
        var c = Starts(For(MovementLevel.Stationary), 3600, 1);
        Assert.Equal(0, c.GetValueOrDefault(DesktopActivity.Walking));
        Assert.Equal(0, c.GetValueOrDefault(DesktopActivity.Dancing));
        Assert.Equal(0, c.GetValueOrDefault(DesktopActivity.SittingDown));
    }

    [Fact]
    public void More_active_levels_do_more_and_relaxed_never_dances()
    {
        int Total(MovementLevel l) => Enumerable.Range(1, 4).Sum(seed => Starts(For(l), 3600, seed).Where(kv => kv.Key is DesktopActivity.Walking or DesktopActivity.SittingDown or DesktopActivity.Dancing).Sum(kv => kv.Value));
        var relaxed = Total(MovementLevel.Relaxed); var active = Total(MovementLevel.Active); var energetic = Total(MovementLevel.Energetic);
        Assert.True(relaxed < active && active < energetic, $"relaxed {relaxed}, active {active}, energetic {energetic}");
        Assert.Equal(0, Enumerable.Range(1, 4).Sum(seed => Starts(For(MovementLevel.Relaxed), 3600, seed).GetValueOrDefault(DesktopActivity.Dancing)));
    }

    [Fact]
    public void Energetic_walks_at_the_same_speed_as_active()
    {
        foreach (var level in new[] { MovementLevel.Active, MovementLevel.Energetic })
        {
            var b = new DesktopBehaviour(For(level), Clips, 2); b.SetMonitors([Main]);
            b.Update(0, 0.1); b.WalkTo(400, 0.1);
            var speeds = Enumerable.Range(0, 60).Select(i => b.Update(0.2 + i / 30.0, 1 / 30.0).SpeedPx).Where(v => v > 0).ToList();
            Assert.InRange(speeds.Max(), 1.08 * 300 / 1.0 * 0.53 * 0.99, 1.08 * 300 * 0.53 * 1.01);   // clip root motion × hip height, not faster
        }
    }

    [Fact]
    public void Switching_to_stationary_stops_a_walk_at_once()
    {
        var b = new DesktopBehaviour(For(MovementLevel.Active), Clips, 2); b.SetMonitors([Main]);
        b.Update(0, 0.1); b.WalkTo(300, 0.1);
        for (var t = 0.2; t < 1.5; t += 1 / 30.0) b.Update(t, 1 / 30.0);
        Assert.Equal(DesktopActivity.Walking, b.Activity);
        b.SetSettings(For(MovementLevel.Stationary));
        Assert.Equal(DesktopActivity.Standing, b.Update(1.6, 1 / 30.0).Activity);
    }

    [Fact]
    public void Profiles_give_characters_different_habits()
    {
        int Count(string profile, DesktopActivity a) => Enumerable.Range(1, 6).Sum(seed => Starts(For(MovementLevel.Energetic, profile), 3600, seed).GetValueOrDefault(a));
        Assert.True(Count("calm", DesktopActivity.SittingDown) > Count("energetic", DesktopActivity.SittingDown), "Sage (calm) sits more than Kai (energetic)");
        Assert.True(Count("playful", DesktopActivity.Dancing) > Count("composed", DesktopActivity.Dancing), "Zara (playful) dances more than Rehan (composed)");
        Assert.Equal("default", BehaviourProfile.For("unknown").Name);
        Assert.Equal(MovementLevel.Active, BehaviourProfile.ParseLevel(null));
        Assert.Equal(MovementLevel.Energetic, BehaviourProfile.ParseLevel("Energetic"));
    }
}
