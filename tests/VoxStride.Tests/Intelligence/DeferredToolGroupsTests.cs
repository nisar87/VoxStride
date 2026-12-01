using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using VoxStride.Tests.Intelligence.U11A;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Final-perf startup: tool families registered as deferred groups are built on first use with exactly the declared
/// names, keep their registration order, and behave like eagerly registered tools through the broker.
/// </summary>
public sealed class DeferredToolGroupsTests
{
    private static IEnumerable<(IReadOnlyList<string> Names, Func<IReadOnlyList<ITool>> Build)> Groups(TypedRig rig) =>
    [
        (DeferredToolGroups.PcNames, () => DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time)),
        (DeferredToolGroups.PackageNames, () => DeferredToolGroups.Packages(() => new PackageHarness().Services)),
        (DeferredToolGroups.CodeNames, () => DeferredToolGroups.Code(() => rig.Code, rig.Scope)),
    ];

    [Fact]
    public async Task Every_group_builds_exactly_its_declared_names_in_order()
    {
        await using var rig = new TypedRig();
        foreach (var (names, build) in Groups(rig))
            Assert.Equal(string.Join(",", names), string.Join(",", build().Select(t => t.Definition.Name)));
    }

    [Fact]
    public async Task A_deferred_group_is_built_once_on_first_use_and_keeps_registration_order()
    {
        await using var rig = new TypedRig();
        var builds = 0;
        var reg = new ToolRegistry();
        reg.Add(new ListDrivesTool(rig.Drives));
        reg.AddDeferred(DeferredToolGroups.PcNames, () => { Interlocked.Increment(ref builds); return DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time); });
        reg.Add(new GetFreeSpaceTool(rig.Drives));
        Assert.Equal(0, builds);
        Assert.Equal(string.Join(",", ["system_list_drives", .. DeferredToolGroups.PcNames, "system_get_free_space"]), string.Join(",", reg.Names));   // names visible, nothing built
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
    public void A_group_whose_tools_do_not_match_its_declared_names_is_never_usable()
    {
        var reg = new ToolRegistry();
        reg.AddDeferred(["pc_power_status", "pc_check_network"], () => [new FakeTool("pc_power_status")]);
        Assert.Throws<InvalidOperationException>(() => reg.TryGet("pc_power_status", out _));
        Assert.Throws<ArgumentException>(() => new ToolRegistry().AddDeferred(["Bad Name"], () => []));
        var dup = new ToolRegistry().Add(new FakeTool("pc_power_status"));
        Assert.Throws<ArgumentException>(() => dup.AddDeferred(["pc_power_status"], () => [new FakeTool("pc_power_status")]));
        var prohibited = new ToolRegistry().AddDeferred(["bad_tool"], () => [new FakeTool("bad_tool", RiskTier.Prohibited)]);
        Assert.Throws<ArgumentException>(() => prohibited.TryGet("bad_tool", out _));
    }

    [Fact]
    public async Task A_deferred_tool_runs_through_the_broker_like_an_eager_one()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        var eager = await rig.TypeAsync("is my laptop plugged in");     // the rig registers pc tools eagerly (as before)
        var h = new Harness();
        h.Registry.AddDeferred(DeferredToolGroups.PcNames, () => DeferredToolGroups.Pc(() => rig.Pc, rig.Scope, rig.Folders, rig.Bin, rig.Time));
        var auth = h.Mint("pc_power_status");
        var r = await h.Broker.DispatchAsync(new ToolRequest(auth.RunId, "s1", Guid.NewGuid().ToString("N"), 1, "pc_power_status", new JsonObject()), auth, CancellationToken.None);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.NotNull(eager);
    }

    private sealed class FakeTool(string name, RiskTier risk = RiskTier.Read) : ToolBase
    {
        public override ToolDefinition Definition { get; } = new(name, "fake", VoxStride.Core.Json.Schema.Object(), risk, false);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) => ValueTask.FromResult(ToolResult.Ok(null, "ok", false));
    }
}
