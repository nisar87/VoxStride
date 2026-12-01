using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Live;
using VoxStride.Core.Packages;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// G-2 (U11-D): install and update of free apps through a fixed winget adapter. Proves the exact argument vectors, that
/// no id/version/query can inject options, the approval binding (A02), honest outcomes for declined, cancelled,
/// interrupted, restart-needed and unconfirmed installs (A08), and the independent two-source verification.
/// </summary>
public sealed class PackageTests : IDisposable
{
    private readonly PackageHarness _p = new();
    public void Dispose() => _p.Dispose();

    private static JsonObject J(params (string K, string V)[] kv)
    {
        var o = new JsonObject();
        foreach (var (k, v) in kv) o[k] = v;
        return o;
    }

    private Task<ToolResult> Call(string tool, JsonObject args) => _p.H.Call(_p.H.Mint(), tool, args);
    private static string Vec(WingetCommand c) => string.Join(" | ", c.Arguments);
    private List<WingetCommand> Changes => _p.Winget.Commands.Where(c => c.ChangesThePc).ToList();

    // ---------------- fixed argument templates ----------------

    [Fact]
    public void Every_template_builds_the_exact_argument_vector()
    {
        Assert.Equal("search | --query | video editor | --source | winget | --count | 10 | --disable-interactivity", Vec(WingetArgs.Search("video editor", "winget", 10)));
        Assert.Equal("show | --id | VideoLAN.VLC | --exact | --source | winget | --disable-interactivity", Vec(WingetArgs.Show("VideoLAN.VLC", "winget")));
        Assert.Equal("show | --id | VideoLAN.VLC | --exact | --source | winget | --version | 3.0.21 | --disable-interactivity", Vec(WingetArgs.Show("VideoLAN.VLC", "winget", "3.0.21")));
        Assert.Equal("list | --id | VideoLAN.VLC | --exact | --source | winget | --disable-interactivity", Vec(WingetArgs.List("VideoLAN.VLC", "winget")));
        Assert.Equal("install | --id | VideoLAN.VLC | --exact | --version | 3.0.21 | --source | winget | --scope | user | --interactive | --no-upgrade | --disable-interactivity",
            Vec(WingetArgs.Install("VideoLAN.VLC", "winget", "3.0.21", PackageScope.User, false, false)));
        Assert.Equal("install | --id | VideoLAN.VLC | --exact | --version | 3.0.21 | --source | winget | --scope | machine | --interactive | --no-upgrade | --disable-interactivity | --accept-package-agreements",
            Vec(WingetArgs.Install("VideoLAN.VLC", "winget", "3.0.21", PackageScope.Machine, true, false)));
        Assert.Equal("upgrade | --id | VideoLAN.VLC | --exact | --version | 3.0.21 | --source | winget | --interactive | --disable-interactivity",
            Vec(WingetArgs.Upgrade("VideoLAN.VLC", "winget", "3.0.21", false, false)));
        Assert.Equal("--version", Vec(WingetArgs.Version()));
        Assert.True(WingetArgs.Install("A.B", "winget", "1.0", PackageScope.User, false, false).ChangesThePc);
        Assert.False(WingetArgs.Show("A.B", "winget").ChangesThePc);
    }

    [Fact]
    public void No_template_ever_emits_a_forbidden_option_and_agreements_only_when_asked()
    {
        var all = new List<WingetCommand>
        {
            WingetArgs.Version(), WingetArgs.Search("vlc", "winget", 5), WingetArgs.Show("A.B", "winget"), WingetArgs.Show("A.B", "winget", "1.2"), WingetArgs.List("A.B", "winget"),
            WingetArgs.Install("A.B", "winget", "1.2", PackageScope.User, false, false), WingetArgs.Install("A.B", "winget", "1.2", PackageScope.Machine, true, true),
            WingetArgs.Upgrade("A.B", "winget", "1.2", false, false), WingetArgs.Upgrade("A.B", "winget", "1.2", true, false),
            WingetArgs.Install("9NBLGGH4NNS1", "msstore", null, PackageScope.User, false, true),
        };
        foreach (var c in all)
            foreach (var f in WingetArgs.Forbidden) Assert.DoesNotContain(f, c.Arguments);
        Assert.DoesNotContain(WingetArgs.AcceptPackageAgreements, WingetArgs.Install("A.B", "winget", "1.2", PackageScope.User, false, false).Arguments);
        Assert.DoesNotContain(WingetArgs.AcceptSourceAgreements, WingetArgs.Install("A.B", "winget", "1.2", PackageScope.User, true, false).Arguments);
        Assert.Throws<ArgumentException>(() => WingetArgs.Install("A.B", "winget", null, PackageScope.User, false, false)); // winget source: version always pinned
        Assert.Throws<ArgumentException>(() => WingetArgs.Show("A.B", "community"));
    }

