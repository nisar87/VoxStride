using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §9/§10 scoped multi-step authorization: after the user explicitly chooses "allow more in this app" on one click/drag
/// question, further clicks and drags in the SAME app for the SAME request run without asking, up to a step and time
/// limit. Negative cases: a plain yes covers one step; other apps, other requests, Send/Delete/Pay presses, careful mode,
/// expiry and the step limit all ask again.
/// </summary>
public sealed class AppStepGrantTests
{
    private readonly ManualTime _time = new();
    private readonly AutoApprove _approvals = new();
    private readonly RunAuthority _authority;
    private readonly ToolBroker _broker;
    private bool _careful;
    private int _n;

    public AppStepGrantTests()
    {
        _authority = new RunAuthority(_time);
        var reg = new ToolRegistry().Add(new PointTool());
        _broker = new ToolBroker(reg, _authority, new InMemoryJournal(), _approvals, new NoStandingRules(), new RecordingSink(), _time)
        { AppGrants = new AppStepGrants(_time), RequireConfirmation = (_, _, _) => _careful };
    }

    /// <summary>A UI step that asks like ui_click / ui_drag / a Send press, in the app named by its arguments.</summary>
    private sealed class PointTool : ToolBase
    {
        public override ToolDefinition Definition { get; } = new("test_point", "Test step that clicks a point in an app window.",
            Schema.Object(("app", Schema.Str("app", null, 40), true), ("op", Schema.Str("op", null, 40), true), ("i", Schema.Int("i", 0, 100000), false)), RiskTier.Moderate, true);

