using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Builds small synthetic VRM 1.0 files for tests (no third-party art in the test suite).</summary>
internal static class SyntheticVrm
{
    // name, parent, local translation
    private static readonly (string Name, string? Parent, Vector3 T)[] Bones =
    [
        ("hips", null, new(0, 0.9f, 0)), ("spine", "hips", new(0, 0.1f, 0)), ("chest", "spine", new(0, 0.15f, 0)), ("neck", "chest", new(0, 0.2f, 0)), ("head", "neck", new(0, 0.1f, 0)),
        ("leftUpperArm", "chest", new(0.15f, 0.15f, 0)), ("leftLowerArm", "leftUpperArm", new(0.25f, 0, 0)), ("leftHand", "leftLowerArm", new(0.22f, 0, 0)),
        ("rightUpperArm", "chest", new(-0.15f, 0.15f, 0)), ("rightLowerArm", "rightUpperArm", new(-0.25f, 0, 0)), ("rightHand", "rightLowerArm", new(-0.22f, 0, 0)),
        ("leftUpperLeg", "hips", new(0.1f, -0.05f, 0)), ("leftLowerLeg", "leftUpperLeg", new(0, -0.4f, 0)), ("leftFoot", "leftLowerLeg", new(0, -0.4f, 0)),
        ("rightUpperLeg", "hips", new(-0.1f, -0.05f, 0)), ("rightLowerLeg", "rightUpperLeg", new(0, -0.4f, 0)), ("rightFoot", "rightLowerLeg", new(0, -0.4f, 0)),
        ("hair1", "head", new(0, 0.1f, -0.05f)), ("hair2", "hair1", new(0, -0.1f, 0)), ("hair3", "hair2", new(0, -0.1f, 0)),
    ];

