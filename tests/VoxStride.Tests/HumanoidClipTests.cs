using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>The shared humanoid clip library: loading/validation, sampling, crossfades, bone folding, mixing, and the
/// shipped Quaternius library playing on the synthetic VRM (same code path as every character).</summary>
public sealed class HumanoidClipTests
{
    private static string Lib(Action<JsonObject>? tweak = null, int frames = 3)
    {
        var turn = new JsonArray();
        for (var f = 0; f < frames; f++) { var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, f * 0.5f); foreach (var v in new[] { q.X, q.Y, q.Z, q.W }) turn.Add((double)v); }
        var id = new JsonArray(); for (var f = 0; f < frames; f++) foreach (var v in new double[] { 0, 0, 0, 1 }) id.Add(v);
        var hips = new JsonArray(); for (var f = 0; f < frames; f++) foreach (var v in new double[] { 0, -0.1 * f, 0 }) hips.Add(v);
        var clip = new JsonObject { ["name"] = "Turn", ["fps"] = 2, ["frames"] = frames, ["loop"] = false, ["speed"] = 1.0,
            ["bones"] = new JsonObject { ["spine"] = turn, ["upperChest"] = id.DeepClone(), ["neck"] = id.DeepClone() }, ["hips"] = hips };
        var doc = new JsonObject { ["format"] = "voxstride-humanoid-clips", ["version"] = 1, ["rotation"] = "vrm-normalized", ["clips"] = new JsonArray(clip) };
        tweak?.Invoke(doc);
        return doc.ToJsonString();
    }

    private static void Near(Quaternion a, Quaternion b) => Assert.True(Math.Abs(Quaternion.Dot(a, b)) > 0.9999f, $"{a} != {b}");
    private static void Run(HumanoidClipPlayer p, double seconds) { for (var t = 0.0; t < seconds - 1e-9; t += 0.1) p.Update(Math.Min(0.1, seconds - t)); }

    private static HumanoidClipLibrary Load(string json) => HumanoidClipLibrary.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)), gzip: false);

    [Fact]
    public void Loads_and_samples_between_frames()
    {
        var c = Load(Lib())["Turn"]!;
        Assert.Equal(1.0, c.Duration, 6);                                   // 3 frames at 2 fps, one-shot
        var bones = new System.Collections.Generic.Dictionary<string, Quaternion>();
        c.Sample(0.25, bones, out var hips);                                // halfway between frame 0 and 1
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f);
        Assert.True(Math.Abs(Quaternion.Dot(bones["spine"], expected)) > 0.9999f);
        Assert.Equal(-0.05f, hips.Y, 4);
        c.Sample(5, bones, out hips);                                       // one-shot holds the last frame
        Assert.Equal(-0.2f, hips.Y, 4);
    }

    [Theory]
    [InlineData("format")]
    [InlineData("bone")]
    [InlineData("count")]
    [InlineData("nan")]
    public void Malformed_libraries_are_rejected(string what)
    {
        var json = Lib(d =>
        {
            var c = d["clips"]![0]!.AsObject();
            switch (what)
            {
                case "format": d["version"] = 2; break;
                case "bone": c["bones"]!.AsObject()["tail"] = c["bones"]!["neck"]!.DeepClone(); break;
                case "count": c["hips"]!.AsArray().RemoveAt(0); break;
                case "nan": c["speed"] = double.NaN.ToString(); break;
            }
        });
        Assert.ThrowsAny<Exception>(() => Load(json));
    }

    [Fact]
    public void Missing_bones_fold_into_their_children_and_hips_scale_by_hip_height()
    {
        // the synthetic VRM has no upperChest: its rotation must reach the neck instead of being lost
        var model = AvatarModel.Load(SyntheticVrm.Build());
        Assert.True(model.Bone("upperChest") < 0);
        var json = Lib(d =>
        {
            var c = d["clips"]![0]!.AsObject(); var frames = 3; var a = new JsonArray();
            var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
            for (var f = 0; f < frames; f++) foreach (var v in new[] { q.X, q.Y, q.Z, q.W }) a.Add((double)v);
            c["bones"]!.AsObject()["upperChest"] = a;
        });
        var player = new HumanoidClipPlayer(model);
        player.Play(Load(json)["Turn"]!, fadeSeconds: 0);
        var pose = new AvatarRigPose(); player.Apply(pose);
        Assert.False(pose.Bones.ContainsKey("upperChest"));
        Assert.True(Math.Abs(Quaternion.Dot(pose.Bones["neck"], Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f))) > 0.9999f);
        Assert.True(player.HipHeight > 0.1f);
        Run(player, 1.0); player.Apply(pose);
        Assert.Equal(-0.2f * player.HipHeight, pose.HipsOffset.Y, 4);
        Assert.True(player.Finished);
        Assert.Equal(player.HipHeight, player.GroundSpeed, 4);              // speed 1 hip height per second
    }

    [Fact]
    public void Crossfade_starts_at_the_old_clip_and_ends_at_the_new_one()
    {
        var model = AvatarModel.Load(SyntheticVrm.Build());
        var lib = Load(Lib());
        var a = lib["Turn"]!;
        var still = new HumanoidClip { Name = "Still", Fps = 2, Frames = 2, Loop = true, Speed = 0, Hips = new Vector3[2],
            Bones = new System.Collections.Generic.Dictionary<string, Quaternion[]> { ["spine"] = [Quaternion.Identity, Quaternion.Identity] } };
        var p = new HumanoidClipPlayer(model);
        p.Play(a, 0); Run(p, 1.0);                                         // spine at 1 rad
        p.Play(still, fadeSeconds: 0.5);
        var pose = new AvatarRigPose(); p.Apply(pose);
        Assert.True(Math.Abs(Quaternion.Dot(pose.Bones["spine"], Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f))) > 0.999f);
        Run(p, 0.6); pose = new AvatarRigPose(); p.Apply(pose);
        Assert.True(Math.Abs(Quaternion.Dot(pose.Bones["spine"], Quaternion.Identity)) > 0.9999f);
    }

    [Fact]
    public void Mixer_keeps_clip_legs_procedural_face_and_blends_arms()
    {
        var clip = new AvatarRigPose { HipsOffset = new Vector3(0, -0.3f, 0) };
        var bend = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1f);
        clip.Bones["leftUpperLeg"] = bend; clip.Bones["leftUpperArm"] = bend; clip.Bones["spine"] = bend;
        var proc = new AvatarRigPose(); proc.Express("aa", 0.7f); proc.Bones["leftUpperArm"] = Quaternion.Identity; proc.Bones["spine"] = Quaternion.Identity;
        var walk = HumanoidMotionMixer.Compose(clip, proc, armsProcedural: 0);
        Near(bend, walk.Bones["leftUpperArm"]);
        Near(bend, walk.Bones["leftUpperLeg"]);
        Assert.Equal(0.7f, walk.Expressions["aa"]);
        Assert.Equal(-0.3f, walk.HipsOffset.Y);
        var talk = HumanoidMotionMixer.Compose(clip, proc, armsProcedural: 1);
        Assert.True(Math.Abs(Quaternion.Dot(talk.Bones["leftUpperArm"], Quaternion.Identity)) > 0.9999f);
        Near(bend, talk.Bones["leftUpperLeg"]);                     // legs never come from the conversation pose
        Near(bend, talk.Bones["spine"]);                            // procedural torso is added on top of the clip
    }

    [Fact]
    public void Shipped_library_plays_every_clip_on_a_VRM_with_finite_poses()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var lib = HumanoidClipLibrary.Load(Path.Combine(dir!.FullName, "src", "VoxStride.Desktop", "Assets", "Animations", "ual_standard.vxanim.json.gz"));
        foreach (var name in new[] { "Idle_Loop", "Idle_Talking_Loop", "Walk_Loop", "Sitting_Enter", "Sitting_Idle_Loop", "Sitting_Exit", "Dance_Loop" })
            Assert.NotNull(lib[name]);
        Assert.InRange(lib["Walk_Loop"]!.Speed, 0.6f, 2f);                   // ~1 hip height per second: a natural walk
        Assert.Equal(0f, lib["Idle_Loop"]!.Speed);
        var model = AvatarModel.Load(SyntheticVrm.Build());
        var poser = new AvatarPoser(model); var player = new HumanoidClipPlayer(model);
        foreach (var clip in lib.Clips.Values)
        {
            player.Play(clip, 0.2, restart: true);
            for (var i = 0; i < 20; i++)
            {
                player.Update(clip.Duration / 20); var pose = new AvatarRigPose(); player.Apply(pose);
                poser.Update(pose, 1 / 30f);
                Assert.All(poser.World, w => Assert.True(float.IsFinite(w.M41) && float.IsFinite(w.M42) && float.IsFinite(w.M43)));
            }
        }
        // sitting lowers the hips by a good part of the hip height; standing idle keeps them up
        player.Play(lib["Sitting_Idle_Loop"]!, 0); var sit = new AvatarRigPose(); player.Apply(sit);
        player.Play(lib["Idle_Loop"]!, 0); var stand = new AvatarRigPose(); player.Apply(stand);
        Assert.True(sit.HipsOffset.Y < stand.HipsOffset.Y - 0.2f * player.HipHeight);
    }
}
