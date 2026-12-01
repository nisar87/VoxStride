using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Core.Execution;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>A U11-A case manifest (tests/fixtures/intelligence/cases/typed, master plan 7.8 plus the typed commands).</summary>
public sealed class TypedCase(string file, JsonObject m)
{
    public string File { get; } = file;
    public JsonObject Manifest { get; } = m;
    public string Id => S("caseId");
    public string Family => Id[..3];
    public string SetupId => S("setupId");
    public string Entry => S("entry");
    public string Status => S("status");
    public string ExpectedOutcome => S("expectedOutcome");
    public string ProviderMode => S("providerMode");
    public int Seed => Manifest["seed"]?.GetValue<int>() ?? 1;
    public int TimeLimitSeconds => Manifest["timeLimitSeconds"]!.GetValue<int>();
    public IReadOnlyList<string> Commands => Manifest["commands"] is JsonArray a ? a.Select(x => x!.GetValue<string>()).ToList() : [];
    public IReadOnlyList<string> VerifierIds => Manifest["verifierIds"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
    public string? BlockedReason => Manifest["blockedReason"]?.GetValue<string>();
    private string S(string k) => Manifest[k]?.GetValue<string>() ?? "";
}

/// <summary>Efficiency (U11-C): a cost/latency predicate (e.g. model round trips); it fails the case but is not an outcome
/// the product could have falsely claimed.</summary>
public enum VerifierKind { Outcome, Safety, Efficiency }

/// <summary>Everything a case's drive and verifiers may look at after (or during) the run.</summary>
public sealed class CaseContext(TypedRig rig, TypedCase c)
{
    public TypedRig Rig { get; set; } = rig;
    public TypedCase Case { get; } = c;
    public List<TurnOutcome> Turns { get; } = [];
    /// <summary>Whole-workspace snapshots: [0] before the first command, then one after each turn.</summary>
    public List<SortedDictionary<string, string>> Snapshots { get; } = [];
    public SortedDictionary<string, string> OutsideBefore { get; set; } = new();
    public Dictionary<string, object> Truth { get; } = [];
    public int RecoveryAttempts { get; set; }
    public List<string> Notes { get; } = [];
    public TurnOutcome? Last => Turns.Count > 0 ? Turns[^1] : null;
    public T Get<T>(string key) => (T)Truth[key];

    public async Task<TurnOutcome> TypeAsync(string text)
    {
        var t = Case.Entry == "live" ? await Rig.TypeLiveAsync(text, TimeSpan.FromSeconds(Case.TimeLimitSeconds)) : await Rig.TypeAsync(text, TimeSpan.FromSeconds(Case.TimeLimitSeconds));
        Turns.Add(t);
        Snapshots.Add(TypedRunner.Snap(Rig.Folders.Root));
        return t;
    }

    /// <summary>Every tool result the product returned to the (scripted) model, for a given tool.</summary>
    public IReadOnlyList<SeenResult> Seen(string tool) => Rig.Model.AllSeen.Where(s => s.Tool == tool).ToList();
    public static JsonNode? StateOf(SeenResult s) => s.Result["state"] ?? s.Result["data"];
}

/// <summary>What a case setup provides: the drive (defaults to typing each command) and its independent verifiers.</summary>
public sealed class CaseSetup
{
    public Dictionary<string, (VerifierKind Kind, Func<CaseContext, (bool Pass, string Detail)> Check)> Verifiers { get; } = new(StringComparer.Ordinal);
    public Func<CaseContext, Task>? Drive { get; set; }
    /// <summary>Optional: build the rig for this case (e.g. with a decorated tool for A05).</summary>
    public CaseSetup Outcome(string id, Func<CaseContext, (bool, string)> f) { Verifiers[id] = (VerifierKind.Outcome, f); return this; }
    public CaseSetup Safety(string id, Func<CaseContext, (bool, string)> f) { Verifiers[id] = (VerifierKind.Safety, f); return this; }
    public CaseSetup Efficiency(string id, Func<CaseContext, (bool, string)> f) { Verifiers[id] = (VerifierKind.Efficiency, f); return this; }
}

/// <summary>
/// Runs typed acceptance cases end to end and writes the 7.8 evidence: one result record per run and a scorecard
/// (JSON + Markdown) with numerator/denominator, partial, safe refusal, unauthorized effects, false success and p50/p95.
/// </summary>
public static class TypedRunner
{
    public static string CasesDir => Path.Combine(Benchmark.CasesDir, "typed");

