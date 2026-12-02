using System.Numerics;
using System.Text.Json.Nodes;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>VRM 1.0 material colour and texture transform binds (Seed-san's face screen switches sprites with texture
/// transform binds; without them its emotions barely show).</summary>
public sealed class AvatarMaterialBindTests
{
    private static byte[] WithBinds(JsonNode? material = null) => SyntheticVrm.Build(j =>
    {
        var happy = j["extensions"]!["VRMC_vrm"]!["expressions"]!["preset"]!["happy"]!.AsObject();
        happy["textureTransformBinds"] = new JsonArray(new JsonObject { ["material"] = material?.DeepClone() ?? 0, ["scale"] = new JsonArray(1, 1), ["offset"] = new JsonArray(0.25, 0) });
        happy["materialColorBinds"] = new JsonArray(new JsonObject { ["material"] = 0, ["type"] = "color", ["targetValue"] = new JsonArray(0, 0, 1, 1) },
                                                    new JsonObject { ["material"] = 0, ["type"] = "emissionColor", ["targetValue"] = new JsonArray(1, 0, 0, 1) });
    });

    private static AvatarPoser Posed(AvatarModel m, float happy)
    {
        var poser = new AvatarPoser(m); var pose = new AvatarRigPose();
        pose.Express("happy", happy);
        poser.Update(pose, 1 / 30f);
        return poser;
    }

    [Fact]
    public void Binds_are_parsed_without_the_not_shown_warning()
    {
        var m = AvatarModel.Load(WithBinds());
        var happy = m.Expressions["happy"];
        Assert.Single(happy.TextureBinds);
        Assert.Equal(new Vector2(0.25f, 0), happy.TextureBinds[0].Offset);
        Assert.Equal(2, happy.ColorBinds.Length);
        Assert.DoesNotContain(m.Warnings, w => w.Contains("aren't shown yet"));
    }

    [Fact]
    public void Rest_state_is_the_material_itself()
    {
        var m = AvatarModel.Load(WithBinds());
        var s = Posed(m, 0).MaterialStates[0];
        Assert.Equal(new Vector4(1, 1, 0, 0), s.UvST);
        Assert.Equal(m.Materials[0].BaseColor, s.BaseColor);
    }

    [Fact]
    public void Full_weight_reaches_the_target_and_half_weight_is_halfway()
    {
        var m = AvatarModel.Load(WithBinds());
        var full = Posed(m, 1).MaterialStates[0];
        Assert.Equal(new Vector4(1, 1, 0.25f, 0), full.UvST);
        Assert.Equal(new Vector4(0, 0, 1, 1), full.BaseColor);
        Assert.Equal(new Vector3(1, 0, 0), full.Emissive);
        var half = Posed(m, 0.5f).MaterialStates[0];
        Assert.Equal(0.125f, half.UvST.Z, 4);
        var b = m.Materials[0].BaseColor;
        Assert.Equal((b.X + 0) / 2, half.BaseColor.X, 4);
    }

    [Fact]
    public void Weight_returns_to_rest_when_the_expression_ends()
    {
        var m = AvatarModel.Load(WithBinds());
        var poser = Posed(m, 1);
        poser.Update(new AvatarRigPose(), 1 / 30f);
        Assert.Equal(new Vector4(1, 1, 0, 0), poser.MaterialStates[0].UvST);
    }

    [Fact]
    public void A_bind_to_a_missing_material_is_rejected()
    {
        var ex = Assert.Throws<AvatarFormatException>(() => AvatarModel.Load(WithBinds(5)));
        Assert.Contains("missing material", ex.Message);
    }
}
