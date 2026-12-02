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
        Assert.Equal(Sealed("holdout-u13.tsv"), RouterLanguageEval.Sha256("holdout-u13.tsv"));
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

    /// <summary>Both versions of the sealed set are kept (owner finding 2026-12-02): the original labels as sealed first, and
    /// the revised set (one label corrected before the first score). Hashes per file in SEALED-u13.sha256.</summary>
    private static string Sealed(string file) =>
        File.ReadAllLines(RouterLanguageEval.SetPath("SEALED-u13.sha256")).Select(l => l.Split("  ", 2)).Single(p => p.Length == 2 && p[1].Trim() == file)[0].Trim();

    [Fact]
    public void U13_original_labels_are_sealed_and_their_only_difference_is_reported()
    {
        Assert.Equal(Sealed("holdout-u13-original.tsv"), RouterLanguageEval.Sha256("holdout-u13-original.tsv"));
        var (v, _) = RouterLanguageEval.Run("holdout-u13-original.tsv", catalog: new FinalEvalCatalog());
        var pos = v.Where(x => x.Sample.Expected != "defer").ToList();
        var def = v.Where(x => x.Sample.Expected == "defer").ToList();
        var wrong = v.Where(x => x.WrongAction).ToList();
        Console.WriteLine($"U13-ROUTER-HOLDOUT-ORIGINAL holdout-u13-original.tsv: positives {pos.Count(x => x.Exact)}/{pos.Count}, must-defer {def.Count(x => x.Exact)}/{def.Count}, wrong actions {wrong.Count}");
        foreach (var w in wrong) Console.WriteLine($"U13-ROUTER-ORIGINAL-WRONG expected {w.Sample.Expected} got {w.Got}: {w.Sample.Text}");
        // under the original labels the one disputed row (two supported commands in sequence) counts as a wrong action
        Assert.True(wrong.All(w => w.Sample.Text == "list every drive and then delete temp files"), string.Join("; ", wrong.Select(w => w.Sample.Text)));
    }

    [Fact]
    public void U13_dev_set_routes_exactly()
    {
        var (v, _) = RouterLanguageEval.Run("dev-u13.tsv", catalog: new FinalEvalCatalog());
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U13-DEV-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got} ({m.Reason}): {m.Sample.Text}");
        Assert.All(v, x => Assert.True(x.Exact, $"{x.Sample.Text} expected {x.Sample.Expected} got {x.Got}"));
    }

    [Fact]
    public void U14_dev_set_routes_exactly()
    {
        var (v, _) = RouterLanguageEval.Run("dev-u14.tsv", catalog: new FinalEvalCatalog());
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U14-DEV-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got} ({m.Reason}): {m.Sample.Text}");
        Assert.All(v, x => Assert.True(x.Exact, $"{x.Sample.Text} expected {x.Sample.Expected} got {x.Got}"));
    }
}
