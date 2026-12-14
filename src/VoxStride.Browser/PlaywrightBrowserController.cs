using System.Text.Json;
using Microsoft.Playwright;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

namespace VoxStride.Browser;

/// <summary>
/// Visible browser automation in a dedicated persistent profile (never the user's default profile), driving an installed
/// Chromium browser: Microsoft Edge by default, or the one the user names (P3, owner correction 2026-12-02): Google
/// Chrome, Brave, Vivaldi or Opera. Each browser has its own VoxStride profile folder. A browser that is missing or can't
/// be automated is reported, never replaced by another one. No cookies, storage or credentials are read. Page content is
/// treated as untrusted observation only. The user signs in manually when a site requires it.
/// </summary>
public sealed class PlaywrightBrowserController : IBrowserController, IWebAutomation, IBrowserSelector, IAsyncDisposable
{
    private readonly string _profileDir;
    private string _channel;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPlaywright? _pw;
    private IBrowserContext? _ctx;

    public PlaywrightBrowserController(string? profileDir = null, string channel = "msedge")
    {
        _profileDir = profileDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "BrowserProfile");
        _channel = BrowserChoice.Normalize(channel) ?? BrowserChoice.Edge;
    }

    public string ActiveBrowser => _channel;

    /// <summary>Edge keeps the original profile folder (its sign-ins stay); every other browser gets its own.</summary>
    private string ProfileFor(string browser) => browser == BrowserChoice.Edge ? _profileDir : _profileDir + "-" + browser;

    private static readonly Dictionary<string, string[]> Executables = new()
    {
        [BrowserChoice.Brave] = [@"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%ProgramFiles(x86)%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%LocalAppData%\BraveSoftware\Brave-Browser\Application\brave.exe"],
        [BrowserChoice.Vivaldi] = [@"%LocalAppData%\Vivaldi\Application\vivaldi.exe", @"%ProgramFiles%\Vivaldi\Application\vivaldi.exe"],
        [BrowserChoice.Opera] = [@"%LocalAppData%\Programs\Opera\opera.exe", @"%ProgramFiles%\Opera\opera.exe"],
    };

    private static string? FindExecutable(string browser) =>
        Executables.TryGetValue(browser, out var list) ? list.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists) : null;

    private async Task<IBrowserContext> LaunchAsync(IPlaywright pw, string browser)
    {
        var profile = ProfileFor(browser);
        Directory.CreateDirectory(profile);
        var options = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            // Playwright adds --no-sandbox unless this is set, and the browser then shows "You are using an unsupported
            // command-line flag: --no-sandbox" over every page (owner live test 2026-12-15). The sandbox is wanted anyway.
            ChromiumSandbox = true,
            ViewportSize = ViewportSize.NoViewport,
            Args = ["--start-maximized", "--autoplay-policy=no-user-gesture-required", "--no-first-run", "--no-default-browser-check"],
            AcceptDownloads = false,
        };
        if (browser is BrowserChoice.Edge or BrowserChoice.Chrome) options.Channel = browser;
        else options.ExecutablePath = FindExecutable(browser) ?? throw new FileNotFoundException(BrowserChoice.Display(browser) + " isn't installed");
        var ctx = await pw.Chromium.LaunchPersistentContextAsync(profile, options).ConfigureAwait(false);
        ctx.Close += (_, _) => { if (ReferenceEquals(_ctx, ctx)) _ctx = null; };
        Log.Info("browser", $"automation window started in {BrowserChoice.Display(browser)}");
        return ctx;
    }

    /// <summary>
    /// Diagnostics: the command line the automation browser runs with (read from its own version page), or null when no
    /// window is open. Used to check that no unsupported flag such as --no-sandbox is passed.
    /// </summary>
    public async Task<string?> BrowserCommandLineAsync(CancellationToken ct)
    {
        if (_ctx is not { } ctx) return null;
        var page = await ctx.NewPageAsync().ConfigureAwait(false);
        try
        {
            await page.GotoAsync((_channel == BrowserChoice.Edge ? "edge" : "chrome") + "://version").ConfigureAwait(false);
            return await page.InnerTextAsync("#command_line").ConfigureAwait(false);
        }
        finally { await page.CloseAsync().ConfigureAwait(false); }
    }

    /// <summary>
    /// Switches the automation window to <paramref name="browser"/>. The new browser starts first; only when it runs is the
    /// old window closed, so a failure leaves everything as it was. Never falls back to another browser.
    /// </summary>
    public async Task<BrowserSwitch> UseAsync(string browser, CancellationToken ct)
    {
        if (browser == BrowserChoice.Firefox)
            return new BrowserSwitch(false, browser, "browser_cannot_automate", "VoxStride can't work inside Firefox: its page automation works with Chromium browsers (Chrome, Edge, Brave, Vivaldi, Opera).");
        if (browser is not (BrowserChoice.Edge or BrowserChoice.Chrome) && FindExecutable(browser) is null)
            return new BrowserSwitch(false, browser, "browser_not_installed", $"{BrowserChoice.Display(browser)} isn't installed on this PC (I couldn't find it).");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (browser == _channel && _ctx is not null) return new BrowserSwitch(true, browser);
            _pw ??= await Playwright.CreateAsync().ConfigureAwait(false);
            IBrowserContext started;
            try { started = await LaunchAsync(_pw, browser).ConfigureAwait(false); }
            catch (Exception ex) when (ex is PlaywrightException or FileNotFoundException)
            {
                var missing = ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("isn't installed", StringComparison.OrdinalIgnoreCase)
                              || ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase);
                Log.Warn("browser", $"{browser} could not start: {ex.Message.Split('\n')[0]}");
                return new BrowserSwitch(false, browser, missing ? "browser_not_installed" : "browser_unavailable",
                    missing ? $"{BrowserChoice.Display(browser)} isn't installed on this PC." : $"{BrowserChoice.Display(browser)} didn't start for VoxStride (it may be updating or blocked).");
            }
            var old = _ctx;
            _ctx = started;
            _channel = browser;
            if (old is not null) { try { await old.CloseAsync().ConfigureAwait(false); } catch (PlaywrightException) { } }
            return new BrowserSwitch(true, browser);
        }
        finally { _gate.Release(); }
    }

    private async Task<IPage> PageAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ctx is null)
            {
                _pw ??= await Playwright.CreateAsync().ConfigureAwait(false);
                _ctx = await LaunchAsync(_pw, _channel).ConfigureAwait(false);
            }
            var page = _ctx.Pages.LastOrDefault(p => !p.IsClosed) ?? await _ctx.NewPageAsync().ConfigureAwait(false);
            await page.BringToFrontAsync().ConfigureAwait(false);
            return page;
        }
        catch (Exception ex) when (ex is PlaywrightException or FileNotFoundException)
        {
            _ctx = null;
            throw new InvalidOperationException($"Could not start the VoxStride browser window in {BrowserChoice.Display(_channel)}: " + ex.Message, ex);
        }
        finally { _gate.Release(); }
    }

    public async Task<PageState> OpenUrlAsync(Uri url, CancellationToken ct)
    {
        var page = await PageAsync(ct).ConfigureAwait(false);
        await page.GotoAsync(url.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 }).ConfigureAwait(false);
        return new PageState(page.Url, await page.TitleAsync().ConfigureAwait(false));
    }

    // Extracts only geometry, title, href and ad/shorts markers from rendered video cards.
    private const string CollectCardsJs = """
        () => {
          const out = [];
          const nodes = document.querySelectorAll('ytd-video-renderer, ytd-rich-item-renderer, ytd-grid-video-renderer, ytd-ad-slot-renderer, ytd-reel-item-renderer, ytm-shorts-lockup-view-model');
          for (const n of nodes) {
            const r = n.getBoundingClientRect();
            if (r.width < 50 || r.height < 50) continue;
            const style = getComputedStyle(n);
            if (style.display === 'none' || style.visibility === 'hidden') continue;
            const a = n.querySelector('a#video-title, a#video-title-link, a.yt-lockup-metadata-view-model__title, a[href*="/watch?v="], a[href*="/shorts/"]');
            const href = a ? a.href : '';
            const title = (a && (a.getAttribute('title') || a.textContent) || '').trim();
            const isAd = n.tagName.toLowerCase() === 'ytd-ad-slot-renderer' || !!n.querySelector('ytd-ad-slot-renderer, [class*="ad-badge"], ytd-display-ad-renderer, ytd-in-feed-ad-layout-renderer') || /[?&]adurl=|googleadservices/.test(href);
            const isShort = href.includes('/shorts/') || n.tagName.toLowerCase().includes('reel') || n.tagName.toLowerCase().includes('shorts');
            if (!href && !isAd) continue;
            out.push({ title, href, x: r.left + window.scrollX, y: r.top + window.scrollY, w: r.width, h: r.height, isAd, isShort, top: r.top });
          }
          return out.filter(c => c.top < window.innerHeight * 1.5);
        }
        """;

    public async Task<IReadOnlyList<VideoCard>> YouTubeSearchAsync(string query, CancellationToken ct)
    {
        var page = await PageAsync(ct).ConfigureAwait(false);
        var url = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query);
        await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 }).ConfigureAwait(false);
        await DismissConsentIfPresent(page).ConfigureAwait(false);
        await page.WaitForSelectorAsync("ytd-video-renderer, ytd-rich-item-renderer", new PageWaitForSelectorOptions { Timeout = 15000, State = WaitForSelectorState.Visible }).ConfigureAwait(false);
        await page.WaitForTimeoutAsync(400).ConfigureAwait(false); // let lazy thumbnails/layout settle
        var json = await page.EvaluateAsync<JsonElement>(CollectCardsJs).ConfigureAwait(false);
        return Parse(json);
    }

    internal static IReadOnlyList<VideoCard> Parse(JsonElement json)
    {
        var list = new List<VideoCard>();
        foreach (var c in json.EnumerateArray())
        {
            var href = c.GetProperty("href").GetString() ?? "";
            if (href.Length > 0 && !Uri.TryCreate(href, UriKind.Absolute, out _)) continue;
            if (href.Length > 0 && !new Uri(href).Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new VideoCard(c.GetProperty("title").GetString() ?? "", href, c.GetProperty("x").GetDouble(), c.GetProperty("y").GetDouble(),
                c.GetProperty("w").GetDouble(), c.GetProperty("h").GetDouble(), c.GetProperty("isAd").GetBoolean(), c.GetProperty("isShort").GetBoolean()));
        }
        return list;
    }

    public async Task<PlaybackState> OpenVideoAndVerifyAsync(VideoCard card, CancellationToken ct)
    {
        if (!Uri.TryCreate(card.Href, UriKind.Absolute, out var target) || !target.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Selected card does not link to YouTube.");
        var page = await PageAsync(ct).ConfigureAwait(false);
        await page.GotoAsync(target.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 }).ConfigureAwait(false);
        await page.WaitForSelectorAsync("video", new PageWaitForSelectorOptions { Timeout = 15000, State = WaitForSelectorState.Attached }).ConfigureAwait(false);
        var playing = false;
        double t = 0;
        for (var i = 0; i < 12 && !playing; i++)
        {
            await page.WaitForTimeoutAsync(500).ConfigureAwait(false);
            var st = await page.EvaluateAsync<JsonElement>("() => { const v = document.querySelector('video.html5-main-video') || document.querySelector('video'); if (!v) return {p:false,t:0,paused:true}; return {p: !v.paused && !v.ended && v.readyState > 2, t: v.currentTime, paused: v.paused}; }").ConfigureAwait(false);
            playing = st.GetProperty("p").GetBoolean() && st.GetProperty("t").GetDouble() > 0.2;
            t = st.GetProperty("t").GetDouble();
            if (i == 4 && st.GetProperty("paused").GetBoolean())
                await page.EvaluateAsync("() => { const v = document.querySelector('video.html5-main-video') || document.querySelector('video'); if (v && v.paused) v.play().catch(() => {}); }").ConfigureAwait(false);
        }
        var title = (await page.TitleAsync().ConfigureAwait(false)).Replace(" - YouTube", "", StringComparison.Ordinal);
        return new PlaybackState(page.Url, title, playing, t);
    }

    public async Task<(bool drafted, string readBack)> ChatGptDraftAsync(string prompt, CancellationToken ct)
    {
        var page = await PageAsync(ct).ConfigureAwait(false);
        await page.GotoAsync("https://chatgpt.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 }).ConfigureAwait(false);
        var input = page.Locator("#prompt-textarea, div[contenteditable='true'][id='prompt-textarea'], textarea[name='prompt-textarea']").First;
        try { await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 20000 }).ConfigureAwait(false); }
        catch (TimeoutException) { return (false, ""); }
        if (!new Uri(page.Url).Host.EndsWith("chatgpt.com", StringComparison.OrdinalIgnoreCase)) return (false, "");
        await input.ClickAsync().ConfigureAwait(false);
        await input.FillAsync(prompt).ConfigureAwait(false); // fills the box; never presses Enter or clicks Send
        var readBack = await input.InnerTextAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(readBack)) readBack = await input.InputValueAsync().ConfigureAwait(false);
        return (true, readBack);
    }

    private static async Task DismissConsentIfPresent(IPage page)
    {
        // Decline non-essential cookies when YouTube's consent dialog blocks results (privacy-preserving default).
        var reject = page.Locator("button[aria-label*='Reject'], tp-yt-paper-button[aria-label*='Reject']").First;
        try { if (await reject.IsVisibleAsync().ConfigureAwait(false)) await reject.ClickAsync(new LocatorClickOptions { Timeout = 3000 }).ConfigureAwait(false); }
        catch (Exception) { }
    }

    // ---------------- IWebAutomation (generic browsing) ----------------
    public string Name => "VoxStride browser (" + BrowserChoice.Display(_channel) + ")";
    public bool IsAvailable => true;

    public static readonly string PageScript = LoadScript();

    private static string LoadScript()
    {
        using var s = typeof(PlaywrightBrowserController).Assembly.GetManifestResourceStream("voxstride-page.js") ?? throw new InvalidOperationException("page script missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private IPage? Tab(string? tabId)
    {
        var pages = _ctx?.Pages.Where(p => !p.IsClosed).ToList();
        if (pages is null || pages.Count == 0) return null;
        if (tabId is { Length: > 1 } && tabId[0] == 'p' && int.TryParse(tabId[1..], out var i) && i >= 0 && i < pages.Count) return pages[i];
        return pages[^1];
    }

    private string TabIdOf(IPage page) => "p" + (_ctx?.Pages.Where(p => !p.IsClosed).ToList().IndexOf(page) ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string OriginOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : url;

    public async Task<WebObservation?> ObserveAsync(string? tabId, int maxElements, CancellationToken ct)
    {
        var page = Tab(tabId);
        if (page is null || page.Url.StartsWith("about:", StringComparison.Ordinal)) return null;
        await page.EvaluateAsync(PageScript).ConfigureAwait(false);
        var o = await page.EvaluateAsync<JsonElement>("m => window.__voxstride.observe(m)", maxElements).ConfigureAwait(false);
        var tab = TabIdOf(page);
        return NativeMessaging.ParseObservation(System.Text.Json.Nodes.JsonNode.Parse(o.GetRawText())!, tab, Name); // same parser as the extension bridge
    }

    private (IPage? Page, string? Nonce, WebActionResult? Error) Target(WebObservation obs)
    {
        var page = Tab(obs.TabId);
        if (page is null) return (null, null, new WebActionResult(false, "tab_gone", "That tab was closed."));
        if (OriginOf(page.Url) != obs.Origin) return (null, null, new WebActionResult(false, "origin_changed", $"The tab is now on {OriginOf(page.Url)}, not {obs.Origin}. Observe again."));
        // U3: the observation's own nonce, never "the tab's latest" (another run may have observed the tab since)
        if (obs.Nonce is not { } nonce) return (null, null, new WebActionResult(false, "observe_first", "Observe the page again."));
        return (page, nonce, null);
    }

    public async Task<WebActionResult> NavigateAsync(string? tabId, Uri url, CancellationToken ct)
    {
        var page = Tab(tabId) ?? await PageAsync(ct).ConfigureAwait(false);
        await page.BringToFrontAsync().ConfigureAwait(false);
        await page.GotoAsync(url.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 }).ConfigureAwait(false);
        return new WebActionResult(true, Url: page.Url, Title: await page.TitleAsync().ConfigureAwait(false), Verified: true);
    }

    public async Task<WebActionResult> ClickAsync(WebObservation obs, string elementId, CancellationToken ct)
    {
        var (page, nonce, err) = Target(obs);
        if (err is not null) return err;
        var loc = page!.Locator($"[data-voxstride~=\"{nonce}:{elementId}\"]");
        if (await loc.CountAsync().ConfigureAwait(false) == 0) return new WebActionResult(false, "element_gone", "That element is gone (the page changed). Observe again.");
        var before = page.Url;
        try { await loc.First.ClickAsync(new LocatorClickOptions { Timeout = 10000 }).ConfigureAwait(false); }
        catch (TimeoutException) { return new WebActionResult(false, "not_clickable", "That element couldn't be clicked (it may be covered or hidden)."); }
        // S-07: only a navigation is an observed effect. Navigation after a click is asynchronous, so wait (briefly) for
        // the URL to commit rather than reading it at once; a click that changed nothing visible to us is not "verified".
        var navigated = false;
        try
        {
            await page.WaitForURLAsync(u => u != before, new PageWaitForURLOptions { Timeout = 1000, WaitUntil = WaitUntilState.Commit }).ConfigureAwait(false);
            navigated = true;
        }
        catch (TimeoutException) { }
        try { await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded, new PageWaitForLoadStateOptions { Timeout = 5000 }).ConfigureAwait(false); } catch (TimeoutException) { }
        return new WebActionResult(true, Message: navigated ? "Opened " + await page.TitleAsync().ConfigureAwait(false) + "." : "Clicked.", Url: page.Url, Title: await page.TitleAsync().ConfigureAwait(false), Verified: navigated);
    }

    public async Task<WebActionResult> FillAsync(WebObservation obs, string elementId, string text, bool pressEnter, CancellationToken ct)
    {
        var (page, nonce, err) = Target(obs);
        if (err is not null) return err;
        var loc = page!.Locator($"[data-voxstride~=\"{nonce}:{elementId}\"]").First;
        if (await loc.CountAsync().ConfigureAwait(false) == 0) return new WebActionResult(false, "element_gone", "That field is gone (the page changed). Observe again.");
        if (await loc.GetAttributeAsync("type").ConfigureAwait(false) is "password") return new WebActionResult(false, "sensitive_field", "I never fill in password fields.");
        await loc.FillAsync(text, new LocatorFillOptions { Timeout = 10000 }).ConfigureAwait(false);
        string? value;
        try { value = await loc.InputValueAsync().ConfigureAwait(false); } catch (PlaywrightException) { value = await loc.TextContentAsync().ConfigureAwait(false); }
        if (pressEnter)
        {
            await loc.PressAsync("Enter").ConfigureAwait(false);
            try { await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded, new PageWaitForLoadStateOptions { Timeout = 8000 }).ConfigureAwait(false); } catch (TimeoutException) { }
        }
        return new WebActionResult(true, Url: page.Url, Title: await page.TitleAsync().ConfigureAwait(false), Value: value, Verified: value == text);
    }

    public async Task<WebActionResult> BackAsync(string? tabId, CancellationToken ct)
    {
        var page = Tab(tabId);
        if (page is null) return new WebActionResult(false, "no_page", "There's no page to go back from.");
        var before = page.Url;
        var r = await page.GoBackAsync(new PageGoBackOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 15000 }).ConfigureAwait(false);
        return r is null ? new WebActionResult(false, "no_history", "There's no previous page.") : new WebActionResult(true, Url: page.Url, Title: await page.TitleAsync().ConfigureAwait(false), Verified: page.Url != before);
    }

    /// <summary>Collects video cards from the current page exactly as YouTubeSearchAsync does (layout fixtures in tests).</summary>
    public async Task<IReadOnlyList<VideoCard>> CollectVideoCardsAsync(CancellationToken ct)
    {
        var page = Tab(null) ?? throw new InvalidOperationException("no page");
        var json = await page.EvaluateAsync<JsonElement>(CollectCardsJs).ConfigureAwait(false);
        return Parse(json);
    }

    /// <summary>Test hook: resizes the VoxStride browser viewport (responsive layout fixtures).</summary>
    public Task ResizeForTestAsync(int width, int height) => (Tab(null) ?? throw new InvalidOperationException("no page")).SetViewportSizeAsync(width, height);

    /// <summary>Test hook: opens a non-https URL (e.g. a local fixture server). The browser_open_url tool only allows public https.</summary>
    public async Task<WebActionResult> OpenForTestAsync(Uri url, CancellationToken ct) => await NavigateAsync(null, url, ct).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (_ctx is not null) { try { await _ctx.CloseAsync().ConfigureAwait(false); } catch (Exception) { } }
        _pw?.Dispose();
        _gate.Dispose();
    }
}
