using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Policy;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// The owner's live test of 2026-12-15 (04:08-04:16, Gemini Live) as a script: each case is a sentence the owner said
/// and the step the model then took, with what should have happened. Items 2-5 and 8 of that night's list; item 1 (the
/// words cover the whole task) is in <see cref="LiveCompanionTests"/>, item 7 (browser sandbox) in the Windows tests.
/// No real names, files or pages from the owner's PC: window titles and addresses are made up in the same shape.
/// </summary>
public sealed class LiveSessionScriptTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private static readonly Dictionary<string, (string Process, string Title)> Windows = new()
    {
        ["wa1-1100"] = ("Notepad", "*test notes - Notepad"),
        ["wa2-1200"] = ("ApplicationFrameHost", "Calculator"),
        ["wa3-1300"] = ("chrome", "Feed | LinkedIn - Google Chrome"),
        ["wa4-1400"] = ("WINWORD", "Report - Word"),
        ["wa5-1500"] = ("notepad++", "new 1 - Notepad++"),
        ["wa6-1600"] = ("chrome", "Notepad - Google Chrome"),   // a page that titles itself like an app
    };

    private CarefulExemptions Exemptions() => new(_h.Authority,
        (id, _) => Task.FromResult(Windows.TryGetValue(id, out var w) ? w : ((string, string)?)null), _h.Time);

    private RunAuthorization Said(string words)
    {
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], _h.Time.GetUtcNow(), InputMode.Live, "live:test", null);
        return _h.Authority.Mint(cmd, ["x"], TimeSpan.FromMinutes(10));
    }

    private static ToolRequest Req(string tool, string argsJson) => new(Guid.Empty, "s1", Guid.NewGuid().ToString(), 1, tool, JsonNode.Parse(argsJson)!.AsObject());

    // ---------------- item 2: careful mode asks only for harmful kinds of change ----------------

    [Fact] // a new tool that changes something can't slip through unclassified (it would be asked, but nobody decided)
    public void EveryToolThatChangesSomethingHasACarefulRule()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(VoxStride.Tests.Intelligence.Benchmark.RepoRoot, "docs", "final", "data", "inventory.json")));
        var missing = doc.RootElement.GetProperty("tools").EnumerateArray()
            .Where(t => t.GetProperty("mutates").GetBoolean())
            .Select(t => t.GetProperty("name").GetString()!)
            .Where(n => !CarefulPolicy.IsClassified(n)).ToList();
        Assert.Empty(missing);
    }

    [Theory]
    // what the owner said, then the step the model took; true = goes ahead in careful mode without a question
    [InlineData("Open calculator.", "apps_launch", """{"name":"Calculator"}""", true)]                                   // 04:14:19, was asked
    [InlineData("Notepad", "apps_launch", """{"name":"Notepad"}""", true)]                                               // 04:11:59, was asked
    [InlineData("You need to look my existing Chrome. And then go to the tab where it says feed LinkedIn.", "apps_focus_window", """{"windowId":"wa3-1300"}""", true)]   // 04:11:12, asked 12 times
    [InlineData("You need to look my existing Chrome. And then go to the tab where it says feed LinkedIn.", "ui_select_option", """{"windowId":"wa3-1300","elementId":"e4","option":"Feed | LinkedIn"}""", true)]   // switching tabs
    [InlineData("No, I want you to multiply on my calculator.", "ui_invoke", """{"windowId":"wa2-1200","elementId":"e7"}""", true)]                // 04:14:56, was asked
    [InlineData("Mhm. Open my Chrome browser tab LinkedIn tab.", "browser_open_url", """{"url":"https://www.linkedin.com/","browser":"chrome"}""", true)]   // 04:10:32, was asked
    [InlineData("Mhm. Open my Chrome browser tab LinkedIn tab.", "browser_search", """{"query":"LinkedIn"}""", true)]
    [InlineData("Okay, now you have to lock my PC.", "system_power", """{"action":"lock"}""", true)]                     // 04:15:59
    // still asked: send, submit, delete, close, install, typing into another app, an address the user didn't name, memory
    [InlineData("Close the Notepad.", "apps_close", """{"name":"Notepad"}""", false)]                                     // 04:12:45 (asked twice then: item 3)
    [InlineData("Mhm. Open my Chrome browser tab LinkedIn tab.", "browser_open_url", """{"url":"https://linkedin-login.example/"}""", false)]   // a look-alike
    [InlineData("Mhm. Open my Chrome browser tab LinkedIn tab.", "browser_search", """{"query":"LinkedIn password reset"}""", false)]
    [InlineData("No, I want you to multiply on my calculator.", "ui_type_text", """{"windowId":"wa4-1400","elementId":"e1","text":"x"}""", false)]   // another app
    [InlineData("Open Notepad and save the file with test notes.", "ui_type_text", """{"windowId":"wa6-1600","elementId":"e1","text":"x"}""", false)]   // a page titled "Notepad"
    [InlineData("Open Notepad and save the file with test notes.", "ui_type_text", """{"windowId":"wa5-1500","elementId":"e1","text":"x"}""", false)]   // Notepad++ is not Notepad
    [InlineData("Okay, now you have to lock my PC.", "system_power", """{"action":"shutdown"}""", false)]
    [InlineData("Remember that I like tea.", "memory_remember", """{"fact":"likes tea"}""", false)]
    [InlineData("delete those", "files_recycle", """{"manifestId":"m1"}""", false)]
    [InlineData("install VLC", "apps_install_package", """{"packageId":"VideoLAN.VLC"}""", false)]
    [InlineData("type it in Notepad and send", "dictation_type", """{"app":"Notepad","text":"hi","send":true}""", false)]
    [InlineData("Open Notepad and save the file with test notes.", "editor_write_new_document", """{"editor":"notepad","text":"test notes"}""", true)]   // 04:11:49, was asked
    [InlineData("Open calculator.", "some_future_tool", """{}""", false)]                                                // unlisted: asked
    public async Task CarefulModeAsksOnlyForHarmfulKindsOfChange(string words, string tool, string args, bool harmless)
    {
        var ok = await Exemptions().IsHarmlessAsync(Said(words), Req(tool, args), CancellationToken.None);
        Assert.Equal(harmless, ok);
    }

    [Theory] // owner fix 2026-12-15: only the site's own name counts, never a subdomain or a path
    [InlineData("open LinkedIn", "https://www.linkedin.com/feed/", true)]
    [InlineData("open LinkedIn", "https://linkedin.com/", true)]
    [InlineData("open linked in", "https://m.linkedin.com/", true)]
    [InlineData("open LinkedIn", "https://linkedin.evil.com/", false)]               // the subdomain is a look-alike
    [InlineData("open LinkedIn", "https://linkedin.com.evil.com/login", false)]
    [InlineData("open LinkedIn", "https://www.linkedin.evil.co.uk/", false)]
    [InlineData("open LinkedIn", "https://evil.com/linkedin", false)]                // a path names nothing
    [InlineData("open LinkedIn", "https://www.linkedin.co.uk/", true)]               // two-part country suffix
    [InlineData("open the BBC news", "https://www.bbc.co.uk/news", true)]
    [InlineData("open Daraz", "https://www.daraz.pk/", true)]                        // one-part country suffix
    [InlineData("open the HEC site", "https://hec.gov.pk/english/", true)]
    [InlineData("open HEC", "https://hec.evil.gov.pk.evil.com/", false)]
    [InlineData("open 192", "https://192.168.1.1/", false)]                          // an address has no site name
    public void OnlyTheSitesOwnNameCountsAsNamed(string words, string url, bool named) =>
        Assert.Equal(named, CarefulPolicy.UrlNamed(words, url));

    [Theory] // owner fix 2026-12-15: text typed into a browser goes into a web page, like browser_fill: asked
    [InlineData("ui_type_text", """{"windowId":"wa3-1300","elementId":"e1","text":"hello"}""", false)]
    [InlineData("ui_set_value", """{"windowId":"wa3-1300","elementId":"e1","text":"hello"}""", false)]
    [InlineData("dictation_type", """{"app":"Chrome","text":"hello"}""", false)]
    [InlineData("dictation_type", """{"app":"Google Chrome","text":"hello"}""", false)]
    [InlineData("ui_invoke", """{"windowId":"wa3-1300","elementId":"e2"}""", true)]                    // buttons: as before
    [InlineData("ui_press_keys", """{"windowId":"wa3-1300","shortcut":"ctrl+tab"}""", true)]           // keys: as before
    [InlineData("ui_select_option", """{"windowId":"wa3-1300","elementId":"e4","option":"Feed | LinkedIn"}""", true)]   // tabs: as before
    public async Task TypingTextIntoABrowserIsAskedEvenInTheNamedBrowser(string tool, string args, bool harmless)
    {
        var words = "You need to look my existing Chrome. And then go to the tab where it says feed LinkedIn.";
        Assert.Equal(harmless, await Exemptions().IsHarmlessAsync(Said(words), Req(tool, args), CancellationToken.None));
    }

    [Fact] // the same typing into an app that isn't a browser still goes ahead when the user named it
    public async Task TypingIntoANamedNonBrowserAppStillGoesAhead()
    {
        var ex = Exemptions();
        Assert.True(await ex.IsHarmlessAsync(Said("type hello in Notepad"), Req("ui_type_text", """{"windowId":"wa1-1100","elementId":"e1","text":"hello"}"""), CancellationToken.None));
        Assert.True(await ex.IsHarmlessAsync(Said("type hello in Notepad"), Req("dictation_type", """{"app":"Notepad","text":"hello"}"""), CancellationToken.None));
        // a browser the user had opened by name a moment ago is still a browser
        ex.OnStepCompleted(Said("open Chrome"), Req("apps_launch", """{"name":"Chrome"}"""), ToolResult.Ok(new JsonObject { ["processId"] = 1300 }, "Opened.", true), true);
        Assert.False(await ex.IsHarmlessAsync(Said("type hello there"), Req("ui_type_text", """{"windowId":"wa3-1300","elementId":"e1","text":"hello"}"""), CancellationToken.None));
    }

    [Fact] // 04:11:58 "Open a new tab." doesn't name Notepad, but the owner had it opened by name a moment before
    public async Task AnAppTheUserJustHadOpenedByNameCountsAsNamed()
    {
        var ex = Exemptions();
        var open = Said("Open Notepad and save the file with test notes.");
        ex.OnStepCompleted(open, Req("apps_launch", """{"name":"Notepad"}"""), ToolResult.Ok(new JsonObject { ["app"] = "Notepad", ["processId"] = 1100 }, "Opened Notepad.", true), true);
        var newTab = Req("ui_press_keys", """{"windowId":"wa1-1100","shortcut":"ctrl+t"}""");
        Assert.True(await ex.IsHarmlessAsync(Said("Open a new tab."), newTab, CancellationToken.None));
        // not for a different app, and not after the user moved on for a while
        Assert.False(await ex.IsHarmlessAsync(Said("Open a new tab."), Req("ui_press_keys", """{"windowId":"wa4-1400","shortcut":"ctrl+t"}"""), CancellationToken.None));
        _h.Time.Advance(CarefulExemptions.InUseFor + TimeSpan.FromMinutes(1));
        Assert.False(await ex.IsHarmlessAsync(Said("Open a new tab."), newTab, CancellationToken.None));
    }

    [Fact] // an app opened without the user's words (the model on its own) never becomes "theirs"
    public async Task AnAppOpenedWithoutTheUsersWordsDoesNotCount()
    {
        var ex = Exemptions();
        ex.OnStepCompleted(Said("(no user words heard)"), Req("apps_launch", """{"name":"Word"}"""), ToolResult.Ok(new JsonObject { ["processId"] = 1400 }, "Opened.", true), true);
        Assert.False(await ex.IsHarmlessAsync(Said("Open a new tab."), Req("ui_type_text", """{"windowId":"wa4-1400","elementId":"e1","text":"x"}"""), CancellationToken.None));
    }

    // ---------------- item 3: never ask twice for one action ----------------

    private sealed class Counting : IUserApproval
    {
        public List<ApprovalRequest> Asked { get; } = [];
        public Task<Approval?> RequestAsync(ApprovalRequest r, CancellationToken ct)
        {
            Asked.Add(r);
            return Task.FromResult<Approval?>(new Approval(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test"));
        }
    }

    /// <summary>A change with an approval card of its own (like "Close these 3 windows?").</summary>
    private sealed class CardTool(string name) : ToolBase
    {
        public int Runs;
        public override ToolDefinition Definition { get; } = new(name, "test", Schema.Object(), RiskTier.LowReversible, true);
        public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, name, "apps.close_match", "d-1", "Close these 3 windows?", ["Notepad: test notes"], RiskTier.Moderate)));
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) { Runs++; return ValueTask.FromResult(ToolResult.Ok(new JsonObject(), "Done.", true)); }
    }

    /// <summary>A change with no card of its own.</summary>
    private sealed class PlainTool(string name) : ToolBase
    {
        public int Runs;
        public override ToolDefinition Definition { get; } = new(name, "Does it. More text.", Schema.Object(), RiskTier.LowReversible, true);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) { Runs++; return ValueTask.FromResult(ToolResult.Ok(new JsonObject(), "Done.", true)); }
    }

    [Fact] // 04:12:45 "Close the Notepad.": "Working on it: Notepad. Shall I go ahead?" and then "Close these 3 windows?"
    public async Task InCarefulModeEachActionIsAskedOnceWithTheRightCard()
    {
        var close = new CardTool("apps_close");
        var remember = new PlainTool("memory_remember");
        var focus = new PlainTool("apps_focus_window");
        var registry = new ToolRegistry().Add(close).Add(remember).Add(focus);
        var asked = new Counting();
        var broker = new ToolBroker(registry, _h.Authority, new InMemoryJournal(), asked, new NoStandingRules(), new RecordingSink(), _h.Time)
        { CarefulExempt = Exemptions().IsHarmlessAsync };
        async Task<ToolResult> Run(string words, string tool) =>
            await broker.DispatchAsync(new ToolRequest(Guid.Empty, "s", Guid.NewGuid().ToString(), 1, tool, [], null, "Working on it. Shall I go ahead?"),
                _h.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], _h.Time.GetUtcNow(), InputMode.Live, null, null),
                    registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(5)), CancellationToken.None);

        await Run("Close the Notepad.", "apps_close");
        var card = Assert.Single(asked.Asked);                  // the tool's own card, once
        Assert.Equal("Close these 3 windows?", card.Title);
        Assert.True(card.AfterUntrusted);                       // never answered automatically (Full control, live auto-yes)
        Assert.Equal(1, close.Runs);

        asked.Asked.Clear();
        await Run("Remember that I like tea.", "memory_remember");
        var generic = Assert.Single(asked.Asked);               // no card of its own: the careful question, once
        Assert.Equal("Working on it. Shall I go ahead?", generic.Title);

        asked.Asked.Clear();
        await Run("You need to look my existing Chrome.", "apps_focus_window");
        Assert.Empty(asked.Asked);                              // harmless: not asked at all
        Assert.Equal(1, focus.Runs);
    }

    // ---------------- item 4: Calculator ----------------

    private static UiWindow Calc => new("wa2-1200", 0x12, 1200, DateTime.UtcNow, "Calculator", "ApplicationFrameHost", true, 0, 0, 320, 500);
    private static UiWindow Pad => new("wa1-1100", 0x11, 1100, DateTime.UtcNow, "notes - Notepad", "Notepad", true, 0, 0, 800, 600);

    [Theory] // 04:15:00 'Press "Clear" (button) in ApplicationFrameHost?' was asked as irreversible
    [InlineData("Clear")]
    [InlineData("Clear entry")]
    [InlineData("CE")]
    [InlineData("Seven")]
    [InlineData("Multiply by")]
    [InlineData("Equals")]
    [InlineData("Backspace")]
    public void CalculatorKeysAreNotIrreversible(string name)
    {
        Assert.False(UiSession.PressNeedsApproval("button", name, Calc));
        Assert.True(UiSession.PressNeedsApproval("button", name, Pad) || name is "Backspace");   // elsewhere unchanged
    }

    [Fact]
    public void CalculatorDoesNotExcuseSendOrDelete()
    {
        Assert.True(UiSession.PressNeedsApproval("button", "Delete history", Calc));
        Assert.True(UiSession.PressNeedsApproval("button", "Send", Calc));
    }

    [Theory]
    [InlineData("enter")]
    [InlineData("delete")]
    [InlineData("escape")]
    public void CalculatorEnterDeleteAndEscapeNeedNoYes(string key)
    {
        var k = KeyChord.Parse(key, 1, out _)!;
        Assert.Equal(KeyDecision.Allow, KeyPolicy.Evaluate(Calc, null, k));
        if (key != "escape") Assert.NotEqual(KeyDecision.Allow, KeyPolicy.Evaluate(Pad, null, k));   // elsewhere still asked
    }

    /// <summary>Calculator after an approval wait: its buttons were rebuilt, so the first press finds a stale element.</summary>
    private sealed class RebuildingCalculator : IUiAutomation
    {
        public bool Rebuilt;
        public List<string> Calls { get; } = [];
        private IReadOnlyList<UiElement> Elements => [
            new(Rebuilt ? "e21" : "e7", "button", "Clear", "clearButton", null, true, false, ["invoke"], 0, 0, 10, 10, 1),
            new(Rebuilt ? "e22" : "e8", "text", "Display is 0", "CalculatorResults", null, true, false, [], 0, 0, 10, 10, 1)];
        public Task<IReadOnlyList<UiWindow>> ListWindowsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UiWindow>>([Calc]);
        public Task<UiWindow?> GetWindowAsync(string id, CancellationToken ct) => Task.FromResult<UiWindow?>(id == Calc.Id ? Calc : null);
        public Task<UiActionResult> FocusAsync(string id, CancellationToken ct) => Task.FromResult(new UiActionResult(true));
        public Task<UiSnapshot?> ObserveAsync(string id, string? filter, int max, CancellationToken ct) =>
            Task.FromResult<UiSnapshot?>(new UiSnapshot(id, "Calculator", Elements, false, DateTimeOffset.UtcNow));
        public Task<UiActionResult> InvokeAsync(string w, string e, string a, CancellationToken ct)
        {
            Calls.Add($"{a} {e}");
            if (!Rebuilt && e == "e7") { Rebuilt = true; return Task.FromResult(new UiActionResult(false, "element_stale", "That control no longer belongs to the window. Observe again.")); }
            return Task.FromResult(new UiActionResult(true, Verified: true));
        }
        public Task<UiActionResult> SetValueAsync(string w, string e, string t, CancellationToken ct) => Task.FromResult(new UiActionResult(true));
        public Task<UiActionResult> TypeTextAsync(string w, string e, string t, CancellationToken ct) => Task.FromResult(new UiActionResult(true));
        public Task<UiCapture?> CaptureAsync(string id, CancellationToken ct) => Task.FromResult<UiCapture?>(null);
        public Task<UiActionResult> ClickAsync(string w, UiCapture c, int x, int y, CancellationToken ct) => Task.FromResult(new UiActionResult(true));
    }

    [Fact] // 04:15:04: after the yes, "That control no longer belongs to the window. Observe again." (element_stale)
    public async Task AControlRebuiltWhileWaitingIsFoundAgainAndPressed()
    {
        var ui = new RebuildingCalculator();
        var session = new UiSession(ui, new UserPermissions(), _h.Time);
        _h.Registry.Add(new ObserveUiTool(session)).Add(new InvokeUiTool(session));
        var auth = _h.Mint();
        await _h.Call(auth, "ui_observe", new JsonObject { ["windowId"] = Calc.Id });
        var r = await _h.Call(auth, "ui_invoke", new JsonObject { ["windowId"] = Calc.Id, ["elementId"] = "e7" });
        Assert.Null(r.ErrorCode);
        Assert.Equal(["invoke e7", "invoke e21"], ui.Calls.Where(c => c.StartsWith("invoke", StringComparison.Ordinal)));
        Assert.Empty(_h.Approvals.Requests);                    // and "Clear" needed no yes
    }

    // ---------------- item 5: "Close Notepad" ----------------

    private sealed class Desk : IDesktopSession
    {
        public List<OpenAppWindow> Open { get; } = [];
        public List<long> Closed { get; } = [];
        public IReadOnlyList<OpenAppWindow> OpenAppWindows() => Open.ToList();
        public Task<CloseOutcome> CloseAsync(OpenAppWindow w, TimeSpan wait, CancellationToken ct) { Closed.Add(w.Hwnd); Open.Remove(w); return Task.FromResult(CloseOutcome.Closed); }
        public string? Power(PowerAction action) => null;
    }

    [Theory] // 04:12:51 "Close the Notepad." closed both Notepad windows AND Notepad++ ("Closed Notepad.exe, Notepad++.")
    [InlineData("Notepad", new long[] { 1, 2 })]
    [InlineData("notepad", new long[] { 1, 2 })]
    [InlineData("Notepad++", new long[] { 3 })]
    public async Task CloseNotepadNeverClosesNotepadPlusPlus(string name, long[] expected)
    {
        var desk = new Desk();
        desk.Open.AddRange([
            new OpenAppWindow(1, 11, "Notepad", "Notepad.exe", "*test notes - Notepad"),   // Windows 11 Notepad describes itself as "Notepad.exe"
            new OpenAppWindow(2, 11, "Notepad", "Notepad.exe", "config.toml - Notepad"),
            new OpenAppWindow(3, 33, "notepad++", "Notepad++", "new 1 - Notepad++")]);
        _h.Registry.Add(new CloseAppTool(desk));
        var r = await _h.Call(_h.Mint(), "apps_close", new JsonObject { ["name"] = name });
        Assert.Null(r.ErrorCode);
        Assert.Equal(expected, desk.Closed.Order());
        Assert.Empty(_h.Approvals.Requests);                    // named exactly: no question
    }

    // ---------------- item 8: "my Chrome" means the user's own Chrome ----------------

    [Theory]
    [InlineData("Mhm. Open my Chrome browser tab LinkedIn tab.", true)]                                              // 04:10:14
    [InlineData("You need to look my existing Chrome. And then go to the tab where it says feed LinkedIn.", true)]   // 04:11:12
    [InlineData("Open the Chrome window. And LinkedIn.", false)]                                                     // 04:19:56: any Chrome
    [InlineData("Open a new tab.", false)]
    [InlineData("search the weather in my browser", true)]
    [InlineData("Open Chrome and search the weather", false)]
    public void MyChromeAndAnOpenTabMeanTheUsersOwnBrowser(string words, bool own) =>
        Assert.Equal(own, TaskRequirements.Extract(words).OwnBrowser);

    private static ToolDefinition OpenUrl => new BrowserOpenUrlTool(null!).Definition;

    [Fact] // 04:10:37 "automation window started in Google Chrome": a separate, empty Chrome instead of the owner's
    public void WithoutTheExtensionMyChromeIsRefusedWithHowToConnectIt()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("Mhm. Open my Chrome browser tab LinkedIn tab.")) { UserBrowserConnected = () => false };
        ledger.Enforce(OpenUrl, new JsonObject { ["url"] = "https://www.linkedin.com/", ["browser"] = "chrome" }, out var refusal);
        Assert.Equal("extension_not_connected", refusal!.ErrorCode);
        Assert.Contains("Load unpacked", refusal.Message);
        Assert.Contains("Use my browser", refusal.Message);
        ledger.Enforce(new ToolDefinition("browser_observe", "x", Schema.Object(), RiskTier.Read, false), [], out var observe);
        Assert.Equal("extension_not_connected", observe!.ErrorCode);                // nor reading VoxStride's own window instead
    }

    [Fact]
    public void WithTheExtensionMyChromeGoesThroughIt()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("Mhm. Open my Chrome browser tab LinkedIn tab.")) { UserBrowserConnected = () => true };
        var args = ledger.Enforce(OpenUrl, new JsonObject { ["url"] = "https://www.linkedin.com/", ["browser"] = "chrome" }, out var refusal);
        Assert.Null(refusal);
        Assert.Equal(BrowserChoice.Mine, args["browser"]!.GetValue<string>());
        ledger.Enforce(OpenUrl, new JsonObject { ["url"] = "https://www.linkedin.com/", ["browser"] = "edge" }, out var wrong);
        Assert.Equal("wrong_browser", wrong!.ErrorCode);
    }

    /// <summary>VoxStride's own window; records every attempt to start or switch it.</summary>
    private sealed class OwnWindow : IBrowserController, IWebAutomation, IBrowserSelector
    {
        public List<string> Started { get; } = [];
        public string ActiveBrowser => BrowserChoice.Edge;
        public Task<BrowserSwitch> UseAsync(string browser, CancellationToken ct) { Started.Add(browser); return Task.FromResult(new BrowserSwitch(true, browser)); }
        public Task<PageState> OpenUrlAsync(Uri url, CancellationToken ct) { Started.Add("open " + url.Host); return Task.FromResult(new PageState(url.ToString(), "Page")); }
        public Task<IReadOnlyList<VideoCard>> YouTubeSearchAsync(string query, CancellationToken ct) => Task.FromResult<IReadOnlyList<VideoCard>>([]);
        public Task<PlaybackState> OpenVideoAndVerifyAsync(VideoCard card, CancellationToken ct) => Task.FromResult(new PlaybackState(card.Href, card.Title, true, 1));
        public Task<(bool drafted, string readBack)> ChatGptDraftAsync(string prompt, CancellationToken ct) => Task.FromResult((true, prompt));
        public string Name => "VoxStride browser";
        public bool IsAvailable => true;
        public Task<WebObservation?> ObserveAsync(string? tabId, int maxElements, CancellationToken ct) => Task.FromResult<WebObservation?>(null);
        public Task<WebActionResult> NavigateAsync(string? tabId, Uri url, CancellationToken ct) { Started.Add("navigate " + url.Host); return Task.FromResult(new WebActionResult(true, Url: url.ToString())); }
        public Task<WebActionResult> ClickAsync(WebObservation o, string id, CancellationToken ct) => Task.FromResult(new WebActionResult(true));
        public Task<WebActionResult> FillAsync(WebObservation o, string id, string text, bool enter, CancellationToken ct) => Task.FromResult(new WebActionResult(true));
        public Task<WebActionResult> BackAsync(string? tabId, CancellationToken ct) => Task.FromResult(new WebActionResult(true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MineOpensInTheUsersBrowserOrNowhere(bool connected)
    {
        var own = new OwnWindow();
        var extension = new FakeWeb("Your browser (extension)") { IsAvailable = connected };
        var web = new WebSession(own, () => extension, new UserPermissions(), _h.Time) { PreferDedicated = true };
        _h.Registry.Add(new BrowserOpenUrlTool(own, null, web));
        var r = await _h.Call(_h.Mint(), "browser_open_url", new JsonObject { ["url"] = "https://www.linkedin.com/", ["browser"] = "mine" });
        Assert.Empty(own.Started);                              // VoxStride's own window is never started for "mine"
        if (connected)
        {
            Assert.Null(r.ErrorCode);
            Assert.Equal(BrowserChoice.Mine, r.ObservedState!["browser"]!.GetValue<string>());
            Assert.Contains(extension.Calls, c => c.Contains("linkedin", StringComparison.OrdinalIgnoreCase));
        }
        else Assert.Equal("extension_not_connected", r.ErrorCode);
    }
}
