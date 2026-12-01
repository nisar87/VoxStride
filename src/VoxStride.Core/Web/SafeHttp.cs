using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Web;

/// <summary>A response whose every redirect hop passed the address policy. Dispose it.</summary>
public sealed class SafeResponse(HttpResponseMessage? response, string finalUrl, IReadOnlyList<string> hops, string? error, string? message) : IDisposable
{
    public HttpResponseMessage? Response { get; } = response;
    public string FinalUrl { get; } = finalUrl;
    public IReadOnlyList<string> Hops { get; } = hops;
    public string? Error { get; } = error;
    public string? Message { get; } = message;
    public bool Ok => Response is not null && Error is null;
    public void Dispose() => Response?.Dispose();
}

/// <summary>
/// The only way VoxStride's reader and downloader reach the web: GET/HEAD only, https only, no cookies, credentials
/// or proxy, redirects followed by hand (at most 5) with every hop checked against <see cref="WebUrlPolicy"/> (and an
/// optional per-call rule) BEFORE it is requested, and every connection refused unless the address the name resolves
/// to at connect time is on the public internet. The connect-time check is what defeats DNS rebinding: there is no
/// separate lookup that a second answer could bypass.
/// </summary>
public sealed class SafeHttp : IDisposable
{
    public const int MaxRedirects = 5;
    private readonly Lazy<Connection> _client;
    private readonly UserPermissions _permissions;

    /// <summary>The HTTP stack is created on first use, so an idle app pays nothing for it (idle-memory gate). Final-perf:
    /// nothing in this type's fields or in the constructor the app calls names an System.Net.Http type, so constructing it
    /// at startup does not load that assembly (the matched startup series showed it loaded only by this build).</summary>
    public SafeHttp(UserPermissions? permissions = null) : this(permissions, static () => Connection.Create(null)) { }

    /// <summary>With a given handler (tests and in-process fakes).</summary>
    public SafeHttp(UserPermissions? permissions, HttpMessageHandler handler) : this(permissions, () => Connection.Create(handler)) { }

    private SafeHttp(UserPermissions? permissions, Func<Connection> connect)
    {
        _permissions = permissions ?? UserPermissions.Default;
        _client = new Lazy<Connection>(connect, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Holds the client, so SafeHttp's own layout needs no System.Net.Http type.</summary>
    private sealed class Connection(HttpClient client)
    {
        public HttpClient Client { get; } = client;

        public static Connection Create(HttpMessageHandler? handler)
        {
            var c = new HttpClient(handler ?? CreateHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(60) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("VoxStride/1.0 (reader on the user's request)");
            return new Connection(c);
        }
    }

    private HttpClient _http => _client.Value.Client;

    public UserPermissions Permissions => _permissions;

    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        Credentials = null,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
            if (addresses.Length == 0 || addresses.Any(a => !IpRanges.IsPublic(a)))
                throw new HttpRequestException("Refused: " + context.DnsEndPoint.Host + " does not resolve only to public internet addresses.");
            var ip = addresses[0];
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), ct).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
    };

    /// <param name="hopAllowed">Extra rule for every address including the first (e.g. "only the approved site"); returns a refusal message or null.</param>
    public async Task<SafeResponse> SendAsync(Uri url, HttpMethod method, CancellationToken ct, bool rangeFirstByte = false, Func<Uri, string?>? hopAllowed = null, string? accept = null)
    {
        var hops = new List<string>();
        var current = url;
        for (var i = 0; ; i++)
        {
            if (WebUrlPolicy.Check(current, _permissions, modelSupplied: false) is { } bad) return new SafeResponse(null, current.AbsoluteUri, hops, bad.Code, bad.Message);
            if (hopAllowed?.Invoke(current) is { } refused) return new SafeResponse(null, current.AbsoluteUri, hops, "redirect_changed", refused);
            HttpResponseMessage resp;
            using (var req = new HttpRequestMessage(method, current))
            {
                if (rangeFirstByte) req.Headers.Range = new RangeHeaderValue(0, 0);
                if (accept is not null) req.Headers.Accept.ParseAdd(accept);
                try { resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
                {
                    return new SafeResponse(null, current.AbsoluteUri, hops, ex is TaskCanceledException ? "timeout" : "network_error", "The site couldn't be reached: " + ex.Message);
                }
            }
            if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } loc)
            {
                resp.Dispose();
                if (i >= MaxRedirects) return new SafeResponse(null, current.AbsoluteUri, hops, "too_many_redirects", "The address redirected too many times.");
                hops.Add(current.AbsoluteUri);
                current = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                continue;
            }
            return new SafeResponse(resp, current.AbsoluteUri, hops, null, null);
        }
    }

    /// <summary>Reads a text body up to a byte cap. Returns the text and whether it was cut.</summary>
    public static async Task<(string Text, bool Truncated)> ReadTextAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct)
    {
        await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[Math.Min(maxBytes + 1, 1 << 16)];
        using var ms = new MemoryStream();
        int read;
        while (ms.Length <= maxBytes && (read = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) ms.Write(buffer, 0, read);
        var truncated = ms.Length > maxBytes;
        var bytes = ms.GetBuffer().AsSpan(0, (int)Math.Min(ms.Length, maxBytes));
        Encoding enc;
        try { enc = resp.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs ? Encoding.GetEncoding(cs.Trim('"')) : Encoding.UTF8; }
        catch (ArgumentException) { enc = Encoding.UTF8; }
        return (enc.GetString(bytes), truncated);
    }

    public void Dispose() { if (_client.IsValueCreated) _client.Value.Client.Dispose(); }
}

