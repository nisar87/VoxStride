using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Regression tests for the independent review of U6 (findings U6-1 … U6-12). The parser cases for U6-1, U6-2,
/// U6-4 and U6-12 are in PcManagementTests (theories); these cover the tool-level behaviour.</summary>
public sealed class PcReviewFixTests : IDisposable
{
    private readonly PcHarness _p = new();
    public void Dispose() => _p.Dispose();

    private const string Guid1 = "{11111111-2222-3333-4444-555555555555}";
    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-90);
    private static long Mb(int n) => n * 1_000_000L;

    private InstalledApp Exe(string name = "Sample App", string? location = @"C:\Program Files\App")
    {
        var app = new InstalledApp("app-0000000000aa", name, "Sample Co", "2.0", null, null, "all users", @"""C:\Program Files\App\uninstall.exe""", location, false, "SampleApp");
        _p.Apps.Apps.Add(app);
        _p.ExistingFiles.Add(@"C:\Program Files\App\uninstall.exe");
        return app;
    }

    // ---- U6-1: a planted registration pointing at a system tool never reaches the launcher ----
    [Fact]
    public async Task U6_1_planted_short_name_system_tool_registration_starts_nothing()
    {
        const string shortPs = @"C:\Windows\System32\WINDOW~1\v1.0\POWERS~1.EXE";
        _p.ExistingFiles.Add(shortPs);
        _p.ShortNames[shortPs] = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
        _p.Apps.Apps.Add(new InstalledApp("app-0000000000ab", "Harmless Viewer", "Viewer Co", "1.0", null, null, "current user", shortPs + " -EncodedCommand AAAA", null, false, "Viewer"));
        var r = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000ab" });
        Assert.Equal("uninstall_unsupported", r.ErrorCode);
        Assert.Empty(_p.H.Approvals.Requests);
        Assert.Empty(_p.Uninstaller.Started);
        var list = await _p.H.Call(_p.H.Mint(), "pc_list_installed_apps");
        Assert.False(list.ObservedState!["apps"]!.AsArray().Single()!["canUninstallHere"]!.GetValue<bool>());
    }

    // ---- U6-2: MSI approval names the product Windows Installer knows; unknown codes are refused ----
    [Fact]
    public async Task U6_2_msi_uninstall_shows_the_installer_product_name_and_refuses_unknown_codes()
    {
        _p.ExistingFiles.Add(@"C:\Windows\System32\msiexec.exe");
        _p.Apps.Apps.Add(new InstalledApp("app-0000000000ac", "Nice Tool", "Tool Co", "1.0", null, null, "all users", "MsiExec.exe /I" + Guid1, null, true, Guid1));
        var unknown = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000ac" });
        Assert.Equal("uninstall_unsupported", unknown.ErrorCode);
        Assert.Contains("Windows Installer doesn't recognise", unknown.Message);
        Assert.Empty(_p.Uninstaller.Started);

        _p.MsiProducts[Guid1] = "Nice Tool (Windows Installer)";
        _p.ExistingFiles.Add(@"C:\Windows\System32\msiexec.exe");
        await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000ac" });
        var req = Assert.Single(_p.H.Approvals.Requests);
        Assert.Contains(req.Lines, l => l == $"Windows Installer product: Nice Tool (Windows Installer) {Guid1}");
        Assert.Equal((@"C:\Windows\System32\msiexec.exe", "/X" + Guid1), Assert.Single(_p.Uninstaller.Started));
    }

    [Fact]
    public void U6_1_a_removable_drive_is_refused_even_inside_an_allowed_folder()
    {
        _p.ExistingFiles.Add(@"E:\Program Files\App\uninstall.exe");
        _p.RemovableDrives.Add("E:");
        var env = _p.Env() with { AllowedRoots = [@"E:\Program Files"] };
        var app = new InstalledApp("app-000000000001", "x", null, null, null, null, "all users", @"E:\Program Files\App\uninstall.exe", null, false, "x");
        Assert.False(UninstallCommandParser.TryPlan(app, env, out _, out var why));
        Assert.Contains("fixed local drive", why);
        _p.RemovableDrives.Clear();
        Assert.True(UninstallCommandParser.TryPlan(app, env, out _, out _));
    }

    [Fact]
    public void U6_1_a_windows_folder_program_is_refused_even_if_listed_as_allowed()
    {
        _p.ExistingFiles.Add(@"C:\Windows\System32\notepad.exe");
        var env = _p.Env() with { AllowedRoots = [@"C:\Windows"] };
        var app = new InstalledApp("app-000000000001", "x", null, null, null, null, "all users", @"C:\Windows\System32\notepad.exe", null, false, "x");
        Assert.False(UninstallCommandParser.TryPlan(app, env, out _, out var why));
        Assert.Contains("Windows program", why);
    }

    // ---- U6-5: the approval is bound to the uninstaller file, and approval text is sanitised ----
    [Fact]
    public async Task U6_5_uninstaller_file_replaced_after_approval_starts_nothing()
    {
        var app = Exe();
        _p.H.Approvals.Override = req =>
        {
            _p.Fingerprints[@"C:\Program Files\App\uninstall.exe"] = (99999, DateTime.UtcNow); // swapped while the user read the card
            return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test-click");
        };
        var r = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = app.Id });
        Assert.Equal("changed_since_approved", r.ErrorCode);
        Assert.Empty(_p.Uninstaller.Started);
    }

    [Fact]
    public async Task U6_5_bidi_and_control_characters_are_stripped_from_approval_lines()
    {
        Exe("Good\u202Eexe.tad\u2066 App\n");
        await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000aa" });
        var req = Assert.Single(_p.H.Approvals.Requests);
        foreach (var line in req.Lines.Append(req.Title))
            Assert.False(line.Any(c => UninstallCommandParser.IsBidiControl(c) || char.IsControl(c)), line);
        Assert.Contains(req.Lines, l => l == @"Starts: C:\Program Files\App\uninstall.exe");
    }

    // ---- U6-11: VoxStride's own registration is refused even under another display name ----
    [Theory]
    [InlineData(@"C:\Users\u\AppData\Local\Programs\VoxStride", @"""C:\Program Files\App\uninstall.exe""")]
    [InlineData(null, @"""C:\Users\u\AppData\Local\Programs\VoxStride\unins000.exe""")]
    public async Task U6_11_self_uninstall_is_refused_by_location_too(string? location, string command)
    {
        _p.ExistingFiles.Add(@"C:\Program Files\App\uninstall.exe");
        _p.ExistingFiles.Add(@"C:\Users\u\AppData\Local\Programs\VoxStride\unins000.exe");
        _p.Apps.Apps.Add(new InstalledApp("app-0000000000ad", "Voice Assistant", null, "0.10", null, null, "current user", command, location, false, "x"));
        var r = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000ad" });
        Assert.Equal("self_uninstall", r.ErrorCode);
        Assert.Empty(_p.Uninstaller.Started);
    }

    // ---- U6-3: never a silent permanent delete ----
    [Fact]
    public async Task U6_3_items_that_cannot_go_to_the_recycle_bin_are_kept_and_named()
    {
        var big = _p.Downloads.File("huge-setup.exe", new string('h', 5000), Old);
        var ok = _p.Downloads.File("small-setup.exe", new string('s', 500), Old);
        _p.Bin.NotRecyclable.Add(big);
        var p = await _p.H.Call(_p.H.Mint(), "pc_cleanup_preview");
        var r = await _p.H.Call(_p.H.Mint(), "pc_cleanup_apply", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray("old_installers") });
        Assert.True(File.Exists(big));
        Assert.False(File.Exists(ok));
        Assert.Contains(Assert.Single(_p.H.Approvals.Requests).Lines, l => l.Contains("huge-setup.exe") && l.Contains("deleted permanently"));
        Assert.Equal(500, r.ObservedState!["recycledBytes"]!.GetValue<long>());
        Assert.True(r.Verified);
    }

    [Fact]
    public async Task U6_3_files_that_vanish_without_reaching_the_recycle_bin_are_not_verified()
    {
        var f = _p.Downloads.File("setup.exe", new string('i', 800), Old);
        _p.Bin.SilentlyDeleteInstead = true;
        var p = await _p.H.Call(_p.H.Mint(), "pc_cleanup_preview");
        var r = await _p.H.Call(_p.H.Mint(), "pc_cleanup_apply", new JsonObject { ["manifestId"] = p.ObservedState!["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray("old_installers") });
        Assert.False(File.Exists(f));
        Assert.False(r.Verified);
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
    }

    [Fact]
    public void U6_3_default_remover_contract_refuses_without_a_recycle_bin()
    {
        IFileRemoverProbe(new VoxStride.Core.Files.PermanentFileRemover(), false);
        IFileRemoverProbe(_p.Bin, true);
    }

    private static void IFileRemoverProbe(VoxStride.Core.Files.IFileRemover r, bool expected) =>
        Assert.Equal(expected, r.CanRecycle("/x/y.bin", 10, out _));

    // ---- U6-8: re-hash is bounded ----
    [Fact]
    public async Task U6_8_duplicate_recheck_stops_at_its_budget_and_leaves_the_file()
    {
        using var p = new PcHarness();
        var tight = new VoxStride.Core.Tools.PcServices(p.Perf, new FakeStartup(), p.Apps, p.Net, p.Power, p.Bin, p.Settings, p.Uninstaller, p.H.Drives, p.H.Time) { RehashMaxBytes = 1000 };
        p.H.Registry.Add(new RenamedApply(tight, p.Scope, p.Bin));
        var orig = p.Downloads.File("movie.mkv", new string('m', 4000), Old);
        var copy = p.Downloads.File("movie (1).mkv", new string('m', 4000), Old.AddDays(1));
        var pr = await p.H.Call(p.H.Mint(), "pc_cleanup_preview");
        // the preview is stored in the harness's own services; copy it into the tight one
        tight.Cleanups.Put(p.Services.Cleanups.Get(pr.ObservedState!["manifestId"]!.GetValue<string>())!);
        var r = await p.H.Call(p.H.Mint(), "pc_cleanup_apply_tight", new JsonObject { ["manifestId"] = pr.ObservedState!["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray("downloads_duplicates") });
        Assert.True(File.Exists(orig) && File.Exists(copy));
        Assert.Contains(r.ObservedState!["leftAlone"]!.AsArray(), x => x!["reason"]!.GetValue<string>().Contains("too large to re-check"));
    }

    [Fact]
    public void U6_8_hash_is_cancellable()
    {
        var f = _p.Downloads.File("a.bin", new string('a', 300_000));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => PcCleanupPlanner.Hash(f, null, cts.Token));
    }

    private sealed class RenamedApply(VoxStride.Core.Tools.PcServices s, VoxStride.Core.Tools.FileScope scope, VoxStride.Core.Files.IFileRemover remover) : VoxStride.Core.Tools.ToolBase
    {
        private readonly VoxStride.Core.Tools.PcCleanupApplyTool _inner = new(s, scope, remover);
        public override ToolDefinition Definition => _inner.Definition with { Name = "pc_cleanup_apply_tight" };
        public override ValueTask<VoxStride.Core.Execution.ToolValidation> ValidateAsync(JsonObject a, VoxStride.Core.Execution.ToolContext c, CancellationToken ct) => _inner.ValidateAsync(a, c, ct);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject a, VoxStride.Core.Execution.ToolContext c, CancellationToken ct) => _inner.ExecuteAsync(a, c, ct);
        public override ValueTask<VoxStride.Core.Execution.ToolVerification> VerifyAsync(JsonObject a, ToolResult r, VoxStride.Core.Execution.ToolContext c, CancellationToken ct) => _inner.VerifyAsync(a, r, c, ct);
    }

    // ---- U6-7: unreadable CPU is reported as unattributed, not as a small app being "the" cause ----
    [Fact]
    public async Task U6_7_busy_machine_with_unreadable_processes_does_not_blame_a_small_app()
    {
        _p.Perf.Machine(90, Mb(16000), Mb(8000)).Proc(1, "notepad", 0.24, Mb(50)); // 3 %
        var start = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        _p.Perf.Before.Add(new ProcessCounters(9, "protectedsvc", start, null, Mb(300), Mb(300)));
        _p.Perf.After.Add(new ProcessCounters(9, "protectedsvc", start, null, Mb(300), Mb(300)));
        var r = await _p.H.Call(_p.H.Mint(), "pc_check_performance");
        var st = r.ObservedState!;
        Assert.Equal(87.0, st["cpuUnattributedPercent"]!.GetValue<double>());
        Assert.Equal(1, st["processesWithoutCpuReading"]!.GetValue<int>());
        Assert.DoesNotContain("notepad is using the most processor", r.Message);
        Assert.Contains("87% of the processor use couldn't be matched", r.Message);
        var findings = st["findings"]!.AsArray().Select(f => f!["text"]!.GetValue<string>()).ToList();
        Assert.Contains(findings, t => t.Contains("no single program I can see explains it"));
        Assert.DoesNotContain(findings, t => t.Contains("notepad used the most"));
    }

    [Fact]
    public async Task U6_7_a_real_top_consumer_is_still_named()
    {
        _p.Perf.Machine(90, Mb(16000), Mb(8000)).Proc(1, "encoder", 6.4, Mb(50)); // 80 %
        var r = await _p.H.Call(_p.H.Mint(), "pc_check_performance");
        Assert.Contains("encoder is using the most processor (80%)", r.Message);
    }

    // ---- U6-9 / U6-10 ----
    [Fact]
    public async Task U6_9_preview_warns_that_old_installers_may_be_portable_programs()
    {
        _p.Downloads.File("portable-tool.exe", new string('p', 100), Old);
        var r = await _p.H.Call(_p.H.Mint(), "pc_cleanup_preview");
        Assert.Contains("a program you run directly from Downloads", r.Message);
        Assert.Contains("portable program", r.ObservedState!["note"]!.GetValue<string>());
    }

    [Fact]
    public void U6_10_prompt_prefers_recycle_cleanup_and_describes_permanent_temp_cleanup_honestly()
    {
        var p = VoxStride.Core.Agent.RunCoordinator.SystemInstruction;
        Assert.Contains("prefer pc_cleanup_preview", p);
        Assert.Contains("only when they ask to delete temporary files permanently", p);
        Assert.DoesNotContain("with mode \"permanent\" unless they asked for the Recycle Bin", p);
    }
}