    [Theory]
    [InlineData("x; rm")]
    [InlineData("--override")]
    [InlineData("-h")]
    [InlineData("A.B --force")]
    [InlineData("A.B\n--override")]
    [InlineData("A.B\n")]
    [InlineData("\"A.B\"")]
    [InlineData("'A.B'")]
    [InlineData("A. B")]
    [InlineData("Video\u2010LAN.VLC")]      // unicode hyphen
    [InlineData("\u2014override.x")]        // em dash
    [InlineData("A.B&calc")]
    [InlineData("A.B|calc")]
    [InlineData("..\\A.B")]
    [InlineData("C:\\setup.exe")]
    [InlineData("https://evil.example/x.exe")]
    [InlineData("VLC")]                     // a name, not an exact Publisher.Package id
    [InlineData("Ａ.Ｂ")]                   // fullwidth letters
    [InlineData("A.B\u202E")]               // bidi override
    public void Package_ids_that_could_inject_or_mislead_are_refused(string id)
    {
        Assert.False(PackagePolicy.IsValidId(id, "winget"));
        Assert.Throws<ArgumentException>(() => WingetArgs.Show(id, "winget"));
        Assert.Throws<ArgumentException>(() => WingetArgs.Install(id, "winget", "1.0", PackageScope.User, false, false));
    }

    [Theory]
    [InlineData("1.0; rm")]
    [InlineData("--force")]
    [InlineData("-1")]
    [InlineData("1.0 --override")]
    [InlineData("1.0\n")]
    [InlineData("\"1.0\"")]
    [InlineData("１.０")]
    [InlineData("1.0\u2013beta")]
    [InlineData("latest version")]
    [InlineData("")]
    public void Versions_that_could_inject_are_refused(string v)
    {
        Assert.False(PackagePolicy.IsValidVersion(v));
        Assert.Throws<ArgumentException>(() => WingetArgs.Install("A.B", "winget", v, PackageScope.User, false, false));
    }

    [Theory]
    [InlineData("--override")]
    [InlineData("-e")]
    [InlineData("vlc; calc")]
    [InlineData("vlc\" --force")]
    [InlineData("\u2013vlc")]
    [InlineData("vlc\n--force")]
    [InlineData("vlc -- --force")]
    [InlineData("vlc|calc")]
    public void Search_words_that_could_inject_are_refused(string q)
    {
        Assert.False(PackagePolicy.IsValidQuery(q));
        Assert.Throws<ArgumentException>(() => WingetArgs.Search(q, "winget", 5));
    }

    [Fact]
    public void Valid_identifiers_pass()
    {
        foreach (var id in new[] { "VideoLAN.VLC", "Microsoft.PowerToys", "Git.Git", "Notepad++.Notepad++", "Mozilla.Firefox.ESR", "7zip.7zip", "Python.Python.3.12" })
            Assert.True(PackagePolicy.IsValidId(id, "winget"), id);
        Assert.True(PackagePolicy.IsValidId("9NBLGGH4NNS1", "msstore"));
        Assert.False(PackagePolicy.IsValidId("VideoLAN.VLC", "msstore"));
        Assert.False(PackagePolicy.IsValidId("9NBLGGH4NNS1", "winget"));
        foreach (var v in new[] { "3.0.21", "1.0.0-beta.2", "24.11.17", "2.0+build5", "1" }) Assert.True(PackagePolicy.IsValidVersion(v), v);
        Assert.True(PackagePolicy.IsValidQuery("video editor"));
        Assert.True(PackagePolicy.IsValidQuery("ویڈیو ایڈیٹر"));
    }