        public override ValueTask<ToolValidation> ValidateAsync(JsonObject a, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Str(a, "op"), "d" + Int(a, "i", 0),
                "Click in " + Str(a, "app") + "?", [], RiskTier.Moderate, Scope: AppStepGrants.ScopeFor(Str(a, "app")))));

        public override ValueTask<ToolResult> ExecuteAsync(JsonObject a, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["evidence"] = ctx.Approval?.Evidence }, "clicked", true));
    }

    private RunAuthorization Run()
    {
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "draw a house in paint", RunAuthority.HashTranscript("draw a house in paint"), "en-US", [], _time.GetUtcNow(), InputMode.Typed, null, null);
        return _authority.Mint(cmd, ["test_point"], TimeSpan.FromHours(2));
    }

    private Task<ToolResult> Step(RunAuthorization run, string app = "mspaint", string op = "ui.click_point") =>
        _broker.DispatchAsync(new ToolRequest(Guid.Empty, "s" + ++_n, Guid.NewGuid().ToString(), 1, "test_point",
            new JsonObject { ["app"] = app, ["op"] = op, ["i"] = _n }), run, CancellationToken.None);

    private void ApproveForApp() => _approvals.Override = r => new Approval(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, _time.GetUtcNow().AddMinutes(2), "ui-click" + AppStepGrants.EvidenceSuffix);
    private void ApproveOnce() => _approvals.Override = r => new Approval(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, _time.GetUtcNow().AddMinutes(2), "ui-click");

    [Fact]
    public async Task APlainYesCoversOnlyThatStep()
    {
        ApproveOnce();
        var run = Run();
        await Step(run); await Step(run); await Step(run);
        Assert.Equal(3, _approvals.Requests.Count);
    }

    [Fact]
    public async Task AllowMoreInThisAppCoversFurtherClicksAndDragsUpToTheLimit()
    {
        ApproveForApp();
        var run = Run();
        Assert.Equal(ToolOutcome.Success, (await Step(run)).Outcome);           // asked once, with "allow more"
        for (var i = 0; i < AppStepGrants.MaxSteps; i++)
        {
            var r = await Step(run, op: i % 2 == 0 ? "ui.click_point" : "ui.drag");
            Assert.Equal(ToolOutcome.Success, r.Outcome);
            Assert.StartsWith("app-scope:app:mspaint", r.ObservedState!["evidence"]!.GetValue<string>());
        }
        Assert.Single(_approvals.Requests);
        ApproveOnce();
        await Step(run);                                                          // limit reached: asks again
        Assert.Equal(2, _approvals.Requests.Count);
    }

    [Fact]
    public async Task AnotherAppOrAnotherRequestAsksAgain()
    {
        ApproveForApp();
        var run = Run();
        await Step(run);
        ApproveOnce();
        await Step(run, app: "notepad");
        await Step(Run());
        Assert.Equal(3, _approvals.Requests.Count);
    }

    [Theory]
    [InlineData("ui.irreversible_press")]
    [InlineData("ui.type_with_enter")]
    [InlineData("ui.capture_window")]
    [InlineData("files.move_batch")]
    public async Task SendDeletePayAndOtherStepsAreNeverCovered(string op)
    {
        ApproveForApp();
        var run = Run();
        await Step(run, op: op);       // "allow more" can't even start from these
        await Step(run);               // so the first click still asks
        Assert.Equal(2, _approvals.Requests.Count);
        await Step(run, op: op);       // and with a grant running they still ask
        Assert.Equal(3, _approvals.Requests.Count);
        Assert.False(AppStepGrants.Offers(_approvals.Requests[0]));
    }

    [Fact]
    public async Task TheGrantExpires()
    {
        ApproveForApp();
        var run = Run();
        await Step(run);
        await Step(run);
        Assert.Single(_approvals.Requests);
        _time.Advance(AppStepGrants.Lifetime + TimeSpan.FromSeconds(1));
        await Step(run);
        Assert.Equal(2, _approvals.Requests.Count);
    }

    [Fact]
    public async Task CarefulModeEndsTheGrant()
    {
        ApproveForApp();
        var run = Run();
        await Step(run);
        _careful = true;                // untrusted content was read: every step is confirmed again
        ApproveOnce();
        await Step(run);
        _careful = false;               // and the grant does not come back
        await Step(run);
        Assert.Equal(3, _approvals.Requests.Count);
    }

    [Fact]
    public void AfterUntrustedContentTheOfferIsNotMade()
    {
        var r = new ApprovalRequest(Guid.NewGuid(), "ui_click", "ui.click_point", "d", "t", [], RiskTier.Moderate, AppStepGrants.ScopeFor("mspaint"), AfterUntrusted: true);
        Assert.False(AppStepGrants.Offers(r));
        Assert.True(AppStepGrants.Offers(r with { AfterUntrusted = false }));
        Assert.False(AppStepGrants.Offers(r with { AfterUntrusted = false, Scope = null }));
        Assert.False(AppStepGrants.Offers(r with { AfterUntrusted = false, Risk = RiskTier.High }));
        Assert.Contains("mspaint", AppStepGrants.OfferText(r));
    }

    [Theory]
    [InlineData("yes to all", true, true)]
    [InlineData("haan sab kar do", true, true)]
    [InlineData("ہاں سب", true, true)]
    [InlineData("yes", true, false)]
    [InlineData("haan", true, false)]
    [InlineData("yes to all, no wait", false, false)]
    [InlineData("sab nahi", false, false)]
    public void SpokenYesToAllChoosesTheGrantAndAnyNoDeclines(string text, bool yes, bool all)
    {
        Assert.Equal(yes, LiveApproval.ClassifyAnswer(text) == true);
        Assert.Equal(all, yes && LiveApproval.AllowsMoreInApp(text));
    }

    [Fact]
    public async Task ASpokenYesToAllMarksTheApprovalOnlyWhereTheGrantIsOffered()
    {
        var live = new LiveApproval(new NeverAnswers(), _time);
        var click = new ApprovalRequest(Guid.NewGuid(), "ui_click", "ui.click_point", "d", "Click?", [], RiskTier.Moderate, AppStepGrants.ScopeFor("mspaint"));
        var ask = live.AskAsync(click, CancellationToken.None);
        await WaitAsking(live);
        live.AnswerByVoice(true, forApp: true);
        Assert.EndsWith(AppStepGrants.EvidenceSuffix, (await ask)!.Evidence);

        var send = click with { Operation = "ui.irreversible_press" };
        ask = live.AskAsync(send, CancellationToken.None);
        await WaitAsking(live);
        live.AnswerByVoice(true, forApp: true);
        Assert.Equal("spoken-yes", (await ask)!.Evidence);
    }

    private static async Task WaitAsking(LiveApproval live)
    {
        for (var i = 0; i < 200 && !live.IsWaitingForVoice; i++) await Task.Delay(5);
        Assert.True(live.IsWaitingForVoice);
    }

    private sealed class NeverAnswers : IUserApproval
    {
        public async Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct)
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return null;
        }
    }
}
