using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// A form page that behaves like the real page script after U3: every observation gets a fresh nonce, and an action is
/// accepted only with the nonce of one of the tab's last four observations (as the extension does). It records which
/// nonce every action used, so a test can prove which observation an action came from.
/// </summary>
public sealed class NonceFormPage(FormPage page) : IWebAutomation
{
    public FormPage Page { get; } = page;
    public string Name => Page.Name;
    public bool IsAvailable => true;
    /// <summary>Nonces in the order the page issued them.</summary>
    public List<string> Issued { get; } = [];
    /// <summary>"fill b1 n0001", "click b6 n0004": action, element and the nonce it was resolved with.</summary>
    public List<string> Actions { get; } = [];

    public async Task<WebObservation?> ObserveAsync(string? tabId, int maxElements, CancellationToken ct)
    {
        var o = await Page.ObserveAsync(tabId, maxElements, ct);
        var nonce = "n" + (Issued.Count + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        Issued.Add(nonce);
        return o! with { Nonce = nonce };
    }

    private bool Known(WebObservation o) => o.Nonce is { } n && Issued.TakeLast(4).Contains(n);

    public Task<WebActionResult> ClickAsync(WebObservation o, string elementId, CancellationToken ct)
    {
        if (!Known(o)) return Task.FromResult(new WebActionResult(false, "element_gone"));
        Actions.Add($"click {elementId} {o.Nonce}");
        return Page.ClickAsync(o, elementId, ct);
    }

    public Task<WebActionResult> FillAsync(WebObservation o, string elementId, string text, bool pressEnter, CancellationToken ct)
    {
        if (!Known(o)) return Task.FromResult(new WebActionResult(false, "element_gone"));
        Actions.Add($"fill {elementId} {o.Nonce}");
        return Page.FillAsync(o, elementId, text, pressEnter, ct);
    }

    public Task<WebActionResult> NavigateAsync(string? tabId, Uri url, CancellationToken ct) => Page.NavigateAsync(tabId, url, ct);
    public Task<WebActionResult> BackAsync(string? tabId, CancellationToken ct) => Page.BackAsync(tabId, ct);
}

/// <summary>Regression tests for the independent review of the U3–U6 integration.</summary>
public sealed class IntegrationReviewTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly RunAuthority _taskAuthority;
    private readonly ElementScopes _scopes = new();
    private readonly NonceFormPage _web;

    public IntegrationReviewTests()
    {
        _taskAuthority = new RunAuthority(_h.Time) { Exclusive = false };
        var page = FormPage.Application();
        page.Elements.RemoveAll(e => e.Id == "b5");            // no ID-number field: a form VoxStride may submit with approval
        page.Values.Remove("b5");
        _web = new NonceFormPage(page);
        var session = new WebSession(_web, time: _h.Time) { Scopes = _scopes };
        _h.Registry.Add(new WebObserveTool(session)).Add(new WebFillFormTool(session)).Add(new WebSubmitFormTool(session));
        // background runs resolve to their own scope, as the task runner does (one scope per attempt)
        _scopes.UseBackgroundScopes(a => _taskAuthority.CommandOf(a.RunId) is not null ? "task:" + a.RunId.ToString("N") : null,
                                    a => _h.Authority.CommandOf(a.RunId) is not null);
    }

    public void Dispose() => _h.Dispose();

    private int _n;
    private Task<ToolResult> Run(ToolBroker broker, RunAuthorization auth, string tool, JsonObject args) =>
        broker.DispatchAsync(new ToolRequest(auth.RunId, "s" + ++_n, Guid.NewGuid().ToString("N"), 1, tool, args), auth, CancellationToken.None);

    private Task<ToolResult> Conversation(string tool, JsonObject args) => Run(_h.Broker, _h.Mint(), tool, args);