    [Fact]
    public async Task Tool_calls_with_injected_ids_start_nothing_and_never_reach_winget()
    {
        foreach (var bad in new[] { "x; rm", "--override", "A.B --force", "A.B\n--override", "VLC" })
        {
            var r = await Call("apps_install_package", J(("packageId", bad)));
            Assert.Equal(ToolOutcome.Failure, r.Outcome);
            Assert.Contains(r.ErrorCode, new[] { "invalid_package_id", "schema_invalid" });
        }
        var v = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC"), ("version", "3.0.21 --force")));
        Assert.Contains(v.ErrorCode, new[] { "invalid_version", "schema_invalid" });
        var q = await Call("apps_search_packages", J(("query", "--override")));
        Assert.Equal("invalid_query", q.ErrorCode);
        Assert.Empty(_p.Winget.Commands);
        Assert.Empty(_p.H.Approvals.Requests);
    }

    // ---------------- search (B10 shortlist: untrusted, sourced, cost flagged) ----------------

    [Fact]
    public async Task Search_returns_manifest_details_marked_untrusted_with_provenance_and_cost_flags()
    {
        var r = await Call("apps_search_packages", J(("query", "Cut")));
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        var st = r.ObservedState!.AsObject();
        Assert.True(st["untrusted"]!.GetValue<bool>());
        Assert.Contains("not checked by VoxStride", st["provenance"]!.GetValue<string>());
        var results = st["results"]!.AsArray().Select(n => n!.AsObject()).ToDictionary(o => o["id"]!.GetValue<string>());
        Assert.Equal("free_licence", results["Example.Shotcut"]["cost"]!.GetValue<string>());
        Assert.Equal("Meltytech", results["Example.Shotcut"]["publisher"]!.GetValue<string>());
        Assert.Equal("https://example.org/app", results["Example.Shotcut"]["homepage"]!.GetValue<string>());
        Assert.Equal("paid_or_trial", results["Example.ProCut"]["cost"]!.GetValue<string>());
        Assert.Contains("trial", results["Example.ProCut"]["costNote"]!.GetValue<string>());
        Assert.Contains("come from the package manifests", r.Message);
        Assert.Empty(Changes);                                                                // read-only
        Assert.Empty(_p.H.Approvals.Requests);
        Assert.Equal("search | --query | Cut | --source | winget | --count | 10 | --disable-interactivity", Vec(_p.Winget.Commands[0]));
    }

    [Fact]
    public void Search_parser_drops_truncated_and_invalid_ids_and_handles_wide_names()
    {
        var output = "\r-\r\\\r" + FakeWinget.Table(["Name", "Id", "Version", "Match"],
        [
            ["視頻編輯器", "Wide.Editor", "2.1", "Tag: video"],
            ["Long one", "Some.VeryLongPublisherName.Pa…", "1.0", ""],
            ["Evil", "--override", "1.0", ""],
            ["Plain", "Plain.App", "<1.0", ""],
        ]);
        var hits = WingetParsers.Search(output, "winget", out var dropped);
        Assert.Equal(2, dropped);
        Assert.Equal(2, hits.Count);
        Assert.Equal("Wide.Editor", hits[0].Id);
        Assert.Equal("2.1", hits[0].Version);
        Assert.Equal("Plain.App", hits[1].Id);
        Assert.Null(hits[1].Version);                                                        // "<1.0" is not an exact version
    }

    [Fact]
    public async Task Search_of_a_source_that_is_not_allowed_is_refused()
    {
        var r = await Call("apps_search_packages", J(("query", "vlc"), ("source", "msstore")));
        Assert.Equal("source_not_allowed", r.ErrorCode);
        Assert.Empty(_p.Winget.Commands);
    }

    [Fact]
    public async Task Without_a_verified_winget_nothing_runs()
    {
        _p.Winget.Available = false;
        var s = await Call("apps_search_packages", J(("query", "vlc")));
        var i = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("winget_unavailable", s.ErrorCode);
        Assert.Equal("winget_unavailable", i.ErrorCode);
        Assert.Contains("yourself", i.Message);
        Assert.Empty(_p.Winget.Commands);
    }

