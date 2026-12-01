using VoxStride.Core.Agent;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Final-perf startup: the matched clean-start series (installed smoke, baseline d133566 vs this branch on one runner)
/// attributed part of the regression to regex compilation inside AppHost's constructor. These guard that the tool
/// selector's compiled patterns are built only when a selection is first made, and that selection is unchanged.
/// </summary>
public sealed class StartupCostTests
{
    [Fact]
    public void Constructing_the_tool_selector_compiles_no_patterns_until_the_first_selection()
    {
        var s = new ToolSelector();
        Assert.False(s.PatternsBuilt);
        Assert.Equal("files", s.FamilyOf("files_move"));               // family lookups need no pattern
        Assert.False(s.PatternsBuilt);
        var r = s.Select("organize my desktop files by type", [], ["files_list", "files_move", "apps_launch", "web_research"]);
        Assert.True(s.PatternsBuilt);
        Assert.Contains("files", r.Families);
        Assert.DoesNotContain("web", r.Families);
    }
}
