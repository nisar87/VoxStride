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
            float sum = 0; foreach (var c in ArtisticFaceDriver.VisemeChannels) { Assert.InRange(d[c], 0f, 1f); sum += d[c]; }
            Assert.True(sum <= 1.0001f, $"weights {sum}");
            Assert.InRange(d["mouthOpen"], 0f, 1f);
        }
        Assert.Equal(0f, ArtisticFaceDriver.OpenTarget(Viseme.M, 1));
        Assert.Equal(0f, ArtisticFaceDriver.OpenTarget(Viseme.Rest, 1));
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
        Assert.Equal(0f, still["headRoll"]); Assert.Equal(0f, still["headYaw"]); Assert.Equal(0.5f, still["breath"]);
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
}
