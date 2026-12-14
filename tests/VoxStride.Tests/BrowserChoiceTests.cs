using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Policy;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// Owner correction phase 2026-12-02, P3: "use Chrome" kept running in Edge. The automation was hard-wired to Edge and no
/// tool could ask for another browser. These check that a named browser is used for the real work, that a missing one
/// is reported (never replaced by Edge), and that the choice holds for every step of the assignment.
/// </summary>
public sealed class BrowserChoiceTests : IDisposable
{
    /// <summary>A dedicated automation window that can switch browsers, like the Playwright controller.</summary>
    private sealed class SwitchingBrowser(params string[] installed) : IBrowserController, IWebAutomation, IBrowserSelector
    {
        public string ActiveBrowser { get; private set; } = BrowserChoice.Edge;
        public List<string> Opened { get; } = [];
        public bool Lie { get; set; }  // reports a different browser than it switched to (verification must catch it)
        public Task<BrowserSwitch> UseAsync(string browser, CancellationToken ct)
        {
            if (!installed.Contains(browser)) return Task.FromResult(new BrowserSwitch(false, browser, "browser_not_installed", $"{BrowserChoice.Display(browser)} isn't installed on this PC."));
            ActiveBrowser = Lie ? BrowserChoice.Edge : browser;
            return Task.FromResult(new BrowserSwitch(true, browser));
        }
        public Task<PageState> OpenUrlAsync(Uri url, CancellationToken ct) { Opened.Add($"{ActiveBrowser} {url.Host}"); return Task.FromResult(new PageState(url.ToString(), "Page")); }
        public Task<IReadOnlyList<VideoCard>> YouTubeSearchAsync(string query, CancellationToken ct) => Task.FromResult<IReadOnlyList<VideoCard>>([]);
        public Task<PlaybackState> OpenVideoAndVerifyAsync(VideoCard card, CancellationToken ct) => Task.FromResult(new PlaybackState(card.Href, card.Title, true, 1));
        public Task<(bool drafted, string readBack)> ChatGptDraftAsync(string prompt, CancellationToken ct) => Task.FromResult((true, prompt));
        public string Name => "VoxStride browser (" + BrowserChoice.Display(ActiveBrowser) + ")";
        public bool IsAvailable => true;
        public Task<WebObservation?> ObserveAsync(string? tabId, int maxElements, CancellationToken ct) => Task.FromResult<WebObservation?>(null);
        public Task<WebActionResult> NavigateAsync(string? tabId, Uri url, CancellationToken ct) { Opened.Add($"{ActiveBrowser} {url.Host}"); return Task.FromResult(new WebActionResult(true, Url: url.ToString(), Title: "Results", Verified: true)); }
        public Task<WebActionResult> ClickAsync(WebObservation o, string id, CancellationToken ct) => Task.FromResult(new WebActionResult(true));
        public Task<WebActionResult> FillAsync(WebObservation o, string id, string text, bool enter, CancellationToken ct) => Task.FromResult(new WebActionResult(true));
        public Task<WebActionResult> BackAsync(string? tabId, CancellationToken ct) => Task.FromResult(new WebActionResult(true));
    }

    private readonly Harness _h = new();
    private readonly SwitchingBrowser _browser;
    private readonly FakeWeb _extension = new("Your browser (extension)");
    private readonly WebSession _web;

    public BrowserChoiceTests() : this("msedge", "chrome") { }

    private BrowserChoiceTests(params string[] installed)
    {
        _browser = new SwitchingBrowser(installed);
        _web = new WebSession(_browser, () => _extension, new UserPermissions(), _h.Time);
        _h.Registry.Add(new BrowserOpenUrlTool(_browser, null, _web)).Add(new WebSearchTool(_web));
    }

    public void Dispose() => _h.Dispose();
    private Task<ToolResult> Call(string tool, JsonObject a) => _h.Call(_h.Mint(), tool, a);

