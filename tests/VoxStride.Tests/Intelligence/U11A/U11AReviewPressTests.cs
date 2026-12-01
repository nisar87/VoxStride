using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Independent review of U11-A F-7 (integration U10+U11): "anything in the window changed" is not verification.
/// Only the pressed control, a new window of the same app, the window closing, or a settled change of a non-ticking
/// text element verifies a press; clocks, timers, progress and other apps never do.</summary>
public sealed class U11AReviewPressTests
{
    private sealed class Bench
    {
        public FakeDesktop Desk { get; } = new() { InvokeVerifies = false };
        public ToolBroker Broker { get; }
        public RunAuthorization Auth { get; }
        public FakeDesktop.Win Win { get; }
        public Bench(params FakeDesktop.Ctl[] ctls)
        {
            var session = new UiSession(Desk);
            var reg = new ToolRegistry().Add(new ObserveUiTool(session)).Add(new InvokeUiTool(session));
            var authority = new RunAuthority(TimeProvider.System);
            Broker = new ToolBroker(reg, authority, new InMemoryJournal(), new ApprovalDesk(), new NoStandingRules(), new VoxStride.Core.Events.EventHub(), TimeProvider.System);
            Win = Desk.Add("fixture", "Form", 0x61, ctls);
            Auth = authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "press", RunAuthority.HashTranscript("press"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
                reg.Definitions.Select(x => x.Name), TimeSpan.FromMinutes(5));
        }
        public async Task<ToolResult> Press(string name)
        {
            var obs = await Broker.DispatchAsync(new ToolRequest(Guid.Empty, "o" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString(), 1, "ui_observe", new JsonObject { ["windowId"] = Win.Id }), Auth, CancellationToken.None);
            var id = obs.ObservedState!["elements"]!.AsArray().First(e => e!["name"]!.GetValue<string>() == name)!["id"]!.GetValue<string>();
            return await Broker.DispatchAsync(new ToolRequest(Guid.Empty, "p" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString(), 1, "ui_invoke", new JsonObject { ["windowId"] = Win.Id, ["elementId"] = id }), Auth, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_ticking_clock_in_the_window_does_not_verify_a_press_that_did_nothing()
    {
        var clock = new FakeDesktop.Ctl("text", "Uptime 0");
        var b = new Bench(new FakeDesktop.Ctl("button", "Nothing", "invoke"), clock);
        var n = 0;
        b.Desk.BeforeObserve = () => clock.Name = "Uptime " + Interlocked.Increment(ref n);   // not clock-shaped text: caught as ticking
        var r = await b.Press("Nothing");
        Assert.False(r.Verified, r.Message);
    }

    [Theory]
    [InlineData("progressbar", "45")]
    [InlineData("text", "12:04:31")]
    [InlineData("text", "75 %")]
    [InlineData("text", "3 seconds remaining")]
    public async Task Progress_and_clock_shaped_changes_do_not_verify_a_press(string role, string after)
    {
        var meter = new FakeDesktop.Ctl(role, role == "progressbar" ? "Progress" : "0");
        var b = new Bench(new FakeDesktop.Ctl("button", "Nothing", "invoke"), meter);
        b.Desk.OnInvoke = (_, _) => { if (role == "progressbar") meter.Value = after; else meter.Name = after; };
        var r = await b.Press("Nothing");
        Assert.False(r.Verified, r.Message);
    }

    [Fact]
    public async Task Another_apps_new_window_does_not_verify_a_press()
    {
        var b = new Bench(new FakeDesktop.Ctl("button", "Nothing", "invoke"));
        b.Desk.OnInvoke = (_, _) => b.Desk.Add("other", "Unrelated", 0x62);
        var r = await b.Press("Nothing");
        Assert.False(r.Verified, r.Message);
    }

    [Fact]
    public async Task A_new_window_of_the_same_app_verifies_a_press()
    {
        var b = new Bench(new FakeDesktop.Ctl("button", "Settings…", "invoke"));
        b.Desk.OnInvoke = (w, _) => { var d = b.Desk.Add("fixture", "Settings", 0x63); d.Pid = w.Pid; };
        var r = await b.Press("Settings…");
        Assert.True(r.Verified, r.Message);
    }

    [Fact]
    public async Task The_pressed_control_becoming_disabled_verifies_a_press_and_window_text_is_marked_untrusted()
    {
        var send = new FakeDesktop.Ctl("button", "Start", "invoke");
        var b = new Bench(send);
        b.Desk.OnInvoke = (_, c) => c.Enabled = false;
        var r = await b.Press("Start");
        Assert.True(r.Verified, r.Message);
        Assert.True(r.ObservedState!["untrusted"]!.GetValue<bool>());
    }
}