    private RunAuthorization TaskRun()
    {
        const string text = "background attempt";
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], _h.Time.GetUtcNow(), InputMode.Typed, null, null);
        return _taskAuthority.Mint(cmd, _h.Registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(10));
    }

    private ToolBroker TaskBroker() => new(_h.Registry, _taskAuthority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time);

    private static JsonObject Fields(params (string Id, string Text)[] f) =>
        new() { ["fields"] = new JsonArray(f.Select(x => (JsonNode)new JsonObject { ["elementId"] = x.Id, ["text"] = x.Text }).ToArray()) };

    // ---------------- 1: windows that come to the front take the foreground ----------------

    [Fact]
    public void Tools_that_bring_a_window_to_the_front_claim_the_foreground()
    {
        bool Foreground(string tool, JsonObject args) =>
            DesktopResources.ClaimsFor(tool, args, true).Any(c => c.Key == ResourceClaim.ForegroundInput && c.Access == ResourceAccess.Write);

        Assert.True(Foreground("browser_search", new JsonObject { ["query"] = "x" }));                        // navigates and raises VoxStride's browser
        Assert.True(Foreground("files_create_document", new JsonObject { ["format"] = "docx" }));             // opens by default
        Assert.True(Foreground("files_create_document", new JsonObject { ["format"] = "xlsx", ["open"] = true }));
        Assert.False(Foreground("files_create_document", new JsonObject { ["format"] = "docx", ["open"] = false }));
        Assert.False(Foreground("files_create_document", new JsonObject { ["format"] = "html" }));            // HTML is never opened (F-11)
        Assert.True(Foreground("mail_draft_open", []));
        Assert.True(Foreground("calendar_create_event", []));
        Assert.False(Foreground("calendar_create_event", new JsonObject { ["open"] = false }));
        // every other tool that launches, opens or focuses a window
        foreach (var t in new[] { "apps_launch", "apps_focus_window", "editor_write_new_document", "browser_open_url", "browser_youtube_play",
                                  "browser_chatgpt_draft", "workspace_restore", "apps_arrange_windows", "pc_open_settings_page", "pc_uninstall_app" })
            Assert.True(Foreground(t, []), t);
        // a created document still claims the user's files
        Assert.Contains(DesktopResources.ClaimsFor("files_create_document", new JsonObject { ["format"] = "docx" }, true), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Write);
    }

    // ---------------- 2: page script version and the change detector ----------------

    [Fact]
    public void The_merged_page_script_is_version_3_in_both_copies_and_the_extension_is_1_2_0()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        foreach (var path in new[] { Path.Combine(dir!.FullName, "src", "VoxStride.Browser", "Scripts", "voxstride-page.js"), Path.Combine(dir.FullName, "extension", "voxstride-page.js") })
        {
            var js = File.ReadAllText(path);
            Assert.Contains("window.__voxstride.version === 3) return;", js);
            Assert.Contains("window.__voxstride = { version: 3,", js);
            Assert.Contains("[data-voxstride~=", js);          // U3: several observations' tags per element
            Assert.Contains("formState: formState()", js);     // U4: change detector
            Assert.Contains("checked,", js);                   // U4: checkbox/radio state
        }
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.FullName, "extension", "manifest.json")))!;
        Assert.Equal("1.2.0", manifest["version"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_page_without_the_change_detector_is_handed_to_the_user_never_submitted()
    {
        _web.Page.FormState = null;                            // an older page script (or extension) that doesn't report it
        await Conversation("browser_observe", []);
        await Conversation("browser_fill_form", Fields(("b1", "Ayesha Khan")));
        await Conversation("browser_observe", []);
        _h.Approvals.Approve = true;
        var r = await Conversation("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal(WebSubmitFormTool.NoChangeDetector, r.ErrorCode);
        Assert.Empty(_h.Approvals.Requests);                   // refused before asking
        Assert.False(_web.Page.Submitted);
        Assert.DoesNotContain(_web.Actions, a => a.StartsWith("click", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_change_detector_that_disappears_after_approval_stops_the_submit()
    {
        await Conversation("browser_observe", []);
        var observed = 0;
        _web.Page.OnObserve = p => { if (++observed == 1) p.FormState = null; };   // the re-observation right before pressing
        _h.Approvals.Approve = true;
        var r = await Conversation("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.True(r.ErrorCode is not null, $"outcome={r.Outcome} msg={r.Message} observed={observed} issued={_web.Issued.Count} actions={string.Join(",", _web.Actions)}");
        Assert.Contains(r.ErrorCode, new[] { "form_changed", WebSubmitFormTool.NoChangeDetector });
        Assert.False(_web.Page.Submitted);
    }

    // ---------------- 3: migrated form tools use their own scope's observation and its nonce ----------------

    [Fact]
    public async Task Fill_acts_with_its_own_observations_nonce_even_after_a_task_observed_the_same_page()
    {
        await Conversation("browser_observe", []);                                             // conversation: n0001
        await Run(TaskBroker(), TaskRun(), "browser_observe", []);                             // task: n0002 (newer, same tab)
        var r = await Conversation("browser_fill_form", Fields(("b1", "Ayesha Khan"), ("b2", "ayesha@example.com")));
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Equal("fill b1 n0001,fill b2 n0001", string.Join(",", _web.Actions));
        Assert.Equal("Ayesha Khan", _web.Page.Values["b1"]);
    }

    [Fact]
    public async Task Submit_reobserves_and_presses_with_the_fresh_nonce()
    {
        await Conversation("browser_observe", []);                                             // n0001: the observation that is approved
        _h.Approvals.Approve = true;
        var r = await Conversation("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(_web.Page.Submitted);
        var click = Assert.Single(_web.Actions);
        Assert.Equal("click b6 n0002", click);                                                  // the re-observation's nonce, not n0001
        Assert.Equal(3, _web.Issued.Count);                                                     // approved, fresh before pressing, after
    }

    [Fact]
    public async Task A_task_can_never_use_the_conversations_observation_for_forms()
    {
        await Conversation("browser_observe", []);
        var task = TaskRun();
        var broker = TaskBroker();
        var fill = await Run(broker, task, "browser_fill_form", Fields(("b1", "Mallory")));
        Assert.Equal("observe_first", fill.ErrorCode);
        var submit = await Run(broker, task, "browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal("observe_first", submit.ErrorCode);
        Assert.Empty(_web.Actions);
        Assert.Empty(_h.Approvals.Requests);
        Assert.Equal("", _web.Page.Values["b1"]);
        Assert.False(_web.Page.Submitted);
        // and the tools stay conversation-only for background tasks regardless (U4)
        Assert.True(TaskRunner.NeverInTasks("browser_fill_form"));
        Assert.True(TaskRunner.NeverInTasks("browser_submit_form"));
    }

    // ---------------- 6: prompt wording matches the tools ----------------

    [Fact]
    public void The_prompt_describes_deletion_honestly_and_names_the_operator_tools()
    {
        var p = VoxStride.Core.Agent.RunCoordinator.SystemInstruction;
        Assert.DoesNotContain("There is no permanent delete", p);
        Assert.Contains("the only permanent deletion is temporary-file cleanup", p);
        foreach (var t in new[] { "ui_scroll", "ui_set_state", "ui_select_option", "ui_press_keys", "ui_drag", "apps_arrange_windows", "workspace_save", "workspace_restore", "workspace_list" })
            Assert.Contains(t, p);
    }
}
