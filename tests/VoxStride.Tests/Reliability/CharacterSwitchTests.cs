using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>Switching character by conversation (§5): a name as the user says it means exactly one character, or the
/// user is asked; never a guess.</summary>
public sealed class CharacterSwitchTests
{
    private static readonly IReadOnlyList<(string Id, IReadOnlyList<string> Names)> Signature =
    [
        ("nova-celestia", ["Nova Celestia", "Nova", "nova celestia"]), ("zara-kitty", ["Zara Kitty", "Zara", "zara kitty"]),
        ("ayaan-vector", ["Ayaan Vector", "Ayaan", "ayaan vector"]), ("kai-scout", ["Kai Scout", "Kai", "kai scout"]),
        ("sage-oracle", ["Sage Oracle", "Sage", "sage oracle"]), ("rehan-regent", ["Rehan Regent", "Rehan", "rehan regent"]),
        ("vela-prism", ["Vela Prism", "Vela", "vela prism"]), ("scarlett-velvet", ["Scarlett Velvet", "Scarlett", "scarlett velvet"]),
    ];

    [Theory]
    [InlineData("Scarlett", "scarlett-velvet")]
    [InlineData("scarlett velvet", "scarlett-velvet")]
    [InlineData("the character Kai Scout", "kai-scout")]
    [InlineData("NOVA!", "nova-celestia")]
    [InlineData("rehan", "rehan-regent")]
    [InlineData("vela-prism", "vela-prism")]
    public void ASpokenNameMeansOneCharacter(string said, string id) => Assert.Equal(id, CharacterNameMatch.Find(said, Signature).Id);

    [Fact]
    public void AnUnknownNameListsWhatIsAvailable()
    {
        var m = CharacterNameMatch.Find("Batman", Signature);
        Assert.Null(m.Id);
        Assert.False(m.Ambiguous);
        Assert.Contains("Scarlett Velvet", m.Message);
    }

    [Fact]
    public void ANameThatFitsTwoIsAskedNeverGuessed()
    {
        IReadOnlyList<(string, IReadOnlyList<string>)> two = [("nova-celestia", ["Nova Celestia"]), ("user-nova", ["Nova Star"])];
        var m = CharacterNameMatch.Find("nova", two);
        Assert.Null(m.Id);
        Assert.True(m.Ambiguous);
        Assert.Contains("Nova Star", m.Message);
        Assert.Equal("user-nova", CharacterNameMatch.Find("nova star", two).Id);
    }

    [Fact]
    public async Task TheToolNeedsANameAndPassesItToTheAppsOwnSwitch()
    {
        var c = new Recording();
        var tool = new CompanionControlTool(c);
        Assert.Equal("character_required", (await tool.ValidateAsync(new JsonObject { ["action"] = "set_character" }, null!, default)).ErrorCode);
        var args = new JsonObject { ["action"] = "set_character", ["character"] = "Scarlett" };
        Assert.True((await tool.ValidateAsync(args, null!, default)).Ok);
        Assert.False(CompanionControlTool.NeedsCharacter(CompanionAction.SetCharacter));   // works in Classic mode too
        await tool.ExecuteAsync(args, Ctx(), default);
        Assert.Equal((CompanionAction.SetCharacter, "Scarlett"), c.Last);
    }

    private static ToolContext Ctx() =>
        new(new RunAuthority(TimeProvider.System).Mint(
                new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "switch to scarlett", RunAuthority.HashTranscript("switch to scarlett"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
                [CompanionControlTool.Name], TimeSpan.FromMinutes(1)),
            new InMemoryJournal(), new VoxStride.Tests.RecordingSink(), "s1", () => true);

    private sealed class Recording : ICompanionControl
    {
        public (CompanionAction, string?) Last;
        private static readonly CompanionStatus S = new(true, false, "connected", "Nova", "Signature 3D", true, "relaxed", false, "idle", 0, null);
        public CompanionStatus Status() => S;
        public Task<CompanionActionResult> RunAsync(CompanionAction action, string? value, string source, CancellationToken ct)
        {
            Last = (action, value);
            return Task.FromResult(new CompanionActionResult(true, true, "ok", null, S));
        }
    }
}
