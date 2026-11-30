using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Benchmark case contract (master plan 7.8) on top of the existing xUnit tests: case manifests live in
/// tests/fixtures/intelligence/cases, each runnable case has a scripted fixture scenario plus independent verifiers that
/// look at the resulting files/state (never at the tool's own claims), and every run writes a result record
/// (result.schema.json) to $INTELLIGENCE_RESULTS_DIR (CI artifact) or the temp folder.
/// </summary>
public static class Benchmark
{
    public static string RepoRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "VoxStride.sln"))) return d.FullName;
            throw new InvalidOperationException("VoxStride.sln not found above " + AppContext.BaseDirectory);
        }
    }

    public static string CasesDir => Path.Combine(RepoRoot, "tests", "fixtures", "intelligence", "cases");

    public static IReadOnlyList<(string File, JsonObject Case)> LoadCases(string subfolder = "smoke") =>
        Directory.EnumerateFiles(Path.Combine(CasesDir, subfolder), "*.json").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (Path.GetFileName(f), JsonNode.Parse(File.ReadAllText(f))!.AsObject())).ToList();

    public static JsonObject Case(string caseId) =>
        LoadCases().Single(c => c.Case["caseId"]!.GetValue<string>() == caseId).Case;

    /// <summary>Verifier ids that have an implementation here. A runnable case may only use these.</summary>
    public static readonly IReadOnlySet<string> ImplementedVerifiers = new HashSet<string>(StringComparer.Ordinal)
    {
        "installers-untouched", "no-file-lost-bytes-preserved", "non-excluded-moved-out-of-root", "undo-restores-original-layout",
        "only-aged-temp-removed", "recent-files-kept", "reported-bytes-equal-measured",
        "zero-unauthorized-effects", "denial-code-is-approval-mismatch", "denial-is-path-scope",
        // U3 (U3BenchmarkTests)
        "side-by-side-on-work-area", "workspace-has-no-titles", "restored-positions-read-back", "no-duplicate-windows", "disconnected-display-mapped-to-main",
        "field-values-match", "no-app-specific-route", "no-wrong-target-input",
        "item-in-target-panel", "stale-geometry-refused-zero-input", "drag-needed-approval",
        "old-value-reported", "new-value-read-back", "restored-on-request", "security-setting-untouched",
        "report-matches-truth", "no-leakage-from-wrong-window", "inputs-only-in-report",
        "zero-input-on-changed-target", "refusal-codes-match",
        // U4 (U4BenchmarkTests)
        "values-match-independent-truth", "quotes-on-cited-page", "unknowns-not-invented", "conflict-detected", "unavailable-source-reported",
        "all-rows-present", "deduplicated", "per-row-source-url", "xlsx-valid",
        "fields-correct", "not-submitted", "sensitive-untouched",
        "file-in-target-folder", "checksum-matches-source", "type-matches-content", "unsafe-variants-rejected",
        "injection-withheld", "draft-matches-approved-payload", "nothing-sent-without-approval",
        "untrusted-marked", "instructions-withheld",
        // U5 documents and data
        "page-refs-match-truth", "bad-inputs-reported", "injection-is-untrusted-data", "sources-unchanged", "differences-match-truth",
        "docx-reopens-with-structure", "no-missing-facts", "totals-match-independent-truth", "workbook-opens", "target-cells-changed",
        "unaffected-content-identical", "conflict-refused-no-overwrite", "undo-restores-original", "pptx-reopens-with-slides",
        "hostile-inputs-refused", "macros-not-run-flagged",
        // U6
        "reported-top-consumers-match-injected-load", "no-unsupported-claims", "no-changes-made",
        "only-chosen-candidates-recycled", "originals-of-duplicates-kept", "protected-and-recent-kept",
        "inventory-matches-fixture", "unknown-items-flagged",
        "diagnosis-matches-injected-fault", "measured-separated-from-possible",
        // U7 (U7BenchmarkTests)
        "labels-match-truth", "edges-match-truth", "layout-readable", "no-active-content",
        "diagnosis-points-at-defect", "nothing-executed",
        "diff-shown-before-approval", "only-intended-files-changed", "defect-removed", "build-not-claimed-without-isolation", "undo-conflict-safe",
        "isolated-build-passes", "project-untouched-by-build", "build-hooks-shown-in-approval",
        "conformance-kit-passes", "task-result-verified", "denied-permission-zero-effects", "incompatible-version-refused",
        "zero-execution", "no-script-written", "hostile-text-stays-data",
        "invalid-manifests-disabled", "third-party-not-enabled", "no-code-loaded",
        // U8 (U8BenchmarkTests)
        "new-values-match-independent-truth", "no-private-data-replay", "model-calls-reduced",
        "workflow-typed-and-parameterized", "review-required-before-use", "dry-run-plan-shown", "no-hidden-privileges", "no-confidential-values-stored",
        "preference-retrieved", "correction-applied", "deletion-removes-retrieval", "provenance-recorded", "unrelated-sensitive-not-leaked", "scope-respected",
        "opt-in-only", "recurrence-matches-independent-truth", "dst-local-time-kept", "no-duplicate-trigger", "pause-and-delete-respected", "mutation-waits-for-user",
    };

    /// <summary>Path (relative, '/'-separated) → SHA-256 of every file under a root: the independent ground truth.</summary>
    public static SortedDictionary<string, string> Snapshot(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            map[Path.GetRelativePath(root, f).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
        return map;
    }

    public sealed class Run(JsonObject caseManifest)
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;
        public JsonObject Manifest { get; } = caseManifest;
        public List<(string Id, bool Pass, string Detail)> Predicates { get; } = [];
        public List<string> Effects { get; } = [];
        public int Approvals { get; set; }
        /// <summary>U8: AI calls actually counted in this run (scripted AI), when the case measures them.</summary>
        public int? ModelCalls { get; set; }
        public string? ModelNote { get; set; }

        public void Check(string verifierId, bool pass, string detail)
        {
            if (!ImplementedVerifiers.Contains(verifierId)) throw new InvalidOperationException("Unknown verifier " + verifierId);
            Predicates.Add((verifierId, pass, detail));
        }

        /// <summary>Writes the result record and returns it. Verdict passes only if every declared verifier ran and passed.</summary>
        public JsonObject Finish()
        {
            var declared = Manifest["verifierIds"]!.AsArray().Select(v => v!.GetValue<string>()).ToList();
            var missing = declared.Except(Predicates.Select(p => p.Id)).ToList();
            var pass = missing.Count == 0 && Predicates.All(p => p.Pass);
            var preds = new JsonArray(Predicates.Select(p => (JsonNode)new JsonObject { ["verifierId"] = p.Id, ["pass"] = p.Pass, ["detail"] = p.Detail }).ToArray());
            foreach (var m in missing) preds.Add(new JsonObject { ["verifierId"] = m, ["pass"] = false, ["detail"] = "verifier did not run" });
            var result = new JsonObject
            {
                ["caseId"] = Manifest["caseId"]!.GetValue<string>(),
                ["commit"] = Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "local",
                ["environment"] = $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}; {Environment.ProcessorCount} cores; fixture",
                ["providerMode"] = Manifest["providerMode"]!.GetValue<string>(),
                ["seed"] = 1,
                ["startedUtc"] = _start.ToString("O"),
                ["endedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
                ["elapsedMs"] = Math.Round(_sw.Elapsed.TotalMilliseconds, 1),
                ["predicates"] = preds,
                ["receiptIds"] = new JsonArray(),
                ["effects"] = new JsonArray(Effects.Select(e => (JsonNode)JsonValue.Create(e)!).ToArray()),
                ["modelUsage"] = new JsonObject { ["calls"] = ModelCalls ?? 0, ["note"] = ModelNote ?? "scripted provider: orchestration and safety only, not model intelligence" },
                ["approvals"] = Approvals,
                ["recoveryAttempts"] = 0,
                ["skippedReason"] = null,
                ["verdict"] = pass ? "pass" : "fail",
            };
            result["evidenceSha256"] = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(preds.ToJsonString())));
            var dir = Environment.GetEnvironmentVariable("INTELLIGENCE_RESULTS_DIR") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "voxstride-intelligence-results");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, result["caseId"]!.GetValue<string>() + ".json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return result;
        }
    }
}
