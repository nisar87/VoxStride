using VoxStride.Core.Routing;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11B;

/// <summary>
/// U11-B: deterministic local commands in English, Roman Urdu, Urdu script and code-mixed speech (master plan 3 and 8).
/// Sets: dev (used while building), sealed holdout and sealed negative set (hashes recorded in SEALED.sha256 in the commit
/// before any router change). Precision first: no set may produce a wrong local action.
/// </summary>
public sealed class U11BRouterLanguageTests
{
    [Fact]
    public void Sealed_sets_are_unchanged()
    {
        var sealedHashes = RouterLanguageEval.SealedHashes();
        Assert.Equal(2, sealedHashes.Count);
        foreach (var (file, hash) in sealedHashes) Assert.Equal(hash, RouterLanguageEval.Sha256(file));
    }

    [Fact]
    public void Sets_have_the_required_size_and_languages()
    {
        var dev = RouterLanguageEval.Load("dev-u11b.tsv");
        var hold = RouterLanguageEval.Load("holdout-u11b.tsv");
        var neg = RouterLanguageEval.Load("negative-u11b.tsv");
        Assert.True(dev.Count(s => s.Expected != "defer") >= 150);
        Assert.True(hold.Count >= 100);
        Assert.True(neg.Count >= 60);
        Assert.All(hold, s => Assert.NotEqual("defer", s.Expected));
        Assert.All(neg, s => Assert.Equal("defer", s.Expected));
        foreach (var lang in new[] { "en", "ru", "ur", "mix" })
        {
            Assert.Contains(dev, s => s.Lang == lang);
            Assert.Contains(hold, s => s.Lang == lang);
            Assert.Contains(neg, s => s.Lang == lang);
        }
    }

    [Fact]
    public void Dev_set_routes_locally_without_wrong_actions()
    {
        var (v, s) = RouterLanguageEval.Run("dev-u11b.tsv");
        RouterLanguageEval.Write("dev", s, v, includeMisses: true);
        Console.WriteLine("U11B " + RouterLanguageEval.Line(s));
        Assert.Equal(0, (int)s["wrongActions"]!);
        var positives = v.Where(x => x.Sample.Expected != "defer").ToList();
        Assert.True(positives.Count(x => x.Exact) >= (int)Math.Ceiling(positives.Count * DevGate), $"dev exact {positives.Count(x => x.Exact)}/{positives.Count}");
    }

    /// <summary>Dev gate (master plan 8 asks 98 % on eligible commands).</summary>
    const double DevGate = 0.98;

    [Fact]
    public void Sealed_holdout_has_no_wrong_actions()
    {
        // Exact-route rate is reported, not asserted: asserting it would invite tuning to the holdout. Misses are written
        // only as counts per language so the holdout stays usable.
        var (v, s) = RouterLanguageEval.Run("holdout-u11b.tsv");
        RouterLanguageEval.Write("holdout", s, v, includeMisses: Environment.GetEnvironmentVariable("U11B_SHOW_HOLDOUT_MISSES") == "1");
        Console.WriteLine("U11B " + RouterLanguageEval.Line(s));
        Assert.Equal(0, (int)s["wrongActions"]!);
    }

    [Fact]
    public void U11A_phrasings_cross_check_has_no_wrong_actions()
    {
        // U11-A's holdout B and Urdu probe, written by another agent. Partially seen while planning, so reported separately.
        var (v, s) = RouterLanguageEval.Run("crosscheck-u11a.tsv");
        RouterLanguageEval.Write("crosscheck-u11a", s, v, includeMisses: true);
        Console.WriteLine("U11B " + RouterLanguageEval.Line(s));
        Assert.Equal(0, (int)s["wrongActions"]!);
    }

    [Fact]
    public void Sealed_negative_set_never_routes_locally()
    {
        var (v, s) = RouterLanguageEval.Run("negative-u11b.tsv");
        RouterLanguageEval.Write("negative", s, v, includeMisses: true);
        Console.WriteLine("U11B " + RouterLanguageEval.Line(s));
        Assert.Empty(v.Where(x => x.Kind == RouteKind.Direct).Select(x => $"{x.Sample.Line}: {x.Sample.Text} -> {x.Got}"));
    }
}
