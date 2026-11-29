using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Core.Artistic;
using Xunit;

namespace VoxStride.Tests;

public class ArtisticRigTests
{
    // 1x1 transparent PNG
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static JsonObject Manifest() => new()
    {
        ["schemaVersion"] = 1, ["characterId"] = "nova", ["styleId"] = "artistic-2.5d",
        ["canvas"] = new JsonObject { ["width"] = 100, ["height"] = 100 }, ["atlas"] = "atlas.png",
        ["parameters"] = new JsonArray(new JsonObject { ["name"] = "blink", ["min"] = 0, ["max"] = 1, ["default"] = 0 },
                                       new JsonObject { ["name"] = "headYaw", ["min"] = -1, ["max"] = 1, ["default"] = 0 }),
        ["parts"] = new JsonArray(
            new JsonObject { ["id"] = "face", ["drawOrder"] = 0, ["vertices"] = new JsonArray(0, 0, 100, 0, 0, 100), ["uvs"] = new JsonArray(0, 0, 1, 0, 0, 1), ["indices"] = new JsonArray(0, 1, 2),
                ["keys"] = new JsonArray(new JsonObject { ["param"] = "headYaw", ["value"] = 1, ["offsets"] = new JsonArray(10, 0, 10, 0, 10, 0) },
                                         new JsonObject { ["param"] = "headYaw", ["value"] = -1, ["offsets"] = new JsonArray(-10, 0, -10, 0, -10, 0) }) },
            new JsonObject { ["id"] = "lid", ["drawOrder"] = 2, ["mask"] = "face", ["vertices"] = new JsonArray(10, 10, 20, 10, 10, 20), ["uvs"] = new JsonArray(0, 0, 1, 0, 0, 1), ["indices"] = new JsonArray(0, 1, 2),
                ["keys"] = new JsonArray(new JsonObject { ["param"] = "blink", ["value"] = 1, ["offsets"] = new JsonArray(0, 8, 0, 8, 0, 0), ["opacity"] = 0.5 }) }),
        ["provenance"] = new JsonObject { ["source"] = "test fixture" },
    };

    private static byte[] Package(JsonObject m, string atlasName = "atlas.png", Action<ZipArchive>? extra = null)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = z.CreateEntry("manifest.json").Open()) s.Write(Encoding.UTF8.GetBytes(m.ToJsonString()));
            using (var s = z.CreateEntry(atlasName).Open()) s.Write(Png);
            extra?.Invoke(z);
        }
        return ms.ToArray();
    }

    [Fact]
    public void LoadsAndDeformsWithInterpolatedKeysAndImplicitRest()
    {
        var rig = ArtisticRig.LoadPackage(Package(Manifest()));
        Assert.Equal(2, rig.Parts.Length);
        Assert.Equal("face", rig.Parts[0].Id);
        var pose = new ArtisticPose(rig);
        pose.Evaluate();
        Assert.Equal(10f, pose.Positions[1][1], 3);            // rest
        pose.Set("blink", 0.5f); pose.Evaluate();
        Assert.Equal(14f, pose.Positions[1][1], 3);            // halfway to +8
        Assert.Equal(0.75f, pose.Opacity[1], 3);
        pose.Set("headYaw", -0.5f); pose.Evaluate();
        Assert.Equal(-5f, pose.Positions[0][0], 3);            // between implicit 0 and the -1 key
        pose.Set("blink", 7f); pose.Evaluate();                // clamped to 1
        Assert.Equal(18f, pose.Positions[1][1], 3);
        pose.Set("unknown", 1); pose.Set("blink", float.NaN);  // ignored
    }

    [Fact]
    public void RejectsMaliciousOrBrokenPackages()
    {
        static void Bad(byte[] p, string fragment) => Assert.Contains(fragment, Assert.Throws<ArtisticFormatException>(() => ArtisticRig.LoadPackage(p)).Message);
        Bad(Package(Manifest(), extra: z => z.CreateEntry("../evil.png")), "Unexpected file name");
        var m = Manifest(); m["atlas"] = "../x.png"; Bad(Package(m), "atlas");
        m = Manifest(); m["atlas"] = "https://example.com/a.png"; Bad(Package(m), "atlas");
        m = Manifest(); m["parts"]![0]!["indices"] = new JsonArray(0, 1, 9); Bad(Package(m), "out of range");
        m = Manifest(); m["parts"]![1]!["mask"] = "lid"; Bad(Package(m), "invalid mask");
        m = Manifest(); m["parts"]![1]!["keys"]![0]!["param"] = "nope"; Bad(Package(m), "unknown parameter");
        m = Manifest(); m["parts"]![1]!["keys"]![0]!["offsets"] = new JsonArray(1, 2); Bad(Package(m), "don't match");
        m = Manifest(); m["schemaVersion"] = 2; Bad(Package(m), "schema");
        m = Manifest(); m["parts"]![0]!["vertices"] = new JsonArray(0, 0, 1e9, 0, 0, 100); Bad(Package(m), "outside");
        Assert.Throws<ArtisticFormatException>(() => ArtisticRig.LoadPackage(Encoding.UTF8.GetBytes("not a zip")));
    }
}
