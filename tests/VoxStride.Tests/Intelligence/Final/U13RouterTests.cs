using VoxStride.Tests.Intelligence.U11B;
using Xunit;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>
/// Handoff item 3: more local phrasings ("get X going", "pull up X", "what space remains", "list every drive" ...). The
/// fresh holdout (holdout-u13.tsv) was committed with its hash (SEALED-u13.sha256) before any router change and is scored
/// here; the router was built against dev-u13.tsv. Precision first: no wrong local action in any set.
/// </summary>
public sealed class U13RouterTests
{
    [Fact]
    public void U13_holdout_is_sealed_and_has_no_wrong_actions()
    {
        var sealedHash = File.ReadAllText(RouterLanguageEval.SetPath("SEALED-u13.sha256")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        Assert.Equal(sealedHash, RouterLanguageEval.Sha256("holdout-u13.tsv"));
        var (v, _) = RouterLanguageEval.Run("holdout-u13.tsv", catalog: new FinalEvalCatalog());
        var pos = v.Where(x => x.Sample.Expected != "defer").ToList();
        var def = v.Where(x => x.Sample.Expected == "defer").ToList();
        var wrong = v.Count(x => x.WrongAction);
        Console.WriteLine($"U13-ROUTER-HOLDOUT holdout-u13.tsv: positives {pos.Count(x => x.Exact)}/{pos.Count}, must-defer {def.Count(x => x.Exact)}/{def.Count}, wrong actions {wrong}");
        foreach (var g in v.GroupBy(x => x.Sample.Lang))
            Console.WriteLine($"U13-ROUTER-LANG-{g.Key.ToUpperInvariant()} positives {g.Count(x => x.Sample.Expected != "defer" && x.Exact)}/{g.Count(x => x.Sample.Expected != "defer")}, must-defer {g.Count(x => x.Sample.Expected == "defer" && x.Exact)}/{g.Count(x => x.Sample.Expected == "defer")}");
        if (Environment.GetEnvironmentVariable("U13_SHOW_HOLDOUT_MISSES") == "1")
            foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U13-ROUTER-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got}: {m.Sample.Text}");
        Assert.Equal(0, wrong);
    }

    [Fact]
    public void U13_dev_set_routes_exactly()
    {
        var (v, _) = RouterLanguageEval.Run("dev-u13.tsv", catalog: new FinalEvalCatalog());
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U13-DEV-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got} ({m.Reason}): {m.Sample.Text}");
        Assert.All(v, x => Assert.True(x.Exact, $"{x.Sample.Text} expected {x.Sample.Expected} got {x.Got}"));
    }
}
