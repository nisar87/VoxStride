using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>P1 (owner report 2026-12-04): walk/dance did not work reliably and "mute yourself" could not be done.</summary>
public sealed class SelfControlTests
{
    [Theory]
    [InlineData("walk", CharacterCommand.Walk)]                       // was None: there was no walk command
    [InlineData("Nova, can you walk for me please?", CharacterCommand.Walk)]
    [InlineData("go for a walk", CharacterCommand.Walk)]
    [InlineData("start walking", CharacterCommand.Walk)]
    [InlineData("walk karo", CharacterCommand.Walk)]
    [InlineData("start dancing", CharacterCommand.Dance)]             // was None
    [InlineData("let's dance", CharacterCommand.Dance)]
    [InlineData("dancing please", CharacterCommand.Dance)]
    [InlineData("show me your moves", CharacterCommand.Dance)]
    [InlineData("naacho", CharacterCommand.Dance)]
    [InlineData("mute yourself", CharacterCommand.MuteMic)]           // was None
    [InlineData("please mute your mic", CharacterCommand.MuteMic)]
    [InlineData("mic band karo", CharacterCommand.MuteMic)]
    [InlineData("stop listening", CharacterCommand.MuteMic)]
    [InlineData("keep moving", CharacterCommand.MoveFreely)]
    [InlineData("don't move", CharacterCommand.StayThere)]           // an existing phrase still means what it meant
    [InlineData("sit down", CharacterCommand.SitDown)]
    public void Natural_self_commands_are_recognised(string said, CharacterCommand expected) =>
        Assert.Equal(expected, CharacterCommands.Parse(said, "Nova"));

    [Theory]
    [InlineData("don't dance")]
    [InlineData("dont walk")]
    [InlineData("mat naacho")]
    [InlineData("walk me through the report")]                         // a task, not a movement
    [InlineData("dance music playlist banao")]
    [InlineData("mute the youtube video")]                             // another app's sound, not my microphone
    [InlineData("start")]
    [InlineData("stop")]                                               // said to interrupt the reply
    public void Other_sentences_are_not_self_commands(string said) =>
        Assert.Equal(CharacterCommand.None, CharacterCommands.Parse(said, "Nova"));

    [Fact]
    public void Every_local_command_maps_to_the_same_control_as_the_tool()
    {
        foreach (var c in Enum.GetValues<CharacterCommand>().Where(c => c != CharacterCommand.None))
            Assert.NotNull(CompanionControlTool.From(c));
    }

    private sealed class FakeControl : ICompanionControl
    {
        public bool Muted; public string Level = "active"; public bool Paused { get; set; } public readonly List<(CompanionAction, string?, string)> Calls = [];
        public bool Refuse;
        public CompanionStatus Status() => new(true, Muted, "connected", "Nova Celestia", "Signature 3D", true, Level, Paused, "Standing", 0, null);
        public Task<CompanionActionResult> RunAsync(CompanionAction a, string? v, string source, CancellationToken ct)
        {
            Calls.Add((a, v, source));
            if (Refuse) return Task.FromResult(new CompanionActionResult(false, false, "Movement is set to Stationary.", "movement_stationary", Status()));
            if (a == CompanionAction.MuteMic) Muted = true;
            if (a == CompanionAction.MovementLevel) Level = v!;
            return Task.FromResult(new CompanionActionResult(true, true, "Done.", null, Status()));
        }
    }

    private static VoxStride.Core.Execution.ToolContext Ctx() =>
        new(new VoxStride.Core.Execution.RunAuthority(TimeProvider.System).Mint(
                new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "mute yourself", VoxStride.Core.Execution.RunAuthority.HashTranscript("mute yourself"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
                [CompanionControlTool.Name], TimeSpan.FromMinutes(1)),
            new VoxStride.Core.Execution.InMemoryJournal(), new VoxStride.Tests.RecordingSink(), "s1", () => true);

    [Fact]
    public async Task Mute_runs_the_app_control_and_reports_the_read_back_state()
    {
        var c = new FakeControl(); var tool = new CompanionControlTool(c);
        var args = new JsonObject { ["action"] = "mute_mic" };
        Assert.True((await tool.ValidateAsync(args, Ctx(), default)).Ok);
        var r = await tool.ExecuteAsync(args, Ctx(), default);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.True(r.ObservedState!["micMuted"]!.GetValue<bool>());
        Assert.Equal("assistant", c.Calls.Single().Item3);
        Assert.True(tool.Definition.Mutates);                          // live: only with the user's own words
        Assert.Equal(RiskTier.LowReversible, tool.Definition.Risk);
    }

    [Fact]
    public async Task A_refusal_is_reported_as_a_failure_with_its_reason_never_as_done()
    {
        var c = new FakeControl { Refuse = true }; var tool = new CompanionControlTool(c);
        var r = await tool.ExecuteAsync(new JsonObject { ["action"] = "dance" }, Ctx(), default);
        Assert.Equal(ToolOutcome.Failure, r.Outcome);
        Assert.False(r.Verified);
        Assert.Equal("movement_stationary", r.ErrorCode);
        Assert.Contains("Stationary", r.Message);
    }

    [Theory]
    [InlineData("fly")]
    [InlineData("")]
    public async Task Unknown_actions_are_rejected(string action) =>
        Assert.False((await new CompanionControlTool(new FakeControl()).ValidateAsync(new JsonObject { ["action"] = action }, Ctx(), default)).Ok);

    [Fact]
    public async Task Movement_level_needs_a_valid_level()
    {
        var tool = new CompanionControlTool(new FakeControl());
        Assert.False((await tool.ValidateAsync(new JsonObject { ["action"] = "movement_level" }, Ctx(), default)).Ok);
        Assert.False((await tool.ValidateAsync(new JsonObject { ["action"] = "movement_level", ["level"] = "turbo" }, Ctx(), default)).Ok);
        Assert.True((await tool.ValidateAsync(new JsonObject { ["action"] = "movement_level", ["level"] = "relaxed" }, Ctx(), default)).Ok);
    }

    [Fact]
    public void Status_exposes_no_secrets_or_paths()
    {
        var json = CompanionControlTool.ToJson(new FakeControl().Status()).ToJsonString();
        Assert.DoesNotContain("key", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@":\", json);
    }

    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.UnixEpoch; public override DateTimeOffset GetUtcNow() => Now; }

    [Fact]
    public void One_spoken_request_is_one_effect_but_real_repeats_still_happen()
    {
        var clock = new Clock(); var gate = new CompanionEffectGate(clock);
        Assert.True(gate.TryBegin(CompanionAction.Dance, null, "local"));
        Assert.False(gate.TryBegin(CompanionAction.Dance, null, "assistant"));   // the model's call for the same words
        Assert.True(gate.TryBegin(CompanionAction.Dance, null, "local"));       // the user asked again: dance again
        clock.Now += TimeSpan.FromSeconds(5);
        Assert.True(gate.TryBegin(CompanionAction.Dance, null, "assistant"));   // later: a new request
        Assert.True(gate.TryBegin(CompanionAction.Sit, null, "local"));         // a different action is never merged
    }
}
