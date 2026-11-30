using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U1 slice 2, finding S-07: no mutating tool reports an unconfirmed effect as a success; and the memory store
/// never replaces saved facts when its file cannot be read.</summary>
public sealed class VerifiedEffectTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vx-verify-" + Guid.NewGuid().ToString("N"));
    public VerifiedEffectTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { _h.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>A tool that acts and reports whatever verification it is told to.</summary>
    private sealed class ActTool(string name, bool mutates, bool verified) : ToolBase
    {
        public override ToolDefinition Definition { get; } = new(name, "test", Schema.Object(), RiskTier.LowReversible, mutates);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(ToolResult.Ok(null, "Pressed.", verified));
    }

    private Task<ToolResult> Run(string tool, JsonObject? args = null) =>
        _h.Broker.DispatchAsync(new ToolRequest(Guid.Empty, "s-" + tool, Guid.NewGuid().ToString("N"), 1, tool, args ?? []), _h.Mint(), CancellationToken.None);

    [Fact]
    public async Task S07_an_unconfirmed_change_is_partial_never_success()
    {
        _h.Registry.Add(new ActTool("press_unconfirmed", mutates: true, verified: false));
        var r = await Run("press_unconfirmed");
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.False(r.Verified);
        Assert.Equal("partial", r.ToProviderJson()["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task S07_a_confirmed_change_and_an_unverified_read_keep_their_outcome()
    {
        _h.Registry.Add(new ActTool("press_confirmed", mutates: true, verified: true));
        _h.Registry.Add(new ActTool("read_only", mutates: false, verified: false));
        Assert.Equal(ToolOutcome.Success, (await Run("press_confirmed")).Outcome);
        Assert.Equal(ToolOutcome.Success, (await Run("read_only")).Outcome);
    }

    [Fact]
    public async Task S07_remember_is_confirmed_by_reading_the_file_back()
    {
        var mem = new CompanionMemory(Path.Combine(_dir, "memory.json"));
        _h.Registry.Add(new RememberTool(mem));
        var r = await Run("memory_remember", new JsonObject { ["fact"] = "The user's sister is called Ayesha." });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.True(new CompanionMemory(Path.Combine(_dir, "memory.json")).Contains("the user's sister is called ayesha."));
    }

    [Fact]
    public async Task S07_forget_is_confirmed_only_when_nothing_matching_remains()
    {
        var mem = new CompanionMemory(Path.Combine(_dir, "memory.json"));
        mem.Add("The user's sister is called Ayesha.");
        mem.Add("The user likes green tea.");
        _h.Registry.Add(new ForgetTool(mem));
        var r = await Run("memory_forget", new JsonObject { ["about"] = "sister Ayesha" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Equal(0, mem.CountMatching("sister Ayesha"));
        Assert.True(mem.Contains("The user likes green tea."));
    }

    [Fact]
    public async Task A_damaged_memory_file_is_kept_aside_never_overwritten()
    {
        var path = Path.Combine(_dir, "memory.json");
        var mem = new CompanionMemory(path);
        for (var i = 0; i < 5; i++) mem.Add($"Fact number {i} about the user.");
        var good = File.ReadAllText(path);
        File.WriteAllText(path, good[..(good.Length / 2)]); // truncated: not valid JSON
        var damaged = File.ReadAllText(path);

        _h.Registry.Add(new RememberTool(mem));
        var saved = await Run("memory_remember", new JsonObject { ["fact"] = "The user's cat is called Miso." });
        Assert.Equal(ToolOutcome.Success, saved.Outcome);
        Assert.True(saved.Verified);
        Assert.Contains("kept it aside", saved.Message);
        var aside = Assert.Single(Directory.GetFiles(_dir, "memory.json.damaged-*"));
        Assert.Equal(damaged, File.ReadAllText(aside));           // the old facts are still recoverable from it
        Assert.True(mem.Contains("The user's cat is called Miso."));
    }

    [Fact]
    public async Task A_memory_file_that_cannot_be_written_reports_failure_and_loses_nothing()
    {
        var path = Path.Combine(_dir, "memory.json");
        var mem = new CompanionMemory(path);
        mem.Add("The user likes green tea.");
        var before = File.ReadAllText(path);
        var tmp = path + ".tmp";
        Directory.CreateDirectory(tmp); // the save's temporary file can't be created: stands in for a locked file
        _h.Registry.Add(new RememberTool(mem));
        _h.Registry.Add(new ForgetTool(mem));
        var saved = await Run("memory_remember", new JsonObject { ["fact"] = "The user's cat is called Miso." });
        Assert.Equal("memory_unavailable", saved.ErrorCode);
        Assert.False(saved.Verified);
        var forgot = await Run("memory_forget", new JsonObject { ["about"] = "green tea" });
        Assert.Equal("memory_unavailable", forgot.ErrorCode);
        Assert.Equal(before, File.ReadAllText(path));
    }

    // ---------------- one status vocabulary everywhere (owner instruction 2026-11-30) ----------------

    [Theory]
    [InlineData(ToolOutcome.Success, true, null, true, ExecutionStatus.Verified)]
    [InlineData(ToolOutcome.Success, false, null, true, ExecutionStatus.Unverified)]
    [InlineData(ToolOutcome.Success, false, null, false, ExecutionStatus.Completed)]
    [InlineData(ToolOutcome.Partial, true, null, true, ExecutionStatus.PartiallyCompleted)]
    [InlineData(ToolOutcome.Partial, false, null, true, ExecutionStatus.Unverified)]
    [InlineData(ToolOutcome.Unknown, false, "cancelled", true, ExecutionStatus.Unverified)]
    [InlineData(ToolOutcome.Unknown, false, "verify_timeout", true, ExecutionStatus.Unverified)]
    [InlineData(ToolOutcome.Failure, false, "approval_declined", true, ExecutionStatus.Cancelled)]
    [InlineData(ToolOutcome.Failure, false, "cancelled", false, ExecutionStatus.Cancelled)]
    [InlineData(ToolOutcome.Failure, false, "in_use", true, ExecutionStatus.Failed)]
    public void Every_outcome_has_exactly_one_status(ToolOutcome outcome, bool verified, string? code, bool mutates, ExecutionStatus expected) =>
        Assert.Equal(expected, ExecutionStatuses.Classify(outcome, verified, code, mutates));

    [Fact]
    public void Nothing_that_is_not_verified_is_ever_labelled_done()
    {
        foreach (var s in Enum.GetValues<ExecutionStatus>())
        {
            var label = ExecutionStatuses.Label(s);
            if (s is not (ExecutionStatus.Verified or ExecutionStatus.Completed or ExecutionStatus.PartiallyCompleted))
                Assert.DoesNotContain("done", label.ToLowerInvariant());
        }
        Assert.Equal("Action attempted; outcome could not be verified.", ExecutionStatuses.Label(ExecutionStatus.Unverified));
    }

    [Fact]
    public async Task The_journal_and_the_AI_tool_result_use_the_same_status()
    {
        _h.Registry.Add(new ActTool("press_unconfirmed", mutates: true, verified: false));
        _h.Registry.Add(new ActTool("press_confirmed", mutates: true, verified: true));
        var auth = _h.Mint();
        async Task<ToolResult> Go(string tool) =>
            await _h.Broker.DispatchAsync(new ToolRequest(auth.RunId, "s-" + tool, Guid.NewGuid().ToString("N"), 1, tool, []), auth, CancellationToken.None);
        var u = await Go("press_unconfirmed");
        var v = await Go("press_confirmed");
        var journal = await _h.Journal.GetRunAsync(auth.RunId, default);
        Assert.Equal(JournalStatus.Unverified, journal.Last(e => e.ToolName == "press_unconfirmed").Status);
        Assert.Equal(JournalStatus.Succeeded, journal.Last(e => e.ToolName == "press_confirmed").Status);
        Assert.Equal("unverified", u.ToProviderJson(true)["status"]!.GetValue<string>());
        Assert.Contains("could not be verified", u.ToProviderJson(true)["note"]!.GetValue<string>());
        Assert.Equal("verified", v.ToProviderJson(true)["status"]!.GetValue<string>());
        Assert.Null(v.ToProviderJson(true)["note"]);
    }
}
