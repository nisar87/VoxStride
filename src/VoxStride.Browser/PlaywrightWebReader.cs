using System.Collections.Concurrent;
using System.Net;
using Microsoft.Playwright;
using VoxStride.Contracts;
using VoxStride.Core.Policy;
using VoxStride.Core.Web;

namespace VoxStride.Browser;

/// <summary>
/// VoxStride's private page reader (U4): a separate, headless Microsoft Edge with a fresh in-memory context — no user
/// profile, cookies, sign-ins, extensions, service workers or downloads — so research never touches the user's visible
/// browser or accounts and nothing appears on screen. Every request is filtered: https only, no IP literals or local
/// network names, and the host must resolve to public internet addresses only. Media and fonts are not loaded.
/// Elements hidden from people (computed style, off-screen, tiny text) are marked so the Core reader drops them.
/// Page content is untrusted data; this class only fetches, it never interprets.
/// </summary>
public sealed class PlaywrightWebReader(UserPermissions? permissions = null, string channel = "msedge") : IWebReader, IAsyncDisposable
{
    private readonly SemaphoreSlim _start = new(1, 1);
    private readonly SemaphoreSlim _pages = new(3, 3);
    private readonly ConcurrentDictionary<string, (bool Public, DateTimeOffset At)> _dns = new(StringComparer.OrdinalIgnoreCase);
    private readonly UserPermissions _permissions = permissions ?? UserPermissions.Default;
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _ctx;
    private bool _failed;

