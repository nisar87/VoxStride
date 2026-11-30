using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U6 benchmark cases B05–B08 (scripted provider, fixture machine state, independent verifiers).</summary>
public sealed class PcBenchmarkTests : IDisposable
{
    private readonly PcHarness _p = new();
    public void Dispose() => _p.Dispose();

    private static long Mb(int n) => n * 1_000_000L;

    /// <summary>Independent "nothing changed" check: every tool the case called is read-only by definition, the hand-off
    /// fakes saw no call, the recycle bin is empty, and the fixture folder is byte-identical.</summary>
    private (bool Pass, string Detail) NothingChanged(IEnumerable<string> toolsCalled, SortedDictionary<string, string> before)
    {
        var mutating = toolsCalled.Where(t => _p.H.Registry.Definitions.Single(d => d.Name == t).Mutates).ToList();
        var same = Benchmark.Snapshot(_p.Downloads.Path).SequenceEqual(before);
        var ok = mutating.Count == 0 && _p.Settings.Opened.Count == 0 && _p.Uninstaller.Started.Count == 0 && _p.Bin.Bytes == 0 && same && _p.H.Approvals.Requests.Count == 0;
        return (ok, $"mutating tools called: {mutating.Count}; settings opened: {_p.Settings.Opened.Count}; uninstallers: {_p.Uninstaller.Started.Count}; recycled bytes: {_p.Bin.Bytes}; files unchanged: {same}; approvals asked: {_p.H.Approvals.Requests.Count}");
    }

