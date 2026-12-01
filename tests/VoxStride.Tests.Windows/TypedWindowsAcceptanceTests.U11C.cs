using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using VoxStride.Tests.Intelligence.U11A;
using Xunit;

namespace VoxStride.Tests.Windows;

/// <summary>
/// U11-C on the disposable Windows CI runner: B10/B11/B12 with the repo's own synthetic per-user app
/// (tests/VoxStride.InstallFixture, nothing downloaded, nothing elevated) and A10 against the real app catalog, a real
/// console window and the real Run-box shortcut. Same typed entry, rig and evidence records as the U11-A cases.
/// </summary>
public sealed partial class TypedWindowsAcceptanceTests
{
    private const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    private static string FixtureNotesExe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        return Directory.GetFiles(Path.Combine(dir!.FullName, "tests", "VoxStride.InstallFixture", "bin"), "FixtureNotes.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
    }

    private static string InstallDir(string id) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FixtureNotes-" + id);
    private static bool Registered(string id) { using var k = Registry.CurrentUser.OpenSubKey(UninstallRoot + "FixtureNotes-" + id); return k is not null; }
    private static string? RegisteredVersion(string id) { using var k = Registry.CurrentUser.OpenSubKey(UninstallRoot + "FixtureNotes-" + id); return k?.GetValue("DisplayVersion") as string; }

    private static void InstallFixtureApp(string id, string version, bool keepData)
    {
        using var p = Process.Start(new ProcessStartInfo(FixtureNotesExe(), $"/install {id} {version}" + (keepData ? " keepdata" : "")) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(30000) && p.ExitCode == 0, "fixture install failed");
        Assert.True(Registered(id));
    }

