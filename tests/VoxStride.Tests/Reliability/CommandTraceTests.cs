using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>§17: one trace per command, from the words to each tool's real outcome, under one short id.</summary>
public sealed class CommandTraceTests
{
    private static CommandEnvelope Command(string words, InputMode mode = InputMode.Typed) =>
        new(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], DateTimeOffset.UtcNow, mode, null, null);

    [Fact]
    public async Task EveryBrokerStepLandsInTheTraceOfItsCommandWithItsRealOutcome()
    {
        using var h = new Harness();
        var cmd = Command("how much space is left on C");
        var auth = h.Authority.Mint(cmd, ["system_get_free_space"], TimeSpan.FromMinutes(5));
        var id = CommandTraces.Heard(cmd);
        CommandTraces.Note(cmd.CommandId, "route", "Direct (FreeSpace)");
        await h.Call(auth, "system_get_free_space", new JsonObject { ["driveLetter"] = "C" });
        await h.Call(auth, "system_get_free_space", new JsonObject { ["driveLetter"] = "Q" });   // a real failure is recorded as one
        var t = CommandTraces.Find(cmd.CommandId)!;
        Assert.Equal(id, t.Id);
        Assert.Equal("heard|route|tool system_get_free_space|tool system_get_free_space", string.Join("|", t.Stages.Select(s => s.Stage)));
        Assert.StartsWith("Completed", t.Stages[2].Detail);
        Assert.StartsWith("Failed", t.Stages[3].Detail);
        var line = t.Format();
        Assert.Contains(id, line);
        Assert.Contains("heard: ", line);
        Assert.Contains(" → route: Direct (FreeSpace) → tool system_get_free_space: Completed", line);
    }

    [Fact]
    public async Task AStepOfAnotherCommandNeverLandsHere()
    {
        using var h = new Harness();
        var a = Command("first"); var b = Command("second");
        CommandTraces.Heard(a); CommandTraces.Heard(b);
        await h.Call(h.Authority.Mint(b, ["system_list_drives"], TimeSpan.FromMinutes(5)), "system_list_drives");
        Assert.Single(CommandTraces.Find(a.CommandId)!.Stages);
        Assert.Equal(2, CommandTraces.Find(b.CommandId)!.Stages.Count);
    }

    [Fact]
    public void IdsAreShortStableAndTheSameCommandIsOneTrace()
    {
        var c = Command("open paint", InputMode.Live);
        var id = CommandTraces.Heard(c);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(id, "^VX-[0-9A-F]{6}$"), id);
        Assert.Equal(id, CommandTraces.Heard(c with { FinalizedTranscript = "open paint please" }));   // more words, same turn
        Assert.Single(CommandTraces.Find(c.CommandId)!.Stages);
        Assert.Equal("live voice", CommandTraces.Find(c.CommandId)!.Source);
        CommandTraces.Note(Guid.NewGuid(), "tool x", "ignored for an unknown command");
    }

    [Fact]
    public void OnlyTheRecentCommandsAreKept()
    {
        var first = Command("oldest");
        CommandTraces.Heard(first);
        for (var i = 0; i < CommandTraces.HardCap + 5; i++) CommandTraces.Heard(Command("c" + i));
        Assert.Null(CommandTraces.Find(first.CommandId));
        Assert.True(CommandTraces.Recent().Count <= CommandTraces.Keep);
        Assert.Equal(CommandTraces.Keep, CommandTraces.Recent().Count);
    }
}