    public static byte[] Build(Action<JsonObject>? tweak = null, bool vrm0 = false, string[]? dropBones = null)
    {
        var bin = new MemoryStream();
        var views = new JsonArray(); var accessors = new JsonArray();
        int Add(byte[] data, int componentType, string type, int count, bool indices = false)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            var off = (int)bin.Length; bin.Write(data);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = off, ["byteLength"] = data.Length });
            accessors.Add(new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = componentType, ["type"] = type, ["count"] = count });
            return accessors.Count - 1;
        }
        static byte[] F(IEnumerable<float> f) => [.. f.SelectMany(BitConverter.GetBytes)];
        var names = Bones.Select(b => b.Name).ToList();
        var nodes = new JsonArray();
        foreach (var b in Bones)
        {
            var kids = Bones.Select((c, i) => (c, i)).Where(x => x.c.Parent == b.Name).Select(x => (JsonNode)x.i).ToArray();
            var n = new JsonObject { ["name"] = b.Name, ["translation"] = new JsonArray(b.T.X, b.T.Y, b.T.Z) };
            if (kids.Length > 0) n["children"] = new JsonArray(kids);
            nodes.Add(n);
        }
        // world positions at rest
        var world = new Vector3[Bones.Length];
        for (var i = 0; i < Bones.Length; i++) world[i] = Bones[i].T + (Bones[i].Parent is { } p ? world[names.IndexOf(p)] : Vector3.Zero);
        // skinned body: one vertex per bone + a small offset, triangles across consecutive bones
        var pos = new List<float>(); var nrm = new List<float>(); var uv = new List<float>(); var jnt = new List<byte>(); var wts = new List<float>();
        for (var i = 0; i < 17; i++)
            for (var k = 0; k < 3; k++)
            {
                var v = world[i] + new Vector3(k * 0.01f, 0, k == 2 ? 0.01f : 0);
                pos.AddRange([v.X, v.Y, v.Z]); nrm.AddRange([0, 0, 1]); uv.AddRange([0, 0]); jnt.AddRange([(byte)i, 0, 0, 0]); wts.AddRange([1, 0, 0, 0]);
            }
        var idx = Enumerable.Range(0, 17).SelectMany(i => new ushort[] { (ushort)(i * 3), (ushort)(i * 3 + 1), (ushort)(i * 3 + 2) }).ToArray();
        var aPos = Add(F(pos), 5126, "VEC3", 51); var aNrm = Add(F(nrm), 5126, "VEC3", 51); var aUv = Add(F(uv), 5126, "VEC2", 51);
        var aJ = Add([.. jnt], 5121, "VEC4", 51); var aW = Add(F(wts), 5126, "VEC4", 51);
        var aIdx = Add([.. idx.SelectMany(BitConverter.GetBytes)], 5123, "SCALAR", idx.Length);
        var ibm = Enumerable.Range(0, 17).SelectMany(i => { var m = Matrix4x4.CreateTranslation(-world[i]); return new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }; });
        var aIbm = Add(F(ibm), 5126, "MAT4", 17);
        // face: a rigid triangle under the head with one morph target ("mouth open")
        var face = new float[] { -0.02f, 0, 0.1f, 0.02f, 0, 0.1f, 0, -0.02f, 0.1f };
        var aFp = Add(F(face), 5126, "VEC3", 3); var aFn = Add(F([0, 0, 1, 0, 0, 1, 0, 0, 1]), 5126, "VEC3", 3); var aFuv = Add(F(new float[6]), 5126, "VEC2", 3);
        var aFt = Add(F([0, 0, 0, 0, 0, 0, 0, -0.03f, 0]), 5126, "VEC3", 3);
        nodes.Add(new JsonObject { ["name"] = "Body", ["mesh"] = 0, ["skin"] = 0 });
        nodes.Add(new JsonObject { ["name"] = "Face", ["mesh"] = 1 });
        var headNode = nodes[names.IndexOf("head")]!.AsObject();
        if (headNode["children"] is not JsonArray headKids) headNode["children"] = headKids = [];
        headKids.Add(nodes.Count - 1);
        var vrmBones = new JsonObject();
        foreach (var (b, i) in Bones.Take(17).Select((b, i) => (b.Name, i)))
            if (dropBones?.Contains(b) != true) vrmBones[b] = new JsonObject { ["node"] = i };
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = 0 }),
            ["nodes"] = nodes, ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0, Bones.Length) }),
            ["meshes"] = new JsonArray(
                new JsonObject { ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = aPos, ["NORMAL"] = aNrm, ["TEXCOORD_0"] = aUv, ["JOINTS_0"] = aJ, ["WEIGHTS_0"] = aW }, ["indices"] = aIdx, ["material"] = 0 }) },
                new JsonObject { ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = aFp, ["NORMAL"] = aFn, ["TEXCOORD_0"] = aFuv }, ["material"] = 0, ["targets"] = new JsonArray(new JsonObject { ["POSITION"] = aFt }) }) }),
            ["skins"] = new JsonArray(new JsonObject { ["joints"] = new JsonArray([.. Enumerable.Range(0, 17).Select(i => (JsonNode)i)]), ["inverseBindMatrices"] = aIbm }),
            ["materials"] = new JsonArray(new JsonObject { ["name"] = "skin", ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(1, 0.9, 0.8, 1) } }),
            ["bufferViews"] = views, ["accessors"] = accessors,
            ["extensions"] = vrm0
                ? new JsonObject { ["VRM"] = new JsonObject() }
                : new JsonObject
                {
                    ["VRMC_vrm"] = new JsonObject
                    {
                        ["specVersion"] = "1.0",
                        ["meta"] = new JsonObject { ["name"] = "Test", ["authors"] = new JsonArray("VoxStride tests"), ["licenseUrl"] = "https://vrm.dev/licenses/1.0/", ["allowRedistribution"] = true, ["modification"] = "allowModificationRedistribution" },
                        ["humanoid"] = new JsonObject { ["humanBones"] = vrmBones },
                        ["expressions"] = new JsonObject { ["preset"] = new JsonObject
                        {
                            ["aa"] = new JsonObject { ["morphTargetBinds"] = new JsonArray(new JsonObject { ["node"] = nodes.Count - 1, ["index"] = 0, ["weight"] = 1 }) },
                            ["happy"] = new JsonObject { ["overrideMouth"] = "block" },
                        } },
                    },
                    ["VRMC_springBone"] = new JsonObject
                    {
                        ["specVersion"] = "1.0",
                        ["springs"] = new JsonArray(new JsonObject { ["name"] = "hair", ["joints"] = new JsonArray(
                            new JsonObject { ["node"] = names.IndexOf("hair1"), ["stiffness"] = 0.2, ["gravityPower"] = 1, ["dragForce"] = 0.4 },
                            new JsonObject { ["node"] = names.IndexOf("hair2"), ["stiffness"] = 0.2, ["gravityPower"] = 1, ["dragForce"] = 0.4 },
                            new JsonObject { ["node"] = names.IndexOf("hair3") }) }),
                    },
                },
        };
        tweak?.Invoke(json);
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        json["buffers"]![0]!["byteLength"] = bin.Length;
        var jb = Encoding.UTF8.GetBytes(json.ToJsonString());
        var pad = (4 - jb.Length % 4) % 4; jb = [.. jb, .. Enumerable.Repeat((byte)' ', pad)];
        var outS = new MemoryStream(); var w = new BinaryWriter(outS);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + jb.Length + 8 + bin.Length));
        w.Write((uint)jb.Length); w.Write(0x4E4F534Au); w.Write(jb);
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin.ToArray());
        return outS.ToArray();
    }
}

