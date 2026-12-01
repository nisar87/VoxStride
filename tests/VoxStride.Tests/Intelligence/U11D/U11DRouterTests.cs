using VoxStride.Tests.Intelligence.U11B;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11D;

/// <summary>
/// U11-D router sets: the fresh sealed holdout (holdout-u11d.tsv, hash in SEALED-u11d.sha256 committed before any U11-D
/// router change), the U11-D dev set (used while building), and every earlier set re-run through the conversation's
/// router as the product now runs it. Precision first: no set may produce a wrong local action.
/// </summary>
public sealed class U11DRouterTests
{
    [Fact]
    public void Fresh_holdout_is_sealed_and_reported()
    {
        var sealedHash = File.ReadAllText(RouterLanguageEval.SetPath("SEALED-u11d.sha256")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        Assert.Equal(sealedHash, RouterLanguageEval.Sha256("holdout-u11d.tsv"));
        var (v, s) = RouterLanguageEval.Run("holdout-u11d.tsv");
        RouterLanguageEval.Write("holdout-u11d", s, v, includeMisses: true);
        var pos = v.Where(x => x.Sample.Expected != "defer").ToList();
        var def = v.Where(x => x.Sample.Expected == "defer").ToList();
        Console.WriteLine($"U11D-ROUTER-HOLDOUT {RouterLanguageEval.Line(s)} | positives {pos.Count(x => x.Exact)}/{pos.Count}, must-defer {def.Count(x => x.Exact)}/{def.Count}");
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U11D-ROUTER-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got}: {m.Sample.Text}");
        Assert.True(v.Count >= 80, "fresh holdout has fewer than 80 phrasings");
        Assert.True(s["wrongActions"]!.GetValue<int>() == 0, "wrong local actions: " + string.Join("; ", v.Where(x => x.WrongAction).Select(x => x.Sample.Text + " -> " + x.Got)));
    }

    [Fact]
    public void Dev_set_routes_locally_without_wrong_actions()
    {
        var (v, s) = RouterLanguageEval.Run("dev-u11d.tsv");
        RouterLanguageEval.Write("dev-u11d", s, v, includeMisses: true);
        Console.WriteLine("U11D-ROUTER-DEV " + RouterLanguageEval.Line(s));
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U11D-DEV-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got} ({m.Reason}): {m.Sample.Text}");
        Assert.Equal(0, (int)s["wrongActions"]!);
        var pos = v.Where(x => x.Sample.Expected != "defer").ToList();
        Assert.True(pos.Count(x => x.Exact) >= (int)Math.Ceiling(pos.Count * 0.95), $"dev exact {pos.Count(x => x.Exact)}/{pos.Count}");
        Assert.All(v.Where(x => x.Sample.Expected == "defer"), x => Assert.True(x.Exact, "must defer: " + x.Sample.Text + " -> " + x.Got));
    }

    [Theory]
    [InlineData("negative-u11b.tsv")]
    [InlineData("dev-u11b.tsv")]
    [InlineData("holdout-u11b.tsv")]
    [InlineData("crosscheck-u11a.tsv")]
    [InlineData("holdout-u11c.tsv")]
    public void Earlier_sets_through_the_conversation_router_have_no_wrong_actions(string file)
    {
        var (v, s) = RouterLanguageEval.Run(file);
        RouterLanguageEval.Write("u11d-" + Path.GetFileNameWithoutExtension(file), s, v, includeMisses: false);
        Console.WriteLine("U11D-RERUN " + RouterLanguageEval.Line(s));
        Assert.True(s["wrongActions"]!.GetValue<int>() == 0, file + " wrong local actions: " + string.Join("; ", v.Where(x => x.WrongAction).Select(x => x.Sample.Text + " -> " + x.Got)));
        if (file.StartsWith("negative", StringComparison.Ordinal)) Assert.All(v, x => Assert.NotEqual(VoxStride.Core.Routing.RouteKind.Direct, x.Kind));
    }
}
