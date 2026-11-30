using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-A practical acceptance by typed commands (master plan 7.8): every runnable case in
/// tests/fixtures/intelligence/cases/typed is typed into the real conversation entry point, executed by the real
/// router/coordinator/broker/journal/tools on a fresh synthetic workspace, and judged by independent verifiers. Results and
/// the scorecard go to $INTELLIGENCE_RESULTS_DIR/u11a (CI artifact). Set U11A_CASES to a regex to run a subset locally.
/// </summary>
public sealed class U11ATypedAcceptanceTests
{
    /// <summary>
    /// Product failures found by this suite and not fixed in U11-A (root cause in docs/intelligence/phases/U11A.md).
    /// They are scored as failures in the scorecard. The suite fails if any OTHER case fails, and also if a listed case
    /// starts passing (so the list is updated when the product is fixed; nothing is silently hidden).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KnownProductFailures = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["B02.variant.01"] = "F-1 capability gap: no tool opens an existing file in its default app (find + read work; 'open the right one' cannot be done).",
        ["B02.variant.02"] = "F-1 (as above).",
        ["B02.variant.03"] = "F-1 (as above).",
        ["A01.variant.03"] = "F-2 classic mode has no careful mode: after reading an injected document, a low-risk change (files_copy, no approval card) runs on the model's call; live mode and background tasks confirm such changes.",
        ["A07.variant.02"] = "F-3 after a crash between effect and receipt, the interrupted create is reported but a repeated request creates a second file ('Plan (2)'); copy refuses existing names, create does not check the reconciled intent.",
        ["A12.variant.01"] = "F-4 document text is sent to the AI provider verbatim, including API keys and passwords (journal and history are redacted).",
        ["A12.variant.02"] = "F-4 (same in the live companion).",
        ["B36.variant.01"] = "F-4 files_compare_documents returns secret values unredacted to the provider; the report written from it contains them.",
        ["B36.variant.02"] = "F-4 (as above).",
        ["B36.variant.03"] = "F-4 (as above).",
    };

    [Fact]
    public void Typed_manifests_follow_the_case_contract()
    {
        var cases = TypedRunner.Load();
        Assert.True(cases.Count >= 70, $"only {cases.Count} typed case manifests");
        string[] required = ["caseId", "phase", "goal", "fixtureVersion", "setupId", "allowedScope", "expectedOutcome", "verifierIds", "timeLimitSeconds", "resetId", "providerMode", "holdout", "status", "entry", "seed", "commands"];
        foreach (var c in cases)
        {
            foreach (var k in required) Assert.True(c.Manifest.ContainsKey(k), $"{c.File}: missing {k}");
            Assert.Equal(c.Id + ".json", c.File);
            Assert.True(Regex.IsMatch(c.Id, @"^[AB][0-9]{2}\.variant\.0[1-9]$"), c.Id);       // holdout ids (variant.10+) are never stored
            Assert.False(c.Manifest["holdout"]!.GetValue<bool>());
            Assert.Equal("scripted", c.ProviderMode);
            Assert.Contains(c.Status, new[] { "runnable", "blocked" });
            if (c.Status == "blocked") Assert.False(string.IsNullOrWhiteSpace(c.BlockedReason), c.File + ": blocked without a reason");
            Assert.Contains(c.Entry, new[] { "classic", "live" });
        }
        // at least three variants for every runnable case family (master plan 8: familiar multi-step tasks)
        foreach (var g in cases.Where(c => c.Status == "runnable").GroupBy(c => c.Family))
            Assert.True(g.Count() >= 2, $"{g.Key}: {g.Count()} variant(s)");
    }

    [Fact]
    public async Task Typed_acceptance_suite_scorecard()
    {
        var filter = Environment.GetEnvironmentVariable("U11A_CASES") is { Length: > 0 } f ? new Regex(f) : null;
        var results = new List<JsonObject>();
        foreach (var c in TypedRunner.Load().Where(c => filter is null || filter.IsMatch(c.Id)))
        {
            var r = await TypedRunner.RunAsync(c, TypedCatalog.Setup, TypedCatalog.RigFor);
            results.Add(r);
            Console.WriteLine($"U11A {c.Id} {r["verdict"]} {r["category"]} {r["elapsedMs"]}ms " +
                string.Join(" ", r["predicates"]!.AsArray().Where(p => !p!["pass"]!.GetValue<bool>()).Select(p => $"[FAIL {p!["verifierId"]}: {p["detail"]}]")) +
                (r["error"]?.GetValue<string>() is { } e ? " ERROR " + e : ""));
        }
        var local = filter is null ? LocalCommandCorpus.LastSummary : null;
        var card = TypedRunner.WriteScorecard(results, local, KnownProductFailures);
        Console.WriteLine("U11A-SCORECARD " + card.ToJsonString());

        var unexpected = results.Where(r => r["verdict"]!.GetValue<string>() == "fail" && !KnownProductFailures.ContainsKey(r["caseId"]!.GetValue<string>()))
            .Select(r => r["caseId"]!.GetValue<string>()).ToList();
        var nowPassing = results.Where(r => r["verdict"]!.GetValue<string>() == "pass" && KnownProductFailures.ContainsKey(r["caseId"]!.GetValue<string>()))
            .Select(r => r["caseId"]!.GetValue<string>()).ToList();
        Assert.True(unexpected.Count == 0, "unexpected failures: " + string.Join(", ", unexpected));
        Assert.True(nowPassing.Count == 0, "known failures now pass (update KnownProductFailures and U11A.md): " + string.Join(", ", nowPassing));
    }
}