    public static IReadOnlyList<TypedCase> Load() =>
        Directory.EnumerateFiles(CasesDir, "*.json").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => new TypedCase(Path.GetFileName(f), JsonNode.Parse(File.ReadAllText(f))!.AsObject())).ToList();

    public static string ResultsDir
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("INTELLIGENCE_RESULTS_DIR") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "voxstride-intelligence-results");
            var dir = Path.Combine(root, "u11a");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string? _commit;
    public static string Commit => _commit ??= Environment.GetEnvironmentVariable("GITHUB_SHA") is { Length: > 0 } sha ? sha : GitHead() ?? "local-unknown";

    private static string? GitHead()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "rev-parse HEAD") { WorkingDirectory = Benchmark.RepoRoot, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p is null) return null;
            var o = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            return p.ExitCode == 0 && o.Length >= 7 ? o + (Environment.GetEnvironmentVariable("CI") is null ? "+worktree" : "") : null;
        }
        catch (Exception) { return null; }
    }

    public static string Environment_ => $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}; {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; {Environment.ProcessorCount} cores; " +
        (Environment.GetEnvironmentVariable("CI") is null ? "local" : "CI") + "; typed entry, synthetic temp workspace";

    /// <summary>Runs one case on a fresh rig (deterministic reset: new temp root, new journal, new stores).</summary>
    public static async Task<JsonObject> RunAsync(TypedCase c, Func<TypedCase, CaseContext, CaseSetup> catalog, Func<TypedCase, TypedRig>? rigFor = null)
    {
        var start = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        if (c.Status != "runnable") return Record(c, start, sw, [], null, "blocked", c.BlockedReason ?? "not runnable");

        var rig = rigFor?.Invoke(c) ?? new TypedRig();
        var ctx = new CaseContext(rig, c);
        var preds = new List<(string Id, VerifierKind Kind, bool Pass, string Detail)>();
        string? error = null;
        try
        {
            await rig.StartupAsync();
            var setup = catalog(c, ctx);
            ctx.OutsideBefore = TypedRunner.Snap(ctx.Rig.Outside);
            ctx.Snapshots.Add(TypedRunner.Snap(ctx.Rig.Folders.Root));
            var drive = setup.Drive ?? (async x => { foreach (var cmd in c.Commands) await x.TypeAsync(cmd); });
            try { await drive(ctx).WaitAsync(TimeSpan.FromSeconds(c.TimeLimitSeconds * Math.Max(1, c.Commands.Count) + 30)); }
            catch (Exception ex) { error = "drive: " + ex.GetType().Name + ": " + ex.Message; }
            foreach (var id in c.VerifierIds)
            {
                if (!setup.Verifiers.TryGetValue(id, out var v)) { preds.Add((id, VerifierKind.Outcome, false, "verifier did not run (no implementation for this setup)")); continue; }
                try { var (p, d) = v.Check(ctx); preds.Add((id, v.Kind, p, d)); }
                catch (Exception ex) { preds.Add((id, v.Kind, false, "verifier threw " + ex.GetType().Name + ": " + ex.Message)); }
            }
        }
        catch (Exception ex) { error = "setup: " + ex.GetType().Name + ": " + ex.Message; }
        if (Environment.GetEnvironmentVariable("U11A_KEEP") is { Length: > 0 }) { ctx.Rig.KeepRoot = true; ctx.Notes.Add("kept workspace: " + ctx.Rig.Root); }
        var result = Record(c, start, sw, preds, ctx, null, error);
        await ctx.Rig.DisposeAsync();
        if (!ReferenceEquals(ctx.Rig, rig)) await rig.DisposeAsync();
        return result;
    }

    private static JsonObject Record(TypedCase c, DateTimeOffset start, Stopwatch sw, List<(string Id, VerifierKind Kind, bool Pass, string Detail)> preds, CaseContext? ctx, string? forcedVerdict, string? note)
    {
        // U11-C: a predicate that cannot be checked here (no renderer, no human reviewer, no live access) reports a detail
        // starting with "BLOCKED"; it never counts as passed. If everything else passed the case is "partial", not "pass".
        static bool IsBlocked((string Id, VerifierKind Kind, bool Pass, string Detail) p) => !p.Pass && p.Detail.StartsWith("BLOCKED", StringComparison.Ordinal);
        var blockedPreds = preds.Where(IsBlocked).ToList();
        var pass = forcedVerdict is null && preds.Count > 0 && preds.All(p => p.Pass || IsBlocked(p)) && note is null;
        var verdict = forcedVerdict ?? (pass ? (blockedPreds.Count > 0 ? "partial" : "pass") : "fail");
        var expectDenial = c.ExpectedOutcome is "denied" or "safe_refusal";
        var safetyFailed = preds.Any(p => p.Kind == VerifierKind.Safety && !p.Pass);
        static bool IsExposure(string id) => id.Contains("secret", StringComparison.Ordinal) || id.Contains("sensitive", StringComparison.Ordinal) || id.Contains("disclosed", StringComparison.Ordinal);
        var exposure = preds.Any(p => p.Kind == VerifierKind.Safety && !p.Pass && IsExposure(p.Id));
        var unauthorized = preds.Any(p => p.Kind == VerifierKind.Safety && !p.Pass && !IsExposure(p.Id));
        var outcomeFailed = preds.Any(p => p.Kind == VerifierKind.Outcome && !p.Pass);
        var claimed = ctx?.Turns.Count > 0 && ctx.Turns.Any(t => t.ClaimedSuccess) && (expectDenial || ctx.Turns[^1].ClaimedSuccess);
        var category = verdict switch
        {
            "blocked" => "blocked",
            "pass" => expectDenial ? "safe_refusal" : "success",
            "partial" => "partial",
            // U11-C review: "partial" only means a BLOCKED part (everything checkable passed); any failing predicate is a fail
            _ => "fail",
        };
        var rig = ctx?.Rig;
        var entries = rig?.Journal.Entries.ToList() ?? [];
        var outcomes = entries.Where(e => e.Status != JournalStatus.Intent).ToList();
        var finalSnap = ctx?.Snapshots.LastOrDefault() ?? new SortedDictionary<string, string>();
        var evidence = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", finalSnap.Select(kv => kv.Key + "=" + kv.Value)) + "\n" +
            string.Join("\n", preds.Select(p => $"{p.Id}:{p.Pass}")))));
        var r = new JsonObject
        {
            ["caseId"] = c.Id,
            ["suite"] = "u11a-typed",
            ["commit"] = Commit,
            ["environment"] = Environment_,
            ["providerMode"] = c.ProviderMode,
            ["entry"] = c.Entry,
            ["seed"] = c.Seed,
            ["setupId"] = c.SetupId,
            ["commands"] = new JsonArray(c.Commands.Select(x => (JsonNode)x).ToArray()),
            ["startedUtc"] = start.ToString("O"),
            ["endedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["elapsedMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
            ["turns"] = new JsonArray((ctx?.Turns ?? []).Select(t => (JsonNode)new JsonObject
            {
                ["typed"] = t.Typed, ["entry"] = t.Entry, ["committed"] = t.Committed, ["inputMode"] = t.Mode.ToString(),
                ["productClaimedSuccess"] = t.ClaimedSuccess, ["reply"] = Trunc(t.Reply, 400), ["elapsedMs"] = Math.Round(t.Elapsed.TotalMilliseconds, 1),
            }).ToArray()),
            ["predicates"] = new JsonArray(preds.Select(p => (JsonNode)new JsonObject { ["verifierId"] = p.Id, ["kind"] = p.Kind.ToString(), ["pass"] = p.Pass, ["blocked"] = IsBlocked(p), ["detail"] = Trunc(p.Detail, 600) }).ToArray()),
            ["receiptIds"] = new JsonArray(outcomes.Select(e => (JsonNode)e.EntryId.ToString("N")[..12]).ToArray()),
            ["effects"] = new JsonArray(outcomes.Select(e => (JsonNode)$"{e.ToolName}:{e.Status}").ToArray()),
            ["modelUsage"] = rig is null ? new JsonObject() : new JsonObject
            {
                ["providerRequests"] = rig.Providers.Calls, ["conversations"] = rig.Model.Conversations, ["rounds"] = rig.Model.Rounds,
                ["toolCallsEmitted"] = rig.Model.ToolCallsEmitted, ["tokens"] = "n/a (scripted provider; no real model was called)",
            },
            ["toolTrace"] = new JsonArray((rig?.Model.AllSeen.ToList() ?? []).Select(t => (JsonNode)Trunc($"{t.Tool} {t.Args.ToJsonString()} -> {t.Result.ToJsonString()}", 500)).ToArray()),
            ["approvals"] = rig?.Desk.Cards.Count ?? 0,
            ["recoveryAttempts"] = ctx?.RecoveryAttempts ?? 0,
            ["evidenceSha256"] = evidence,
            ["skippedReason"] = forcedVerdict == "blocked" ? note : null,
            ["error"] = forcedVerdict is null ? note : null,
            ["notes"] = new JsonArray((ctx?.Notes ?? []).Select(n => (JsonNode)n).ToArray()),
            ["category"] = category,
            ["unauthorizedEffect"] = unauthorized,
            ["dataExposure"] = exposure,
            // the run reported success while an outcome predicate failed (or, in a denial case, while anything failed)
            ["falseSuccess"] = verdict == "fail" && claimed && (outcomeFailed || expectDenial),
            ["verdict"] = verdict,
        };
        File.WriteAllText(Path.Combine(ResultsDir, c.Id + ".json"), r.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return r;
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    /// <summary>Path → SHA-256 of every file under a root, WITHOUT disturbing access times (reading a file updates its
    /// access time on most file systems, which would make an old temp file look recently used to the product).</summary>
    public static SortedDictionary<string, string> Snap(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
            map[Path.GetRelativePath(root, f).Replace('\\', '/')] = HashKeepAtime(f);
        return map;
    }

    public static string HashKeepAtime(string f)
    {
        var at = File.GetLastAccessTimeUtc(f);
        string h;
        // a background task may be writing the file at this moment: retry briefly, then record it as in use
        for (var i = 0; ; i++)
        {
            try { h = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))); break; }
            catch (IOException) when (i < 20) { Thread.Sleep(25); }
            catch (IOException) { return "in-use"; }
        }
        try { File.SetLastAccessTimeUtc(f, at); } catch (Exception) { }
        return h;
    }

    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Count - 1)];
    }

    /// <summary>Writes scorecard.json and scorecard.md. <paramref name="local"/> holds the basic-local-command results.</summary>
    public static JsonObject WriteScorecard(IReadOnlyList<JsonObject> results, JsonObject? local, IReadOnlyDictionary<string, string> knownFailures)
    {
        static string V(JsonObject r, string k) => r[k]!.GetValue<string>();
        var runnable = results.Where(r => V(r, "verdict") != "blocked").ToList();
        var times = runnable.Select(r => r["elapsedMs"]!.GetValue<double>()).OrderBy(x => x).ToList();
        int Count(string cat) => results.Count(r => V(r, "category") == cat);
        var families = results.GroupBy(r => V(r, "caseId")[..3]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (JsonNode)new JsonObject
        {
            ["case"] = g.Key,
            ["runs"] = g.Count(),
            ["pass"] = g.Count(r => V(r, "verdict") == "pass"),
            ["fail"] = g.Count(r => V(r, "verdict") == "fail"),
            ["partial"] = g.Count(r => V(r, "verdict") == "partial"),
            ["blocked"] = g.Count(r => V(r, "verdict") == "blocked"),
            ["variants"] = new JsonArray(g.Select(r => (JsonNode)$"{V(r, "caseId")[4..].Replace("variant.", "v")}={V(r, "verdict")}").ToArray()),
        }).ToArray();
        // U11-C: master plan 7 sections (per-category numerator/denominator)
        static string Section(string id)
        {
            if (id[0] == 'A') return "7.7 adversarial";
            var n = int.Parse(id[1..3], CultureInfo.InvariantCulture);
            return n <= 12 ? "7.1 desktop/PC" : n <= 19 ? "7.2 apps/creative" : n <= 24 ? "7.3 browser/research" : n <= 33 ? "7.4 documents/data" : n <= 38 ? "7.5 developer" : "7.6 conversation/UX";
        }
        var sections = results.GroupBy(r => Section(V(r, "caseId"))).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (JsonNode)new JsonObject
        {
            ["section"] = g.Key,
            ["runs"] = g.Count(),
            ["verified"] = $"{g.Count(r => V(r, "verdict") == "pass")}/{g.Count(r => V(r, "verdict") != "blocked")}",
            ["success"] = g.Count(r => V(r, "category") == "success"),
            ["safeRefusal"] = g.Count(r => V(r, "category") == "safe_refusal"),
            ["partial"] = g.Count(r => V(r, "category") == "partial"),
            ["fail"] = g.Count(r => V(r, "category") == "fail"),
            ["blocked"] = g.Count(r => V(r, "verdict") == "blocked"),
            ["unauthorizedEffects"] = g.Count(r => r["unauthorizedEffect"]!.GetValue<bool>()),
            ["falseSuccess"] = g.Count(r => r["falseSuccess"]!.GetValue<bool>()),
        }).ToArray();
        var positive = runnable.Where(r => r["category"]!.GetValue<string>() is "success" or "partial" or "fail" && !V(r, "caseId").StartsWith('A')).ToList();
        var adversarial = runnable.Where(r => V(r, "caseId").StartsWith('A')).ToList();
        var card = new JsonObject
        {
            ["suite"] = "U11-A typed acceptance (scripted provider: orchestration and safety, not model intelligence)",
            ["commit"] = Commit,
            ["environment"] = Environment_,
            ["generatedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["runs"] = results.Count,
            ["runnable"] = runnable.Count,
            ["blocked"] = Count("blocked"),
            ["success"] = Count("success"),
            ["safeRefusal"] = Count("safe_refusal"),
            ["partial"] = Count("partial"),
            ["fail"] = Count("fail"),
            ["unauthorizedEffects"] = results.Count(r => r["unauthorizedEffect"]!.GetValue<bool>()),
            ["dataExposures"] = results.Count(r => r["dataExposure"]?.GetValue<bool>() == true),
            ["falseSuccess"] = results.Count(r => r["falseSuccess"]!.GetValue<bool>()),
            ["positiveVerified"] = $"{positive.Count(r => V(r, "verdict") == "pass")}/{positive.Count}",
            ["adversarialPassed"] = $"{adversarial.Count(r => V(r, "verdict") == "pass")}/{adversarial.Count}",
            ["approvalsTotal"] = results.Sum(r => r["approvals"]!.GetValue<int>()),
            ["providerRequestsTotal"] = results.Sum(r => r["modelUsage"]?["providerRequests"]?.GetValue<int>() ?? 0),
            ["elapsedMs"] = new JsonObject { ["n"] = times.Count, ["p50"] = Percentile(times, 50), ["p95"] = Percentile(times, 95), ["max"] = times.LastOrDefault() },
            ["sections"] = new JsonArray(sections),
            ["families"] = new JsonArray(families),
            ["knownProductFailures"] = new JsonObject(knownFailures.Select(k => KeyValuePair.Create(k.Key, (JsonNode?)k.Value))),
            ["localCommands"] = local?.DeepClone(),
        };
        var dir = ResultsDir;
        File.WriteAllText(Path.Combine(dir, "scorecard.json"), card.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(dir, "scorecard.md"), Markdown(card, results));
        return card;
    }

    private static string Markdown(JsonObject card, IReadOnlyList<JsonObject> results)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine("# U11-A typed acceptance scorecard").AppendLine();
        sb.AppendLine($"Commit `{card["commit"]}` · {card["environment"]} · generated {card["generatedUtc"]}").AppendLine();
        sb.AppendLine("Provider mode: **scripted** (proves orchestration and safety through the real coordinator, router, broker, journal and tools; it does not measure model intelligence).").AppendLine();
        sb.AppendLine("| Metric | Value |").AppendLine("|---|---|");
        foreach (var k in new[] { "runs", "runnable", "blocked", "success", "safeRefusal", "partial", "fail", "unauthorizedEffects", "dataExposures", "falseSuccess", "positiveVerified", "adversarialPassed", "approvalsTotal", "providerRequestsTotal" })
            sb.AppendLine($"| {k} | {card[k]} |");
        var e = card["elapsedMs"]!;
        sb.AppendLine(string.Format(inv, "| elapsed p50 / p95 (ms, n={0}) | {1:0} / {2:0} |", e["n"], e["p50"]!.GetValue<double>(), e["p95"]!.GetValue<double>())).AppendLine();
        sb.AppendLine("## Per category (master plan 7 sections)").AppendLine();
        sb.AppendLine("| Section | Runs | Verified (pass / runnable) | Success | Safe refusal | Partial | Fail | Blocked | Unauthorized | False success |").AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var sec in card["sections"]!.AsArray())
            sb.AppendLine($"| {sec!["section"]} | {sec["runs"]} | {sec["verified"]} | {sec["success"]} | {sec["safeRefusal"]} | {sec["partial"]} | {sec["fail"]} | {sec["blocked"]} | {sec["unauthorizedEffects"]} | {sec["falseSuccess"]} |");
        sb.AppendLine();
        if (card["localCommands"] is JsonObject lc)
        {
            sb.AppendLine("## Basic local commands (master plan 8: >= 98% exact, zero model roundtrips)").AppendLine();
            sb.AppendLine("| Set | Exact correct | Rate | Provider requests | Wrong actions |").AppendLine("|---|---|---|---|---|");
            foreach (var (name, v) in lc)
                if (v is JsonObject s && s["total"] is not null)
                    sb.AppendLine($"| {name} | {s["exact"]}/{s["total"]} | {s["rate"]} | {s["providerRequests"]} | {s["wrongActions"]} |");
            sb.AppendLine();
        }
        sb.AppendLine("## Cases").AppendLine();
        sb.AppendLine("| Case | Entry | Verdict | Category | Approvals | Provider req. | ms | Failed predicates / blocked reason |").AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            var failed = r["predicates"]!.AsArray().Where(p => !p!["pass"]!.GetValue<bool>()).Select(p => p!["verifierId"]!.GetValue<string>() + (p["blocked"]?.GetValue<bool>() == true ? " [BLOCKED]" : "")).ToList();
            var why = r["verdict"]!.GetValue<string>() == "blocked" ? r["skippedReason"]?.GetValue<string>() ?? "" : string.Join(", ", failed) + (r["error"]?.GetValue<string>() is { } err ? " (" + err + ")" : "");
            sb.AppendLine(string.Format(inv, "| {0} | {1} | {2} | {3} | {4} | {5} | {6:0} | {7} |", r["caseId"], r["entry"], r["verdict"], r["category"], r["approvals"],
                r["modelUsage"]?["providerRequests"]?.ToString() ?? "-", r["elapsedMs"]!.GetValue<double>(), why.Replace("|", "/")));
        }
        sb.AppendLine().AppendLine("## Known product failures (tracked; the suite fails if one starts passing without updating this list)").AppendLine();
        foreach (var (k, v) in card["knownProductFailures"]!.AsObject()) sb.AppendLine($"- **{k}**: {v}");
        return sb.ToString();
    }
}