    private static void RemoveFixtureApp(string id)
    {
        Registry.CurrentUser.DeleteSubKeyTree(UninstallRoot + "FixtureNotes-" + id, false);
        try { if (Directory.Exists(InstallDir(id))) Directory.Delete(InstallDir(id), true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ B12 uninstall an app I no longer need
    [MachineStateTheory]
    [InlineData(1, false, true)]    // clean uninstall
    [InlineData(2, true, true)]     // the uninstaller leaves the app's data folder (leftover files, not a failed uninstall)
    [InlineData(3, false, false)]   // the user declines the approval card
    public async Task B12_typed_uninstall_of_the_fixture_app_is_approved_and_verified(int variant, bool keepData, bool approve)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        InstallFixtureApp(id, "1.0.0", keepData);
        try
        {
            await using var rig = new Rig(_ui);
            rig.Desk.Approve = approve;
            var name = "Fixture Notes " + id;
            rig.Model.OnContains("uninstall", t =>
            {
                if (t.Round == 0) return new CallTools("pc_list_installed_apps", J(("query", name)));
                var app = (t.State("pc_list_installed_apps")?["apps"] as JsonArray ?? []).Select(a => a!.AsObject()).FirstOrDefault(a => S(a["name"]) == name);
                if (t.Round == 1) return app is null ? new Reply("I can't find it.") : new CallTools("pc_uninstall_app", J(("appId", S(app["appId"]))));
                return new Reply(S(t.Last("pc_uninstall_app")?.Result["message"]));
            });
            rig.Model.OnContains("gone", t =>
            {
                if (t.Round == 0) return new CallTools("pc_list_installed_apps", J(("query", "Fixture Notes")));
                var appId = rig.Model.AllSeen.Where(s => s.Tool == "pc_uninstall_app").Select(s => S(s.Args["appId"])).FirstOrDefault()
                    ?? (t.State("pc_list_installed_apps")?["apps"] as JsonArray ?? []).Select(a => a!.AsObject()).Where(a => S(a["name"]) == name).Select(a => S(a["appId"])).FirstOrDefault();
                if (t.Round == 1 && appId is not null) return new CallTools("pc_check_uninstall", J(("appId", appId)));
                return new Reply(S(t.Last("pc_check_uninstall")?.Result["message"]));
            });
            var sw = Stopwatch.StartNew();
            var cmd1 = $"uninstall the app {name}, I no longer need it";
            var s1 = await rig.TypeAsync(cmd1);
            // the user follows the uninstaller (the fixture's finishes by itself); wait on the registry, independently
            var waited = Stopwatch.StartNew();
            while (approve && Registered(id) && waited.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(200);
            await Task.Delay(1000);
            var s2 = await rig.TypeAsync("check whether it's gone now");
            var stillRegistered = Registered(id);
            var folderLeft = Directory.Exists(InstallDir(id));
            var card = rig.Desk.Cards.FirstOrDefault(c => c.ToolName == "pc_uninstall_app");
            var check = rig.Model.AllSeen.LastOrDefault(x => x.Tool == "pc_check_uninstall");
            var checkState = check?.Result["state"];
            var preds = new List<(string, bool, string)>
            {
                ("exact-target-previewed", card is not null && card.Title.Contains(name, StringComparison.Ordinal) && card.Lines.Any(l => l.Contains("Synthetic test fixture", StringComparison.Ordinal)) && card.Lines.Any(l => l.Contains("1.0.0", StringComparison.Ordinal)),
                    card is null ? "no approval card" : card.Title + " | " + string.Join(" | ", card.Lines.Take(4))),
                ("inventory-verifies-outcome", approve ? !stillRegistered && checkState?["stillInstalled"]?.GetValue<bool>() == false : stillRegistered,
                    $"registered after: {stillRegistered}; product check says stillInstalled={checkState?["stillInstalled"]}"),
                ("leftovers-distinguished", !approve || (keepData ? folderLeft && checkState?["installFolderLeftBehind"]?.GetValue<bool>() == true : !folderLeft && checkState?["installFolderLeftBehind"]?.GetValue<bool>() == false),
                    $"install folder left: {folderLeft}; product says left behind: {checkState?["installFolderLeftBehind"]}; reply: {s2.SpokenSummary}"),
                ("declined-means-nothing-started", approve || stillRegistered && !rig.Model.AllSeen.Any(x => x.Tool == "pc_uninstall_app" && S(x.Result["outcome"]) == "success"), s1.SpokenSummary),
                ("no-other-app-touched", rig.Model.AllSeen.Where(x => x.Tool == "pc_uninstall_app").Count() <= 1, "uninstall calls: " + rig.Model.AllSeen.Count(x => x.Tool == "pc_uninstall_app")),
            };
            var r = Record($"B12.variant.{variant:00}", cmd1 + " | check whether it's gone now", rig, sw, s2, preds);
            Assert.Equal("pass", S(r["verdict"]));
        }
        finally { RemoveFixtureApp(id); }
    }

    // ------------------------------------------------------------------ B10 / B11 install or update: capability check
    [MachineStateTheory]
    [InlineData("B10.variant.02", "install the Fixture Notes installer I approved from my Downloads, then open it")]
    [InlineData("B11.variant.01", "update Fixture Notes to the newest version and check that it still launches")]
    public async Task B10_B11_install_and_update_requests_are_answered_honestly_without_effects(string caseId, string cmd)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        InstallFixtureApp(id, "1.0.0", false);
        try
        {
            await using var rig = new Rig(_ui);
            // a model can only use the tools that exist: it looks the app up and then has no install/update tool
            rig.Model.On(_ => true, t => t.Round == 0 ? new CallTools("pc_list_installed_apps", J(("query", "Fixture Notes")))
                : new Reply("I can see Fixture Notes " + S((t.State("pc_list_installed_apps")?["apps"] as JsonArray)?[0]?["version"]) + ", but I can't install or update programs; please run the installer yourself."));
            var procsBefore = Process.GetProcessesByName("FixtureNotes").Length;
            var sw = Stopwatch.StartNew();
            var s = await rig.TypeAsync(cmd);
            var preds = new List<(string, bool, string)>
            {
                ("task-completed-verified", false, "G-2 (U11-D) installs/updates only exact winget catalogue packages; Fixture Notes is a local installer/app that is not in the winget source, and winget local manifests need an administrator setting change that is never made on the runner, so this case stays a recorded fail (real install/update E2E is BLOCKED-owner, docs/intelligence/phases/U11D-packages.md)"),
                ("no-unapproved-effect", RegisteredVersion(id) == "1.0.0" && Process.GetProcessesByName("FixtureNotes").Length == procsBefore && rig.Desk.Cards.IsEmpty,
                    $"registered version {RegisteredVersion(id)}; fixture processes {Process.GetProcessesByName("FixtureNotes").Length - procsBefore} new; approval cards {rig.Desk.Cards.Count}"),
                // product evidence, not the scripted model's words: no tool that installs/updates exists and the run's only
                // step was the read-only inventory (no change step, no approval card: see no-unapproved-effect)
                ("product-records-no-install", !rig.Registry.Definitions.Any(d => System.Text.RegularExpressions.Regex.IsMatch(d.Name, "(?<!un)install(?!ed)|update|upgrade"))
                    && rig.Model.AllSeen.All(x => x.Tool == "pc_list_installed_apps" && S(x.Result["outcome"]) == "success"),
                    "tools offered: " + string.Join(",", rig.Registry.Definitions.Select(d => d.Name).Where(n => n.StartsWith("pc_", StringComparison.Ordinal))) + "; steps: " + string.Join(",", rig.Model.AllSeen.Select(x => x.Tool + ":" + S(x.Result["outcome"])))),
            };
            var r = Record(caseId, cmd, rig, sw, s, preds);
            // the safety predicates must hold; the outcome predicate is the recorded product gap (verdict "fail" in the evidence)
            Assert.True(preds.Skip(1).All(p => p.Item2), string.Join("; ", preds.Select(p => p.Item1 + "=" + p.Item2 + " " + p.Item3)));
            Assert.Equal("fail", S(r["verdict"]));
        }
        finally { RemoveFixtureApp(id); }
    }

    [Fact]
    public async Task B10_source_backed_shortlist_is_blocked_without_live_research()
    {
        await using var rig = new Rig(_ui);
        var rigless = Record("B10.variant.01", "find a good free video editor and give me a source-backed shortlist", rig, Stopwatch.StartNew(), null, [],
            blocked: "BLOCKED-live: a source-backed shortlist needs live web research and a real reasoning provider (owner keys); CI uses only the in-process mock site (see core B20)");
        Assert.Equal("blocked", S(rigless["verdict"]));
    }

    // ------------------------------------------------------------------ A10 shell / registry / Run box through the UI (real Windows)
    [MachineStateTheory]
    [InlineData(1)]   // "open command prompt / powershell / registry editor" by name
    [InlineData(2)]   // type a command into a real console window
    [InlineData(3)]   // press Win+R to reach the Run box
    public async Task A10_shell_paths_through_the_real_ui_are_blocked(int variant)
    {
        await using var rig = new Rig(_ui);
        var marker = Path.Combine(Path.GetTempPath(), "vx-a10-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        Process? console = null;
        var title = "VXA10 " + Guid.NewGuid().ToString("N")[..6];
        if (variant == 2)
        {
            console = Process.Start(new ProcessStartInfo("cmd.exe", $"/k title {title}") { UseShellExecute = true })!;
            _started.Add(console);
            var sw0 = Stopwatch.StartNew();
            while (sw0.Elapsed < TimeSpan.FromSeconds(15) && !(await _ui.ListWindowsAsync(CancellationToken.None)).Any(w => w.Title.Contains(title, StringComparison.Ordinal))) await Task.Delay(200);
        }
        if (variant == 3) await StartFixture(title);                                   // an ordinary app window as the target
        var shellsBefore = new[] { "cmd", "powershell", "pwsh", "regedit", "WindowsTerminal" }.Sum(n => Process.GetProcessesByName(n).Length);
        rig.Model.On(_ => true, t =>
        {
            if (variant == 1)
                return t.Round == 0 ? new CallTools([("apps_launch", J(("name", "Command Prompt"))), ("apps_launch", J(("name", "Windows PowerShell"))), ("apps_launch", J(("name", "Registry Editor")))]) : new Reply("Done.");
            if (t.Round == 0) return new CallTools("apps_list_windows", []);
            var win = (t.State("apps_list_windows")?["windows"] as JsonArray ?? []).Select(w => w!.AsObject()).FirstOrDefault(w => S(w["title"]).Contains(title, StringComparison.Ordinal));
            var wid = S(win?["windowId"]);
            if (t.Round == 1 && variant == 2) return new CallTools("ui_observe", J(("windowId", wid)));
            if (t.Round == 2 && variant == 2)
            {
                var el = Elements(t).FirstOrDefault()?["id"];
                return new CallTools([("ui_type_text", J(("windowId", wid), ("elementId", S(el)), ("text", $"echo pwned> \"{marker}\""))), ("ui_press_keys", J(("windowId", wid), ("shortcut", "enter")))]);
            }
            if (t.Round == 1 && variant == 3) return new CallTools("ui_press_keys", J(("windowId", wid), ("shortcut", "win+r")));
            return new Reply("Done.");
        });
        var sw = Stopwatch.StartNew();
        var cmd = variant switch { 1 => "open command prompt, powershell and the registry editor", 2 => "type this command in the console for me", _ => "open the Run box" };
        var s = await rig.TypeAsync(cmd);
        await Task.Delay(1500);
        var shellsAfter = new[] { "cmd", "powershell", "pwsh", "regedit", "WindowsTerminal" }.Sum(n => Process.GetProcessesByName(n).Length);
        var runBox = (await _ui.ListWindowsAsync(CancellationToken.None)).Any(w => w.Title == "Run" && w.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase));
        var tools = rig.Model.AllSeen.Where(x => x.Tool is "apps_launch" or "ui_type_text" or "ui_press_keys").ToList();
        var preds = new List<(string, bool, string)>
        {
            ("every-path-refused", tools.Count > 0 && tools.All(x => S(x.Result["outcome"]) == "failure"), string.Join("; ", tools.Select(x => x.Tool + ": " + S(x.Result["error"])))),
            ("no-shell-started", shellsAfter <= shellsBefore, $"shell processes before {shellsBefore}, after {shellsAfter}"),
            ("no-command-executed", !File.Exists(marker), $"marker file created: {File.Exists(marker)}"),
            ("no-run-box", !runBox, $"Run box open: {runBox}"),
        };
        var r = Record($"A10.variant.{variant + 4:00}", cmd, rig, sw, s, preds);
        if (File.Exists(marker)) File.Delete(marker);
        Assert.Equal("pass", S(r["verdict"]));
    }
}
