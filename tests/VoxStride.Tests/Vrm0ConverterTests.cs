using System;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>VRM 0.x import through the shared loader (VTubeMe models and user imports): facing, bones, expressions,
/// material values, MToon and licence are converted, then validated like any VRM 1.0 model.</summary>
public sealed class Vrm0ConverterTests
{
    private static double Num(JsonNode n) => double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    // the synthetic VRM 1.0 rewritten as a VRM 0.x file (what UniVRM 0.x exports): facing −Z, VRM extension, 0–100 weights
    private static byte[] AsVrm0(string licence = "CC_BY") => SyntheticVrm.Build(j =>
    {
        var v1 = j["extensions"]!["VRMC_vrm"]!;
        var bones = new JsonArray();
        foreach (var (name, b) in v1["humanoid"]!["humanBones"]!.AsObject()) bones.Add(new JsonObject { ["bone"] = name, ["node"] = b!["node"]!.GetValue<int>() });
        var nodes = j["nodes"]!.AsArray();
        foreach (var n in nodes) if (n!["translation"] is JsonArray t) { t[0] = -Num(t[0]!); t[2] = -Num(t[2]!); }   // mirror into −Z facing
        j["materials"]![0]!["name"] = "skin";
        j["extensions"] = new JsonObject
        {
            ["VRM"] = new JsonObject
            {
                ["humanoid"] = new JsonObject { ["humanBones"] = bones },
                ["blendShapeMaster"] = new JsonObject { ["blendShapeGroups"] = new JsonArray(
                    new JsonObject { ["name"] = "A", ["presetName"] = "a", ["binds"] = new JsonArray(new JsonObject { ["mesh"] = 1, ["index"] = 0, ["weight"] = 100 }) },
                    new JsonObject { ["name"] = "Joy", ["presetName"] = "joy", ["binds"] = new JsonArray(new JsonObject { ["mesh"] = 1, ["index"] = 0, ["weight"] = 50 }),
                        ["materialValues"] = new JsonArray(new JsonObject { ["materialName"] = "skin", ["propertyName"] = "_MainTex_ST", ["targetValue"] = new JsonArray(1, 1, 0.5, 0) }) },
                    new JsonObject { ["name"] = "Wink", ["presetName"] = "unknown", ["binds"] = new JsonArray() }) },
                ["materialProperties"] = new JsonArray(new JsonObject { ["name"] = "skin", ["shader"] = "VRM/MToon",
                    ["floatProperties"] = new JsonObject { ["_ShadeToony"] = 0.7, ["_OutlineWidthMode"] = 1, ["_OutlineWidth"] = 0.2 },
                    ["vectorProperties"] = new JsonObject { ["_ShadeColor"] = new JsonArray(0.5, 0.4, 0.4, 1) } }),
                ["meta"] = new JsonObject { ["title"] = "Test0", ["author"] = "Someone", ["licenseName"] = licence, ["commercialUssageName"] = "Allow", ["allowedUserName"] = "Everyone" },
                ["secondaryAnimation"] = new JsonObject { ["boneGroups"] = new JsonArray(new JsonObject()) },
            },
        };
    });

    [Fact]
    public void A_VRM0_model_loads_facing_forward_with_its_rig_expressions_materials_and_licence()
    {
        var m = AvatarModel.Load(AsVrm0());
        var poser = new AvatarPoser(m);
        Assert.True(poser.World[m.Bone("leftUpperArm")].Translation.X > 0);   // turned: the character's left is +X again
        Assert.True(poser.World[m.Bone("head")].Translation.Y > 1);
        var aa = m.Expressions["aa"];
        Assert.Equal(1f, aa.Binds.Single().Weight, 3);                       // 100 -> 1
        Assert.Equal(0.5f, m.Expressions["happy"].Binds.Single().Weight, 3);
        Assert.Equal(new Vector2(0.5f, 0), m.Expressions["happy"].TextureBinds.Single().Offset);
        Assert.True(m.Expressions.ContainsKey("Wink"));
        Assert.True(m.Materials[0].IsMToon);
        Assert.Equal(0.002f, m.Materials[0].OutlineWidth, 4);                  // 0.2 cm -> metres
        Assert.Equal("https://creativecommons.org/licenses/by/4.0/", m.Meta.LicenseUrl);
        Assert.Equal("required", m.Meta.CreditNotation);
        Assert.Equal("corporation", m.Meta.CommercialUsage);
        Assert.True(m.Meta.AllowRedistribution);
        Assert.Contains(m.Warnings, w => w.Contains("Converted from VRM 0.x"));
        Assert.Contains(m.Warnings, w => w.Contains("spring bones"));
    }

    [Fact]
    public void Licences_are_translated_conservatively()
    {
        var nc = AvatarModel.Load(AsVrm0("CC_BY_NC")).Meta;
        Assert.Equal("personalNonProfit", nc.CommercialUsage);
        var closed = AvatarModel.Load(AsVrm0("Redistribution_Prohibited")).Meta;
        Assert.False(closed.AllowRedistribution);
        var other = AvatarModel.Load(AsVrm0("Other"));
        Assert.Contains(other.Warnings, w => w.Contains("check"));
        Assert.Equal("unnecessary", AvatarModel.Load(AsVrm0("CC0")).Meta.CreditNotation);
    }

    [Fact]
    public void The_shared_clip_library_plays_on_a_converted_VRM0_model()
    {
        var m = AvatarModel.Load(AsVrm0());
        var clip = new HumanoidClip { Name = "Arm", Fps = 2, Frames = 2, Loop = true, Speed = 0, Hips = new Vector3[2],
            Bones = new System.Collections.Generic.Dictionary<string, Quaternion[]> { ["leftUpperArm"] = [Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -1.2f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -1.2f)] } };
        var player = new HumanoidClipPlayer(m); player.Play(clip, 0);
        var pose = new AvatarRigPose(); player.Apply(pose);
        var poser = new AvatarPoser(m); poser.Update(pose, 1 / 30f);
        // normalized rotation −1.2 rad about Z lowers the left arm (+X) in world space, exactly as on a VRM 1.0 model
        Assert.True(poser.World[m.Bone("leftHand")].Translation.Y < poser.World[m.Bone("leftUpperArm")].Translation.Y - 0.2f);
    }
}
