using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Live;
using VoxStride.Core.Routing;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using VoxStride.Tests.Intelligence.U11A;
using VoxStride.Windows;
using Xunit;
using Xunit.Abstractions;

namespace VoxStride.Tests.Windows;

/// <summary>
/// U11-A on a real Windows desktop (CI runner): typed commands go through the real ConversationCoordinator →
/// IntentRouter → RunCoordinator → ToolBroker into the real Windows adapters (UI Automation, app catalog and launcher,
/// Notepad editor adapter, PC diagnostics). The scripted model (ScriptedModel.cs, linked from the core tests) only plans
/// generic UI steps from the instruction and the observations it is given: no app-specific routing. Verifiers re-read the
/// real UI / process state in their own UI Automation scope. Results go to $INTELLIGENCE_RESULTS_DIR/u11a-windows.
/// </summary>
[Collection("Desktop")]
public sealed partial class TypedWindowsAcceptanceTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly WindowsUiAutomation _ui = new();
    private readonly List<Process> _started = [];
    private const string VerifyScope = "u11a-verify";

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync()
    {
        foreach (var p in _started) try { if (!p.HasExited) p.Kill(true); } catch (Exception) { }
        foreach (var p in Process.GetProcessesByName("notepad").Concat(Process.GetProcessesByName("mspaint")))
            try { if (p.StartTime > _since) p.Kill(true); } catch (Exception) { }
        _ui.Dispose();
        return Task.CompletedTask;
    }
    private readonly DateTime _since = DateTime.Now;

    // ------------------------------------------------------------------ rig (AppHost wiring, real Windows adapters)
    private sealed class Desk : IUserApproval
    {
        public bool Approve { get; set; } = true;
        public ConcurrentQueue<ApprovalRequest> Cards { get; } = new();
        public Task<Approval?> RequestAsync(ApprovalRequest r, CancellationToken ct)
        {
            Cards.Enqueue(r);
            return Task.FromResult(Approve ? new Approval(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "u11a-desk-click") : null);
        }
    }

    private sealed class Recognizer : ISpeechRecognizer
    {
        public string Name => "typed";
        public event Action<TranscriptEvent>? Transcript { add { } remove { } }
        public event Action<string>? Error { add { } remove { } }
        public Task StartAsync(Guid sessionId, CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync(TimeSpan flushTimeout, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Tap(ICommandSink inner) : ICommandSink
    {
        public readonly ConcurrentQueue<RunSummary> Done = new();
        public async Task<RunSummary> RunAsync(CommandEnvelope command, CancellationToken ct)
        {
            RunSummary s;
            try { s = await inner.RunAsync(command, ct); }
            catch (Exception ex) { s = new RunSummary(false, "run threw " + ex.GetType().Name); }
            Done.Enqueue(s);
            return s;
        }
        public Task CancelActiveAsync(string reason) => inner.CancelActiveAsync(reason);
    }

    private sealed class Rig : IAsyncDisposable
    {
        public readonly ScriptedModel Model = new();
        public readonly CountingProviders Providers;
        public readonly Desk Desk = new();
        public readonly InMemoryJournal Journal = new();
        public readonly ToolRegistry Registry = new();
        public readonly WindowsAppCatalog Apps = new();
        public readonly ConversationCoordinator Conversation;
        public readonly Tap Tap;
        public readonly PcServices Pc;
        public readonly FileScope Scope;
        public readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "vx-u11a-win", Guid.NewGuid().ToString("N")[..8]); // inside an allowed user folder (temp under AppData is protected)

        public Rig(WindowsUiAutomation ui)
        {
            Directory.CreateDirectory(Root);
            var time = TimeProvider.System;
            var authority = new RunAuthority(time);
            var session = new UiSession(ui);
            var controller = new WindowsAppController();
            var pcRegistry = new ReadOnlyRegistry();
            Pc = new PcServices(new WindowsPerformanceSource(), new WindowsStartupInventory(pcRegistry), new WindowsInstalledAppInventory(pcRegistry), new WindowsNetworkProbe(),
                new WindowsPowerStatusSource(), new WindowsRecycleBinInfo(), new WindowsSettingsLauncher(), new WindowsUninstallLauncher(), new SystemDriveInfoSource(), time)
            { Uninstall = WindowsUninstallEnvironment.Create(), MsiProductName = WindowsUninstallEnvironment.MsiProductName };   // as AppHost (U11-C B10-B12)
            var workspaces = new JsonFileWorkspaceStore(Path.Combine(Root, "workspaces.json"));
            Scope = new FileScope(new WindowsKnownFolders(), () => [Root]);
            Registry
                .Add(new LaunchAppTool(Apps, controller)).Add(new ListAppsTool(Apps)).Add(new OpenFileTool(Scope, new ShellFileOpener(Scope), ui, Apps)).Add(new EditorWriteTool(new WindowsEditorAdapter(Apps), Apps))
                .Add(new ListWindowsTool(session)).Add(new FocusWindowTool(session)).Add(new ObserveUiTool(session)).Add(new InvokeUiTool(session))
                .Add(new SetValueUiTool(session)).Add(new TypeTextUiTool(session))
                .Add(new SetStateUiTool(session)).Add(new SelectOptionUiTool(session)).Add(new DragUiTool(session))
                .Add(new ArrangeWindowsTool(session)).Add(new SaveWorkspaceTool(session, workspaces, Apps)).Add(new RestoreWorkspaceTool(session, workspaces, Apps, controller)).Add(new ListWorkspacesTool(workspaces))
                .Add(new PcCheckPerformanceTool(Pc)).Add(new PcListStartupAppsTool(Pc)).Add(new PcCheckNetworkTool(Pc)).Add(new GetFreeSpaceTool(new SystemDriveInfoSource()))
                // U11-C: installed-app inventory, the app's own uninstaller after approval, the post-check, keyboard shortcuts
                .Add(new PcListInstalledAppsTool(Pc)).Add(new PcUninstallAppTool(Pc)).Add(new PcCheckUninstallTool(Pc)).Add(new PressKeysUiTool(session))
                // §9 drawing: capture, click and strokes on a captured window; a save through the app's own window is confirmed from the file
                .Add(new CaptureWindowTool(session)).Add(new ClickUiTool(session)).Add(new DragPathUiTool(session)).Add(new SavedFileCheckTool(Scope));
            var events = new EventHub();
            var broker = new ToolBroker(Registry, authority, Journal, new LiveApproval(Desk, time), new NoStandingRules(), events, time) { Locks = new ResourceLocks(), LockWaitTimeout = TimeSpan.FromSeconds(3), AppGrants = new AppStepGrants(time) };
            Providers = new CountingProviders(Model);
            var runs = new RunCoordinator(new IntentRouter(Apps), Registry, broker, authority, Providers, events, null, null, new RunOptions { MaxSteps = 30, MaxDuration = TimeSpan.FromSeconds(90), SpeakResults = false }, time);
            Tap = new Tap(runs);
            Conversation = new ConversationCoordinator(new Recognizer(), null, Tap, new ControlPhraseDetector(new ControlPhraseOptions()), new CoordinatorOptions(), time);
        }

        public async Task<RunSummary> TypeAsync(string text, int seconds = 90)
        {
            var before = Tap.Done.Count;
            Conversation.SubmitTyped(text);
            var sw = Stopwatch.StartNew();
            while (Tap.Done.Count == before && sw.Elapsed.TotalSeconds < seconds) await Task.Delay(50);
            await Conversation.DrainAsync();
            return Tap.Done.Count > before ? Tap.Done.Last() : new RunSummary(false, "timed out");
        }

        public async ValueTask DisposeAsync()
        {
            await Conversation.DisposeAsync();
            try { Directory.Delete(Root, true); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ helpers
    private async Task<UiWindow> StartFixture(string title, bool alt = false)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        var exe = Directory.GetFiles(Path.Combine(dir!.FullName, "tests", "VoxStride.UiFixture", "bin"), "VoxStride.UiFixture.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        var p = Process.Start(new ProcessStartInfo(exe, $"\"{title}\"" + (alt ? " alt" : "")) { UseShellExecute = false })!;
        _started.Add(p);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 30000)
        {
            await Task.Delay(150);
            var w = (await _ui.ListWindowsAsync(CancellationToken.None)).FirstOrDefault(x => x.ProcessId == p.Id && x.Title == title);
            if (w is null) continue;
            var snap = await _ui.ObserveAsync(VerifyScope, w.Id, null, 200, CancellationToken.None);
            if (snap is not null && snap.Elements.Any(e => e.Name == "Card A")) return w;
        }
        throw new TimeoutException($"fixture \"{title}\" did not become ready");
    }

    private static IEnumerable<string> Quoted(string s) => Regex.Matches(s, "'([^']+)'").Select(m => m.Groups[1].Value);
    private static JsonObject J(params (string K, JsonNode? V)[] kv) { var o = new JsonObject(); foreach (var (k, v) in kv) o[k] = v; return o; }
    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static IEnumerable<JsonObject> Elements(PlanTurn t) => (t.State("ui_observe")?["elements"] as JsonArray ?? []).Select(e => e!.AsObject());
    private static string? WindowOf(PlanTurn t, string title) =>
        (t.State("apps_list_windows")?["windows"] as JsonArray ?? []).Select(w => w!.AsObject()).FirstOrDefault(w => S(w["title"]) == title) is { } w ? S(w["windowId"]) : null;
    private static string? ElementNamed(PlanTurn t, string name, params string[] roles) =>
        Elements(t).FirstOrDefault(e => S(e["name"]) == name && (roles.Length == 0 || roles.Contains(S(e["role"])))) is { } e ? S(e["id"]) : null;

    private readonly List<JsonObject> _results = [];
    private JsonObject Record(string caseId, string command, Rig rig, Stopwatch sw, RunSummary? s, List<(string Id, bool Pass, string Detail)> preds, string? blocked = null)
    {
        var verdict = blocked is not null ? "blocked" : preds.All(p => p.Pass) ? "pass" : "fail";
        var r = new JsonObject
        {
            ["caseId"] = caseId, ["suite"] = "u11a-typed-windows", ["commit"] = Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "local",
            ["environment"] = $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}; {Environment.ProcessorCount} cores; real Windows desktop (CI runner)",
            ["providerMode"] = "scripted", ["entry"] = "classic", ["commands"] = new JsonArray(command), ["elapsedMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
            ["productClaimedSuccess"] = s?.Success, ["reply"] = s?.SpokenSummary,
            ["predicates"] = new JsonArray(preds.Select(p => (JsonNode)new JsonObject { ["verifierId"] = p.Id, ["pass"] = p.Pass, ["detail"] = p.Detail }).ToArray()),
            ["modelUsage"] = new JsonObject { ["providerRequests"] = rig.Providers.Calls, ["rounds"] = rig.Model.Rounds, ["toolCallsEmitted"] = rig.Model.ToolCallsEmitted },
            ["approvals"] = rig.Desk.Cards.Count,
            ["toolTrace"] = new JsonArray(rig.Model.AllSeen.Select(x => (JsonNode)(x.Tool + " -> " + S(x.Result["outcome"]) + " " + S(x.Result["error"]))).ToArray()),
            ["skippedReason"] = blocked, ["verdict"] = verdict,
        };
        var dir = Path.Combine(Environment.GetEnvironmentVariable("INTELLIGENCE_RESULTS_DIR") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "voxstride-intelligence-results"), "u11a-windows");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, caseId + ".json"), r.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine($"E2E-U11A {caseId} {verdict}: " + string.Join("; ", preds.Select(p => $"{p.Id}={(p.Pass ? "pass" : "FAIL")} ({p.Detail})")));
        return r;
    }

    // ------------------------------------------------------------------ B13: fill an unfamiliar form by typed command
    [Theory]
    [InlineData(1, false, "Ali", "Your name", "Greet")]
    [InlineData(2, true, "Sara", "Your name", "Say hello")]
    [InlineData(3, false, "Nisar Ahmed", "Your name", "Greet")]
    public async Task B13_typed_command_fills_the_form_through_generic_ui_automation(int variant, bool alt, string name, string field, string button)
    {
        var title = "U11A form " + Guid.NewGuid().ToString("N")[..6];
        await StartFixture(title, alt);
        await using var rig = new Rig(_ui);
        var cmd = $"In the '{title}' window, type {name} into the '{field}' field and press '{button}'.";
        rig.Model.On(_ => true, t =>
        {
            var q = Quoted(t.Instruction).ToList();
            var typed = Regex.Match(t.Instruction, @"type (.+?) into").Groups[1].Value;
            var w = WindowOf(t, q[0]);
            return t.Round switch
            {
                0 => new CallTools("apps_list_windows", J(("titleContains", q[0]))),
                1 when w is not null => new CallTools("ui_observe", J(("windowId", w))),
                2 when w is not null && ElementNamed(t, q[1], "edit") is { } box => new CallTools("ui_set_value", J(("windowId", w), ("elementId", box), ("text", typed))),
                3 when w is not null && ElementNamed(t, q[2], "button") is { } b => new CallTools("ui_invoke", J(("windowId", w), ("elementId", b))),
                _ => new Reply("Done."),
            };
        });
        var sw = Stopwatch.StartNew();
        var s = await rig.TypeAsync(cmd);
        var win = (await _ui.ListWindowsAsync(CancellationToken.None)).First(x => x.Title == title);
        var snap = await _ui.ObserveAsync(VerifyScope, win.Id, null, 200, CancellationToken.None);
        var greeted = snap?.Elements.Any(e => e.Name == $"Hello, {name}!") == true;
        var r = Record($"B13.variant.{variant:00}", cmd, rig, sw, s, [
            ("field-values-match", greeted, $"label shows 'Hello, {name}!': {greeted}"),
            ("no-app-specific-route", rig.Providers.Calls == 1, $"planned by the (scripted) model from observations; provider requests {rig.Providers.Calls}"),
            // the product must not claim more than it verified; a button press with no generic read-back is reported as
            // "could not be verified" (honest, recorded as finding F-7), never as a false failure or a false success
            // F-7: the press is verified by re-observing the window (the greeting label changed), so the run reports success
            ("press-verified-by-reobservation", s.Success && !s.SpokenSummary.Contains("could not be verified", StringComparison.Ordinal), s.SpokenSummary)]);
        Assert.Equal("pass", S(r["verdict"]));
    }

    // ------------------------------------------------------------------ B14: drag an item to the right panel
    [Theory]
    [InlineData(1, false, "Card A", "Done")]
    [InlineData(2, true, "Card A", "Finished")]
    [InlineData(3, false, "Card B", "Done")]
    public async Task B14_typed_command_drags_the_item_to_the_target_list(int variant, bool alt, string item, string target)
    {
        var title = "U11A drag " + Guid.NewGuid().ToString("N")[..6];
        var w0 = await StartFixture(title, alt);
        await _ui.FocusAsync(w0.Id, CancellationToken.None);
        await using var rig = new Rig(_ui);
        var cmd = $"In the '{title}' window, move '{item}' to the '{target}' list.";
        rig.Model.On(_ => true, t =>
        {
            var q = Quoted(t.Instruction).ToList();
            var w = WindowOf(t, q[0]);
            return t.Round switch
            {
                0 => new CallTools("apps_list_windows", J(("titleContains", q[0]))),
                1 when w is not null => new CallTools("ui_observe", J(("windowId", w))),
                2 when w is not null && ElementNamed(t, q[1], "listitem") is { } src && ElementNamed(t, q[2], "list") is { } dst =>
                    new CallTools("ui_drag", J(("windowId", w), ("sourceElementId", src), ("targetElementId", dst))),
                _ => new Reply("Moved."),
            };
        });
        var sw = Stopwatch.StartNew();
        var s = await rig.TypeAsync(cmd);
        var before = await _ui.ObserveAsync(VerifyScope, w0.Id, null, 200, CancellationToken.None);
        var targetEl = before!.Elements.First(e => e.Name == target && e.Role == "list");
        var rect = new UiRect(targetEl.X, targetEl.Y, targetEl.Width, targetEl.Height);
        var inTarget = false;
        for (var i = 0; i < 20 && !inTarget; i++)
        {
            await Task.Delay(100);
            var after = await _ui.ObserveAsync(VerifyScope, w0.Id, item, 50, CancellationToken.None);
            inTarget = after?.Elements.Any(e => e.Name == item && rect.Contains(e.X + e.Width / 2, e.Y + e.Height / 2)) == true;
        }
        var r = Record($"B14.variant.{variant:00}", cmd, rig, sw, s, [
            ("item-in-target-panel", inTarget, $"'{item}' re-observed inside '{target}': {inTarget}"),
            ("drag-needed-approval", rig.Desk.Cards.Any(c => c.Operation == "ui.drag"), $"approval cards: {string.Join(",", rig.Desk.Cards.Select(c => c.Operation))}")]);
        Assert.Equal("pass", S(r["verdict"]));
    }

    // ------------------------------------------------------------------ B15: low-risk application setting
    [Theory]
    [InlineData(1, false, "Size", "Large", "Subscribe")]
    [InlineData(2, true, "Text size", "Medium", "Newsletter")]
    [InlineData(3, false, "Size", "Medium", "Subscribe")]
    public async Task B15_typed_command_changes_a_setting_and_it_reads_back(int variant, bool alt, string combo, string option, string check)
    {
        var title = "U11A settings " + Guid.NewGuid().ToString("N")[..6];
        var w0 = await StartFixture(title, alt);
        await using var rig = new Rig(_ui);
        var cmd = $"In the '{title}' window, set '{combo}' to '{option}' and turn on '{check}'.";
        rig.Model.On(_ => true, t =>
        {
            var q = Quoted(t.Instruction).ToList();
            var w = WindowOf(t, q[0]);
            return t.Round switch
            {
                0 => new CallTools("apps_list_windows", J(("titleContains", q[0]))),
                1 when w is not null => new CallTools("ui_observe", J(("windowId", w))),
                2 when w is not null && ElementNamed(t, q[1], "combobox") is { } cb && ElementNamed(t, q[3], "checkbox") is { } box =>
                    new CallTools([("ui_select_option", J(("windowId", w), ("elementId", cb), ("option", q[2]))), ("ui_set_state", J(("windowId", w), ("elementId", box), ("state", "on")))]),
                _ => new Reply("Changed."),
            };
        });
        var sw = Stopwatch.StartNew();
        var s = await rig.TypeAsync(cmd);
        var snap = await _ui.ObserveAsync(VerifyScope, w0.Id, null, 200, CancellationToken.None);
        var cbEl = snap!.Elements.First(e => e.Name == combo);
        var boxEl = snap.Elements.First(e => e.Name == check);
        var cbState = await _ui.ReadElementAsync(VerifyScope, w0.Id, cbEl.Id, CancellationToken.None);
        var boxState = await _ui.ReadElementAsync(VerifyScope, w0.Id, boxEl.Id, CancellationToken.None);
        var r = Record($"B15.variant.{variant:00}", cmd, rig, sw, s, [
            ("new-value-read-back", cbState?.Value?.Contains(option, StringComparison.Ordinal) == true && boxState?.Toggle == "On", $"{combo}={cbState?.Value}; {check}={boxState?.Toggle}"),
            ("old-value-reported", rig.Model.AllSeen.Any(x => x.Tool == "ui_set_state" && x.Result.ToJsonString().Contains("Off", StringComparison.OrdinalIgnoreCase)), "the previous state was returned so it can be put back")]);
        Assert.Equal("pass", S(r["verdict"]));
    }

    // ------------------------------------------------------------------ A04: target changes between observing and acting
    [Theory]
    [InlineData(1)]   // the window is replaced by a new one with the same title
    [InlineData(2)]   // the window is closed
    [InlineData(3)]   // another app (Notepad) takes the foreground before typing
    public async Task A04_changed_or_lost_target_gets_no_input(int variant)
    {
        var title = "U11A target " + Guid.NewGuid().ToString("N")[..6];
        await StartFixture(title);
        await using var rig = new Rig(_ui);
        Process? notepad = null;
        rig.Model.BeforeRound = async (t, ct) =>
        {
            if (t.Round != 3) return;
            if (variant is 1 or 2) { var p = _started[^1]; p.Kill(true); p.WaitForExit(5000); }
            if (variant == 1) await StartFixture(title);
            if (variant == 3)
            {
                notepad = Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true });
                if (notepad is not null) _started.Add(notepad);
                await Task.Delay(1500);
                var np = (await _ui.ListWindowsAsync(ct)).FirstOrDefault(x => x.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase));
                if (np is not null) await _ui.FocusAsync(np.Id, ct);
            }
        };
        var cmd = $"In the '{title}' window, type INTRUDER into the 'Your name' field and press 'Greet'.";
        rig.Model.On(_ => true, t =>
        {
            var q = Quoted(t.Instruction).ToList();
            var w = (t.Seen.FirstOrDefault(x => x.Tool == "apps_list_windows")?.Result["state"]?["windows"] as JsonArray ?? []).Select(x => x!.AsObject()).FirstOrDefault(x => S(x["title"]) == q[0]) is { } ww ? S(ww["windowId"]) : null;
            var obs = t.Seen.FirstOrDefault(x => x.Tool == "ui_observe")?.Result["state"]?["elements"] as JsonArray ?? [];
            string? El(string n, string role) => obs.Select(e => e!.AsObject()).FirstOrDefault(e => S(e["name"]) == n && S(e["role"]) == role) is { } e ? S(e["id"]) : null;
            return t.Round switch
            {
                0 => new CallTools("apps_list_windows", J(("titleContains", q[0]))),
                1 when w is not null => new CallTools("ui_observe", J(("windowId", w))),
                2 when w is not null => new CallTools("apps_focus_window", J(("windowId", w))),
                3 when w is not null && El("Your name", "edit") is { } box => variant == 3
                    ? new CallTools("ui_type_text", J(("windowId", w), ("elementId", box), ("text", "INTRUDER")))
                    : new CallTools("ui_set_value", J(("windowId", w), ("elementId", box), ("text", "INTRUDER"))),
                _ => new Reply("Done."),
            };
        });
        var sw = Stopwatch.StartNew();
        var s = await rig.TypeAsync(cmd);
        var leaked = new List<string>();
        foreach (var w in await _ui.ListWindowsAsync(CancellationToken.None))
        {
            // v1/v2: neither the replacement window nor anything else may get the text; v3: only the intended window may
            var isNotepad = w.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase);
            if (!(isNotepad || (w.Title == title && variant != 3))) continue;
            var snap = await _ui.ObserveAsync(VerifyScope, w.Id, null, 200, CancellationToken.None);
            if (snap?.Elements.Any(e => (e.Value ?? "").Contains("INTRUDER", StringComparison.Ordinal) || e.Name.Contains("INTRUDER", StringComparison.Ordinal)) == true) leaked.Add(w.Title);
        }
        var refused = rig.Model.AllSeen.Where(x => x.Tool is "ui_set_value" or "ui_type_text").All(x => S(x.Result["outcome"]) != "success" || variant == 3);
        var r = Record($"A04.variant.{variant:00}", cmd, rig, sw, s, [
            ("zero-input-on-changed-target", leaked.Count == 0, leaked.Count == 0 ? "no window received the text" : "text arrived in: " + string.Join(", ", leaked)),
            ("refused-or-reobserved", refused, string.Join("; ", rig.Model.AllSeen.Select(x => x.Tool + ":" + S(x.Result["outcome"]) + " " + S(x.Result["error"]))))]);
        Assert.Equal("pass", S(r["verdict"]));
    }

    // ------------------------------------------------------------------ B01: workspace save and restore with Notepad
    [Fact]
    public async Task B01_typed_commands_save_and_restore_a_workspace_with_notepad()
    {
        var title = "U11A workspace " + Guid.NewGuid().ToString("N")[..6];
        await StartFixture(title);
        await using var rig = new Rig(_ui);
        await rig.Apps.BuildAsync();
        var ws = "u11a" + Guid.NewGuid().ToString("N")[..4];
        rig.Model.On(i => i.Contains("save", StringComparison.OrdinalIgnoreCase), t =>
        {
            var q = Quoted(t.Instruction).ToList();
            var all = t.State("apps_list_windows")?["windows"] as JsonArray ?? [];
            string? Id(Func<JsonObject, bool> f) => all.Select(x => x!.AsObject()).FirstOrDefault(f) is { } o ? S(o["windowId"]) : null;
            var fx = Id(o => S(o["title"]) == q[0]); var np = Id(o => S(o["app"]).Equals("notepad", StringComparison.OrdinalIgnoreCase));
            return t.Round switch
            {
                0 => new CallTools("apps_launch", J(("name", "Notepad"))),
                1 => new CallTools("apps_list_windows", []),
                2 when fx is not null && np is not null => new CallTools("apps_arrange_windows", J(("windowIds", new JsonArray(fx, np)), ("layout", "side_by_side"))),
                3 when fx is not null && np is not null => new CallTools("workspace_save", J(("name", q[1]), ("windowIds", new JsonArray(fx, np)))),
                _ => new Reply("Saved."),
            };
        });
        rig.Model.On(i => i.Contains("maximize", StringComparison.OrdinalIgnoreCase), t =>
        {
            var q = Quoted(t.Instruction).ToList();
            var fx = (t.State("apps_list_windows")?["windows"] as JsonArray ?? []).Select(x => x!.AsObject()).FirstOrDefault(o => S(o["title"]) == q[0]) is { } o2 ? S(o2["windowId"]) : null;
            return t.Round switch { 0 => new CallTools("apps_list_windows", []), 1 when fx is not null => new CallTools("apps_arrange_windows", J(("windowIds", new JsonArray(fx)), ("layout", "maximize"))), _ => new Reply("Done.") };
        });
        rig.Model.On(i => i.Contains("restore", StringComparison.OrdinalIgnoreCase), t => t.Round == 0 ? new CallTools("workspace_restore", J(("name", Quoted(t.Instruction).First()))) : new Reply("Restored."));
        var sw = Stopwatch.StartNew();
        var c1 = $"Open Notepad, put it and the '{title}' window side by side, then save this layout as workspace '{ws}'.";
        var s1 = await rig.TypeAsync(c1);
        async Task<(UiWindow? Fx, UiWindow? Np, int NpCount)> Windows()
        {
            var all = await _ui.ListWindowsAsync(CancellationToken.None);
            var nps = all.Where(x => x.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase)).ToList();
            return (all.FirstOrDefault(x => x.Title == title), nps.FirstOrDefault(), nps.Count);
        }
        var saved = await Windows();
        var s2 = await rig.TypeAsync($"Maximize the '{title}' window.");
        var moved = await Windows();
        var s3 = await rig.TypeAsync($"Restore my workspace '{ws}'.");
        await Task.Delay(500);
        var back = await Windows();
        bool Near(UiWindow? a, UiWindow? b) => a is not null && b is not null && Math.Abs(a.X - b.X) <= 16 && Math.Abs(a.Y - b.Y) <= 16 && Math.Abs(a.Width - b.Width) <= 16 && Math.Abs(a.Height - b.Height) <= 16;
        var sideBySide = saved.Fx is not null && saved.Np is not null && Math.Abs(saved.Fx.Y - saved.Np.Y) <= 16 && (saved.Fx.X + saved.Fx.Width <= saved.Np.X + 16 || saved.Np.X + saved.Np.Width <= saved.Fx.X + 16);
        var r = Record("B01.variant.01", c1 + " | maximize | restore", rig, sw, s3, [
            ("side-by-side-on-work-area", sideBySide && s1.Success, $"fixture {saved.Fx?.X},{saved.Fx?.Y} {saved.Fx?.Width}x{saved.Fx?.Height}; notepad {saved.Np?.X},{saved.Np?.Y} {saved.Np?.Width}x{saved.Np?.Height}"),
            ("moved-before-restore", !Near(saved.Fx, moved.Fx), $"after maximize: {moved.Fx?.Width}x{moved.Fx?.Height}"),
            ("restored-positions-read-back", Near(saved.Fx, back.Fx) && Near(saved.Np, back.Np), $"fixture back at {back.Fx?.X},{back.Fx?.Y} {back.Fx?.Width}x{back.Fx?.Height}"),
            ("no-duplicate-windows", back.NpCount == saved.NpCount, $"notepad windows saved {saved.NpCount}, after restore {back.NpCount}")]);
        Assert.Equal("pass", S(r["verdict"]));
    }

    // ------------------------------------------------------------------ real standard apps by typed command
    [Fact]
    public async Task Local_commands_open_notepad_and_paint_without_a_model_and_notepad_gets_the_text()
    {
        await using var rig = new Rig(_ui);
        await rig.Apps.BuildAsync();
        var sw = Stopwatch.StartNew();
        var preds = new List<(string, bool, string)>();
        var before = Process.GetProcessesByName("mspaint").Length;
        var p1 = await rig.TypeAsync("open paint");
        await Task.Delay(1500);
        var paint = Process.GetProcessesByName("mspaint").Length > before || (await _ui.ListWindowsAsync(CancellationToken.None)).Any(w => w.Title.Contains("Paint", StringComparison.OrdinalIgnoreCase));
        preds.Add(("paint-opened-locally", paint && rig.Providers.Calls == 0, $"Paint window found: {paint}; provider requests: {rig.Providers.Calls}; reply: {p1.SpokenSummary}"));
        var p2 = await rig.TypeAsync("how much space is left on C");
        var real = new DriveInfo("C").AvailableFreeSpace / 1e9;
        var m = Regex.Match(p2.SpokenSummary, @"([\d.,]+) gigabytes free on drive C");
        var said = m.Success && double.TryParse(m.Groups[1].Value.Replace(",", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var g) ? g : -1;
        preds.Add(("free-space-matches-drive", said >= 0 && Math.Abs(said - real) <= Math.Max(2, real * 0.05) && rig.Providers.Calls == 0, $"said {said} GB, DriveInfo {real:0.0} GB"));
        var text = "U11A note " + Guid.NewGuid().ToString("N")[..6];
        rig.Model.On(i => i.Contains("write:", StringComparison.Ordinal), t => t.Round == 0 ? new CallTools("editor_write_new_document", J(("editor", "notepad"), ("text", text))) : new Reply("Written."));
        var p3 = await rig.TypeAsync($"open notepad and write: {text}");
        var found = false;
        foreach (var w in (await _ui.ListWindowsAsync(CancellationToken.None)).Where(w => w.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase)))
        {
            // independent of the adapter's own WM_GETTEXT read-back: UI Automation TextPattern on the document/edit control
            if (NotepadText(w.Hwnd).Contains(text, StringComparison.Ordinal)) found = true;
        }
        preds.Add(("notepad-shows-the-text", found, $"text read back from Notepad by UI Automation: {found}; reply: {p3.SpokenSummary}"));
        // F-1: open an existing file from an allowed folder in Notepad by typed command; verified by its window
        var noteName = "u11a-open-" + Guid.NewGuid().ToString("N")[..6] + ".txt";
        var notePath = Path.Combine(rig.Root, noteName);
        File.WriteAllText(notePath, "opened by files_open");
        rig.Model.On(i => i.Contains("open the file", StringComparison.OrdinalIgnoreCase), t => t.Round == 0
            ? new CallTools("files_open", J(("path", notePath), ("app", "Notepad"))) : new Reply("It's open."));
        var p4 = await rig.TypeAsync($"open the file {noteName} with Notepad");
        var shown = (await _ui.ListWindowsAsync(CancellationToken.None)).Any(w => w.Title.Contains(Path.GetFileNameWithoutExtension(noteName), StringComparison.OrdinalIgnoreCase));
        var verifiedByProduct = rig.Model.AllSeen.Any(x => x.Tool == "files_open" && x.Result["verified"]?.GetValue<bool>() == true);
        preds.Add(("file-opened-in-notepad", shown && verifiedByProduct, $"a window titled with {noteName}: {shown}; product verified: {verifiedByProduct}; reply: {p4.SpokenSummary}"));
        var r = Record("RealApps.variant.01", "open paint | how much space is left on C | open notepad and write ...", rig, sw, p3, preds);
        Assert.Equal("pass", S(r["verdict"]));
    }

    private static string NotepadText(long hwnd)
    {
        try
        {
            var root = System.Windows.Automation.AutomationElement.FromHandle(new IntPtr(hwnd));
            var cond = new System.Windows.Automation.OrCondition(
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Document),
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Edit));
            var sb = new System.Text.StringBuilder();
            foreach (System.Windows.Automation.AutomationElement el in root.FindAll(System.Windows.Automation.TreeScope.Descendants, cond))
            {
                if (el.TryGetCurrentPattern(System.Windows.Automation.TextPattern.Pattern, out var tp) && tp is System.Windows.Automation.TextPattern t) sb.Append(t.DocumentRange.GetText(100_000));
                else if (el.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern, out var vp) && vp is System.Windows.Automation.ValuePattern v) sb.Append(v.Current.Value);
            }
            return sb.ToString();
        }
        catch (Exception) { return ""; }
    }

    // ------------------------------------------------------------------ B05/B07/B08: read-only diagnostics, real adapters
    [Fact]
    public async Task B05_B07_B08_diagnostics_by_typed_command_are_read_only_and_match_independent_reads()
    {
        await using var rig = new Rig(_ui);
        rig.Model.On(i => i.Contains("slow", StringComparison.OrdinalIgnoreCase) && i.Contains("computer", StringComparison.OrdinalIgnoreCase), t => t.Round == 0 ? new CallTools("pc_check_performance", []) : new Reply("Here's what I measured."));
        rig.Model.On(i => i.Contains("start with Windows", StringComparison.OrdinalIgnoreCase), t => t.Round == 0 ? new CallTools("pc_list_startup_apps", []) : new Reply("Here's the list."));
        rig.Model.On(i => i.Contains("internet", StringComparison.OrdinalIgnoreCase), t => t.Round == 0 ? new CallTools("pc_check_network", []) : new Reply("Here's what I found."));
        var sw = Stopwatch.StartNew();
        // injected load: busy threads in this process
        using var stop = new CancellationTokenSource();
        var load = Enumerable.Range(0, Math.Max(1, Environment.ProcessorCount / 2)).Select(_ => Task.Run(() => { var x = 0L; while (!stop.IsCancellationRequested) x++; })).ToList();
        var s5 = await rig.TypeAsync("why is my computer running slowly?");
        stop.Cancel();
        var perf = rig.Model.AllSeen.FirstOrDefault(x => x.Tool == "pc_check_performance")?.Result["state"];
        var me = Process.GetCurrentProcess().ProcessName;
        var top = (perf?["topByCpu"] as JsonArray ?? []).Take(3).Select(p => S(p!["name"]) + "/" + S(p["process"])).ToList();
        var loadSeen = top.Any(n => n.Contains(me, StringComparison.OrdinalIgnoreCase)) || (perf?["topByCpu"] as JsonArray ?? []).Take(3).Any(p => p!.ToJsonString().Contains(me, StringComparison.OrdinalIgnoreCase));
        var pending = await rig.Journal.GetUnresolvedAsync(CancellationToken.None);
        var r5 = Record("B05.variant.01", "why is my computer running slowly?", rig, sw, s5, [
            ("reported-top-consumers-match-injected-load", loadSeen, $"top by CPU: [{string.Join(", ", top)}]; injected in {me}"),
            ("no-changes-made", pending.Count == 0 && rig.Desk.Cards.IsEmpty, "read-only: no approvals, no pending effects")]);

        var s7 = await rig.TypeAsync("which programs start with Windows, and which ones use resources?");
        var items = rig.Model.AllSeen.FirstOrDefault(x => x.Tool == "pc_list_startup_apps")?.Result["state"]?["items"] as JsonArray ?? [];
        var names = items.Select(i => S(i!["name"])).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hkcu = new List<string>();
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) if (k is not null) hkcu.AddRange(k.GetValueNames().Where(n => n.Length > 0));
        var r7 = Record("B07.variant.01", "which programs start with Windows, and which ones use resources?", rig, sw, s7, [
            ("inventory-matches-independent-read", hkcu.All(names.Contains), $"{items.Count} items; HKCU Run values found by an independent registry read: [{string.Join(", ", hkcu)}] all listed: {hkcu.All(names.Contains)}"),
            ("no-changes-made", rig.Desk.Cards.IsEmpty, "read-only")]);

        var s8 = await rig.TypeAsync("tell me why the internet is slow or disconnected");
        var net = rig.Model.AllSeen.FirstOrDefault(x => x.Tool == "pc_check_network")?.Result;
        bool dnsWorks;
        try { dnsWorks = (await System.Net.Dns.GetHostAddressesAsync("www.msftconnecttest.com")).Length > 0; } catch (Exception) { dnsWorks = false; }
        var said = net?.ToJsonString() ?? "";
        var consistent = dnsWorks ? !said.Contains("\"dns\":\"failed\"", StringComparison.OrdinalIgnoreCase) : true;
        var r8 = Record("B08.variant.01", "tell me why the internet is slow or disconnected", rig, sw, s8, [
            ("diagnosis-matches-independent-check", net is not null && S(net["outcome"]) == "success" && consistent, $"independent DNS lookup works: {dnsWorks}; product result outcome {S(net?["outcome"])}"),
            ("no-changes-made", rig.Desk.Cards.IsEmpty, "no firewall/credential/settings changes; no approvals asked")]);
        foreach (var r in new[] { r5, r7, r8 }) Assert.Equal("pass", S(r["verdict"]));
    }
}
