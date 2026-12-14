using Microsoft.Playwright;
using VoxStride.Contracts;
using VoxStride.Core.Web;

namespace VoxStride.Browser;

/// <summary>
/// VoxStride's private page reader (U4). The browser never touches the network:
/// <list type="bullet">
/// <item>Every page, robots.txt and stylesheet is fetched by <see cref="HttpWebReader"/> through <c>SafeHttp</c>
/// (https only, every redirect hop checked before it is requested, connect-time public-address check against DNS
/// rebinding, no cookies, proxy or credentials).</item>
/// <item>A headless Microsoft Edge then renders that HTML OFFLINE in a fresh context per page, with JavaScript disabled:
/// the main document and stylesheets are served from what was already fetched, every other request (scripts, images,
/// frames, fetch/XHR, fonts, media) is aborted. Page scripts never run, so they can't reach the local network or
/// anything else.</item>
/// <item>Rendering only marks elements people can't see (computed style, off-screen, tiny text) so the Core reader drops
/// them. If rendering fails, the fetched HTML is used as is (inline-style hidden detection only).</item>
/// </list>
/// Content that only appears when a page's scripts run is therefore not read (the user can open the page in the browser).
/// </summary>
public sealed class PlaywrightWebReader(HttpWebReader fetcher, string channel = "msedge") : IWebReader, IAsyncDisposable
{
    public const int MaxStylesheets = 20;
    private readonly SemaphoreSlim _start = new(1, 1);
    private readonly SemaphoreSlim _pages = new(3, 3);
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private bool _renderFailed;
    private int _aborted;

    public string Name => fetcher.Name;
    public bool IsAvailable => true; // fetching works without the browser; rendering is best effort

    /// <summary>Requests the renderer refused (everything except the fetched page and its stylesheets).</summary>
    public int AbortedRequests => Volatile.Read(ref _aborted);

    private const string MarkHiddenJs = """
        () => {
          let n = 0;
          for (const el of (document.body ? document.body.querySelectorAll('*') : [])) {
            if (++n > 30000) break;
            const s = getComputedStyle(el);
            if (s.display === 'none' || s.visibility === 'hidden' || s.visibility === 'collapse' || Number(s.opacity) < 0.05 || parseFloat(s.fontSize) < 2) { el.setAttribute('data-vs-hidden', ''); continue; }
            if (el.children.length === 0 && (el.textContent || '').trim()) {
              const r = el.getBoundingClientRect();
              if (r.right < -50 || r.bottom < -50 || (s.overflow === 'hidden' && (r.width < 2 || r.height < 2))) el.setAttribute('data-vs-hidden', '');
            }
          }
          return n;
        }
        """;

    private async Task<IBrowser> BrowserAsync(CancellationToken ct)
    {
        if (_browser is { IsConnected: true } b) return b;
        await _start.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_browser is { IsConnected: true } b2) return b2;
            _pw ??= await Playwright.CreateAsync().ConfigureAwait(false);
            _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Channel = channel,
                Headless = true,
                ChromiumSandbox = true,   // no --no-sandbox (owner live test 2026-12-15): the reader renders untrusted pages
                Args = ["--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync", "--mute-audio", "--disable-background-networking"],
            }).ConfigureAwait(false);
            return _browser;
        }
        finally { _start.Release(); }
    }

    public async Task<WebReadResult> ReadAsync(WebReadRequest request, CancellationToken ct)
    {
        var r = await fetcher.ReadAsync(request, ct).ConfigureAwait(false);
        if (!r.Ok || r.Html.Length == 0 || r.ContentType == "text/plain" || _renderFailed) return r;
        try { return r with { Html = await RenderAsync(r.FinalUrl, r.Html, ct).ConfigureAwait(false) }; }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or InvalidOperationException)
        {
            Log.Warn("web", "private reader: rendering for hidden-text detection failed; using the page as served", ex);
            if (_browser is null) _renderFailed = true; // Edge couldn't start: don't retry for every page this session
            return r;
        }
    }

    /// <summary>Renders already-fetched HTML offline (no scripts, no network) and returns it with hidden elements marked.</summary>
    public async Task<string> RenderAsync(string url, string html, CancellationToken ct)
    {
        var browser = await BrowserAsync(ct).ConfigureAwait(false);
        await _pages.WaitAsync(ct).ConfigureAwait(false);
        IBrowserContext? ctx = null;
        try
        {
            // a fresh context per page: nothing (cookies, storage, cache) carries over between reads
            ctx = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                JavaScriptEnabled = false,
                AcceptDownloads = false,
                ServiceWorkers = ServiceWorkerPolicy.Block,
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            }).ConfigureAwait(false);
            var styles = 0;
            await ctx.RouteAsync("**/*", async route =>
            {
                var req = route.Request;
                if (req.IsNavigationRequest && req.Frame.ParentFrame is null && SameAddress(req.Url, url))
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "text/html; charset=utf-8", Body = html }).ConfigureAwait(false);
                else if (req.ResourceType == "stylesheet" && Interlocked.Increment(ref styles) <= MaxStylesheets && Uri.TryCreate(req.Url, UriKind.Absolute, out var cssUrl)
                         && await fetcher.FetchStylesheetAsync(cssUrl, ct).ConfigureAwait(false) is { } css)
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "text/css", Body = css }).ConfigureAwait(false);
                else
                {
                    Interlocked.Increment(ref _aborted);
                    await route.AbortAsync("blockedbyclient").ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
            var page = await ctx.NewPageAsync().ConfigureAwait(false);
            await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.Load, Timeout = 10000 }).ConfigureAwait(false);
            await page.EvaluateAsync<int>(MarkHiddenJs).ConfigureAwait(false);
            return await page.ContentAsync().ConfigureAwait(false);
        }
        finally
        {
            if (ctx is not null) { try { await ctx.CloseAsync().ConfigureAwait(false); } catch (PlaywrightException) { } }
            _pages.Release();
        }
    }

    private static bool SameAddress(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) && x.GetLeftPart(UriPartial.Query) == y.GetLeftPart(UriPartial.Query);

    public Task<(int Status, string? Text)> FetchRobotsAsync(Uri origin, CancellationToken ct) => fetcher.FetchRobotsAsync(origin, ct);

    public async ValueTask DisposeAsync()
    {
        try { if (_browser is not null) await _browser.CloseAsync().ConfigureAwait(false); } catch (PlaywrightException) { }
        _pw?.Dispose();
        _start.Dispose();
        _pages.Dispose();
    }
}
