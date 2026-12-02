using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Character Credits and Licences: the shipped catalogue is valid and covers every third-party asset in the repo.</summary>
public sealed class CharacterCreditsTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static CharacterCredits Shipped() => CharacterCredits.Load(Path.Combine(Repo(), "src", "VoxStride.Desktop", "Assets", "Credits", "credits.json"));

    [Fact]
    public void Shipped_catalogue_is_valid_and_describes_the_shipped_assets()
    {
        var c = Shipped();
        var text = c.Describe();
        Assert.Contains("Quaternius", text);
        Assert.DoesNotContain("Seed-san", text);                             // not bundled yet: not listed as shipped
    }

    [Fact]
    public void Every_third_party_character_source_has_a_matching_credit()
    {
        var c = Shipped();
        var root = Path.Combine(Repo(), "art", "characters3d");
        foreach (var file in Directory.EnumerateFiles(root, "*.vrm", SearchOption.AllDirectories).Where(f => f.Contains($"{Path.DirectorySeparatorChar}source{Path.DirectorySeparatorChar}")))
        {
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
            Assert.True(c.Entries.Any(e => e.Sha256 == hash), $"{file} has no credits entry with its SHA-256");
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(file)!)!, "PROVENANCE.md")), $"{file} has no PROVENANCE.md");
        }
    }

    [Fact]
    public void Shipped_animation_libraries_are_credited()
    {
        var anims = Directory.EnumerateFiles(Path.Combine(Repo(), "src", "VoxStride.Desktop", "Assets", "Animations"), "*.vxanim.json.gz").ToList();
        Assert.NotEmpty(anims);
        Assert.Contains(Shipped().Shipped, e => e.Kind == "animation");
    }

    [Theory]
    [InlineData("""{"format":"voxstride-credits","version":1,"entries":[{"id":"a","kind":"character","original":"X","creator":"Y","licence":"L","licenceUrl":"https://l","source":"s","sha256":"00","creditRequired":true,"credit":"c"}]}""")]
    [InlineData("""{"format":"voxstride-credits","version":1,"entries":[{"id":"a","kind":"character","original":"X","creator":"Y","licence":"L","licenceUrl":"https://l","source":"s","sha256":"0000000000000000000000000000000000000000000000000000000000000000","creditRequired":true}]}""")]
    [InlineData("""{"format":"voxstride-credits","version":1,"entries":[{"id":"a","kind":"character","original":"X","creator":"","licence":"L","licenceUrl":"https://l","source":"s","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    public void Invalid_entries_are_rejected(string json) => Assert.Throws<InvalidDataException>(() => CharacterCredits.Parse(json));
}