    // ---------------- install: exact card, binding, verification ----------------

    [Fact]
    public async Task Install_shows_the_exact_card_runs_the_exact_vector_and_is_verified_by_two_sources()
    {
        _p.Winget.OnStart = j => j.Finish(0);
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        var req = Assert.Single(_p.H.Approvals.Requests);
        Assert.Equal(AppsInstallPackageTool.Op, req.Operation);
        Assert.Equal(RiskTier.High, req.Risk);
        Assert.Equal("Install VLC media player 3.0.21?", req.Title);
        foreach (var expected in new[] { "Package id: VideoLAN.VLC", "Publisher: VideoLAN", "Version: 3.0.21", "Source: winget", "Licence: GPL-2.0-or-later", "Download size: not reported", "Scope: just for you", "administrator", "downloads.example.org" })
            Assert.Contains(req.Lines, l => l.Contains(expected, StringComparison.Ordinal));
        var job = Assert.Single(Changes);
        Assert.Equal("install | --id | VideoLAN.VLC | --exact | --version | 3.0.21 | --source | winget | --scope | user | --interactive | --no-upgrade | --disable-interactivity", Vec(job));
        Assert.True(r.Verified, r.Message);
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Contains("winget lists that version and Windows' installed apps list has a matching entry (VLC media player 3.0.21)", r.Message);
    }

    [Fact]
    public async Task Declined_approval_starts_nothing()
    {
        _p.H.Approvals.Approve = false;
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("approval_declined", r.ErrorCode);
        Assert.Empty(Changes);
        Assert.Empty(_p.Winget.Jobs);
    }

