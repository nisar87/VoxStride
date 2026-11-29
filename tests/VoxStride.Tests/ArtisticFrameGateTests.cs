using System;
using System.IO;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using VoxStride.Contracts;
using Xunit;

namespace VoxStride.Tests;

public class ArtisticFrameGateTests
{
    internal static ArtisticRig SyntheticKit()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        return ArtisticRig.LoadPackage(File.ReadAllBytes(Path.Combine(dir!.FullName, "tests", "fixtures", "artistic", "kit-synthetic.vxart")));
    }

    [Fact]
    public void Skips_invisible_changes_and_never_skips_visible_ones()
    {
        var rig = SyntheticKit(); var pose = new ArtisticPose(rig); var gate = new ArtisticFrameGate();
        const float scale = 0.2f; // 1536 px canvas shown ~300 px tall
        pose.Evaluate();
        Assert.True(gate.ShouldRender(pose, 240, 300, scale, 0));      // first frame
        Assert.False(gate.ShouldRender(pose, 240, 300, scale, 0.1));   // identical
        pose.Set("breath", 0.02f); pose.Evaluate();                     // ~0.4 canvas px = 0.07 display px
        Assert.False(gate.ShouldRender(pose, 240, 300, scale, 0.2));
        pose.Set("breath", 1f); pose.Evaluate();                        // whole breath: visible
        Assert.True(gate.ShouldRender(pose, 240, 300, scale, 0.3));
        pose.Set("blinkL", 0.3f); pose.Evaluate();                      // closed-lid art fading in
        Assert.True(gate.ShouldRender(pose, 240, 300, scale, 0.4));
        Assert.True(gate.ShouldRender(pose, 360, 450, scale, 0.5));     // resized
        Assert.False(gate.ShouldRender(pose, 360, 450, scale, 1.0));
        Assert.True(gate.ShouldRender(pose, 360, 450, scale, 2.6));     // safety redraw
        Assert.Equal(5, gate.Drawn); Assert.Equal(3, gate.Skipped);
    }

    [Fact]
    public void Idle_companion_skips_most_frames_but_draws_every_blink()
    {
        var rig = SyntheticKit(); var pose = new ArtisticPose(rig); var gate = new ArtisticFrameGate(); var d = new ArtisticFaceDriver(3);
        var listening = new CompanionPose { State = CompanionState.Listening, Lid = 1 };
        int blinkFrames = 0, blinkDrawn = 0;
        for (var i = 0; i < 30 * 60; i++)   // one minute at 30 fps, idle
        {
            var t = i / 30.0;
            d.Update(listening, t, 1 / 30f, 0, 0, 0, 1); d.ApplyTo(pose); pose.Evaluate();
            var drawn = gate.ShouldRender(pose, 240, 300, 0.2f, t);
            if (d["blinkL"] > 0.05f) { blinkFrames++; if (drawn) blinkDrawn++; }
        }
        Assert.True(blinkFrames > 0);
        Assert.True(blinkDrawn >= blinkFrames * 0.8, $"blink frames drawn {blinkDrawn}/{blinkFrames}");
        Assert.True(gate.Skipped > gate.Drawn * 2, $"drawn {gate.Drawn}, skipped {gate.Skipped}");
    }
}
