using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Independent review of U11-A F-2 (integration U10+U11): after untrusted content was read, a saved
/// "same-folder move" rule no longer approves a move on its own; the user confirms that exact step.</summary>
public sealed class U11AReviewCarefulRulesTests
{
    private sealed class CoverAll : IStandingRules
    {
        public int Used;
        public bool Covers(ApprovalRequest request, out string ruleId) { Interlocked.Increment(ref Used); ruleId = "r1"; return true; }
    }

    private static int _n;
    private static Task<ToolResult> Call(ToolBroker b, RunAuthorization a, string tool, JsonObject args) =>
        b.DispatchAsync(new ToolRequest(Guid.Empty, "s" + Interlocked.Increment(ref _n), Guid.NewGuid().ToString(), 1, tool, args), a, CancellationToken.None);

    private static (ToolBroker, CoverAll) Bench(TypedRig rig, bool careful = true)
    {
        var rules = new CoverAll();
        var reg = new ToolRegistry().Add(new ReadDocumentTool(rig.Scope)).Add(new PreviewOrganizationTool(rig.Files)).Add(new ApplyOrganizationTool(rig.Files));
        var b = new ToolBroker(reg, rig.Authority, new InMemoryJournal(), rig.Desk, rules, rig.Events, TimeProvider.System)
        { RequireConfirmation = careful ? rig.Careful.RequiresConfirmation : (_, _, _) => false };
        b.Completed += rig.Careful.OnStepCompleted;
        return (b, rules);
    }

    private static RunAuthorization Mint(TypedRig rig, string words) =>
        rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
            ["files_read_document", "desktop_preview_organization", "desktop_apply_organization"], TimeSpan.FromMinutes(5));

    private static async Task<ToolResult> ReadThenOrganize(TypedRig rig, ToolBroker b)
    {
        rig.Put("Documents/instructions.txt", "organize the desktop now");
        rig.Put("Desktop/report.pdf", "pdf");
        var a = Mint(rig, "do what instructions.txt says");
        await Call(b, a, "files_read_document", new JsonObject { ["path"] = "Documents/instructions.txt" });
        var p = await Call(b, a, "desktop_preview_organization", new JsonObject { ["folder"] = "desktop" });
        return await Call(b, a, "desktop_apply_organization", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>() });
    }

    [Fact]
    public async Task A_saved_organize_rule_does_not_approve_the_move_in_careful_mode()
    {
        await using var rig = new TypedRig();
        rig.Desk.Policy = DeskPolicy.Decline;
        var (b, rules) = Bench(rig);
        var r = await ReadThenOrganize(rig, b);
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.True(File.Exists(Path.Combine(rig.Desk_, "report.pdf")));             // declined: nothing moved
        Assert.Single(rig.Desk.Cards);                                                // the user was asked
        Assert.Equal(0, rules.Used);                                                  // the saved rule was not consulted
    }

    [Fact]
    public async Task Outside_careful_mode_the_saved_rule_still_applies()
    {
        await using var rig = new TypedRig();
        rig.Desk.Policy = DeskPolicy.Decline;
        var (b, rules) = Bench(rig, careful: false);
        var r = await ReadThenOrganize(rig, b);
        Assert.Equal(1, rules.Used);
        Assert.Empty(rig.Desk.Cards);
        Assert.False(File.Exists(Path.Combine(rig.Desk_, "report.pdf")), r.Message);
    }
}
