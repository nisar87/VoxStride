using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Owner report 2026-12-05: "close this app", "close everything" and "shut down my computer" never worked (there
/// were no tools). Closing one app is like clicking its X; closing all and power actions ask first; lock sends a low-risk
/// request that live conversation answers from the user's words.</summary>
public sealed class CloseAndPowerToolTests : IDisposable
{
    private readonly Harness _h = new();

    private sealed class FakeDesktop : IDesktopSession
    {
        public List<OpenAppWindow> Windows { get; } =
        [
            new(1, 10, "chrome", "Google Chrome", "News - Google Chrome"),
            new(2, 10, "chrome", "Google Chrome", "Mail - Google Chrome"),
            new(3, 20, "notepad", "Notepad", "notes.txt - Notepad"),
            new(4, 30, "WINWORD", "Microsoft Word", "Report.docx - Word"),
        ];
        public HashSet<long> RefusesToClose { get; } = [];
        public List<PowerAction> Power { get; } = [];
        public IReadOnlyList<OpenAppWindow> OpenAppWindows() => Windows.ToList();
        public Task<CloseOutcome> CloseAsync(OpenAppWindow w, TimeSpan wait, CancellationToken ct)
        {
            if (RefusesToClose.Contains(w.Hwnd)) return Task.FromResult(CloseOutcome.StillOpen);
            Windows.RemoveAll(x => x.Hwnd == w.Hwnd);
            return Task.FromResult(CloseOutcome.Closed);
        }
        string? IDesktopSession.Power(PowerAction a) { Power.Add(a); return null; }
    }

    private ToolContext Ctx() => new(_h.Mint(), _h.Journal, _h.Events, "s-close", () => true);

    private static async Task<(ToolValidation V, ToolResult? R)> Run(ITool tool, JsonObject args, ToolContext ctx)
    {
        var v = await tool.ValidateAsync(args, ctx, CancellationToken.None);
        if (!v.Ok || v.ApprovalNeeded is not null) return (v, null);
        return (v, await tool.ExecuteAsync(args, ctx, CancellationToken.None));
    }

    [Theory]
    [InlineData("Chrome")]
    [InlineData("google chrome")]
    [InlineData("WINWORD")]
    public async Task Closing_an_app_by_its_exact_name_closes_all_its_windows_without_asking(string said)
    {
        var d = new FakeDesktop();
        var before = d.Windows.Count;
        var (v, r) = await Run(new CloseAppTool(d), new JsonObject { ["name"] = said }, Ctx());
        Assert.True(v.Ok, v.Message);
        Assert.Null(v.ApprovalNeeded);
        Assert.Equal(ToolOutcome.Success, r!.Outcome);
        Assert.True(d.Windows.Count < before);
        Assert.Contains(d.Windows, w => w.ProcessName == "notepad");
    }

    [Fact] // audit F-02: a match on part of a window title is a guess, so the exact window is shown and nothing closes before the yes
    public async Task Closing_by_part_of_a_window_title_asks_first_and_lists_the_exact_window()
    {
        var d = new FakeDesktop();
        var (v, r) = await Run(new CloseAppTool(d), new JsonObject { ["name"] = "News" }, Ctx());
        Assert.True(v.Ok, v.Message);
        Assert.Null(r);
        var ask = v.ApprovalNeeded!;
        Assert.Equal(CloseAppTool.GuessedMatchOperation, ask.Operation);
        Assert.Equal(RiskTier.Moderate, ask.Risk);
        Assert.Contains("News - Google Chrome", ask.Title);
        Assert.Contains(ask.Lines, l => l == "Google Chrome: News - Google Chrome");
        Assert.Equal(4, d.Windows.Count);
    }

    [Fact] // audit F-02: "close Word" with Word not open used to close a browser tab titled "Password reset" with no question
    public async Task Close_Word_never_silently_closes_a_browser_tab_whose_title_contains_word()
    {
        var d = new FakeDesktop();
        d.Windows.RemoveAll(w => w.ProcessName == "WINWORD");
        d.Windows.Add(new(5, 10, "chrome", "Google Chrome", "Password reset - Google Chrome"));
        var (v, r) = await Run(new CloseAppTool(d), new JsonObject { ["name"] = "Word" }, Ctx());
        Assert.Null(r);
        Assert.NotNull(v.ApprovalNeeded);
        Assert.Contains(v.ApprovalNeeded!.Lines, l => l.Contains("Password reset"));
        Assert.Contains(d.Windows, w => w.Hwnd == 5);
    }

    [Fact] // audit F-02: the blocked-apps list applies to closing too
    public async Task An_app_the_user_blocked_is_never_closed()
    {
        var d = new FakeDesktop();
        var perms = new VoxStride.Core.Policy.UserPermissions(() => new[] { "notepad" });
        var (v, r) = await Run(new CloseAppTool(d, perms), new JsonObject { ["name"] = "Notepad" }, Ctx());
        Assert.False(v.Ok);
        Assert.Equal("app_blocked_by_user", v.ErrorCode);
        Assert.Null(r);
        Assert.Contains(d.Windows, w => w.ProcessName == "notepad");
        var (ok, closed) = await Run(new CloseAppTool(d, perms), new JsonObject { ["name"] = "Chrome" }, Ctx());   // other apps still close
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal(ToolOutcome.Success, closed!.Outcome);
    }

    [Fact]
    public async Task An_app_that_is_asking_to_save_is_reported_not_forced_and_an_unknown_name_lists_what_is_open()
    {
        var d = new FakeDesktop();
        d.RefusesToClose.Add(3);
        var (_, r) = await Run(new CloseAppTool(d), new JsonObject { ["name"] = "notepad" }, Ctx());
        Assert.Equal(ToolOutcome.Partial, r!.Outcome);
        Assert.Contains("asking whether to save", r.Message);
        var (v, _) = await Run(new CloseAppTool(d), new JsonObject { ["name"] = "Spotify" }, Ctx());
        Assert.False(v.Ok);
        Assert.Equal("window_not_found", v.ErrorCode);
        Assert.Contains("Google Chrome", v.Message);
    }

    [Fact]
    public async Task Closing_everything_asks_first_and_lists_the_apps()
    {
        var d = new FakeDesktop();
        var (v, r) = await Run(new CloseAllAppsTool(d), new JsonObject(), Ctx());
        Assert.NotNull(v.ApprovalNeeded);
        Assert.Null(r);
        Assert.Contains("Close all 3 open apps", v.ApprovalNeeded!.Title);
        Assert.Contains("Microsoft Word", v.ApprovalNeeded.Lines);
        var tool = new CloseAllAppsTool(d);
        var ctx = Ctx();
        await tool.ValidateAsync(new JsonObject(), ctx, CancellationToken.None);   // the user said yes: it runs
        var all = await tool.ExecuteAsync(new JsonObject(), ctx, CancellationToken.None);
        Assert.Equal(ToolOutcome.Success, all.Outcome);
        Assert.Empty(d.Windows);
    }

    [Theory]
    [InlineData("shutdown", true)]
    [InlineData("restart", true)]
    [InlineData("sleep", true)]
    [InlineData("signout", true)]
    [InlineData("lock", false)]
    public async Task Power_actions_ask_first_and_lock_sends_its_own_low_risk_request(string action, bool power)
    {
        var d = new FakeDesktop();
        var tool = new SystemPowerTool(d);
        var ctx = Ctx();
        var v = await tool.ValidateAsync(new JsonObject { ["action"] = action }, ctx, CancellationToken.None);
        Assert.Equal(power ? "system.power" : SystemPowerTool.LockOperation, v.ApprovalNeeded!.Operation);
        Assert.Equal(power ? RiskTier.Moderate : RiskTier.LowReversible, v.ApprovalNeeded.Risk);
        Assert.Equal(power, VoxStride.Core.Policy.FullControl.AlwaysAsked.Contains(v.ApprovalNeeded.Operation));
        Assert.Equal(!power, VoxStride.Core.Live.LiveApproval.AutoInLive.Contains(v.ApprovalNeeded.Operation));
        var r = await tool.ExecuteAsync(new JsonObject { ["action"] = action }, ctx, CancellationToken.None);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Single(d.Power);
    }

    private sealed class Refuses : IUserApproval
    {
        public int Asked;
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) { Asked++; return Task.FromResult<Approval?>(null); }
    }

    [Fact] // re-audit 2026-12-14: the broker refused every lock (approval_manifest_missing); the old test never went through it
    public async Task Lock_my_PC_works_through_the_broker()
    {
        var d = new FakeDesktop();
        _h.Registry.Add(new SystemPowerTool(d));
        var r = await _h.Call(_h.Mint(), "system_power", new JsonObject { ["action"] = "lock" });
        Assert.Null(r.ErrorCode);                                    // was approval_manifest_missing
        Assert.Equal(ToolOutcome.Unknown, r.Outcome);                // honest: Windows accepted it, the lock itself can't be checked
        Assert.Contains("accepted the lock request", r.Message);
        Assert.Equal(PowerAction.Lock, Assert.Single(d.Power));
        Assert.Equal(SystemPowerTool.LockOperation, Assert.Single(_h.Approvals.Requests).Operation);   // classic mode: asked once
    }

    [Theory] // live conversation: the user's own words lock the PC with no question; a shutdown still waits for the yes
    [InlineData("lock", true)]
    [InlineData("shutdown", false)]
    public async Task In_live_conversation_lock_needs_no_question_but_shutdown_does(string action, bool runs)
    {
        var d = new FakeDesktop();
        var registry = new ToolRegistry().Add(new SystemPowerTool(d));
        var click = new Refuses();
        var live = new VoxStride.Core.Live.LiveApproval(click, _h.Time);
        var broker = new ToolBroker(registry, _h.Authority, _h.Journal, live, new NoStandingRules(), _h.Events, _h.Time);
        var auth = _h.Mint("system_power");
        live.MarkLive(auth.RunId);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(runs ? 30 : 1));   // nobody answers the shutdown question
        ToolResult? r = null;
        try { r = await broker.DispatchAsync(new ToolRequest(Guid.Empty, "s1", Guid.NewGuid().ToString(), 1, "system_power", new JsonObject { ["action"] = action }), auth, cts.Token); }
        catch (OperationCanceledException) { }
        if (runs)
        {
            Assert.Null(r!.ErrorCode);
            Assert.Equal(0, click.Asked);
            Assert.Equal(PowerAction.Lock, Assert.Single(d.Power));
        }
        else
        {
            Assert.Equal(1, click.Asked);
            Assert.Empty(d.Power);
        }
    }

    [Fact]
    public void They_are_always_offered_and_never_run_in_background_tasks()
    {
        foreach (var t in new[] { "apps_close", "apps_close_all", "system_power" })
        {
            Assert.Contains(t, VoxStride.Core.Agent.ToolSelector.CoreTools);
            Assert.True(VoxStride.Core.Tasks.TaskRunner.NeverInTasks(t));
        }
    }

    public void Dispose() => _h.Dispose();
}
