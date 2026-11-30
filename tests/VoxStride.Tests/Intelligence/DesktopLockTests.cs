using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Concurrent work (tasks, live commands) cannot interfere through mouse, keyboard, clipboard, focus or app state.</summary>
public sealed class DesktopLockTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    /// <summary>Pretends to be a desktop tool; counts how many of its kind run at the same time.</summary>
    private sealed class DesktopTool(string name, bool mutates, Shared shared, int holdMs = 120, bool needsApproval = false) : ToolBase
    {
        public int Executions;
        public override ToolDefinition Definition { get; } = new(name, "test", Schema.Object(("windowId", Schema.Str("w", null, 64), false)), RiskTier.LowReversible, mutates);
        public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(needsApproval
                ? ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, name, "test.op", "digest-" + name, "Test", [], RiskTier.Moderate))
                : ToolValidation.Valid());
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            Interlocked.Increment(ref Executions);
            shared.Enter(); try { await Task.Delay(holdMs, ct); } finally { shared.Leave(); }
            return ToolResult.Ok(null, "ok", true);
        }
    }

    private sealed class Shared
    {
        private int _now; public int Max;
        public void Enter() { var n = Interlocked.Increment(ref _now); int m; while ((m = Max) < n && Interlocked.CompareExchange(ref Max, n, m) != m) { } }
        public void Leave() => Interlocked.Decrement(ref _now);
    }

    private ToolBroker Broker(ResourceLocks? locks, TimeSpan? wait = null) =>
        new(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time) { Locks = locks, LockWaitTimeout = wait ?? TimeSpan.FromSeconds(30) };

    private static Task<ToolResult> Go(ToolBroker b, RunAuthorization a, string tool, CancellationToken ct = default, JsonObject? args = null) =>
        b.DispatchAsync(new ToolRequest(a.RunId, "s-" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString("N"), 1, tool, args ?? []), a, ct);

    [Fact]
    public async Task Two_input_actions_never_overlap_but_do_overlap_without_locks()
    {
        var shared = new Shared();
        var unlockedShared = new Shared();
        _h.Registry.Add(new DesktopTool("ui_type_text", true, shared)).Add(new DesktopTool("ui_click", true, shared))
            .Add(new DesktopTool("apps_focus_window", true, unlockedShared));
        var auth = _h.Mint();
        var locked = Broker(new ResourceLocks());
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Go(locked, auth, i % 2 == 0 ? "ui_type_text" : "ui_click")));
        Assert.Equal(1, shared.Max);

        var noLocks = Broker(null);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Go(noLocks, auth, "apps_focus_window")));
        Assert.True(unlockedShared.Max > 1, "the control run must show that, without locks, actions do overlap");
    }

    [Fact]
    public async Task Screen_reads_overlap_each_other_but_never_an_input_action()
    {
        var reads = new Shared(); var mixed = new Shared(); var serial = new Shared();
        _h.Registry.Add(new DesktopTool("ui_observe", false, reads, holdMs: 200)).Add(new DesktopTool("screen_look", false, reads, holdMs: 200))
            .Add(new DesktopTool("ui_capture_window", false, mixed, holdMs: 150)).Add(new DesktopTool("ui_invoke", true, mixed, holdMs: 150))
            .Add(new DesktopTool("ui_set_value", true, serial, holdMs: 150)).Add(new DesktopTool("apps_list_windows", false, serial, holdMs: 150));
        var auth = _h.Mint();
        var b = Broker(new ResourceLocks());
        await Task.WhenAll(Go(b, auth, "ui_observe"), Go(b, auth, "screen_look"));
        Assert.Equal(2, reads.Max);

        await Task.WhenAll(Go(b, auth, "ui_capture_window"), Go(b, auth, "ui_invoke"), Go(b, auth, "ui_capture_window"));
        Assert.True(mixed.Max <= 2);   // the two captures may overlap with each other...
        await Task.WhenAll(Go(b, auth, "ui_set_value"), Go(b, auth, "apps_list_windows"));
        Assert.Equal(1, serial.Max);   // ...but a screen read never overlaps an input action
    }

    [Fact]
    public async Task A_busy_desktop_refuses_the_step_without_doing_anything_and_never_hangs()
    {
        var locks = new ResourceLocks();
        var tool = new DesktopTool("ui_click", true, new Shared());
        _h.Registry.Add(tool);
        var auth = _h.Mint();
        await using (await locks.AcquireAsync([ResourceClaim.Foreground()], default))   // another task is typing
        {
            var r = await Go(Broker(locks, TimeSpan.FromMilliseconds(150)), auth, "ui_click");
            Assert.Equal("desktop_busy", r.ErrorCode);
            Assert.Equal(ExecutionStatus.Failed, ExecutionStatuses.Classify(r, true));
        }
        Assert.Equal(0, tool.Executions);
        var journal = await _h.Journal.GetRunAsync(auth.RunId, default);
        Assert.DoesNotContain(journal, e => e.Status == JournalStatus.Intent);         // no effect was ever started
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_the_desktop_is_reported_as_cancelled()
    {
        var locks = new ResourceLocks();
        var tool = new DesktopTool("ui_type_text", true, new Shared());
        _h.Registry.Add(tool);
        var auth = _h.Mint();
        await using var hold = await locks.AcquireAsync([new ResourceClaim(DesktopResources.Clipboard, ResourceAccess.Write)], default);
        using var cts = new CancellationTokenSource(100);
        var r = await Go(Broker(locks), auth, "ui_type_text", cts.Token);
        Assert.Equal(ExecutionStatus.Cancelled, ExecutionStatuses.Classify(r, true));
        Assert.Equal(0, tool.Executions);
    }

    [Fact]
    public async Task No_desktop_lock_is_held_while_the_user_is_deciding_on_an_approval()
    {
        var locks = new ResourceLocks();
        _h.Registry.Add(new DesktopTool("ui_click", true, new Shared(), needsApproval: true));
        bool? idleDuringApproval = null;
        _h.Approvals.Override = req =>
        {
            idleDuringApproval = locks.IsIdle(ResourceClaim.ForegroundInput);
            return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test-click");
        };
        var r = await Go(Broker(locks), _h.Mint(), "ui_click");
        Assert.True(idleDuringApproval == true);
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(r, true));
        Assert.True(locks.AllIdle);
    }

    [Fact]
    public void Every_desktop_input_tool_claims_the_keyboard_and_mouse_and_typing_claims_the_clipboard()
    {
        bool Has(IReadOnlyList<ResourceClaim> c, string key, ResourceAccess a) => c.Any(x => x.Key == key && x.Access == a);
        foreach (var t in new[] { "ui_click", "ui_invoke", "ui_set_value", "ui_type_text", "apps_focus_window", "apps_launch", "editor_write_new_document", "browser_open_url" })
            Assert.True(Has(DesktopResources.ClaimsFor(t, [], true), ResourceClaim.ForegroundInput, ResourceAccess.Write), t);
        foreach (var t in new[] { "ui_type_text", "editor_write_new_document" })
            Assert.True(Has(DesktopResources.ClaimsFor(t, [], true), DesktopResources.Clipboard, ResourceAccess.Write), t);
        Assert.True(Has(DesktopResources.ClaimsFor("ui_observe", [], false), ResourceClaim.ForegroundInput, ResourceAccess.Read));
        Assert.True(Has(DesktopResources.ClaimsFor("ui_click", new JsonObject { ["windowId"] = "w-12" }, true), "window:w-12", ResourceAccess.Write));
        Assert.True(Has(DesktopResources.ClaimsFor("files_move", [], true), DesktopResources.UserFiles, ResourceAccess.Write));
        Assert.True(Has(DesktopResources.ClaimsFor("some_future_tool", [], true), ResourceClaim.ForegroundInput, ResourceAccess.Write)); // unknown change: strictest
        Assert.Empty(DesktopResources.ClaimsFor("system_get_free_space", [], false));
    }
}
