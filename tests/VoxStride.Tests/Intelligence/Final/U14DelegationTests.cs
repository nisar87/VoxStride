using VoxStride.Core.Agent;
using VoxStride.Core.Routing;
using VoxStride.Tests.Intelligence.U11B;
using Xunit;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>
/// Owner finding 3 (2026-12-02): unfamiliar or uncertain commands are delegated to the reasoning engine rather than handled
/// by ever more predefined phrases. Every unfamiliar command must leave the local router undecided (model or clarification,
/// never a local action), and the model is offered the right tool family up front (keyword selection) or can load it in the
/// same turn (the loader is always offered). The family hit rate is reported, not assumed.
/// </summary>
public sealed class U14DelegationTests
{
    [Fact]
    public void Unfamiliar_commands_go_to_the_reasoning_engine_with_the_right_tools_or_the_loader()
    {
        var router = new IntentRouter(new FinalEvalCatalog());
        var selector = new ToolSelector();
        var families = new[] { "files", "documents", "apps", "browser", "web", "pc", "packages", "memory", "code", "creative", "workflows", "tasks" };
        var registered = selector.ToolsFor(families, []).ToHashSet(StringComparer.Ordinal);
        var rows = RouterLanguageEval.Load("delegation-u14.tsv");
        var local = new List<string>();
        var hits = 0;
        foreach (var r in rows)
        {
            var d = router.Route(r.Text);
            if (d.Kind == RouteKind.Direct) local.Add($"{r.Text} -> {string.Join(";", d.Recipes.Select(RouterLanguageEval.Describe))}");
            var sel = selector.Select(r.Text, [], registered);
            if (sel.Families.Contains(r.Expected)) hits++;
            else Console.WriteLine($"U14-DELEGATION-FAMILY-MISS [{r.Lang}] needs {r.Expected}, offered [{string.Join(",", sel.Families)}] + loader: {r.Text}");
        }
        Console.WriteLine($"U14-DELEGATION delegation-u14.tsv: delegated {rows.Count - local.Count}/{rows.Count}, right family offered up front {hits}/{rows.Count}, loader always offered");
        Assert.True(local.Count == 0, "ran locally: " + string.Join("; ", local));
        Assert.Equal(ToolSelector.LoaderName, selector.LoaderDefinition().Name);   // the same-turn fallback for every family
    }
}