    [Fact]
    public async Task ChromeIsUsedForTheActualWorkWhenAsked()
    {
        _extension.IsAvailable = false;
        var r = await Call("browser_open_url", new JsonObject { ["url"] = "https://www.bbc.com/", ["browser"] = "chrome" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Equal("chrome", r.ObservedState!["browser"]!.GetValue<string>());
        Assert.Equal("chrome www.bbc.com", Assert.Single(_browser.Opened));
    }

    [Fact]
    public async Task AMissingBrowserIsReportedNeverReplacedByEdge()
    {
        _extension.IsAvailable = false;
        var r = await Call("browser_open_url", new JsonObject { ["url"] = "https://www.bbc.com/", ["browser"] = "brave" });
        Assert.Equal("browser_not_installed", r.ErrorCode);
        Assert.Contains("did NOT use another browser", r.Message);
        Assert.Empty(_browser.Opened);                                   // nothing was opened in Edge instead
        Assert.Equal(BrowserChoice.Edge, _browser.ActiveBrowser);        // and nothing changed
    }

    [Fact]
    public async Task TheChoiceStaysForLaterSteps()
    {
        _extension.IsAvailable = false;
        await Call("browser_open_url", new JsonObject { ["url"] = "https://www.bbc.com/", ["browser"] = "chrome" });
        var s = await Call("browser_search", new JsonObject { ["query"] = "weather lahore" });
        Assert.Equal("chrome", s.ObservedState!["browser"]!.GetValue<string>());
        Assert.All(_browser.Opened, o => Assert.StartsWith("chrome", o));
    }

    [Fact]
    public async Task NamingABrowserBypassesTheExtensionsUnknownBrowser()
    {
        _extension.IsAvailable = true;                                   // the user's own browser is connected (Chrome or Edge, unknown)
        var r = await Call("browser_search", new JsonObject { ["query"] = "weather lahore", ["browser"] = "chrome" });
        Assert.Equal("chrome", r.ObservedState!["browser"]!.GetValue<string>());
        Assert.Empty(_extension.Calls);                                  // not silently run in whatever the extension is in
        Assert.True(ReferenceEquals(_browser, _web.Current));
    }

    [Fact]
    public async Task ABrowserThatDidNotActuallySwitchFailsVerification()
    {
        _extension.IsAvailable = false;
        _browser.Lie = true;
        var r = await Call("browser_open_url", new JsonObject { ["url"] = "https://www.bbc.com/", ["browser"] = "chrome" });
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.False(r.Verified);
    }

    [Theory] // external audit F-04: the page writes its own title, so these results must switch careful mode on
    [InlineData("browser_open_url", "url", "https://www.bbc.com/")]
    [InlineData("browser_search", "query", "weather lahore")]
    public async Task ResultsThatCarryAPageTitleAreMarkedUntrusted(string tool, string arg, string value)
    {
        _extension.IsAvailable = false;
        var r = await Call(tool, new JsonObject { [arg] = value });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.NotNull(r.ObservedState!["title"]);
        Assert.True(WebSafety.CarriesUntrustedContent(r));
    }

    private sealed class VideoBrowser(params VideoCard[] cards) : IBrowserController
    {
        public Task<PageState> OpenUrlAsync(Uri url, CancellationToken ct) => Task.FromResult(new PageState(url.ToString(), "Page"));
        public Task<IReadOnlyList<VideoCard>> YouTubeSearchAsync(string query, CancellationToken ct) => Task.FromResult<IReadOnlyList<VideoCard>>(cards);
        public Task<PlaybackState> OpenVideoAndVerifyAsync(VideoCard card, CancellationToken ct) => Task.FromResult(new PlaybackState(card.Href, card.Title, true, 1));
        public Task<(bool drafted, string readBack)> ChatGptDraftAsync(string prompt, CancellationToken ct) => Task.FromResult((true, prompt));
    }

    private static VideoCard Video(string id, double x) => new("Lofi mix " + id, $"https://www.youtube.com/watch?v={id}", x, 100, 300, 250, false, false);

    [Theory] // F-04: video titles are written by whoever uploaded the video, on the played result and on the list of choices
    [InlineData(1, ToolOutcome.Success)]
    [InlineData(3, ToolOutcome.Failure)]   // only two videos in the row: the tool answers with their titles instead
    public async Task YouTubeResultsAreMarkedUntrusted(int position, ToolOutcome expected)
    {
        _h.Registry.Add(new YouTubePlayTool(new VideoBrowser(Video("a1", 10), Video("b2", 330))));
        var r = await Call("browser_youtube_play", new JsonObject { ["query"] = "lofi", ["row"] = 1, ["position"] = position });
        Assert.Equal(expected, r.Outcome);
        Assert.True(WebSafety.CarriesUntrustedContent(r));
    }

    [Theory]
    [InlineData("Google Chrome", "chrome")]
    [InlineData("edge", "msedge")]
    [InlineData("Microsoft Edge", "msedge")]
    [InlineData("Brave", "brave")]
    [InlineData("netscape", null)]
    public void NamesNormalize(string said, string? id) => Assert.Equal(id, BrowserChoice.Normalize(said));

    [Fact]
    public void TheUsersBrowserIsAppliedToEveryStepOfTheAssignment()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("open the weather site in Google Chrome"));
        var def = new BrowserOpenUrlTool(_browser).Definition;
        var applied = ledger.Enforce(def, new JsonObject { ["url"] = "https://x.example/" }, out var none);
        Assert.Null(none);
        Assert.Equal("chrome", applied["browser"]!.GetValue<string>());
        ledger.Enforce(def, new JsonObject { ["url"] = "https://x.example/", ["browser"] = "edge" }, out var refused);
        Assert.Equal("wrong_browser", refused!.ErrorCode);
    }

    [Fact]
    public void ToolsWithoutABrowserAreLeftAlone()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("open the weather site in Chrome"));
        var args = new JsonObject { ["query"] = "x" };
        var same = ledger.Enforce(new ToolDefinition("files_x", "x", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }, RiskTier.Read, false), args, out var r);
        Assert.True(ReferenceEquals(args, same));
        Assert.Null(r);
    }
}
