using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U6: Recycle-Bin-only cleanup with byte evidence, and software management by hand-off (Settings, the app's own uninstaller).</summary>
public sealed class PcManagementTests : IDisposable
{
    private readonly PcHarness _p = new();
    public void Dispose() => _p.Dispose();

    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-90);

    /// <summary>Downloads with: an old installer, a recent installer, a duplicate pair, a same-size-different-content
    /// pair, an ordinary document; temp with an old and a recent file.</summary>
    private (string OldInstaller, string NewInstaller, string Original, string Copy, string SameSizeA, string SameSizeB, string Doc, string OldTemp, string NewTemp) Seed()
    {
        var d = _p.Downloads;
        return (
            d.File("setup-old.exe", new string('i', 4000), Old),
            d.File("setup-new.exe", new string('n', 3000), DateTime.UtcNow.AddDays(-2)),
            d.File("report.pdf", new string('r', 2500), Old.AddDays(1)),
            d.File("sub/report (1).pdf", new string('r', 2500), DateTime.UtcNow.AddDays(-3)),
            d.File("photo.jpg", new string('p', 1800), Old),
            d.File("photo-edit.jpg", new string('q', 1800), Old),
            d.File("notes.txt", "my notes", Old),
            _p.H.Temp.File("old.tmp", new string('t', 700), Old),
            _p.H.Temp.File("fresh.tmp", "now"));
    }

    private async Task<JsonObject> Preview()
    {
        var r = await _p.H.Call(_p.H.Mint(), "pc_cleanup_preview");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        return r.ObservedState!.AsObject();
    }

    private Task<ToolResult> Apply(JsonObject preview, params string[] categories) =>
        _p.H.Call(_p.H.Mint(), "pc_cleanup_apply", new JsonObject { ["manifestId"] = preview["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray(categories.Select(c => (JsonNode)c!).ToArray()) });

    [Fact]
    public async Task Preview_counts_measured_bytes_per_category_and_changes_nothing()
    {
        var f = Seed();
        var before = Benchmark.Snapshot(_p.Downloads.Path);
        var st = await Preview();
        var cats = st["categories"]!;
        Assert.Equal(1, cats["old_installers"]!["files"]!.GetValue<int>());
        Assert.Equal(new FileInfo(f.OldInstaller).Length, cats["old_installers"]!["bytes"]!.GetValue<long>());
        Assert.Equal(1, cats["downloads_duplicates"]!["files"]!.GetValue<int>());
        Assert.Equal("report (1).pdf", cats["downloads_duplicates"]!["examples"]!.AsArray()[0]!["name"]!.GetValue<string>());
        Assert.Equal("report.pdf", cats["downloads_duplicates"]!["examples"]!.AsArray()[0]!["keptCopy"]!.GetValue<string>());
        Assert.Equal(1, cats["temp"]!["files"]!.GetValue<int>());
        Assert.Equal(new FileInfo(f.OldTemp).Length, cats["temp"]!["bytes"]!.GetValue<long>());
        Assert.NotNull(st["recycleBin"]);
        Assert.True(Benchmark.Snapshot(_p.Downloads.Path).SequenceEqual(before));
    }

    [Fact]
    public async Task Apply_recycles_only_the_chosen_category_with_exact_approval_and_keeps_originals()
    {
        var f = Seed();
        var p = await Preview();
        var r = await Apply(p, "downloads_duplicates");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        var req = Assert.Single(_p.H.Approvals.Requests);
        Assert.Equal("pc.cleanup_recycle", req.Operation);
        Assert.Contains(req.Lines, l => l.StartsWith(Path.GetFullPath(f.Copy), StringComparison.Ordinal) && l.Contains("which stays"));
        Assert.Contains(req.Lines, l => l.Contains("empty the Recycle Bin yourself"));
        Assert.False(File.Exists(f.Copy));
        foreach (var keep in new[] { f.Original, f.OldInstaller, f.NewInstaller, f.SameSizeA, f.SameSizeB, f.Doc, f.OldTemp, f.NewTemp }) Assert.True(File.Exists(keep), keep);
        Assert.Equal(2500, r.ObservedState!["recycledBytes"]!.GetValue<long>());
        Assert.Equal(2500, _p.Bin.Bytes);                                   // independent: what actually arrived in the bin
        Assert.Equal(2500, r.ObservedState!["recycleBinGrowthBytes"]!.GetValue<long>());
        Assert.Contains("empty the Recycle Bin", r.Message);
        Assert.Empty(_p.Bin.PermanentDeletes);
    }

    [Fact]
    public async Task Choosing_installers_too_never_removes_every_copy_of_a_duplicate()
    {
        // two identical old installers: one is the kept copy (installer category), the other its duplicate
        var a = _p.Downloads.File("tool.exe", new string('z', 999), Old);
        var b = _p.Downloads.File("tool (1).exe", new string('z', 999), Old.AddDays(1));
        var p = await Preview();
        var r = await Apply(p, "old_installers", "downloads_duplicates");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Contains(Assert.Single(_p.H.Approvals.Requests).Lines, l => l.Contains("its original is also chosen"));
        Assert.True(File.Exists(a) != File.Exists(b), "exactly one copy remains");
        Assert.True(File.Exists(b));
    }

    [Fact]
    public async Task Files_changed_after_the_preview_are_left_alone_and_the_result_is_partial()
    {
        var f = Seed();
        var p = await Preview();
        File.WriteAllText(f.OldInstaller, "changed since preview");
        File.SetLastWriteTimeUtc(f.OldInstaller, Old);
        File.WriteAllText(f.Original, new string('X', 2500));           // the original no longer matches the copy
        File.SetLastWriteTimeUtc(f.Original, Old.AddDays(1));
        var r = await Apply(p, "old_installers", "downloads_duplicates", "temp");
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.True(File.Exists(f.OldInstaller));
        Assert.True(File.Exists(f.Copy));                                // not recycled: it is no longer a duplicate
        Assert.False(File.Exists(f.OldTemp));
        var left = r.ObservedState!["leftAlone"]!.AsArray().Select(x => x!["reason"]!.GetValue<string>()).ToList();
        Assert.Contains("changed since the preview", left);
        Assert.Contains("no longer an identical copy", left);
        Assert.Equal(700, r.ObservedState!["recycledBytes"]!.GetValue<long>());
    }

    [Fact]
    public async Task A_locked_file_is_reported_and_the_rest_continue()
    {
        var f = Seed();
        _p.Bin.Locked.Add(f.OldTemp);
        var p = await Preview();
        var r = await Apply(p, "temp", "old_installers");
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.True(File.Exists(f.OldTemp));
        Assert.False(File.Exists(f.OldInstaller));
        Assert.Contains(r.ObservedState!["leftAlone"]!.AsArray(), x => x!["reason"]!.GetValue<string>() == "in use or locked");
    }

    [Fact]
    public async Task Without_a_recycle_bin_nothing_is_deleted()
    {
        using var p = new PcHarness(new PermanentFileRemover());
        var f = p.Downloads.File("setup.exe", new string('i', 100), Old);
        var pr = await p.H.Call(p.H.Mint(), "pc_cleanup_preview");
        var r = await p.H.Call(p.H.Mint(), "pc_cleanup_apply", new JsonObject { ["manifestId"] = pr.ObservedState!["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray("old_installers") });
        Assert.Equal("recycle_unavailable", r.ErrorCode);
        Assert.True(File.Exists(f));
        Assert.Empty(p.H.Approvals.Requests);
    }

    [Fact]
    public async Task A_declined_or_forged_approval_changes_nothing()
    {
        var f = Seed();
        var before = Benchmark.Snapshot(_p.Downloads.Path);
        var p = await Preview();
        _p.H.Approvals.Approve = false;
        var r = await Apply(p, "old_installers", "downloads_duplicates");
        Assert.Equal("approval_declined", r.ErrorCode);
        _p.H.Approvals.Approve = true;
        _p.H.Approvals.Override = req => new Approval(Guid.NewGuid(), req.RunId, "sha256:other", req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "forged");
        var p2 = await Preview();
        var r2 = await Apply(p2, "old_installers", "downloads_duplicates");
        Assert.Equal("approval_mismatch", r2.ErrorCode);
        Assert.True(Benchmark.Snapshot(_p.Downloads.Path).SequenceEqual(before));
        Assert.Equal(0, _p.Bin.Bytes);
        _ = f;
    }

    [Fact]
    public async Task Excluded_files_and_a_disabled_Downloads_folder_are_respected()
    {
        var f = Seed();
        var p = await Preview();
        var r = await _p.H.Call(_p.H.Mint(), "pc_cleanup_apply", new JsonObject
        {
            ["manifestId"] = p["manifestId"]!.GetValue<string>(), ["categories"] = new JsonArray("old_installers", "temp"), ["excludeFiles"] = new JsonArray("setup-old.exe"),
        });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(File.Exists(f.OldInstaller));
        Assert.False(File.Exists(f.OldTemp));

        _p.DisabledFolders.Add("Downloads");
        var p2 = await Preview();
        Assert.False(p2["categories"]!["old_installers"]!["available"]!.GetValue<bool>());
        Assert.False(p2["categories"]!["downloads_duplicates"]!["available"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Downloads_disabled_after_the_preview_blocks_the_recycle()
    {
        var f = Seed();
        var p = await Preview();
        _p.DisabledFolders.Add("Downloads");
        var r = await Apply(p, "old_installers");
        Assert.Equal(ToolOutcome.Failure, r.Outcome);
        Assert.True(File.Exists(f.OldInstaller));
        Assert.Equal("no longer in an allowed folder", r.ObservedState!["leftAlone"]!.AsArray()[0]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public void Copy_markers_are_recognised_for_choosing_which_copy_stays()
    {
        Assert.True(PcCleanupPlanner.LooksLikeCopy("report (1).pdf"));
        Assert.True(PcCleanupPlanner.LooksLikeCopy("report - Copy.pdf"));
        Assert.True(PcCleanupPlanner.LooksLikeCopy("report - Copy (2).pdf"));
        Assert.False(PcCleanupPlanner.LooksLikeCopy("report.pdf"));
        Assert.False(PcCleanupPlanner.LooksLikeCopy("copyright.pdf"));
    }

    // ---------------- software management ----------------

    private const string Guid1 = "{11111111-2222-3333-4444-555555555555}";

    [Theory]
    [InlineData("MsiExec.exe /I{11111111-2222-3333-4444-555555555555}", true, @"C:\Windows\System32\msiexec.exe", "/X{11111111-2222-3333-4444-555555555555}")]
    [InlineData("MsiExec.exe /x{11111111-2222-3333-4444-555555555555}", true, @"C:\Windows\System32\msiexec.exe", "/X{11111111-2222-3333-4444-555555555555}")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" /user", true, @"C:\Program Files\App\uninstall.exe", "/user")]
    [InlineData(@"C:\Program Files\App\uninstall.exe", true, @"C:\Program Files\App\uninstall.exe", "")]
    [InlineData(@"C:\Program Files\App\uninstall.exe --remove now", true, @"C:\Program Files\App\uninstall.exe", "--remove now")]
    [InlineData(@"""C:\Users\u\AppData\Local\Programs\Tool\unins000.exe""", true, @"C:\Users\u\AppData\Local\Programs\Tool\unins000.exe", "")]
    [InlineData(@"""C:\PROGRA~1\App\UNINST~1.EXE""", true, @"C:\Program Files\App\uninstall.exe", "")]
    [InlineData("MsiExec.exe /I{11111111-2222-3333-4444-555555555555} /quiet", false, "", "")]
    [InlineData(@"cmd.exe /c del C:\stuff", false, "", "")]
    [InlineData(@"C:\Windows\System32\rundll32.exe shell32,Control_RunDLL", false, "", "")]
    [InlineData(@"""C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"" -c x", false, "", "")]
    [InlineData(@"C:\Windows\System32\WINDOW~1\v1.0\POWERS~1.EXE -EncodedCommand AAAA", false, "", "")]
    [InlineData(@"C:\Windows\System32\vssadmin.exe delete shadows /all", false, "", "")]
    [InlineData(@"C:\Windows\SysWOW64\setx.exe X 1", false, "", "")]
    [InlineData(@"C:\Users\u\AppData\Local\Temp\evil\uninstall.exe", false, "", "")]
    [InlineData(@"C:\Users\u\Downloads\uninstall.exe", false, "", "")]
    [InlineData(@"E:\App\uninstall.exe", false, "", "")]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe -c x", false, "", "")]
    [InlineData(@"C:\Program Files\App\UNRES~1.EXE", false, "", "")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" /S", false, "", "")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" /SILENT", false, "", "")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" /VERYSILENT /SUPPRESSMSGBOXES", false, "", "")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" -q", false, "", "")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" --silent", false, "", "")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe"" /qn", false, "", "")]
    [InlineData(@"\\server\share\uninstall.exe", false, "", "")]
    [InlineData(@"uninstall.exe", false, "", "")]
    [InlineData(@"C:\Program Files\App\..\..\Windows\evil.exe", false, "", "")]
    [InlineData(@"C:\Program Files\Missing\uninstall.exe", false, "", "")]
    [InlineData(@"""C:\Program Files\App\setup.bat""", false, "", "")]
    [InlineData("C:\\Program Files\\App\\uninstall.exe \u202Etxt.exe", false, "", "")]
    [InlineData("", false, "", "")]
    public void Uninstall_commands_are_planned_only_for_the_apps_own_uninstaller(string command, bool ok, string exe, string args)
    {
        // covers: 8.3 names resolved before deciding, Windows folder and system tools refused, locations outside Program
        // Files / %LOCALAPPDATA%\Programs refused, removable drives, interpreters, silent switches, bidi controls
        foreach (var f in new[] { @"C:\Program Files\App\uninstall.exe", @"C:\Users\u\AppData\Local\Programs\Tool\unins000.exe", @"C:\Windows\System32\rundll32.exe",
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", @"C:\Windows\System32\WINDOW~1\v1.0\POWERS~1.EXE", @"C:\Windows\System32\vssadmin.exe",
            @"C:\Windows\SysWOW64\setx.exe", @"C:\Users\u\AppData\Local\Temp\evil\uninstall.exe", @"C:\Users\u\Downloads\uninstall.exe", @"E:\App\uninstall.exe",
            @"C:\Program Files\PowerShell\7\pwsh.exe", @"C:\Program Files\App\setup.bat", @"C:\Windows\evil.exe", @"C:\PROGRA~1\App\UNINST~1.EXE", @"C:\Program Files\App\UNRES~1.EXE" })
            _p.ExistingFiles.Add(f);
        _p.ShortNames[@"C:\Windows\System32\WINDOW~1\v1.0\POWERS~1.EXE"] = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
        _p.ShortNames[@"C:\PROGRA~1\App\UNINST~1.EXE"] = @"C:\Program Files\App\uninstall.exe";
        _p.ShortNames[@"C:\Program Files\App\UNRES~1.EXE"] = null;
        _p.RemovableDrives.Add("E:");
        var app = new InstalledApp("app-000000000001", "App", null, null, null, null, "all users", command, null, true, Guid1);
        var parsed = UninstallCommandParser.TryPlan(app, _p.Env(), out var plan, out var reason);
        Assert.Equal(ok, parsed);
        if (ok) { Assert.Equal(exe, plan.Executable); Assert.Equal(args, plan.Arguments); }
        else Assert.True(reason.Length > 0);
    }

    [Theory]
    [InlineData(true, "{11111111-2222-3333-4444-555555555555}", true)]
    [InlineData(true, "{99999999-2222-3333-4444-555555555555}", false)]
    [InlineData(true, "SomeAppKey", false)]
    [InlineData(false, "{11111111-2222-3333-4444-555555555555}", false)]
    public void Msi_product_code_must_be_the_registrations_own(bool windowsInstaller, string key, bool ok)
    {
        var app = new InstalledApp("app-000000000001", "App", null, null, null, null, "all users", "MsiExec.exe /X" + Guid1, null, windowsInstaller, key);
        Assert.Equal(ok, UninstallCommandParser.TryPlan(app, _p.Env(), out _, out _));
    }

    [Fact]
    public void Msiexec_in_an_odd_folder_is_normalised_and_reported()
    {
        var app = new InstalledApp("app-000000000001", "App", null, null, null, null, "all users", @"""C:\Users\u\AppData\Local\Temp\msiexec.exe"" /I" + Guid1, null, true, Guid1);
        Assert.True(UninstallCommandParser.TryPlan(app, _p.Env(), out var plan, out _));
        Assert.Equal(@"C:\Windows\System32\msiexec.exe", plan.Executable);
        Assert.Contains(plan.Notes!, n => n.Contains("unusual folder"));
    }

    private InstalledApp AddApp(string id = "app-0000000000aa", string? location = @"C:\Program Files\App")
    {
        var app = new InstalledApp(id, "Sample App", "Sample Co", "2.0", new DateOnly(2026, 1, 1), 50_000_000, "all users", @"""C:\Program Files\App\uninstall.exe""", location, false);
        _p.Apps.Apps.Add(app);
        _p.ExistingFiles.Add(@"C:\Program Files\App\uninstall.exe");
        return app;
    }

    [Fact]
    public async Task Uninstall_asks_with_the_exact_program_starts_it_and_reports_unverified_until_gone()
    {
        var app = AddApp();
        var r = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = app.Id });
        var req = Assert.Single(_p.H.Approvals.Requests);
        Assert.Equal("pc.uninstall_app", req.Operation);
        Assert.Equal(RiskTier.High, req.Risk);
        Assert.Contains(req.Lines, l => l == @"Starts: C:\Program Files\App\uninstall.exe");
        Assert.Equal((@"C:\Program Files\App\uninstall.exe", ""), Assert.Single(_p.Uninstaller.Started));
        Assert.False(r.Verified);                                   // the app is still registered: never reported as done
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);

        var still = await _p.H.Call(_p.H.Mint(), "pc_check_uninstall", new JsonObject { ["appId"] = app.Id });
        Assert.True(still.ObservedState!["stillInstalled"]!.GetValue<bool>());
        // the user finishes the uninstaller; its folder is left behind
        _p.Apps.Apps.Clear();
        _p.ExistingDirs.Add(@"C:\Program Files\App");
        var left = await _p.H.Call(_p.H.Mint(), "pc_check_uninstall", new JsonObject { ["appId"] = app.Id });
        Assert.False(left.ObservedState!["stillInstalled"]!.GetValue<bool>());
        Assert.True(left.ObservedState!["installFolderLeftBehind"]!.GetValue<bool>());
        Assert.Contains("leftover files, not a failed uninstall", left.Message);
        _p.ExistingDirs.Clear();
        var gone = await _p.H.Call(_p.H.Mint(), "pc_check_uninstall", new JsonObject { ["appId"] = app.Id });
        Assert.Contains("is uninstalled", gone.Message);
    }

    [Fact]
    public async Task Uninstall_verified_when_the_app_is_gone_by_the_verification_read()
    {
        var app = AddApp();
        _p.Uninstaller.OnStart = () => _p.Apps.Apps.Clear();
        var r = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = app.Id });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
    }

    [Fact]
    public async Task Declined_unsupported_or_changed_uninstalls_start_nothing()
    {
        var app = AddApp();
        _p.H.Approvals.Approve = false;
        var d = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = app.Id });
        Assert.Equal("approval_declined", d.ErrorCode);
        _p.H.Approvals.Approve = true;

        _p.Apps.Apps.Add(new InstalledApp("app-0000000000bb", "Scripted", null, null, null, null, "all users", "powershell.exe -File x.ps1", null, false));
        var u = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000bb" });
        Assert.Equal("uninstall_unsupported", u.ErrorCode);
        Assert.Contains("Settings › Apps › Installed apps", u.Message);

        _p.Apps.Apps.Add(new InstalledApp("app-0000000000cc", "VoxStride", null, null, null, null, "current user", @"""C:\Program Files\App\uninstall.exe""", null, false));
        Assert.Equal("self_uninstall", (await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-0000000000cc" })).ErrorCode);

        // the registration changes while the user is reading the approval: nothing starts
        _p.H.Approvals.Override = req =>
        {
            _p.Apps.Apps[0] = _p.Apps.Apps[0] with { UninstallCommand = @"""C:\Program Files\App\other.exe""" };
            return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test-click");
        };
        var c = await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = app.Id });
        Assert.Equal("changed_since_approved", c.ErrorCode);
        Assert.Empty(_p.Uninstaller.Started);
        Assert.Equal("app_not_found", (await _p.H.Call(_p.H.Mint(), "pc_uninstall_app", new JsonObject { ["appId"] = "app-ffffffffffff" })).ErrorCode);
    }

    [Fact]
    public async Task Settings_pages_open_only_from_the_fixed_list_with_approval_and_read_back()
    {
        var r = await _p.H.Call(_p.H.Mint(), "pc_open_settings_page", new JsonObject { ["page"] = "startup_apps" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Equal("ms-settings:startupapps", Assert.Single(_p.Settings.Opened));
        Assert.Equal("pc.open_settings", Assert.Single(_p.H.Approvals.Requests).Operation);
        Assert.Contains("you make any change yourself", string.Join(" ", _p.H.Approvals.Requests[0].Lines));

        var bad = await _p.H.Call(_p.H.Mint(), "pc_open_settings_page", new JsonObject { ["page"] = "ms-settings:privacy" });
        Assert.Equal("schema_invalid", bad.ErrorCode);
        Assert.Single(_p.Settings.Opened);
    }

    [Theory]
    [InlineData(SettingsWindowCheck.AlreadyOpen, ToolOutcome.Partial)]
    [InlineData(SettingsWindowCheck.NotRunning, ToolOutcome.Unknown)]
    public async Task Settings_page_is_verified_only_when_a_new_window_started(SettingsWindowCheck found, ToolOutcome expected)
    {
        _p.Settings.After = found;
        var r = await _p.H.Call(_p.H.Mint(), "pc_open_settings_page", new JsonObject { ["page"] = "storage" });
        Assert.False(r.Verified);
        Assert.Equal(expected, r.Outcome);
        Assert.Equal(_p.H.Time.GetUtcNow().UtcDateTime, Assert.Single(_p.Settings.CheckedSince));
    }
}
