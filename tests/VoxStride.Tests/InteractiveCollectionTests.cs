using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Every character in the Interactive 3D collection loads through the one shared importer (VRM 0.x converted on
/// load) and plays every clip of the one shared library with finite poses: no per-character code anywhere.</summary>
public sealed class InteractiveCollectionTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void Every_bundled_character_loads_and_plays_the_shared_library()
    {
        var repo = Repo();
        var lib = HumanoidClipLibrary.Load(Path.Combine(repo, "src", "VoxStride.Desktop", "Assets", "Animations", "ual_standard.vxanim.json.gz"));
        var manifests = Directory.EnumerateFiles(Path.Combine(repo, "src", "VoxStride.Desktop", "Assets", "Interactive3D"), "character.json", SearchOption.AllDirectories).ToList();
        Assert.True(manifests.Count >= 5, $"{manifests.Count} characters");
        foreach (var mf in manifests)
        {
            var j = JsonNode.Parse(File.ReadAllText(mf))!;
            var file = Directory.EnumerateFiles(Path.Combine(repo, "art", "characters3d"), j["model"]!.GetValue<string>(), SearchOption.AllDirectories).Single();
            var model = AvatarModel.Load(File.ReadAllBytes(file));
            var id = j["id"]!.GetValue<string>();
            foreach (var e in new[] { "aa", "ih", "ou", "ee", "oh", "blink", "happy", "sad" })
                Assert.True(model.Expressions.ContainsKey(e), $"{id}: no {e} expression");
            var player = new HumanoidClipPlayer(model); var poser = new AvatarPoser(model);
            Assert.InRange(player.HipHeight, 0.5f, 1.3f);                    // adult-sized humanoid in metres
            foreach (var clip in lib.Clips.Values)
            {
                player.Play(clip, 0, restart: true);
                for (var k = 0; k < 4; k++)
                {
                    var p = new AvatarRigPose(); player.Apply(p); poser.Update(p, 1 / 30f); player.Update(clip.Duration / 4);
                    Assert.All(poser.World, w => Assert.True(float.IsFinite(w.M41) && float.IsFinite(w.M42) && float.IsFinite(w.M43), $"{id} {clip.Name}"));
                }
            }
            // facing +Z after any conversion: the character's left hand is on +X
            Assert.True(new AvatarPoser(model).World[model.Bone("leftHand")].Translation.X > 0, $"{id} faces the wrong way");
        }
    }
}
