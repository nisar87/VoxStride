using System;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public class ArtisticFaceDriverTests
{
    private const float Dt = 1 / 30f;

    private static float Run(ArtisticFaceDriver d, CompanionPose p, ref double t, int frames, string channel)
    {
        float v = 0;
        for (var i = 0; i < frames; i++) { d.Update(p, t, Dt, 0, 0, 0, 1); t += Dt; v = d[channel]; }
        return v;
    }

    [Fact]
    public void Speech_opens_quickly_and_closes_when_playback_stops()
    {
        var d = new ArtisticFaceDriver(); double t = 0;
        var talk = new CompanionPose { Mouth = Viseme.A, MouthOpen = 0.8 };
        var opened = Run(d, talk, ref t, 3, "mouthOpen");              // 100 ms
        Assert.True(opened > 0.6f, $"open after 100 ms: {opened}");
        Assert.True(d["mouthA"] > 0.3f, $"A weight {d["mouthA"]}");
        var closed = Run(d, new CompanionPose { Mouth = Viseme.Rest }, ref t, 9, "mouthOpen"); // 300 ms of silence
        Assert.True(closed < 0.02f, $"still open after silence: {closed}");
        Run(d, new CompanionPose { Mouth = Viseme.Rest }, ref t, 30, "mouthOpen");
        Assert.Equal(0f, d["mouthOpen"]);
        foreach (var c in ArtisticFaceDriver.VisemeChannels) Assert.True(d[c] < 0.01f, $"{c} = {d[c]}");
    }

    [Fact]
    public void Quiet_noise_below_the_gate_does_not_move_the_mouth()
    {
        var d = new ArtisticFaceDriver(); double t = 0;
        var v = Run(d, new CompanionPose { Mouth = Viseme.A, MouthOpen = 0.02 }, ref t, 30, "mouthOpen");
        Assert.Equal(0f, v);
    }

    [Fact]
    public void Closed_shapes_stay_closed_and_weights_never_exceed_one()
    {
        var d = new ArtisticFaceDriver(); double t = 0;
        var seq = new[] { Viseme.A, Viseme.M, Viseme.E, Viseme.O, Viseme.F, Viseme.Big, Viseme.Laugh, Viseme.Rest, Viseme.Yawn, Viseme.Sad };
        for (var i = 0; i < 400; i++)
        {
            var v = seq[i * 7 % seq.Length];
            d.Update(new CompanionPose { Mouth = v, MouthOpen = (i % 5) / 4.0 }, t, Dt, 0, 0, 0, 1); t += Dt;
            var op = new float[6]; var contrib = new float[6]; float sum = 0;
            for (var k = 0; k < 6; k++) { op[k] = d[ArtisticFaceDriver.VisemeChannels[k]]; Assert.InRange(op[k], 0f, 1f); sum += d.ShapeWeight(k); }
            Assert.True(sum <= 1.0001f, $"weights {sum}");
            ArtisticFaceDriver.StackContributions(op, contrib);
            for (var k = 0; k < 6; k++) Assert.True(Math.Abs(contrib[k] - d.ShapeWeight(k)) < 1e-4f, $"shape {k}: shows {contrib[k]}, weight {d.ShapeWeight(k)}");
            Assert.InRange(d["mouthOpen"], 0f, 1f);
        }
        Assert.Equal(0f, ArtisticFaceDriver.OpenTarget(Viseme.M, 1));
        Assert.Equal(0f, ArtisticFaceDriver.OpenTarget(Viseme.Rest, 1));
    }

    [Fact]
    public void Painted_mouth_shapes_never_show_two_outlines_at_30_fps()
    {
        // production-art review 2026-11-30: a dissolve between two painted mouths shows two lip outlines (a ghost); swaps are
        // cuts, so at 30 fps no frame has a half-transparent shape and at 60 fps at most one frame per swap
        foreach (var dt in new[] { 1 / 30f, 1 / 60f })
        {
            var d = new ArtisticFaceDriver(); double t = 0; int partial = 0, swaps = 0; int last = -1;
            var seq = new[] { Viseme.A, Viseme.E, Viseme.O, Viseme.F, Viseme.A, Viseme.Rest, Viseme.O, Viseme.E };
            for (var i = 0; i < (int)(12 / dt); i++)
            {
                var v = seq[(int)(t / 0.18) % seq.Length];
                d.Update(new CompanionPose { Mouth = v, MouthOpen = v == Viseme.Rest ? 0 : 0.9 }, t, dt, 0, 0, 0, 1); t += dt;
                int shown = -1, half = 0;
                for (var k = 0; k < ArtisticFaceDriver.VisemeChannels.Length; k++)
                {
                    var o = d[ArtisticFaceDriver.VisemeChannels[k]];
                    if (o > 0.1f && o < 0.9f) half++;
                    if (o >= 0.9f) shown = k;
                }
                if (half > 0) partial++;
                if (shown != last && shown >= 0) { swaps++; last = shown; }
            }
            Assert.True(swaps > 20, $"swaps {swaps}");
            if (dt > 1 / 40f) Assert.Equal(0, partial);
            else Assert.True(partial <= swaps * 2, $"{partial} blended frames for {swaps} swaps at 60 fps");
        }
    }

    [Fact]
    public void Rapid_syllables_do_not_flicker()
    {
        // alternate open/closed every 40 ms (the analysis window): the smoothed mouth must not jump by more than ~70 % in one frame
        var d = new ArtisticFaceDriver(); double t = 0; float prev = 0, maxStep = 0;
        for (var i = 0; i < 120; i++)
        {
            d.Update(new CompanionPose { Mouth = i % 2 == 0 ? Viseme.A : Viseme.M, MouthOpen = i % 2 == 0 ? 1 : 0 }, t, 0.04f, 0, 0, 0, 1); t += 0.04;
            maxStep = Math.Max(maxStep, Math.Abs(d["mouthOpen"] - prev)); prev = d["mouthOpen"];
        }
        Assert.True(maxStep < 0.75f, $"step {maxStep}");
    }

    [Fact]
    public void Saccades_are_small_held_and_deterministic()
    {
        var a = new ArtisticFaceDriver(3); var b = new ArtisticFaceDriver(3); double t = 0; int changes = 0; float prev = 0;
        for (var i = 0; i < 300; i++)   // 10 s
        {
            a.Update(default, t, Dt, 0, 0, 0, 1); b.Update(default, t, Dt, 0, 0, 0, 1); t += Dt;
            Assert.Equal(a["gazeX"], b["gazeX"]);
            Assert.InRange(a["gazeX"], -0.07f, 0.07f);
            if (a["gazeX"] != prev) changes++; prev = a["gazeX"];
        }
        Assert.InRange(changes, 3, 20); // jumps every 0.6–2.6 s, held in between
    }

    [Fact]
    public void Expressions_blinks_and_reduced_motion()
    {
        var d = new ArtisticFaceDriver(); double t = 0;
        Run(d, new CompanionPose { Mood = Mood.Surprised, Smile = 1.2, HeadTilt = 14, HappyEyes = true }, ref t, 90, "surprise");
        Assert.True(d["surprise"] > 0.9f && d["smile"] > 0.9f && d["headRoll"] > 0.9f);
        Assert.True(d["blinkL"] >= 0.45f && d["blinkL"] == d["blinkR"]);
        var still = new ArtisticFaceDriver(); t = 0;
        for (var i = 0; i < 90; i++) { still.Update(new CompanionPose { HeadTilt = 14 }, t, Dt, 0, 4, 0, 0); t += Dt; }
        Assert.Equal(0f, still["headRoll"]); Assert.Equal(0f, still["headYaw"]); Assert.True(still["breath"] <= 0.2f);
    }

    [Fact]
    public void Driver_channels_drive_matching_rig_parameters_and_ignore_the_rest()
    {
        var m = new System.Text.Json.Nodes.JsonObject
        {
            ["schemaVersion"] = 1, ["characterId"] = "t", ["canvas"] = new System.Text.Json.Nodes.JsonObject { ["width"] = 10, ["height"] = 10 }, ["atlas"] = "atlas.png",
            ["parameters"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["name"] = "mouthA", ["min"] = 0, ["max"] = 1, ["default"] = 0 }),
            ["parts"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = "mouth.a", ["drawOrder"] = 0, ["opacity"] = 1, ["vertices"] = new System.Text.Json.Nodes.JsonArray(0, 0, 10, 0, 0, 10), ["uvs"] = new System.Text.Json.Nodes.JsonArray(0, 0, 1, 0, 0, 1), ["indices"] = new System.Text.Json.Nodes.JsonArray(0, 1, 2),
                // a painted mouth-shape variant: invisible at rest (explicit key at the default), fully shown at 1
                ["keys"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["param"] = "mouthA", ["value"] = 0, ["opacity"] = 0 }, new System.Text.Json.Nodes.JsonObject { ["param"] = "mouthA", ["value"] = 1, ["opacity"] = 1 }),
            }),
        };
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        var rig = ArtisticRig.Load(System.Text.Encoding.UTF8.GetBytes(m.ToJsonString()), n => n == "atlas.png" ? png : null);
        var pose = new ArtisticPose(rig); pose.Evaluate();
        Assert.Equal(0f, pose.Opacity[0]);
        var d = new ArtisticFaceDriver(); double t = 0;
        for (var i = 0; i < 10; i++) { d.Update(new CompanionPose { Mouth = Viseme.A, MouthOpen = 1 }, t, Dt, 0, 0, 0, 1); t += Dt; }
        d.ApplyTo(pose); pose.Evaluate();
        Assert.True(pose.Opacity[0] > 0.8f, $"variant opacity {pose.Opacity[0]}");
    }

    /// <summary>A package built by tools/AvatarArt/kit_build.py from a synthetic kit (flat shapes, not art) must load in the
    /// runtime, be identical to the master at rest (every variant invisible) and show each painted shape on its channel.</summary>
    [Fact]
    public void Kit_builder_package_loads_and_its_variants_follow_the_driver()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var rig = ArtisticRig.LoadPackage(System.IO.File.ReadAllBytes(System.IO.Path.Combine(dir!.FullName, "tests", "fixtures", "artistic", "kit-synthetic.vxart")));
        foreach (var c in new[] { "blinkL", "blinkR", "mouthA", "mouthE", "mouthO", "mouthF", "mouthSmileOpen", "surprise", "browConcern", "headYaw", "headRoll", "jawOpen" })
            Assert.Contains(rig.Parameters, p => p.Name == c);
        var pose = new ArtisticPose(rig); pose.Evaluate();
        for (var i = 0; i < rig.Parts.Length; i++)
            Assert.Equal(rig.Parts[i].Id is "base" or "face" || rig.Parts[i].Id.StartsWith("eye.open") ? 1f : 0f, pose.Opacity[i]); // rest = the master
        var d = new ArtisticFaceDriver(); double t = 0;
        for (var i = 0; i < 15; i++) { d.Update(new CompanionPose { Mouth = Viseme.O, MouthOpen = 0.9 }, t, Dt, 1, 0, 0, 1); t += Dt; }
        d.ApplyTo(pose); pose.Evaluate();
        float Op(string id) => pose.Opacity[Array.FindIndex(rig.Parts, p => p.Id == id)];
        Assert.True(Op("mouth.o") > 0.8f, $"mouth.o {Op("mouth.o")}");
        Assert.True(Op("mouth.a") < 0.05f, $"mouth.a {Op("mouth.a")}");
        Assert.True(Op("eye.open.L") < 0.05f && Op("eye.open.R") < 0.05f, "closed lids: the open eyes are gone, the closed-eye art shows");
    }
    // owner 2026-12-03: the pendant moves on its own, like a weight on a short chain
    private static (float peak, float end, float maxAbs) Pendant(float fps, float lean, double seconds)
    {
        var d = new ArtisticFaceDriver(); double t = 0; var dt = 1f / fps; float peak = 0, maxAbs = 0;
        for (var i = 0; t < 1; i++, t += dt) d.Update(new CompanionPose(), t, dt, 0, 0, 0, 1);            // settle at rest
        var start = t;
        for (; t < start + seconds; t += dt)
        {
            var k = Math.Clamp((t - start) / 0.2, 0, 1);                                                   // lean over 200 ms
            d.Update(new CompanionPose { BodyLean = lean * k }, t, dt, 0, 0, 0, 1);
            var v = d["pendantSwing"]; maxAbs = Math.Max(maxAbs, Math.Abs(v)); if (t - start < 1.5) peak = Math.Max(peak, Math.Abs(v));
        }
        return (peak, Math.Abs(d["pendantSwing"]), maxAbs);
    }

    [Fact]
    public void Pendant_hangs_still_when_the_body_is_still()
    {
        var (peak, end, _) = Pendant(60, 0, 5);
        Assert.True(peak < 0.01f && end < 0.01f, $"peak {peak}, end {end}");
    }

    [Fact]
    public void Pendant_swings_after_a_lean_then_settles_and_stays_in_range()
    {
        var (peak, end, maxAbs) = Pendant(60, 8, 7);
        Assert.True(peak > 1f, $"no visible swing: {peak}");
        Assert.True(end < 0.3f, $"still swinging after 7 s: {end}");
        Assert.True(maxAbs <= ArtisticFaceDriver.PendantMax, $"out of range: {maxAbs}");
    }

    [Fact]
    public void Pendant_motion_does_not_depend_on_the_frame_rate()
    {
        var slow = Pendant(30, 8, 3).peak; var fast = Pendant(144, 8, 3).peak;
        Assert.True(Math.Abs(slow - fast) / fast < 0.3f, $"30 fps {slow} vs 144 fps {fast}");
    }
}
