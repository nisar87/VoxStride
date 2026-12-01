using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using VoxStride.Tests.Intelligence.U11A;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Final-perf startup: tool families registered as deferred groups are built once on first use with exactly the declared
/// names and change flags, keep their registration order, answer "does it change anything" without building, and behave
/// like eagerly registered tools through the broker. A group that fails to build makes only its own tools unavailable for
/// the session (honestly refused, skipped in listings, never retried); everything else keeps working.
/// </summary>
public sealed class DeferredToolGroupsTests
{
    private static IEnumerable<(IReadOnlyList<DeferredTool> Declared, Func<IReadOnlyList<ITool>> Build)> Groups(TypedRig rig) =>
    [
        (DeferredToolGroups.PcTools, () => DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time)),
        (DeferredToolGroups.PackageTools, () => DeferredToolGroups.Packages(() => new PackageHarness().Services)),
        (DeferredToolGroups.CodeTools, () => DeferredToolGroups.Code(() => rig.Code, rig.Scope)),
        (DeferredToolGroups.TaskTools, () => DeferredToolGroups.Tasks(() => rig.TaskToolServices)),
        (DeferredToolGroups.WorkflowTools, () => DeferredToolGroups.Workflows(() => rig.WorkflowServices)),
        (DeferredToolGroups.WebTools, () => DeferredToolGroups.Web(() => rig.Research, rig.Web, () => new VoxStride.Core.Web.HttpWebDownloader(new VoxStride.Core.Web.SafeHttp()),
            VoxStride.Core.Policy.UserPermissions.Default, rig.Scope, rig.Handoff, rig.Time)),
    ];

    private static string Show(IEnumerable<(string Name, bool Mutates)> xs) => string.Join(",", xs.Select(x => x.Name + (x.Mutates ? "*" : "")));

    [Fact]
    public async Task Every_group_builds_exactly_its_declared_names_and_change_flags_in_order()
    {
        await using var rig = new TypedRig();
        foreach (var (declared, build) in Groups(rig))
            Assert.Equal(Show(declared.Select(d => (d.Name, d.Mutates))), Show(build().Select(t => (t.Definition.Name, t.Definition.Mutates))));
    }

    private static ToolRegistry PcRegistry(TypedRig rig, Func<IReadOnlyList<ITool>>? build = null)
    {
        var reg = new ToolRegistry();
        reg.Add(new ListDrivesTool(rig.Drives));
        reg.AddDeferred(DeferredToolGroups.PcTools, build ?? (() => DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time)));
        reg.Add(new GetFreeSpaceTool(rig.Drives));
        return reg;
    }

    [Fact]
    public async Task A_deferred_group_is_built_once_on_first_use_and_keeps_registration_order()
    {
        await using var rig = new TypedRig();
        var builds = 0;
        var reg = PcRegistry(rig, () => { Interlocked.Increment(ref builds); return DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time); });
        Assert.Equal(string.Join(",", ["system_list_drives", .. DeferredToolGroups.PcTools.Select(d => d.Name), "system_get_free_space"]), string.Join(",", reg.Names));
        // the task center and journals ask whether a tool changes anything: answered from the declaration, nothing built
        Assert.True(reg.Mutates("pc_cleanup_apply"));
        Assert.False(reg.Mutates("pc_power_status"));
        Assert.False(reg.Mutates("not_a_tool"));
        Assert.Equal(0, builds);
        Assert.False(reg.IsBuilt("pc_power_status"));
        Assert.True(reg.TryGet("pc_power_status", out var t));
        Assert.Equal("pc_power_status", t.Definition.Name);
        Assert.True(reg.IsBuilt("pc_power_status"));
        _ = reg.Definitions;
        Assert.Equal(1, builds);
        Assert.Equal(string.Join(",", reg.Names), string.Join(",", reg.Definitions.Select(d => d.Name)));
        Assert.False(reg.TryGet("pc_not_a_tool", out _));
    }

    [Fact]
    public async Task Two_first_uses_at_the_same_time_build_the_group_once()
    {
        await using var rig = new TypedRig();
        var builds = 0;
        using var inside = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var reg = PcRegistry(rig, () =>
        {
            Interlocked.Increment(ref builds);
            inside.Set();
            release.Wait(TimeSpan.FromSeconds(5));                                 // the second caller arrives while this one builds
            return DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time);
        });
        var a = Task.Run(() => reg.TryGet("pc_power_status", out var t) ? t : null);
        Assert.True(inside.Wait(TimeSpan.FromSeconds(5)));
        var b = Task.Run(() => reg.TryGet("pc_check_network", out var t) ? t : null);
        var c = Task.Run(() => reg.Definitions.Count);
        await Task.Delay(50);
        release.Set();
        Assert.NotNull(await a.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.NotNull(await b.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(2 + DeferredToolGroups.PcTools.Count, await c.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, builds);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("wrong-names")]
    [InlineData("wrong-change-flag")]
    [InlineData("prohibited")]
    public async Task A_group_that_fails_to_build_is_unavailable_alone_and_never_retried(string failure)
    {
        await using var rig = new TypedRig();
        var builds = 0;
        var reg = PcRegistry(rig, () =>
        {
            Interlocked.Increment(ref builds);
            return failure switch
            {
                "throws" => throw new IOException("synthetic: a service could not start"),
                "wrong-names" => [.. DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time).Skip(1)],
                "wrong-change-flag" => [.. DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time).Where(t => t.Definition.Name != "pc_power_status"), new FakeTool("pc_power_status", mutates: true)],
                _ => [.. DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time).Where(t => t.Definition.Name != "pc_power_status"), new FakeTool("pc_power_status", RiskTier.Prohibited)],
            };
        });
        Assert.False(reg.TryGet("pc_power_status", out _));
        Assert.False(reg.TryGet("pc_check_network", out _));
        Assert.NotNull(reg.UnavailableReason("pc_power_status"));
        Assert.Null(reg.UnavailableReason("system_list_drives"));
        // listings work and skip only the failed group (cloud runs, live connect and the companion list definitions)
        Assert.Equal("system_list_drives,system_get_free_space", string.Join(",", reg.Definitions.Select(d => d.Name)));
        Assert.Equal("system_list_drives,system_get_free_space", string.Join(",", reg.Names));
        Assert.True(reg.TryGet("system_get_free_space", out _));
        Assert.True(reg.Mutates("pc_cleanup_apply"));                     // declared metadata still answers (reconciliation, journals)
        Assert.Equal(1, builds);                                            // not retried in this session
    }

    [Fact]
    public async Task The_broker_refuses_a_failed_groups_tool_honestly_and_other_tools_and_reconciliation_still_work()
    {
        await using var rig = new TypedRig();
        var h = new Harness();
        h.Registry.AddDeferred(DeferredToolGroups.PcTools, () => throw new IOException("synthetic"));
        var auth = h.Mint("pc_power_status", "system_get_free_space");
        var refused = await h.Broker.DispatchAsync(new ToolRequest(auth.RunId, "s1", Guid.NewGuid().ToString("N"), 1, "pc_power_status", new JsonObject()), auth, CancellationToken.None);
        Assert.Equal(ToolOutcome.Failure, refused.Outcome);
        Assert.Equal("tool_unavailable", refused.ErrorCode);
        Assert.Contains("couldn't be set up", refused.Message ?? "");
        Assert.False(refused.Verified);
        var ok = await h.Broker.DispatchAsync(new ToolRequest(auth.RunId, "s2", Guid.NewGuid().ToString("N"), 1, "system_get_free_space", new JsonObject { ["drive"] = "C" }), auth, CancellationToken.None);
        Assert.NotEqual("tool_unavailable", ok.ErrorCode);
        Assert.NotEqual("unknown_tool", ok.ErrorCode);
        // restart reconciliation reads change flags from the declaration: an interrupted change of the failed group is still reported
        await h.Journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth.RunId, "s-x", "k-x", "pc_cleanup_apply", "{}", JournalStatus.Intent, null, h.Time.GetUtcNow()), default);
        var report = await Reconciliation.ReconcileAfterRestartAsync(h.Journal, h.Time, h.Registry.Mutates, CancellationToken.None);
        Assert.Equal("pc_cleanup_apply", string.Join(",", report.Tools));
    }

    [Fact]
    public async Task A_deferred_tool_runs_through_the_broker_like_an_eager_one()
    {
        await using var rig = new TypedRig();
        var h = new Harness();
        h.Registry.AddDeferred(DeferredToolGroups.PcTools, () => DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time));
        var auth = h.Mint("pc_power_status");
        var r = await h.Broker.DispatchAsync(new ToolRequest(auth.RunId, "s1", Guid.NewGuid().ToString("N"), 1, "pc_power_status", new JsonObject()), auth, CancellationToken.None);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
    }

    [Fact]
    public void Declarations_are_checked_when_registered()
    {
        Assert.Throws<ArgumentException>(() => new ToolRegistry().AddDeferred([new("Bad Name", false)], () => []));
        Assert.Throws<ArgumentException>(() => new ToolRegistry().AddDeferred([new("pc_a_tool", false), new("pc_a_tool", true)], () => []));
        var dup = new ToolRegistry().Add(new FakeTool("pc_power_status"));
        Assert.Throws<ArgumentException>(() => dup.AddDeferred([new("pc_power_status", false)], () => [new FakeTool("pc_power_status")]));
    }

    private sealed class FakeTool(string name, RiskTier risk = RiskTier.Read, bool mutates = false) : ToolBase
    {
        public override ToolDefinition Definition { get; } = new(name, "fake", VoxStride.Core.Json.Schema.Object(), risk, mutates);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) => ValueTask.FromResult(ToolResult.Ok(null, "ok", false));
    }
}