public sealed class AvatarModelTests
{
    [Fact]
    public void LoadsAHumanoidWithSkinMorphsExpressionsAndLicence()
    {
        var m = AvatarModel.Load(SyntheticVrm.Build());
        Assert.Equal("VRM 1.0", m.Format);
        Assert.All(AvatarModel.RequiredBones, b => Assert.True(m.Bone(b) >= 0, b));
        Assert.Equal(2, m.Primitives.Length);
        Assert.Single(m.Primitives[1].Targets);
        Assert.True(m.Expressions.ContainsKey("aa"));
        Assert.True(m.Meta.AllowRedistribution);
        Assert.Single(m.Springs);
    }

    [Fact]
    public void ReadsPbrMaterialValuesForTheStylisedPbrPath()
    {
        var plain = AvatarModel.Load(SyntheticVrm.Build()).Materials[0];
        Assert.True(plain.HasPbr);
        Assert.Equal(1f, plain.Metallic, 3);       // glTF default when the factor is absent
        Assert.Equal(1f, plain.Roughness, 3);
        var glossy = AvatarModel.Load(SyntheticVrm.Build(j =>
        {
            var pbr = j["materials"]![0]!["pbrMetallicRoughness"]!.AsObject();
            pbr["metallicFactor"] = 0.25; pbr["roughnessFactor"] = 0.0;
        })).Materials[0];
        Assert.Equal(0.25f, glossy.Metallic, 3);
        Assert.Equal(0.03f, glossy.Roughness, 3);  // clamped so highlights stay finite
        var toon = AvatarModel.Load(SyntheticVrm.Build(j => j["materials"]![0]!["extensions"] = new JsonObject { ["VRMC_materials_mtoon"] = new JsonObject { ["specVersion"] = "1.0" } })).Materials[0];
        Assert.False(toon.HasPbr);                  // MToon (VRoid) models keep their toon look
    }