    public string Name => "VoxStride private reader";
    public bool IsAvailable => !_failed;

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
        }
        """;

    private async Task<IBrowserContext> ContextAsync(CancellationToken ct)
    {
        if (_ctx is { } existing) return existing;
        await _start.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ctx is not null) return _ctx;
            _pw ??= await Playwright.CreateAsync().ConfigureAwait(false);
            _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Channel = channel,
                Headless = true,
                Args = ["--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync", "--mute-audio"],
            }).ConfigureAwait(false);
            _browser.Disconnected += (_, _) => { _ctx = null; _browser = null; };
            var ctx = await _browser.NewContextAsync(new BrowserNewContextOptions
            {
                AcceptDownloads = false,
                JavaScriptEnabled = true,          // many pages render their content with scripts; they run in this isolated, cookie-less context only
                ServiceWorkers = ServiceWorkerPolicy.Block,
                Locale = "en-US",
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            }).ConfigureAwait(false);
            await ctx.RouteAsync("**/*", FilterAsync).ConfigureAwait(false);
            _ctx = ctx;
            return ctx;
        }
        catch (PlaywrightException ex)
        {
            _failed = true;
            throw new InvalidOperationException("Could not start the private page reader (Microsoft Edge is required): " + ex.Message, ex);
        }
        finally { _start.Release(); }
    }

    /// <summary>Every request the page makes passes here. Redirect hops are not routed by Playwright: Core re-checks them and discards the page.</summary>
    private async Task FilterAsync(IRoute route)
    {
        var req = route.Request;
        if (!Uri.TryCreate(req.Url, UriKind.Absolute, out var u)) { await route.AbortAsync("blockedbyclient").ConfigureAwait(false); return; }
        if (u.Scheme is "data" or "blob") { await route.ContinueAsync().ConfigureAwait(false); return; }
        if (req.ResourceType is "media" or "font" or "websocket" or "eventsource" or "manifest") { await route.AbortAsync("blockedbyclient").ConfigureAwait(false); return; }
        // the top-level page obeys the user's blocked sites too; embedded resources only need to be public https
        var mainNav = req.IsNavigationRequest && req.Frame.ParentFrame is null;
        var check = WebUrlPolicy.Check(u, mainNav ? _permissions : UserPermissions.Default, modelSupplied: false);
        if (check is not null || !await PublicAsync(u.IdnHost).ConfigureAwait(false))
        {
            Log.Debug("web", $"reader blocked a request to {u.Host} ({check?.Code ?? "non-public address"})");
            await route.AbortAsync("blockedbyclient").ConfigureAwait(false);
            return;
        }
        await route.ContinueAsync().ConfigureAwait(false);
    }

    private async Task<bool> PublicAsync(string host)
    {
        if (_dns.TryGetValue(host, out var c) && DateTimeOffset.UtcNow - c.At < TimeSpan.FromMinutes(5)) return c.Public;
        bool ok;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            ok = addresses.Length > 0 && addresses.All(IpRanges.IsPublic);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException or ArgumentException) { ok = false; }
        _dns[host] = (ok, DateTimeOffset.UtcNow);
        return ok;
    }

    public async Task<WebReadResult> ReadAsync(WebReadRequest request, CancellationToken ct)
    {
        var url = request.Url.AbsoluteUri;
        IBrowserContext ctx;
        try { ctx = await ContextAsync(ct).ConfigureAwait(false); }
        catch (InvalidOperationException ex) { return new WebReadResult(false, "reader_unavailable", ex.Message, url, 0, "", "", false, []); }
        await _pages.WaitAsync(ct).ConfigureAwait(false);
        IPage? page = null;
        try
        {
            var opened = await ctx.NewPageAsync().ConfigureAwait(false);
            page = opened;
            using var reg = ct.Register(() => { try { _ = opened.CloseAsync(); } catch (PlaywrightException) { } });
            var timeout = (float)Math.Max(1000, request.Timeout.TotalMilliseconds);
            IResponse? resp;
            try { resp = await opened.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = timeout }).ConfigureAwait(false); }
            catch (TimeoutException) { return new WebReadResult(false, "timeout", "The page took too long to load.", url, 0, "", "", false, []); }
            catch (PlaywrightException ex) { return new WebReadResult(false, "network", "The page couldn't be loaded: " + First(ex.Message), url, 0, "", "", false, []); }
            if (resp is null) return new WebReadResult(false, "network", "The page didn't answer.", url, 0, "", "", false, []);

            var redirects = new List<string>();
            for (var r = resp.Request.RedirectedFrom; r is not null; r = r.RedirectedFrom) redirects.Insert(0, r.Url);
            var type = resp.Headers.TryGetValue("content-type", out var ctHeader) ? ctHeader.Split(';')[0].Trim().ToLowerInvariant() : "";
            if (type.Length > 0 && type is not ("text/html" or "application/xhtml+xml" or "text/plain"))
                return new WebReadResult(false, "not_html", $"That address is a {type} file, not a web page.", opened.Url, resp.Status, type, "", false, redirects);

            var met = true;
            if (request.WaitForSelector is { Length: > 0 } sel)
            {
                try { await opened.WaitForSelectorAsync(sel, new PageWaitForSelectorOptions { State = WaitForSelectorState.Attached, Timeout = Math.Min(timeout, 10000) }).ConfigureAwait(false); }
                catch (TimeoutException) { met = false; }
                catch (PlaywrightException) { met = false; } // invalid selector
            }
            if (request.ScrollToLoad)
            {
                for (var i = 0; i < 8 && !ct.IsCancellationRequested; i++)
                {
                    await opened.EvaluateAsync("() => window.scrollBy(0, Math.max(600, window.innerHeight * 2))").ConfigureAwait(false);
                    await opened.WaitForTimeoutAsync(350).ConfigureAwait(false);
                }
            }
            else
            {
                try { await opened.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = 2500 }).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
            string html;
            if (type == "text/plain")
                html = "<html><body><pre>" + WebUtility.HtmlEncode(await opened.InnerTextAsync("body").ConfigureAwait(false)) + "</pre></body></html>";
            else
            {
                try { await opened.EvaluateAsync(MarkHiddenJs).ConfigureAwait(false); } catch (PlaywrightException) { }
                html = await opened.ContentAsync().ConfigureAwait(false);
            }
            var truncated = html.Length > request.MaxHtmlChars;
            if (truncated) html = html[..request.MaxHtmlChars];
            return new WebReadResult(true, null, null, opened.Url, resp.Status, type, html, truncated, redirects, met);
        }
        catch (PlaywrightException ex) when (!ct.IsCancellationRequested)
        {
            return new WebReadResult(false, "network", "The page couldn't be read: " + First(ex.Message), url, 0, "", "", false, []);
        }
        finally
        {
            if (page is not null) { try { await page.CloseAsync().ConfigureAwait(false); } catch (PlaywrightException) { } }
            _pages.Release();
        }
    }

    public async Task<(int Status, string? Text)> FetchRobotsAsync(Uri origin, CancellationToken ct)
    {
        try
        {
            var ctx = await ContextAsync(ct).ConfigureAwait(false);
            if (!await PublicAsync(origin.IdnHost).ConfigureAwait(false)) return (0, null);
            var resp = await ctx.APIRequest.GetAsync(new Uri(origin, "/robots.txt").AbsoluteUri, new APIRequestContextOptions { Timeout = 8000, MaxRedirects = 3 }).ConfigureAwait(false);
            try
            {
                if (resp.Status != 200) return (resp.Status, null);
                var text = await resp.TextAsync().ConfigureAwait(false);
                return (200, text.Length > 500_000 ? text[..500_000] : text);
            }
            finally { await resp.DisposeAsync().ConfigureAwait(false); }
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or InvalidOperationException) { return (0, null); }
    }

    private static string First(string message) => message.Split('\n')[0];

    public async ValueTask DisposeAsync()
    {
        try { if (_browser is not null) await _browser.CloseAsync().ConfigureAwait(false); } catch (PlaywrightException) { }
        _pw?.Dispose();
        _start.Dispose();
        _pages.Dispose();
    }
}