/// <summary>
/// Reads pages as served (no scripts run) through <see cref="SafeHttp"/>. This is the network half of the private
/// reader: <c>PlaywrightWebReader</c> only renders what this fetched (offline, scripts disabled) to find hidden text.
/// </summary>
public sealed class HttpWebReader(SafeHttp http) : IWebReader
{
    public const int MaxRobotsBytes = 500_000, MaxStylesheetBytes = 1_000_000;
    public string Name => "VoxStride private reader";
    public bool IsAvailable => true;

    public async Task<WebReadResult> ReadAsync(WebReadRequest request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(request.Timeout);
        try
        {
            using var r = await http.SendAsync(request.Url, HttpMethod.Get, timeout.Token, accept: "text/html,application/xhtml+xml,text/plain;q=0.8").ConfigureAwait(false);
            if (!r.Ok) return new WebReadResult(false, r.Error == "timeout" ? "timeout" : r.Error is "network_error" ? "network" : "blocked", r.Message, r.FinalUrl, 0, "", "", false, r.Hops);
            var resp = r.Response!;
            var type = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            if (type.Length > 0 && type is not ("text/html" or "application/xhtml+xml" or "text/plain"))
                return new WebReadResult(false, "not_html", $"That address is a {type} file, not a web page.", r.FinalUrl, (int)resp.StatusCode, type, "", false, r.Hops);
            var (text, truncated) = await SafeHttp.ReadTextAsync(resp, request.MaxHtmlChars, timeout.Token).ConfigureAwait(false);
            if (type == "text/plain") text = "<html><body><pre>" + WebUtility.HtmlEncode(text) + "</pre></body></html>";
            // pages are read as served: content that needs scripts to appear is not there, so a wait condition can't be met
            return new WebReadResult(true, null, null, r.FinalUrl, (int)resp.StatusCode, type, text, truncated, r.Hops, request.WaitForSelector is null && !request.ScrollToLoad);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new WebReadResult(false, "timeout", "The page took too long to load.", request.Url.AbsoluteUri, 0, "", "", false, []);
        }
    }

    public async Task<(int Status, string? Text)> FetchRobotsAsync(Uri origin, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var r = await http.SendAsync(new Uri(new Uri(WebUrlPolicy.Origin(origin)), "/robots.txt"), HttpMethod.Get, timeout.Token).ConfigureAwait(false);
            if (!r.Ok) return (0, null);
            var status = (int)r.Response!.StatusCode;
            if (status != 200) return (status, null);
            return (200, (await SafeHttp.ReadTextAsync(r.Response, MaxRobotsBytes, timeout.Token).ConfigureAwait(false)).Text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (0, null); }
    }

    /// <summary>A stylesheet for rendering (hidden-text detection only), or null.</summary>
    public async Task<string?> FetchStylesheetAsync(Uri url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var r = await http.SendAsync(url, HttpMethod.Get, timeout.Token, accept: "text/css").ConfigureAwait(false);
            if (!r.Ok || (int)r.Response!.StatusCode != 200 || r.Response.Content.Headers.ContentType?.MediaType is { } t && t != "text/css") return null;
            var (text, truncated) = await SafeHttp.ReadTextAsync(r.Response, MaxStylesheetBytes, timeout.Token).ConfigureAwait(false);
            return truncated ? null : text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
}