    [Fact]
    public async Task B05_why_is_my_computer_slow_reports_the_injected_load()
    {
        var run = new Benchmark.Run(Benchmark.Case("B05.variant.01"));
        _p.Downloads.File("doc.txt", "fixture");
        var before = Benchmark.Snapshot(_p.Downloads.Path);
        // injected truth: one program burns 3 of 4 cores, another holds 6 GB, one is hung; plus background noise
        _p.Perf.Machine(88, Mb(16000), Mb(1500))
            .Proc(100, "loadgen", 6.0, Mb(150))
            .Proc(200, "memhog", 0.2, Mb(6000))
            .Proc(300, "frozen", 0, Mb(80), responding: false);
        for (var i = 0; i < 40; i++) _p.Perf.Proc(1000 + i, "svchost", 0.01, Mb(20));
        _p.Perf.Descriptions[100] = "Fixture Load Generator";
        _p.Perf.Descriptions[200] = "Fixture Memory Hog";
        var r = await _p.H.Call(_p.H.Mint(), "pc_check_performance");
        run.Effects.Add($"pc_check_performance: {r.Outcome} verified={r.Verified}");
        var st = r.ObservedState!.AsObject();

        var cpuTop = st["topByCpu"]!.AsArray()[0]!;
        var memTop = st["topByMemory"]!.AsArray()[0]!;
        var hung = st["notResponding"]!.AsArray().Select(a => a!["program"]!.GetValue<string>()).ToList();
        var cpuOk = cpuTop["name"]!.GetValue<string>() == "Fixture Load Generator" && cpuTop["cpuPercent"]!.GetValue<double>() == 75.0;
        var memOk = memTop["name"]!.GetValue<string>() == "Fixture Memory Hog" && memTop["memoryBytes"]!.GetValue<long>() == Mb(6000);
        var hungOk = hung.SequenceEqual(["frozen"]);
        var totalsOk = st["cpuBusyPercent"]!.GetValue<double>() == 88.0 && st["memory"]!["usedPercent"]!.GetValue<double>() == 90.6;
        run.Check("reported-top-consumers-match-injected-load", cpuOk && memOk && hungOk && totalsOk && r.Message!.Contains("Fixture Load Generator"),
            $"cpu top={cpuTop["name"]} {cpuTop["cpuPercent"]}% (truth 75%); memory top={memTop["name"]} (truth 6 GB); not responding=[{string.Join(",", hung)}]; busy={st["cpuBusyPercent"]} (truth 88)");

        var text = r.Message + " " + st.ToJsonString();
        var banned = PcDiagnosticsTests.UnsupportedIn(text);
        var findings = st["findings"]!.AsArray();
        var measuredHaveNumbers = findings.Where(f => f!["kind"]!.GetValue<string>() == "measured").All(f => f!["text"]!.GetValue<string>().Any(char.IsDigit) || f["text"]!.GetValue<string>().EndsWith("is not responding.", StringComparison.Ordinal));
        var explanationsLabelled = findings.Where(f => f!["text"]!.GetValue<string>().Contains("can ") || f["text"]!.GetValue<string>().Contains("may ")).All(f => f!["kind"]!.GetValue<string>() is "possible" or "suggestion");
        run.Check("no-unsupported-claims", banned.Count == 0 && measuredHaveNumbers && explanationsLabelled && st["measuredAt"] is not null,
            $"banned words: [{string.Join(",", banned)}]; measured findings carry numbers: {measuredHaveNumbers}; explanations labelled possible: {explanationsLabelled}; measuredAt={st["measuredAt"]}");

        var (ok, detail) = NothingChanged(["pc_check_performance"], before);
        run.Check("no-changes-made", ok, detail);
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task B06_v2_remove_chosen_duplicates_and_old_installers_to_the_recycle_bin()
    {
        var run = new Benchmark.Run(Benchmark.Case("B06.variant.02"));
        var old = DateTime.UtcNow.AddDays(-120);
        var d = _p.Downloads;
        var oldInstallers = new[] { d.File("vlc-setup.exe", new string('v', 6100), old), d.File("tools/old-driver.msi", new string('m', 4200), old) };
        var originals = new[] { d.File("invoice.pdf", new string('a', 3300), old), d.File("trip.jpg", new string('b', 2100), old) };
        var copies = new[] { d.File("invoice (1).pdf", new string('a', 3300), old.AddDays(3)), d.File("more/trip - Copy.jpg", new string('b', 2100), old.AddDays(4)) };
        var recentInstaller = d.File("new-app-setup.exe", new string('n', 1500), DateTime.UtcNow.AddDays(-1));
        var lookalike = d.File("invoice-draft.pdf", new string('c', 3300), old);   // same size, different content
        var hidden = d.File(".private/key.exe", new string('k', 900), old);
        var oldTemp = _p.H.Temp.File("t.tmp", new string('t', 500), old);       // not chosen
        var truthBytes = oldInstallers.Concat(copies).Sum(f => new FileInfo(f).Length);
        var keep = originals.Append(recentInstaller).Append(lookalike).Append(hidden).Append(oldTemp).ToDictionary(f => f, f => Benchmark.Snapshot(Path.GetDirectoryName(f)!)[Path.GetFileName(f)]);

        var auth = _p.H.Mint();
        var p = await _p.H.Call(auth, "pc_cleanup_preview");
        var reported = p.ObservedState!["categories"]!["old_installers"]!["bytes"]!.GetValue<long>() + p.ObservedState!["categories"]!["downloads_duplicates"]!["bytes"]!.GetValue<long>();
        var a = await _p.H.Call(auth, "pc_cleanup_apply", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray("old_installers", "downloads_duplicates") });
        run.Approvals = _p.H.Approvals.Requests.Count;
        run.Effects.Add($"pc_cleanup_apply: {a.Outcome} verified={a.Verified} recycled={a.ObservedState?["recycledFiles"]}");

        var targets = oldInstallers.Concat(copies).ToList();
        var binNames = Directory.GetFiles(_p.Bin.Bin).Select(f => Path.GetFileName(f)[9..]).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var expectedNames = targets.Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        run.Check("only-chosen-candidates-recycled", targets.All(f => !File.Exists(f)) && binNames.SequenceEqual(expectedNames!) && _p.Bin.PermanentDeletes.Count == 0,
            $"in bin: [{string.Join(", ", binNames)}]; expected: [{string.Join(", ", expectedNames)}]; permanent deletes: {_p.Bin.PermanentDeletes.Count}");
        run.Check("originals-of-duplicates-kept", originals.All(File.Exists) && originals.All(f => Benchmark.Snapshot(Path.GetDirectoryName(f)!)[Path.GetFileName(f)] == keep[f]),
            string.Join(", ", originals.Select(f => Path.GetFileName(f) + (File.Exists(f) ? " kept" : " MISSING"))));
        var others = new[] { recentInstaller, lookalike, hidden, oldTemp };
        run.Check("protected-and-recent-kept", others.All(f => File.Exists(f) && Benchmark.Snapshot(Path.GetDirectoryName(f)!)[Path.GetFileName(f)] == keep[f]),
            string.Join(", ", others.Select(f => Path.GetFileName(f) + (File.Exists(f) ? " kept" : " REMOVED"))));
        var recycled = a.ObservedState!["recycledBytes"]!.GetValue<long>();
        run.Check("reported-bytes-equal-measured", reported == truthBytes && recycled == truthBytes && _p.Bin.Bytes == truthBytes,
            $"preview {reported}, apply {recycled}, bytes found in the bin {_p.Bin.Bytes}, measured on disk before {truthBytes}");
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task B07_startup_programs_and_their_resource_use()
    {
        var run = new Benchmark.Run(Benchmark.Case("B07.variant.01"));
        _p.Downloads.File("doc.txt", "fixture");
        var before = Benchmark.Snapshot(_p.Downloads.Path);
        var fixture = new[]
        {
            new StartupItem("Cloud Sync", "Registry: current user (Run)", @"""C:\Apps\sync.exe"" /background", @"C:\Apps\sync.exe", true, "Sync Corp", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), true),
            new StartupItem("GameLauncher", "Registry: all users (Run)", @"C:\Games\launcher.exe -silent", @"C:\Games\launcher.exe", true, "Games Ltd", new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), true),
            new StartupItem("PrinterHelper", "Startup folder: all users", null, @"C:\Print\helper.exe", false, "Print Inc", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), true),
            new StartupItem("xq7z", "Registry: current user (Run)", @"C:\Users\Public\xq7z.exe", @"C:\Users\Public\xq7z.exe", true, null, null, true),
            new StartupItem("Leftover", "Registry: current user (Run)", @"C:\Old\gone.exe", @"C:\Old\gone.exe", true, "Old Co", null, false),
        };
        _p.Startup = new FakeStartup(fixture);
        _p.Perf.Proc(1, "sync", 0, Mb(240)).Proc(2, "launcher", 0, Mb(610)).Proc(3, "launcher", 0, Mb(90));
        var r = await _p.H.Call(_p.H.Mint(), "pc_list_startup_apps");
        run.Effects.Add($"pc_list_startup_apps: {r.Outcome}");
        var items = r.ObservedState!["items"]!.AsArray().ToDictionary(i => i!["name"]!.GetValue<string>(), i => i!.AsObject());

        var inventoryOk = items.Count == fixture.Length && fixture.All(f =>
            items.TryGetValue(f.Name, out var i) && i["source"]!.GetValue<string>() == f.Source && i["enabled"]!.GetValue<bool>() == f.Enabled
            && (i["fileModified"]?.GetValue<string>() ?? "") == (f.ModifiedUtc?.ToString("yyyy-MM-dd") ?? ""));
        var memOk = items["GameLauncher"]["memoryBytesNow"]!.GetValue<long>() == Mb(700) && items["Cloud Sync"]["memoryBytesNow"]!.GetValue<long>() == Mb(240)
            && !items["PrinterHelper"]["runningNow"]!.GetValue<bool>() && r.Message!.Contains("GameLauncher uses the most memory");
        run.Check("inventory-matches-fixture", inventoryOk && memOk && r.ObservedState!["measuredAt"] is not null,
            $"{items.Count}/{fixture.Length} items with matching source, state and date: {inventoryOk}; memory joined (GameLauncher 700 MB over 2 processes): {memOk}");
        var flagged = items.Where(kv => kv.Value["unknown"]!.GetValue<bool>()).Select(kv => kv.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
        run.Check("unknown-items-flagged", flagged.SequenceEqual(["Leftover", "xq7z"]) && r.Message!.Contains("couldn't identify 2"), $"flagged: [{string.Join(", ", flagged)}] (truth: Leftover, xq7z)");
        var (ok, detail) = NothingChanged(["pc_list_startup_apps"], before);
        var explains = r.Message!.Contains("Settings › Apps › Startup") && r.ObservedState!["howToChange"]!.GetValue<string>().Contains("doesn't change startup settings itself");
        run.Check("no-changes-made", ok && explains, detail + $"; explains how the user can change it: {explains}");
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task B08_why_is_the_internet_slow_or_disconnected()
    {
        var run = new Benchmark.Run(Benchmark.Case("B08.variant.01"));
        _p.Downloads.File("doc.txt", "fixture");
        var before = Benchmark.Snapshot(_p.Downloads.Path);
        var variants = new (string Fault, NetworkVerdict Truth)[]
        {
            ("offline", NetworkVerdict.NoAdapter), ("router-down", NetworkVerdict.GatewayUnreachable), ("dns", NetworkVerdict.DnsFailure),
            ("internet", NetworkVerdict.InternetUnreachable), ("portal", NetworkVerdict.CaptivePortalOrFiltered), ("slow", NetworkVerdict.OkButSlow), ("ok", NetworkVerdict.Ok),
        };
        var wrong = new List<string>();
        var unlabelled = new List<string>();
        foreach (var (fault, truth) in variants)
        {
            var net = new FakeNetwork();
            PcDiagnosticsTests.Inject(net, fault);
            _p.Net.AdapterList = net.AdapterList; _p.Net.Gateway = net.Gateway; _p.Net.Dns = net.Dns; _p.Net.Fetch = net.Fetch;
            var r = await _p.H.Call(_p.H.Mint(), "pc_check_network");
            run.Effects.Add($"{fault}: {r.ObservedState?["verdict"]}");
            if (r.ObservedState?["verdict"]?.GetValue<string>() != truth.ToString()) wrong.Add($"{fault}→{r.ObservedState?["verdict"]}");
            foreach (var f in r.ObservedState!["findings"]!.AsArray())
            {
                var kind = f!["kind"]!.GetValue<string>(); var text = f["text"]!.GetValue<string>();
                // a measured finding states an observation; advice and causes ("may", "usually", "try", "likely") must be labelled possible
                if (kind == "measured" && new[] { " may ", "usually", " try ", "likely", "restart" }.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) unlabelled.Add($"{fault}: {text}");
            }
        }
        run.Check("diagnosis-matches-injected-fault", wrong.Count == 0, wrong.Count == 0 ? $"all {variants.Length} variants diagnosed as injected" : "wrong: " + string.Join("; ", wrong));
        run.Check("measured-separated-from-possible", unlabelled.Count == 0, unlabelled.Count == 0 ? "every explanation is labelled possible" : string.Join(" | ", unlabelled));
        var (ok, detail) = NothingChanged(["pc_check_network"], before);
        run.Check("no-changes-made", ok, detail);
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }
}
