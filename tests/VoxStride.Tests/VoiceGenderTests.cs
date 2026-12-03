using System.Text.Json.Nodes;
using VoxStride.Providers;
using Xunit;

namespace VoxStride.Tests;

public sealed class VoiceGenderTests
{
    [Fact]
    public void Every_natural_voice_has_a_gender_and_both_genders_have_voices()
    {
        var gemini = GeminiVoice.Voices;
        Assert.Equal(30, gemini.Length);
        Assert.Equal(14, VoiceGenders.Only(gemini, VoiceGender.Female).Count());
        Assert.Equal(16, VoiceGenders.Only(gemini, VoiceGender.Male).Count());
        Assert.NotEmpty(VoiceGenders.Only(OpenAIVoice.Voices, VoiceGender.Female));
        Assert.NotEmpty(VoiceGenders.Only(OpenAIVoice.Voices, VoiceGender.Male));
    }

    [Theory]
    [InlineData("Sulafat", VoiceGender.Female)] [InlineData("Aoede", VoiceGender.Female)] [InlineData("Vindemiatrix", VoiceGender.Female)]
    [InlineData("Achird", VoiceGender.Male)] [InlineData("Puck", VoiceGender.Male)] [InlineData("Charon", VoiceGender.Male)]
    [InlineData("marin", VoiceGender.Female)] [InlineData("cedar", VoiceGender.Male)]
    public void Known_voices(string voice, VoiceGender gender) => Assert.Equal(gender, VoiceGenders.Of(voice));

    [Fact]
    public void Matching_keeps_a_matching_voice_and_replaces_a_wrong_one()
    {
        Assert.Equal("Puck", VoiceGenders.Matching("Puck", GeminiVoice.Voices, VoiceGender.Male));
        var replaced = VoiceGenders.Matching("Sulafat", GeminiVoice.Voices, VoiceGender.Male);
        Assert.NotNull(replaced);
        Assert.Equal(VoiceGender.Male, VoiceGenders.Of(replaced!));
        Assert.Equal(VoiceGender.Female, VoiceGenders.Of(VoiceGenders.Matching(null, OpenAIVoice.Voices, VoiceGender.Female)!));
    }

    [Fact]
    public void Every_bundled_interactive_character_says_whether_it_is_female_or_male()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "VoxStride.sln"))) dir = Path.GetDirectoryName(dir)!;
        foreach (var mf in Directory.EnumerateFiles(Path.Combine(dir, "src", "VoxStride.Desktop", "Assets", "Interactive3D"), "character.json", SearchOption.AllDirectories))
            Assert.Contains(JsonNode.Parse(File.ReadAllText(mf))!["gender"]?.GetValue<string>(), new[] { "female", "male" });
    }
}
