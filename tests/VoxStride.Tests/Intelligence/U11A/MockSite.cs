using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-C: a local mock web site served in-process. It is the <see cref="HttpMessageHandler"/> under the product's real
/// <c>SafeHttp</c>, so pages travel the real network code path (URL policy, redirects, size limits, content types,
/// timeouts) without leaving the machine. Addresses are made-up <c>*.example.com</c> hosts; nothing here is a real site.
/// Pages can change between reads (DOM change), go missing (404), hang (timeout), redirect, or serve files.
/// </summary>
public sealed class MockSite : HttpMessageHandler
{
    public sealed record Page(int Status, string Type, byte[] Body, TimeSpan Delay = default, string? Location = null, string? FileName = null);

    private readonly ConcurrentDictionary<string, Func<int, Page>> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Serves html at an address; <paramref name="html"/> receives the hit number (1-based) so a page can change between reads.</summary>
    public MockSite Html(string url, Func<int, string> html, int status = 200, TimeSpan delay = default)
    { _routes[url] = n => new Page(status, "text/html", Encoding.UTF8.GetBytes(html(n)), delay); return this; }
    public MockSite Html(string url, string html, int status = 200, TimeSpan delay = default) => Html(url, _ => html, status, delay);
    public MockSite File(string url, byte[] body, string type, string? fileName = null) { _routes[url] = _ => new Page(200, type, body, default, null, fileName); return this; }
    public MockSite Redirect(string url, string to) { _routes[url] = _ => new Page(302, "text/html", [], default, to); return this; }
    public MockSite Robots(string origin, string text) => Html(origin.TrimEnd('/') + "/robots.txt", text);
    public int Hits(string url) => _hits.TryGetValue(url, out var n) ? n : 0;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Enqueue(request.Method + " " + url);
        var n = _hits.AddOrUpdate(url, 1, (_, v) => v + 1);
        if (!_routes.TryGetValue(url, out var route))
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent("<html><body><h1>Not found</h1></body></html>"u8.ToArray()) { Headers = { { "Content-Type", "text/html" } } } };
        var p = route(n);
        if (p.Delay > TimeSpan.Zero) await Task.Delay(p.Delay, ct).ConfigureAwait(false);
        var resp = new HttpResponseMessage((HttpStatusCode)p.Status) { RequestMessage = request };
        if (p.Location is not null) { resp.Headers.Location = new Uri(p.Location); resp.Content = new ByteArrayContent([]); return resp; }
        var body = p.Body;
        if (request.Headers.Range is { } range && range.Ranges.FirstOrDefault() is { From: 0, To: 0 } && body.Length > 0)
        {
            resp.StatusCode = HttpStatusCode.PartialContent;
            resp.Content = new ByteArrayContent(body[..1]);
            resp.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 0, body.Length);
        }
        else resp.Content = new ByteArrayContent(request.Method == HttpMethod.Head ? [] : body);
        resp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(p.Type);
        if (request.Method == HttpMethod.Head || resp.StatusCode != HttpStatusCode.PartialContent) resp.Content.Headers.ContentLength = request.Method == HttpMethod.Head ? body.Length : body.Length;
        if (p.FileName is not null) resp.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = p.FileName };
        return resp;
    }
}
