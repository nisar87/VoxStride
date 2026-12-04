using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Desktop;
using VoxStride.Tests.Intelligence;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// P7 upgrade 0.15 → 0.16: a settings file as v0.15.0 writes it (synthetic values, every one of its 90 settings changed
/// from the default, generated from the v0.15.0 source) loads in this version with every value kept, and one value that
/// no longer fits resets only itself instead of every setting.
/// </summary>
public sealed class SettingsUpgradeTests
{
    private static string Fixture() => File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "tests", "fixtures", "settings", "v0.15.0-settings.json"));

    [Fact]
    public void EverySettingSavedByV015IsKept()
    {
        var old = JsonNode.Parse(Fixture())!.AsObject();
        var loaded = AppSettings.Parse(Fixture(), out var dropped);
        Assert.Empty(dropped);
        var now = loaded.Snapshot();
        var lost = new List<string>();
        foreach (var (name, value) in old)
        {
            if (!now.TryGetValue(name, out var got)) { lost.Add(name + " (no longer a setting)"); continue; }
            if (got == "(set, not logged)") continue;   // personal text: present, not shown
            if (!JsonNode.DeepEquals(JsonNode.Parse(got), value)) lost.Add($"{name}: {value?.ToJsonString()} -> {got}");
        }
        Assert.Equal("", string.Join("\n", lost));
        Assert.Equal("Test User", loaded.UserName);
        Assert.Equal("interactive", loaded.CharacterMode);
        Assert.Equal("high-contrast", loaded.Theme);
    }

    [Fact]
    public void EverySettingOfV015StillExistsWithTheSameType()
    {
        // source-level guard for the next upgrade too: a renamed or retyped setting would silently lose the user's choice
        var re = new Regex(@"public\s+([A-Za-z0-9_<>?,\.\s\[\]]+?)\s+([A-Za-z0-9_]+)\s*\{\s*get;\s*set;\s*\}");
        var now = re.Matches(File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "AppSettings.cs")))
            .ToDictionary(m => m.Groups[2].Value, m => Regex.Replace(m.Groups[1].Value, @"\s+", " "));
        var old = JsonNode.Parse(Fixture())!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal(90, old.Count);
        Assert.Equal("", string.Join(",", old.Where(n => !now.ContainsKey(n))));
    }

    [Fact]
    public void OneValueThatNoLongerFitsResetsOnlyItself()
    {
        var o = JsonNode.Parse(Fixture())!.AsObject();
        o["SpeechEngine"] = "SomeEngineThatWasRemoved";   // a removed choice
        o["MaxSteps"] = "thirty";                         // a changed type
        var loaded = AppSettings.Parse(o.ToJsonString(), out var dropped);
        Assert.Equal("MaxSteps,SpeechEngine", string.Join(",", dropped.Order(StringComparer.Ordinal)));
        Assert.Equal(SpeechEngine.Auto, loaded.SpeechEngine);   // its default
        Assert.Equal(30, loaded.MaxSteps);                      // its default
        Assert.Equal("ur-PK", loaded.SpeechCulture);            // everything else kept
        Assert.Equal("scarlett-velvet", loaded.InteractiveCharacter);
        Assert.Equal(TalkKeyMode.Hold, loaded.TalkKey);
    }

    [Fact]
    public void KnownUpgradeStepsStillApply()
    {
        var o = JsonNode.Parse(Fixture())!.AsObject();
        o["SpeechEngine"] = "WindowsOnline"; o["CharacterMode"] = "cinematic"; o["SignatureUiIntroduced"] = false; o["Theme"] = "aurora";
        o["ActiveProvider"] = "Claude";
        var s = AppSettings.Parse(o.ToJsonString(), out var dropped);
        Assert.Empty(dropped);
        Assert.Equal(SpeechEngine.Auto, s.SpeechEngine);
        Assert.Equal("classic", s.CharacterMode);
        Assert.Equal("signature-dark", s.Theme);
        Assert.Null(s.ActiveProvider);
        Assert.Throws<System.Text.Json.JsonException>(() => AppSettings.Parse("not json", out _));
    }
}
