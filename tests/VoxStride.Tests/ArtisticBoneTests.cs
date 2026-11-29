using System;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public class ArtisticBoneTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    /// <summary>An arm drawn in CompanionMotion's own drawing units: upper arm, forearm and a hand point, on two bones.</summary>
    private static JsonObject Arm(JsonArray? bones = null)
    {
        var sh = CompanionMotion.ShoulderRight;
        var (rs, re) = CompanionMotion.SolveArm(sh, new Pt(161, 287), +1);          // the rest pose (RestR)
        var elbow = CompanionMotion.HandAt(sh, rs, 0) is var _ ? ElbowAt(sh, rs) : default;
        var hand = CompanionMotion.HandAt(sh, rs, re);
        JsonObject Part(string id, string bone, double x, double y) => new()
        {
            ["id"] = id, ["drawOrder"] = 1, ["bone"] = bone,
            ["vertices"] = new JsonArray(x, y, x + 1, y, x, y + 1), ["uvs"] = new JsonArray(0, 0, 1, 0, 0, 1), ["indices"] = new JsonArray(0, 1, 2),
        };
        return new JsonObject
        {
            ["schemaVersion"] = 1, ["characterId"] = "arm", ["canvas"] = new JsonObject { ["width"] = 240, ["height"] = 320 }, ["atlas"] = "atlas.png",
            ["parameters"] = new JsonArray(P("shoulderR", rs), P("elbowR", re)),
            ["bones"] = bones ?? new JsonArray(
                new JsonObject { ["id"] = "arm.R.upper", ["pivot"] = new JsonArray(sh.X, sh.Y), ["param"] = "shoulderR", ["rest"] = rs },
                new JsonObject { ["id"] = "arm.R.fore", ["parent"] = "arm.R.upper", ["pivot"] = new JsonArray(elbow.X, elbow.Y), ["param"] = "elbowR", ["rest"] = re }),
            ["parts"] = new JsonArray(Part("upper", "arm.R.upper", elbow.X, elbow.Y), Part("hand", "arm.R.fore", hand.X, hand.Y)),
        };
        static JsonObject P(string n, double def) => new() { ["name"] = n, ["min"] = -180, ["max"] = 180, ["default"] = def };
    }

    private static Pt ElbowAt(Pt sh, double shoulderDeg)
    {
        var u = shoulderDeg * Math.PI / 180;
        return new Pt(sh.X - Math.Sin(u) * CompanionMotion.UpperArm, sh.Y + Math.Cos(u) * CompanionMotion.UpperArm);
    }

    private static ArtisticRig Load(JsonObject m) => ArtisticRig.Load(Encoding.UTF8.GetBytes(m.ToJsonString()), n => n == "atlas.png" ? Png : null);

    [Fact]
    public void A_two_bone_arm_follows_the_companions_solved_angles_exactly()
    {
        var rig = Load(Arm()); var pose = new ArtisticPose(rig);
        var sh = CompanionMotion.ShoulderRight;
        foreach (var target in new[] { new Pt(192, 166), new Pt(184, 246), new Pt(138, 262), new Pt(120, 250), new Pt(161, 287) })   // wave, talking hand, typing, asking, rest
        {
            var (s, e) = CompanionMotion.SolveArm(sh, target, +1);
            pose.Set("shoulderR", (float)s); pose.Set("elbowR", (float)e); pose.Evaluate();
            var want = CompanionMotion.HandAt(sh, s, e);
            var hi = Array.FindIndex(rig.Parts, p => p.Id == "hand");
            Assert.True(Math.Abs(pose.Positions[hi][0] - want.X) < 0.05 && Math.Abs(pose.Positions[hi][1] - want.Y) < 0.05,
                $"hand at ({pose.Positions[hi][0]:F2},{pose.Positions[hi][1]:F2}), solved ({want.X:F2},{want.Y:F2}) for target {target.X},{target.Y}");
            var elbow = ElbowAt(sh, s); var ui = Array.FindIndex(rig.Parts, p => p.Id == "upper");
            Assert.True(Math.Abs(pose.Positions[ui][0] - elbow.X) < 0.05 && Math.Abs(pose.Positions[ui][1] - elbow.Y) < 0.05, "elbow");
        }
    }

    [Fact]
    public void Bad_skeletons_are_refused()
    {
        var sh = CompanionMotion.ShoulderRight;
        JsonObject B(string id, string? parent, string param) => new() { ["id"] = id, ["parent"] = parent, ["pivot"] = new JsonArray(sh.X, sh.Y), ["param"] = param };
        Assert.Throws<ArtisticFormatException>(() => Load(Arm(new JsonArray(B("a", "b", "shoulderR"), B("b", null, "elbowR")))));   // parent after child (cycles impossible)
        Assert.Throws<ArtisticFormatException>(() => Load(Arm(new JsonArray(B("arm.R.upper", null, "nope"), B("arm.R.fore", null, "elbowR")))));
        Assert.Throws<ArtisticFormatException>(() => Load(Arm(new JsonArray(B("arm.R.upper", null, "shoulderR"), B("arm.R.upper", null, "elbowR")))));
        var far = Arm(); far["bones"]![0]!["pivot"] = new JsonArray(1e6, 0);
        Assert.Throws<ArtisticFormatException>(() => Load(far));
        var orphan = Arm(); orphan["parts"]![0]!["bone"] = "missing";
        Assert.Throws<ArtisticFormatException>(() => Load(orphan));
    }

    [Fact]
    public void Rigs_without_bones_are_unchanged()
    {
        var m = Arm(); m.Remove("bones"); foreach (var p in (JsonArray)m["parts"]!) p!.AsObject().Remove("bone");
        var rig = Load(m); var pose = new ArtisticPose(rig);
        pose.Set("shoulderR", 90); pose.Evaluate();
        Assert.True(System.Linq.Enumerable.SequenceEqual(rig.Parts[0].Vertices, pose.Positions[0]));
        Assert.Empty(rig.Bones);
    }

    /// <summary>A body package built by tools/AvatarArt (synthetic shapes): skeleton and arm calibration load, and the
    /// driver's wave moves the right hand to the drawn wave position while the left arm stays.</summary>
    [Fact]
    public void Body_kit_package_drives_the_arms_from_the_companions_gestures()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        var rig = ArtisticRig.LoadPackage(System.IO.File.ReadAllBytes(System.IO.Path.Combine(dir!.FullName, "tests", "fixtures", "artistic", "kit-synthetic-body.vxart")));
        Assert.Equal(5, rig.Bones.Length);                                     // two arms of two bones + the pendant
        Assert.NotNull(rig.Arms); Assert.True(rig.Arms!.Poses.ContainsKey("Wave") && rig.Arms.Poses.ContainsKey("ThumbsUp"));
        var pose = new ArtisticPose(rig); var d = new ArtisticFaceDriver { Arms = rig.Arms }; var m = new CompanionMotion();
        int hand = Array.FindIndex(rig.Parts, p => p.Id == "hand.R.relaxed"), left = Array.FindIndex(rig.Parts, p => p.Id == "hand.L.relaxed");
        float Y(int part) { var v = pose.Positions[part]; float s = 0; for (var i = 1; i < v.Length; i += 2) s += v[i]; return s / (v.Length / 2); }
        d.Update(m.Update(0, 0, 0), 0, 1 / 30f, 0, 0, 0, 1); d.ApplyTo(pose); pose.Evaluate();
        float restR = Y(hand), restL = Y(left);
        m.OnState(VoxStride.Contracts.CompanionState.Listening, 0.1);          // hello wave
        float highest = float.MaxValue;
        for (var t = 0.1; t < 1.4; t += 1 / 30.0) { d.Update(m.Update(t, 0, 0), t, 1 / 30f, 0, 0, 0, 1); d.ApplyTo(pose); pose.Evaluate(); highest = Math.Min(highest, Y(hand)); }
        Assert.True(restR - highest > 400, $"the right hand rose {restR - highest:F0} px for the wave");
        Assert.True(Math.Abs(Y(left) - restL) < 5, "the left hand stayed");
    }
}