    [Fact]
    public void RejectsAVrm0FileWithoutAHumanoidRig() => Assert.Contains("humanoid", Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(vrm0: true))).Message);

    [Fact]
    public void RejectsAnIncompleteRig() => Assert.Contains("leftHand", Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(dropBones: ["leftHand"]))).Message);

    [Fact]
    public void RejectsExternalFilesAndWebAddresses()
    {
        var ex = Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(j => j["images"] = new JsonArray(new JsonObject { ["uri"] = "https://example.com/x.png" }))));
        Assert.Contains("external", ex.Message);
        Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(j => j["buffers"]![0]!["uri"] = "../../secret.bin")));
    }

    [Fact]
    public void RejectsReadsPastTheBufferAndBadIndices()
    {
        Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(j => j["accessors"]![0]!["count"] = 5000)));
        Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(j => j["bufferViews"]![0]!["byteLength"] = 1 << 30)));
    }

    [Fact]
    public void RejectsHierarchyLoopsAndDuplicateParents()
        => Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(j => ((JsonArray)j["nodes"]![1]!["children"]!).Add(0))));

    [Fact]
    public void EnforcesComplexityLimits()
    {
        var ex = Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build(), AvatarLimits.Default with { MaxTrianglesTotal = 5 }));
        Assert.Contains("too detailed", ex.Message);
        Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(new byte[100]));
        Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(SyntheticVrm.Build()[..200]));
    }

    [Fact]
    public void ReadsImageSizesFromHeadersWithoutDecoding()
    {
        var png = new byte[32]; png[0] = 0x89; png[1] = 0x50; png[2] = 0x4E; png[3] = 0x47; png[18] = 0x13; png[19] = 0x88; png[22] = 0x01; png[23] = 0x00;
        Assert.True(ImageHeader.TryGetSize(png, out var w, out var h));
        Assert.Equal((5000, 256), (w, h));
    }
}

public sealed class AvatarPoserTests
{
    private static AvatarModel Model() => AvatarModel.Load(SyntheticVrm.Build());

    [Fact]
    public void RestPoseSkinningReproducesTheBindPose()
    {
        var m = Model(); var p = new AvatarPoser(m);
        p.Update(new AvatarRigPose(), 0);
        var (pos, _) = p.Skin(0);
        for (var i = 0; i < pos.Length; i++) Assert.Equal(m.Primitives[0].Positions[i], pos[i], 4);
    }

    [Fact]
    public void NormalizedRotationsUseWorldAxes()
    {
        var m = Model(); var p = new AvatarPoser(m);
        var r = new AvatarRigPose(); r.Rotate("leftUpperArm", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2));
        p.Update(r, 0);
        var shoulder = p.World[m.Bone("leftUpperArm")].Translation; var hand = p.World[m.Bone("leftHand")].Translation;
        Assert.Equal(shoulder.X, hand.X, 3);
        Assert.Equal(shoulder.Y - 0.47f, hand.Y, 3); // arm now hangs straight down
    }

    [Fact]
    public void ExpressionsDriveMorphsAndOverridesBlockTheMouth()
    {
        var m = Model(); var p = new AvatarPoser(m);
        var r = new AvatarRigPose(); r.Express("aa", 0.8f);
        p.Update(r, 0);
        Assert.Equal(0.8f, p.MorphWeights[1][0], 3);
        var (pos, _) = p.Skin(1);
        var rest = new AvatarPoser(m); rest.Update(new AvatarRigPose(), 0);
        Assert.Equal(-0.024f, pos[7] - rest.Skin(1).Positions[7], 3); // the vertex moved by the morph (rigid part under the head)
        r.Express("happy", 1);
        p.Update(r, 0);
        Assert.Equal(0f, p.MorphWeights[1][0]);
    }

    [Fact]
    public void SpringBonesFallWithGravityAndKeepTheirLength()
    {
        var m = Model(); var p = new AvatarPoser(m);
        var r = new AvatarRigPose(); r.Rotate("head", Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f));
        for (var i = 0; i < 120; i++) p.Update(r, 1 / 60f);
        var h1 = p.World[m.Nodes.First(n => n.Name == "hair1").Index].Translation;
        var h2 = p.World[m.Nodes.First(n => n.Name == "hair2").Index].Translation;
        Assert.Equal(0.1f, Vector3.Distance(h1, h2), 3);
        Assert.All(p.World, w => Assert.True(float.IsFinite(w.M41) && float.IsFinite(w.M42) && float.IsFinite(w.M43)));
    }
}

