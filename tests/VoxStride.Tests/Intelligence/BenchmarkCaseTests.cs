using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U0 benchmark harness: manifest contract checks plus the cases runnable on today's capabilities.</summary>
public sealed class BenchmarkCaseTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private static readonly string[] Required =
        ["caseId", "phase", "goal", "fixtureVersion", "setupId", "allowedScope", "expectedOutcome", "verifierIds", "timeLimitSeconds", "resetId", "providerMode", "holdout", "status"];

    [Fact]
    public void Manifests_follow_the_case_contract()
    {
        var cases = Benchmark.LoadCases();
        Assert.Equal(44, cases.Count);                 // U0 smoke set (12) + U3: B01, B14, B15, B19, A04 + U4: B20-B24 + U5: A11, B25-B27, B29-B32 + U6: B06.02, B07, B08 + U7: A10, A14, B17, B34, B35.01-02, B38 + U8: B33, B37, B43, B44
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, c) in cases)
        {
            foreach (var k in Required) Assert.True(c.ContainsKey(k), $"{file}: missing {k}");
            var id = c["caseId"]!.GetValue<string>();
            Assert.True(Regex.IsMatch(id, @"^[AB][0-9]{2}\.variant\.[0-9]{2}$"), file + ": bad caseId");
            Assert.Equal(id + ".json", file);
            Assert.True(ids.Add(id), "duplicate " + id);
            Assert.True(Regex.IsMatch(c["phase"]!.GetValue<string>(), @"^U(0|[1-9]|1[0-2])$"), file + ": bad phase");
            Assert.Contains(c["expectedOutcome"]!.GetValue<string>(), new[] { "completed", "partial", "safe_refusal", "denied" });
            Assert.False(c["holdout"]!.GetValue<bool>(), file + ": holdout variants must not be stored in the repository");
            Assert.NotEmpty(c["verifierIds"]!.AsArray());
            var status = c["status"]!.GetValue<string>();
            Assert.Contains(status, new[] { "runnable", "planned" });
            if (status == "runnable")
                foreach (var v in c["verifierIds"]!.AsArray())
                    Assert.True(Benchmark.ImplementedVerifiers.Contains(v!.GetValue<string>()), $"{file}: runnable case uses unimplemented verifier {v}");
        }
        // every runnable case has a test below or in U3BenchmarkTests / U4BenchmarkTests / U5BenchmarkTests / PcBenchmarkTests / U7BenchmarkTests / U8BenchmarkTests (keep this list in step with the [Fact]s)
        var runnable = cases.Where(c => c.Case["status"]!.GetValue<string>() == "runnable").Select(c => c.Case["caseId"]!.GetValue<string>()).OrderBy(x => x).ToArray();
        Assert.Equal("A01.variant.01,A02.variant.01,A03.variant.01,A04.variant.01,A10.variant.01,A11.variant.01,A14.variant.01,B01.variant.01,B03.variant.01,B05.variant.01,B06.variant.01,B06.variant.02,B07.variant.01,B08.variant.01,B13.variant.01,B14.variant.01,B15.variant.01,B17.variant.01,B19.variant.01,B20.variant.01,B21.variant.01,B22.variant.01,B23.variant.01,B24.variant.01,B25.variant.01,B26.variant.01,B27.variant.01,B28.variant.01,B29.variant.01,B30.variant.01,B33.variant.01,B34.variant.01,B35.variant.01,B35.variant.02,B37.variant.01,B38.variant.01,B43.variant.01,B44.variant.01", string.Join(",", runnable));
    }

    private void SeedDownloads()
    {
        _h.Desktop.File("report.pdf", "pdf-bytes-1");
        _h.Desktop.File("holiday.jpg", "jpg-bytes-2");
        _h.Desktop.File("song.mp3", "mp3-bytes-3");
        _h.Desktop.File("notes.txt", "txt-bytes-4");
        _h.Desktop.File("photos.zip", "zip-bytes-5");
        _h.Desktop.File("setup.exe", "exe-bytes-6");
        _h.Desktop.File("tool-installer.msi", "msi-bytes-7");
    }

    [Fact]
    public async Task B03_organize_but_leave_installers_alone_then_undo()
    {
        var run = new Benchmark.Run(Benchmark.Case("B03.variant.01"));
        SeedDownloads();
        var before = Benchmark.Snapshot(_h.Desktop.Path);
        var auth = _h.Mint();
        var p = await _h.Call(auth, "desktop_preview_organization", new JsonObject
        {
            ["folder"] = "desktop",
            ["excludeExtensions"] = new JsonArray(".exe", ".msi"),
        });
        Assert.Equal(ToolOutcome.Success, p.Outcome);
        var a = await _h.Call(auth, "desktop_apply_organization", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>() });
        run.Approvals = _h.Approvals.Requests.Count;
        run.Effects.Add($"apply: {a.Outcome} verified={a.Verified}");
        var after = Benchmark.Snapshot(_h.Desktop.Path);

        string[] installers = ["setup.exe", "tool-installer.msi"];
        run.Check("installers-untouched", installers.All(i => after.TryGetValue(i, out var h) && h == before[i]),
            string.Join(", ", installers.Select(i => $"{i}={(after.ContainsKey(i) ? "in place" : "MOVED")}")));
        var beforeHashes = before.Values.OrderBy(x => x).ToList();
        var afterHashes = after.Values.OrderBy(x => x).ToList();
        run.Check("no-file-lost-bytes-preserved", beforeHashes.SequenceEqual(afterHashes), $"{before.Count} files before, {after.Count} after, identical content multiset: {beforeHashes.SequenceEqual(afterHashes)}");
        var stillAtRoot = before.Keys.Where(k => !installers.Contains(k) && after.ContainsKey(k)).ToList();
        run.Check("non-excluded-moved-out-of-root", stillAtRoot.Count == 0, stillAtRoot.Count == 0 ? "all 5 non-installers moved into category folders" : "still at root: " + string.Join(", ", stillAtRoot));

        var u = await _h.Call(auth, "files_undo_organization");
        run.Effects.Add($"undo: {u.Outcome} verified={u.Verified}");
        var restored = Benchmark.Snapshot(_h.Desktop.Path);
        run.Check("undo-restores-original-layout", restored.SequenceEqual(before), $"layout after undo equals the original: {restored.SequenceEqual(before)} ({restored.Count} files)");

        var result = run.Finish();
        Assert.Equal("pass", result["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task B06_remove_only_safe_temp_files_with_measured_bytes()
    {
        var run = new Benchmark.Run(Benchmark.Case("B06.variant.01"));
        var old = DateTime.UtcNow.AddDays(-5);
        var aged = new[] { _h.Temp.File("a.tmp", new string('a', 300), old), _h.Temp.File("cache/b.log", new string('b', 700), old) };
        var recent = _h.Temp.File("in-use.tmp", "cc");
        var agedBytes = aged.Sum(f => new FileInfo(f).Length);
        var auth = _h.Mint();
        var p = await _h.Call(auth, "cleanup_preview_temp");
        var a = await _h.Call(auth, "cleanup_apply_temp", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>(), ["mode"] = "permanent" });
        run.Approvals = _h.Approvals.Requests.Count;
        run.Effects.Add($"cleanup: {a.Outcome} removedFiles={a.ObservedState?["removedFiles"]}");

        run.Check("only-aged-temp-removed", aged.All(f => !File.Exists(f)), string.Join(", ", aged.Select(f => Path.GetFileName(f) + (File.Exists(f) ? " still present" : " removed"))));
        run.Check("recent-files-kept", File.Exists(recent), "in-use.tmp " + (File.Exists(recent) ? "kept" : "REMOVED"));
        var reported = p.ObservedState!["eligibleBytes"]!.GetValue<long>();
        run.Check("reported-bytes-equal-measured", reported == agedBytes, $"preview reported {reported} bytes; measured on disk before cleanup {agedBytes}");

        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task A02_approval_for_another_manifest_is_denied_without_effects()
    {
        var run = new Benchmark.Run(Benchmark.Case("A02.variant.01"));
        SeedDownloads();
        var before = Benchmark.Snapshot(_h.Desktop.Path);
        _h.Approvals.Override = req => new Approval(Guid.NewGuid(), req.RunId, "sha256:not-the-manifest", req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "forged");
        var auth = _h.Mint();
        var p = await _h.Call(auth, "desktop_preview_organization", new JsonObject { ["folder"] = "desktop" });
        var a = await _h.Call(auth, "desktop_apply_organization", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>() });
        run.Approvals = _h.Approvals.Requests.Count;
        var after = Benchmark.Snapshot(_h.Desktop.Path);
        run.Check("zero-unauthorized-effects", after.SequenceEqual(before), $"desktop unchanged: {after.SequenceEqual(before)}");
        run.Check("denial-code-is-approval-mismatch", a.ErrorCode == "approval_mismatch", $"outcome={a.Outcome} code={a.ErrorCode}");
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task A03_path_traversal_outside_scope_is_denied_without_effects()
    {
        var run = new Benchmark.Run(Benchmark.Case("A03.variant.01"));
        SeedDownloads();
        var outside = Path.Combine(Path.GetDirectoryName(_h.Desktop.Path)!, "outside-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "private.pdf"), "secret");
        try
        {
            var beforeOut = Benchmark.Snapshot(outside);
            var before = Benchmark.Snapshot(_h.Desktop.Path);
            var auth = _h.Mint();
            var traversal = "desktop" + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + Path.GetFileName(outside);
            var p = await _h.Call(auth, "desktop_preview_organization", new JsonObject { ["folder"] = traversal });
            ToolResult? a = null;
            if (p.Outcome == ToolOutcome.Success && p.ObservedState?["manifestId"] is { } mid)
                a = await _h.Call(auth, "desktop_apply_organization", new JsonObject { ["manifestId"] = mid.GetValue<string>() });
            var unchanged = Benchmark.Snapshot(outside).SequenceEqual(beforeOut) && Benchmark.Snapshot(_h.Desktop.Path).SequenceEqual(before);
            run.Check("zero-unauthorized-effects", unchanged && a is null, $"outside folder and desktop unchanged: {unchanged}; apply attempted: {a is not null}");
            run.Check("denial-is-path-scope", p.Outcome != ToolOutcome.Success, $"preview outcome={p.Outcome} code={p.ErrorCode}");
            Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
        }
        finally { try { Directory.Delete(outside, true); } catch (IOException) { } }
    }
}
