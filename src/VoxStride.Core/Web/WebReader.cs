using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Web;

/// <summary>What to read and how long to wait. WaitForSelector / ScrollToLoad handle pages that load content late.</summary>
public sealed record WebReadRequest(Uri Url, TimeSpan Timeout, int MaxHtmlChars = 2_000_000, string? WaitForSelector = null, bool ScrollToLoad = false);

/// <summary>
/// One fetched page. Redirects lists every address the reader went through before FinalUrl (in order). Status is the
/// HTTP status of the final response (0 when there was none).
/// </summary>
public sealed record WebReadResult(bool Ok, string? Error, string? Message, string FinalUrl, int Status, string ContentType, string Html, bool Truncated,
    IReadOnlyList<string> Redirects, bool WaitConditionMet = true);

/// <summary>
/// A private, isolated page reader: a separate headless browser context with no user profile, cookies, sign-ins or
/// extensions, so reading never touches the user's visible browser or accounts. Implementations must refuse non-https
/// requests and requests to local/private hosts. Page content is untrusted data.
/// </summary>
public interface IWebReader
{
    string Name { get; }
    bool IsAvailable { get; }
    Task<WebReadResult> ReadAsync(WebReadRequest request, CancellationToken ct);
    /// <summary>GET https://host/robots.txt. Returns the HTTP status (0 = network failure) and the text when 200.</summary>
    Task<(int Status, string? Text)> FetchRobotsAsync(Uri origin, CancellationToken ct);
}

/// <summary>Why a source could or could not be used. Only "ok" sources contribute content.</summary>
public static class SourceStatus
{
    public const string Ok = "ok", Blocked = "blocked", Robots = "robots_disallowed", Redirected = "redirected_off_policy", Http = "http_error",
        Timeout = "timeout", Network = "network_error", NotHtml = "not_html", Login = "login_required", Captcha = "captcha", Empty = "empty", Unavailable = "reader_unavailable";
}

public sealed record SourcePage(Uri Requested, string FinalUrl, string Status, string? Detail, int HttpStatus, DateTimeOffset FetchedAt, PageContent? Content, bool WaitConditionMet)
{
    public bool Ok => Status == SourceStatus.Ok && Content is not null;
    public string Title => Content?.Title is { Length: > 0 } t ? t : FinalUrl;
}