public sealed class AvatarAnimatorTests
{
    [Fact]
    public void EveryCompanionStateProducesAFiniteSafePose()
    {
        var m = AvatarModel.Load(SyntheticVrm.Build());
        var poser = new AvatarPoser(m); var anim = new AvatarAnimator(m); var motion = new CompanionMotion(3);
        var t = 0.0;
        foreach (var s in Enum.GetValues<CompanionState>())
        {
            motion.OnState(s, t);
            if (s == CompanionState.Speaking) motion.OnAssistantText("haha that's great, thank you!", true, t);
            for (var i = 0; i < 40; i++, t += 1 / 30.0)
            {
                var pose = motion.Update(t, 0.3 * Math.Abs(Math.Sin(t * 7)), 0.2);
                var rig = anim.Pose(pose, t, 0);
                Assert.All(rig.Bones.Values, q => Assert.True(float.IsFinite(q.X) && Math.Abs(q.Length() - 1) < 1e-3, $"{s}"));
                poser.Update(rig, 1 / 30f);
                Assert.All(poser.World, w => Assert.True(float.IsFinite(w.M41) && float.IsFinite(w.M42)));
            }
        }
    }

    [Fact]
    public void HandsMeetButNeverCrossAndThinkingRaisesAHand()
    {
        var m = AvatarModel.Load(SyntheticVrm.Build());
        var poser = new AvatarPoser(m); var anim = new AvatarAnimator(m);
        // hands together in front (asking): screen-left hand at the middle
        var (sl, el) = CompanionMotion.SolveArm(CompanionMotion.ShoulderLeft, new Pt(122, 250), -1);
        var (sr, er) = CompanionMotion.SolveArm(CompanionMotion.ShoulderRight, new Pt(118, 250), 1);
        poser.Update(anim.Pose(new CompanionPose { ShoulderL = sl, ElbowL = el, ShoulderR = sr, ElbowR = er, Lid = 1 }, 0, 0), 0);
        Assert.True(poser.World[m.Bone("rightHand")].Translation.X < 0);
        Assert.True(poser.World[m.Bone("leftHand")].Translation.X > 0);
        // a raised hand (thinking) goes above the shoulder and in front of the body
        var (s2, e2) = CompanionMotion.SolveArm(CompanionMotion.ShoulderRight, new Pt(176, 194), 1);
        poser.Update(anim.Pose(new CompanionPose { ShoulderR = s2, ElbowR = e2, Lid = 1 }, 0, 0), 0);
        var hand = poser.World[m.Bone("leftHand")].Translation; var shoulder = poser.World[m.Bone("leftUpperArm")].Translation;
        Assert.True(hand.Y > shoulder.Y && hand.Z > 0.05f);
    }

    [Fact]
    public void VisemesFromTheRealAudioOpenTheMouth()
    {
        var m = AvatarModel.Load(SyntheticVrm.Build());
        var anim = new AvatarAnimator(m);
        var open = anim.Pose(new CompanionPose { Mouth = Viseme.A, MouthOpen = 0.8, Lid = 1 }, 0, 0);
        Assert.True(open.Expressions["aa"] > 0.8f);
        var closed = anim.Pose(new CompanionPose { Mouth = Viseme.M, Lid = 1 }, 0, 0);
        Assert.False(closed.Expressions.ContainsKey("aa"));
        var blink = anim.Pose(new CompanionPose { Lid = 1 }, 0, 1);
        Assert.Equal(1f, blink.Expressions["blink"]);
    }
}