    [Fact]
    public async Task An_approval_for_another_digest_is_refused()
    {
        _p.H.Approvals.Override = req => new Approval(Guid.NewGuid(), req.RunId, "forged-digest", req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test");
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("approval_mismatch", r.ErrorCode);
        Assert.Empty(_p.Winget.Jobs);
    }

    [Fact]
    public async Task A_manifest_changed_after_approval_starts_nothing()
    {
        // A02: the user approved installer hash a…; before the start the package now points at another installer
        _p.H.Approvals.Override = req =>
        {
            _p.Winget.Catalogue["VideoLAN.VLC"].Sha = new string('b', 64);
            _p.Winget.Catalogue["VideoLAN.VLC"].InstallerUrl = "https://other.example.net/vlc.exe";
            return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test");
        };
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("changed_since_approved", r.ErrorCode);
        Assert.Empty(_p.Winget.Jobs);
    }

    [Fact]
    public async Task A_different_version_or_id_needs_a_new_exact_approval()
    {
        _p.Winget.OnStart = j => j.Finish(WingetCodes.CancelledByUser, register: false, wingetSees: false);
        var a = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC"), ("version", "3.0.20")));
        var b = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC"), ("version", "3.0.21")));
        Assert.Equal(2, _p.H.Approvals.Requests.Count);
        Assert.NotEqual(_p.H.Approvals.Requests[0].ManifestDigest, _p.H.Approvals.Requests[1].ManifestDigest);
        Assert.Contains(_p.H.Approvals.Requests[0].Lines, l => l == "Version: 3.0.20");
        Assert.Contains(_p.H.Approvals.Requests[1].Lines, l => l == "Version: 3.0.21");
        // each start carries exactly the version its card showed
        Assert.Equal("3.0.20,3.0.21", string.Join(",", Changes.Select(c => c.Arguments[c.Arguments.ToList().IndexOf("--version") + 1])));
        _ = (a, b);
        // and an unknown version is refused before any card
        var c = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC"), ("version", "9.9.9")));
        Assert.Equal("package_not_found", c.ErrorCode);
        Assert.Equal(2, _p.H.Approvals.Requests.Count);
    }

    [Fact]
    public async Task Approval_replayed_for_a_changed_scope_is_refused()
    {
        // the digest covers the scope: approving the per-user card and replaying it for an all-users install fails
        string? userDigest = null;
        _p.H.Approvals.Override = req =>
        {
            userDigest ??= req.ManifestDigest;
            return new Approval(Guid.NewGuid(), req.RunId, userDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test");
        };
        _p.Winget.OnStart = j => j.Finish(WingetCodes.CancelledByUser, register: false, wingetSees: false);
        await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        var r = await Call("apps_install_package", new JsonObject { ["packageId"] = "VideoLAN.VLC", ["scope"] = "machine" });
        Assert.Equal("approval_mismatch", r.ErrorCode);
        Assert.Single(_p.Winget.Jobs);
    }

    [Fact]
    public async Task Machine_scope_says_windows_will_ask_for_administrator_permission()
    {
        _p.Winget.OnStart = j => j.Finish(0);
        await Call("apps_install_package", new JsonObject { ["packageId"] = "VideoLAN.VLC", ["scope"] = "machine" });
        Assert.Contains(_p.H.Approvals.Requests[0].Lines, l => l.Contains("all users") && l.Contains("never approves it for you"));
        Assert.Contains("--scope | machine", Vec(Assert.Single(Changes)));
    }

    [Fact]
    public async Task Agreements_are_shown_and_accepted_only_through_the_approved_card()
    {
        _p.Winget.Catalogue["Example.Shotcut"].Agreements.Add("Terms of Transaction: https://example.org/terms");
        _p.Winget.OnStart = j => j.Finish(0);
        await Call("apps_install_package", J(("packageId", "Example.Shotcut")));
        var req = _p.H.Approvals.Requests[0];
        Assert.Contains(req.Lines, l => l.StartsWith("By approving you accept the package's agreements", StringComparison.Ordinal));
        Assert.Contains(req.Lines, l => l.Contains("https://example.org/terms"));
        Assert.Contains(WingetArgs.AcceptPackageAgreements, Assert.Single(Changes).Arguments);
        Assert.DoesNotContain(WingetArgs.AcceptSourceAgreements, Changes[0].Arguments);

        // without agreements in the manifest the flag is never passed (VLC above)
        Assert.DoesNotContain(WingetArgs.AcceptPackageAgreements, WingetArgs.Install("VideoLAN.VLC", "winget", "1.0", PackageScope.User, false, false).Arguments);
    }

    [Fact]
    public async Task Paid_or_trial_packages_are_flagged_on_the_card()
    {
        _p.Winget.OnStart = j => j.Finish(WingetCodes.CancelledByUser, false, false);
        await Call("apps_install_package", J(("packageId", "Example.ProCut")));
        Assert.Contains(_p.H.Approvals.Requests[0].Lines, l => l.StartsWith("Cost: ", StringComparison.Ordinal) && l.Contains("trial") && l.Contains("won't buy anything"));
    }

    [Fact]
    public async Task A_package_without_an_installer_hash_is_refused()
    {
        _p.Winget.Catalogue["VideoLAN.VLC"].Sha = null;
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("no_installer_hash", r.ErrorCode);
        Assert.Empty(_p.H.Approvals.Requests);
    }

    [Fact]
    public async Task Already_installed_suggests_update_and_msstore_is_refused_by_default()
    {
        _p.Winget.Installed["VideoLAN.VLC"] = "3.0.20";
        Assert.Equal("already_installed", (await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")))).ErrorCode);
        Assert.Equal("source_not_allowed", (await Call("apps_install_package", J(("packageId", "9NBLGGH4NNS1"), ("source", "msstore")))).ErrorCode);
        Assert.Empty(_p.H.Approvals.Requests);
    }

    // ---------------- outcomes: cancelled UAC, hash mismatch, restart, interrupted, unconfirmed ----------------

    private Task<ToolResult> InstallAndFinish(string id, Action<FakeWinget.FakeJob> finish)
    {
        _p.Winget.OnStart = finish;
        return Call("apps_install_package", J(("packageId", id)));
    }

    [Fact]
    public async Task Declined_uac_or_cancelled_installer_is_reported_with_a_checked_state()
    {
        var r = await InstallAndFinish("VideoLAN.VLC", j => j.Finish(WingetCodes.ErrorCancelled, register: false, wingetSees: false));
        Assert.Equal(ToolOutcome.Failure, r.Outcome);
        Assert.Equal("cancelled_by_user", r.ErrorCode);
        Assert.Contains("is not installed (checked)", r.Message);
        Assert.False(r.Verified);
    }

    [Fact]
    public async Task Hash_mismatch_is_a_safety_stop_not_retried()
    {
        var r = await InstallAndFinish("VideoLAN.VLC", j => j.Finish(WingetCodes.HashMismatch, register: false, wingetSees: false));
        Assert.Equal("hash_mismatch", r.ErrorCode);
        Assert.False(r.Retryable);
        Assert.Contains("safety stop", r.Message);
        Assert.Single(_p.Winget.Jobs);
    }

    [Fact]
    public async Task Restart_needed_is_partial_and_unverified()
    {
        var r = await InstallAndFinish("VideoLAN.VLC", j => j.Finish(WingetCodes.RebootRequiredToFinish));
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.False(r.Verified);
        Assert.Contains("restart", r.Message);
    }

    [Fact]
    public async Task Winget_success_without_a_new_windows_registration_is_not_claimed()
    {
        var r = await InstallAndFinish("VideoLAN.VLC", j => j.Finish(0, register: false, wingetSees: true));
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.False(r.Verified);
        Assert.Contains("can't fully confirm", r.Message);
    }

    [Fact]
    public async Task Exit_zero_but_nothing_installed_is_unknown_not_success()
    {
        var r = await InstallAndFinish("VideoLAN.VLC", j => j.Finish(0, register: false, wingetSees: false));
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.False(r.Verified);
        Assert.Contains("can't find", r.Message);
    }

    [Fact]
    public async Task Interrupted_install_is_reconciled_before_any_retry()
    {
        // the installer is still running when the step's wait ends (A08): partial, unverified, remembered
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.False(r.Verified);
        Assert.Contains("still running", r.Message);
        var job = Assert.Single(_p.Winget.Jobs);

        // a retry while it runs is refused; the check says it's still running
        var again = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("package_action_in_progress", again.ErrorCode);
        var check = await Call("apps_check_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Contains("still running", check.Message);
        Assert.Single(_p.Winget.Jobs);

        // the installer finishes later: the check reconciles from real evidence
        job.Finish(0);
        var done = await Call("apps_check_package", J(("packageId", "VideoLAN.VLC")));
        Assert.True(done.ObservedState!["verified"]!.GetValue<bool>(), done.Message);
        Assert.Contains("is installed", done.Message);
    }

    [Fact]
    public async Task Cancelling_the_wait_never_stops_the_installer_and_reports_uncertainty()
    {
        // the user pressed Stop while the installer was running (A08)
        _p.Winget.OnStart = j => j.ThrowOnWait = true;
        var r = await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("cancelled_waiting", r.ErrorCode);
        Assert.Equal(ToolOutcome.Unknown, r.Outcome);
        Assert.False(r.Verified);
        Assert.Contains("may still finish", r.Message);
        var job = Assert.Single(_p.Winget.Jobs);
        Assert.False(job.HasExited);                                   // nothing stopped it (the host has no way to)
        Assert.Equal("package_action_in_progress", (await Call("apps_install_package", J(("packageId", "VideoLAN.VLC")))).ErrorCode);
    }

    // ---------------- update ----------------

    [Fact]
    public async Task Update_shows_old_and_new_version_runs_upgrade_and_verifies_the_new_version()
    {
        _p.Winget.Installed["VideoLAN.VLC"] = "3.0.20";
        _p.Apps.Apps.Add(new InstalledApp("app-00000000vlc0", "VLC media player", "VideoLAN", "3.0.20", null, 1000, "user", null, null, false));
        _p.Winget.OnStart = j => j.Finish(0);
        var r = await Call("apps_update_package", J(("packageId", "VideoLAN.VLC")));
        var req = Assert.Single(_p.H.Approvals.Requests);
        Assert.Equal(AppsUpdatePackageTool.Op, req.Operation);
        Assert.Equal("Update VLC media player to 3.0.21?", req.Title);
        Assert.Contains(req.Lines, l => l == "Version: 3.0.20 → 3.0.21");
        Assert.Equal("upgrade | --id | VideoLAN.VLC | --exact | --version | 3.0.21 | --source | winget | --interactive | --disable-interactivity", Vec(Assert.Single(Changes)));
        Assert.True(r.Verified, r.Message);
    }

    [Fact]
    public async Task Update_refuses_when_not_installed_or_already_newest()
    {
        Assert.Equal("not_installed", (await Call("apps_update_package", J(("packageId", "VideoLAN.VLC")))).ErrorCode);
        _p.Winget.Installed["VideoLAN.VLC"] = "3.0.21";
        Assert.Equal("no_update_available", (await Call("apps_update_package", J(("packageId", "VideoLAN.VLC")))).ErrorCode);
        Assert.Empty(_p.H.Approvals.Requests);
        Assert.Empty(Changes);
    }

    [Fact]
    public async Task Update_where_the_installed_version_changed_after_approval_starts_nothing()
    {
        _p.Winget.Installed["VideoLAN.VLC"] = "3.0.20";
        _p.H.Approvals.Override = req =>
        {
            _p.Winget.Installed["VideoLAN.VLC"] = "3.0.21";   // updated by something else meanwhile
            return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test");
        };
        var r = await Call("apps_update_package", J(("packageId", "VideoLAN.VLC")));
        Assert.Equal("changed_since_approved", r.ErrorCode);
        Assert.Empty(Changes);
    }

    // ---------------- parsers and verification logic ----------------

    [Fact]
    public void Show_parser_reads_fields_through_spinner_redraws_and_rejects_bad_urls_and_hashes()
    {
        var text = "\r-\r\\\r \rFound Some App [Some.App]\nVersion: 1.2.3\nPublisher: Someone\nHomepage: javascript:alert(1)\nLicense: MIT\nInstaller:\n  Installer Type: msi\n  Installer Url: https://dl.example.org/a.msi\n  Installer SHA256: XYZ\n";
        var m = WingetParsers.Show(text)!;
        Assert.Equal("Some.App", m.Id);
        Assert.Equal("Some App", m.Name);
        Assert.Equal("1.2.3", m.Version);
        Assert.Null(m.Homepage);                    // only http(s)
        Assert.Null(m.InstallerSha256);             // not 64 hex characters
        Assert.Equal("dl.example.org", m.InstallerHost);
        Assert.Null(WingetParsers.Show("No package found matching input criteria."));
    }

    [Fact]
    public void List_parser_reads_version_and_available_and_ignores_other_ids()
    {
        var output = FakeWinget.Table(["Name", "Id", "Version", "Available", "Source"], [["VLC media player", "VideoLAN.VLC", "3.0.20", "3.0.21", "winget"], ["Other", "VideoLAN.VLC.Nightly", "4.0", "", "winget"]]);
        var row = WingetParsers.ListRow(output, "VideoLAN.VLC")!;
        Assert.Equal("3.0.20", row.Version);
        Assert.Equal("3.0.21", row.Available);
        var noAvail = FakeWinget.Table(["Name", "Id", "Version", "Source"], [["VLC media player", "VideoLAN.VLC", "3.0.21", "winget"]]);
        Assert.Null(WingetParsers.ListRow(noAvail, "VideoLAN.VLC")!.Available);
        Assert.Null(WingetParsers.ListRow(output, "VideoLAN"));
    }

    [Fact]
    public void Versions_compare_numerically()
    {
        Assert.Equal(1, PackageVersions.Compare("3.0.21", "3.0.9"));
        Assert.Equal(0, PackageVersions.Compare("1.2", "1.2.0.0"));
        Assert.Equal(-1, PackageVersions.Compare("24.1", "24.11.17"));
        Assert.Null(PackageVersions.Compare("Unknown version", "1.0"));
    }

    [Fact]
    public void Verification_needs_both_winget_and_windows_inventory()
    {
        var a = new PackageAttempt("install", "A.B", "winget", "Some App", null, "1.2", null, [], new DoneJob(0), DateTimeOffset.UtcNow);
        Assert.True(PackageEvidence.Judge(new PackageEvidence.Result(true, "1.2", true, ["Some App 1.2"], null), a, 0).Verified);
        Assert.False(PackageEvidence.Judge(new PackageEvidence.Result(true, "1.2", false, [], null), a, 0).Verified);
        Assert.False(PackageEvidence.Judge(new PackageEvidence.Result(false, null, true, ["Some App 1.2"], null), a, 0).Verified);
        Assert.False(PackageEvidence.Judge(new PackageEvidence.Result(true, "1.2", true, ["Some App 1.2"], null), a, WingetCodes.RebootRequiredToFinish).Verified);
        // an unrelated registration that appeared at the same time is not evidence
        var before = new List<InstalledApp>();
        var after = new List<InstalledApp> { new("app-000000000001", "Totally Different Tool", null, "9.9", null, null, "user", null, null, false) };
        Assert.Single(PackageEvidence.Changes(before, after));
        Assert.False(PackageEvidence.NameMatches("Totally Different Tool", "Some App"));
        Assert.True(PackageEvidence.NameMatches("VLC media player", "VLC media player"));
    }

    private sealed class DoneJob(int code) : IWingetJob
    {
        public bool HasExited => true;
        public int? ExitCode => code;
        public Task<bool> WaitAsync(TimeSpan max, CancellationToken ct) => Task.FromResult(true);
        public string OutputTail => "";
        public int? ProcessId => null;
        public DateTime? ProcessStartUtc => null;
    }

    // ---------------- policy placement ----------------

    [Fact]
    public void Install_and_update_are_high_risk_conversation_only_and_never_auto_approved_in_live_mode()
    {
        var defs = _p.H.Registry.Definitions.Where(d => d.Name.StartsWith("apps_", StringComparison.Ordinal)).ToDictionary(d => d.Name);
        Assert.Equal(RiskTier.High, defs["apps_install_package"].Risk);
        Assert.Equal(RiskTier.High, defs["apps_update_package"].Risk);
        Assert.True(defs["apps_install_package"].Mutates && defs["apps_update_package"].Mutates);
        Assert.False(defs["apps_search_packages"].Mutates || defs["apps_check_package"].Mutates);
        Assert.Equal(RiskTier.Read, defs["apps_search_packages"].Risk);
        Assert.True(TaskRunner.NeverInTasks("apps_install_package"));
        Assert.True(TaskRunner.NeverInTasks("apps_update_package"));
        Assert.False(TaskRunner.NeverInTasks("apps_search_packages"));
        Assert.False(TaskRunner.NeverInTasks("apps_check_package"));
        Assert.DoesNotContain(AppsInstallPackageTool.Op, LiveApproval.AutoInLive);
        Assert.DoesNotContain(AppsUpdatePackageTool.Op, LiveApproval.AutoInLive);
        foreach (var t in new[] { "apps_install_package", "apps_update_package" })
        {
            var c = DesktopResources.ClaimsFor(t, [], true);
            Assert.Contains(c, x => x == ResourceClaim.Foreground());
            Assert.Contains(c, x => x.Key == DesktopResources.Packages && x.Access == ResourceAccess.Write);
        }
        Assert.Empty(DesktopResources.ClaimsFor("apps_search_packages", [], false));
        Assert.Empty(DesktopResources.ClaimsFor("apps_check_package", [], false));
        var sel = new ToolSelector();
        foreach (var t in defs.Keys) Assert.Equal("packages", sel.FamilyOf(t));
        Assert.Contains("packages", sel.Select("install a free video editor", [], defs.Keys.ToList()).Families);
        Assert.Contains("packages", sel.Select("VLC update karo", [], defs.Keys.ToList()).Families);
    }

    [Fact]
    public void Nothing_runs_until_a_tool_is_called()
    {
        using var p = new PackageHarness();
        Assert.Empty(p.Winget.Commands);
        Assert.Equal(0, p.Winget.Locates);
        Assert.Equal(0, p.Apps.Reads);
        Assert.Equal(0, p.Store.Loads);
    }
}