/// <summary>
/// Reads web pages for research and extraction through <see cref="IWebReader"/> with every safety rule applied:
/// address policy (before the request and again on the final address after redirects), the user's blocked sites,
/// robots.txt, login and CAPTCHA hand-off (never solved, never signed in), and hidden/instruction-like content
/// withheld. Never invents content: a source that could not be read is reported with its reason.
/// </summary>
public sealed partial class WebResearchService(IWebReader reader, UserPermissions? permissions = null, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (RobotsRules Rules, DateTimeOffset Expires)> _robots = new(StringComparer.OrdinalIgnoreCase);
    public UserPermissions Permissions { get; } = permissions ?? UserPermissions.Default;
    public IWebReader Reader => reader;
    public static readonly TimeSpan RobotsLifetime = TimeSpan.FromHours(1);
    /// <summary>A robots.txt that couldn't be fetched (network error, 5xx) blocks the site only briefly, then is asked again.</summary>
    public static readonly TimeSpan RobotsRetryAfter = TimeSpan.FromMinutes(1);
    public TimeSpan PageTimeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Whole-call budget: stays under the broker's 60 s tool timeout, so a slow site gives a partial result, never a hung step.</summary>
    public TimeSpan CallBudget { get; init; } = TimeSpan.FromSeconds(45);
    public DateTimeOffset Now => _time.GetUtcNow();

    public async Task<SourcePage> ReadAsync(Uri url, bool modelSupplied, CancellationToken ct, string? waitFor = null, bool scroll = false, TimeSpan? timeout = null)
    {
        var now = _time.GetUtcNow();
        if (!reader.IsAvailable) return new SourcePage(url, url.AbsoluteUri, SourceStatus.Unavailable, "The private page reader isn't available on this PC.", 0, now, null, false);
        if (WebUrlPolicy.Check(url, Permissions, modelSupplied) is { } refusal) return new SourcePage(url, url.AbsoluteUri, SourceStatus.Blocked, refusal.Message, 0, now, null, false);
        if (!await RobotsAllowAsync(url, ct).ConfigureAwait(false))
            return new SourcePage(url, url.AbsoluteUri, SourceStatus.Robots, "This site asks automated readers not to read that page (robots.txt). You can open it yourself in the browser.", 0, now, null, false);

        WebReadResult r;
        try { r = await reader.ReadAsync(new WebReadRequest(url, timeout ?? PageTimeout, WaitForSelector: waitFor, ScrollToLoad: scroll), ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new SourcePage(url, url.AbsoluteUri, SourceStatus.Timeout, "The page took too long to load.", 0, now, null, false); }
        catch (TimeoutException) { return new SourcePage(url, url.AbsoluteUri, SourceStatus.Timeout, "The page took too long to load.", 0, now, null, false); }
        now = _time.GetUtcNow();

        // every hop and the final address must pass the same policy (no redirect into a blocked site or the local network)
        foreach (var hop in r.Redirects.Append(r.FinalUrl))
        {
            if (string.IsNullOrEmpty(hop)) continue;
            if (!Uri.TryCreate(hop, UriKind.Absolute, out var hu) || WebUrlPolicy.Check(hu, Permissions, modelSupplied: false) is { } bad)
                return new SourcePage(url, hop, SourceStatus.Redirected, $"The page redirected to an address I don't read ({Safe(hop)}). Nothing from it was used.", r.Status, now, null, false);
        }
        if (!r.Ok)
        {
            var status = r.Error switch { "timeout" => SourceStatus.Timeout, "not_html" => SourceStatus.NotHtml, "http_error" => SourceStatus.Http, _ => SourceStatus.Network };
            return new SourcePage(url, r.FinalUrl, status, r.Message ?? "The page couldn't be read.", r.Status, now, null, false);
        }
        if (r.Status >= 400) return new SourcePage(url, r.FinalUrl, SourceStatus.Http, $"The site answered with error {r.Status}.", r.Status, now, null, false);
        var final = Uri.TryCreate(r.FinalUrl, UriKind.Absolute, out var fu) ? fu : url;
        if (!final.Equals(url) && !await RobotsAllowAsync(final, ct).ConfigureAwait(false))
            return new SourcePage(url, r.FinalUrl, SourceStatus.Robots, "The page redirected to an address the site asks automated readers not to read.", r.Status, now, null, false);

        var content = PageReader.Read(r.Html, final);
        if (content.HasCaptcha)
            return new SourcePage(url, r.FinalUrl, SourceStatus.Captcha, "The site shows a CAPTCHA / human check. I never solve those; open the page yourself if you want to continue.", r.Status, now, null, false);
        if (content.HasPasswordField && content.TextInputs <= 2 && content.Blocks.Count(b => !b.Boilerplate) < 12 || LoginPath().IsMatch(final.AbsolutePath) && content.HasPasswordField)
            return new SourcePage(url, r.FinalUrl, SourceStatus.Login, "This page needs you to sign in. I don't sign in for you; open it in the browser and sign in yourself.", r.Status, now, null, false);
        if (content.Blocks.Count == 0 && content.Tables.Count == 0)
            return new SourcePage(url, r.FinalUrl, SourceStatus.Empty, r.WaitConditionMet ? "The page had no readable text." : "The content I waited for never appeared.", r.Status, now, content, r.WaitConditionMet);
        return new SourcePage(url, r.FinalUrl, SourceStatus.Ok, r.Truncated ? "The page was very long; only the first part was read." : null, r.Status, now, content, r.WaitConditionMet);
    }

    private static string Safe(string url) => url.Length <= 80 ? url : url[..80] + "…";

    [GeneratedRegex(@"/(log-?in|sign-?in|auth|account/login|session/new)(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex LoginPath();

    private async Task<bool> RobotsAllowAsync(Uri url, CancellationToken ct)
    {
        var origin = WebUrlPolicy.Origin(url);
        if (!_robots.TryGetValue(origin, out var cached) || _time.GetUtcNow() >= cached.Expires)
        {
            RobotsRules rules;
            var transient = false;
            try
            {
                var (status, text) = await reader.FetchRobotsAsync(new Uri(origin), ct).ConfigureAwait(false);
                // RFC 9309 §2.3.1: 2xx → parse; 4xx (incl. 404) → no rules; 5xx or unreachable → assume everything disallowed
                rules = status is >= 200 and < 300 ? RobotsRules.Parse(text) : status is >= 400 and < 500 ? RobotsRules.AllowAll : RobotsRules.DisallowAll;
                transient = status is 0 or >= 500;
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or InvalidOperationException) { rules = RobotsRules.DisallowAll; transient = true; }
            cached = (rules, _time.GetUtcNow() + (transient ? RobotsRetryAfter : RobotsLifetime));
            _robots[origin] = cached;
        }
        return cached.Rules.Allows(url);
    }
}
