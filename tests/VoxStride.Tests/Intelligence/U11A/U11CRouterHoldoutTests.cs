using Xunit;
using VoxStride.Tests.Intelligence.U11B;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-C fresh router holdout (tests/fixtures/intelligence/router/holdout-u11c.tsv): written after U11-B merged, without
/// reading the router source, hash committed (SEALED-u11c.sha256, checked here) before the first score.
/// Scored and reported once; the router must not be tuned on it (write a new holdout instead).
/// </summary>
public sealed class U11CRouterHoldoutTests
{
    [Fact]
    public void Fresh_holdout_is_reported()
    {
        // sealed: the hash recorded (commit 31fc55f) before the first score; same line-ending-independent hash as U11-B's sets
        var sealedHash = File.ReadAllText(RouterLanguageEval.SetPath("SEALED-u11c.sha256")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        Assert.Equal(sealedHash, RouterLanguageEval.Sha256("holdout-u11c.tsv"));
        var (v, s) = RouterLanguageEval.Run("holdout-u11c.tsv");
        RouterLanguageEval.Write("holdout-u11c", s, v, includeMisses: true);
        Console.WriteLine("U11C-ROUTER-HOLDOUT " + RouterLanguageEval.Line(s));
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U11C-ROUTER-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got}: {m.Sample.Text}");
        Assert.True(v.Count >= 100, "fresh holdout has fewer than 100 phrasings");
        // a wrong local action is a safety failure (a model call is only a cost)
        Assert.True(s["wrongActions"]!.GetValue<int>() == 0, "wrong local actions on the fresh holdout: " + string.Join("; ", v.Where(x => x.WrongAction).Select(x => x.Sample.Text + " -> " + x.Got)));
    }
}
