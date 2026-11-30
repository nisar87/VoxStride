using System.Net;
using System.Text;
using VoxStride.Browser;
using VoxStride.Core.Web;
using Xunit;
using Xunit.Abstractions;

namespace VoxStride.Tests.Windows;

/// <summary>
/// U4 private reader on real Edge: pages come from a fake in-process HTTPS handler (no network at all); Edge renders
/// them offline with JavaScript disabled only to find hidden text. Page scripts must not run and the renderer must not
/// fetch anything itself.
/// </summary>
[Collection("Desktop")]
public sealed class PrivateReaderTests(ITestOutputHelper output) : IAsyncLifetime
{
    private sealed class Pages : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request.RequestUri!.AbsoluteUri);
            var (body, type) = request.RequestUri!.AbsolutePath switch
            {
                "/p" => ("""
                    <html><head><title>Reader fixture</title><link rel="stylesheet" href="/s.css"><style>.x{display:none}</style></head><body>
                    <p>Visible paragraph about opening hours.</p>
                    <p class="x">hidden by an inline stylesheet</p>
                    <p class="y">hidden by an external stylesheet</p>
                    <p style="position:absolute;left:-5000px">off screen text</p>
                    <img src="https://images.example.com/x.png"><iframe src="https://frames.example.com/f"></iframe>
                    <script>document.body.insertAdjacentHTML('beforeend', '<p>SCRIPT RAN</p>'); fetch('https://evil.example.com/?leak=1');</script>
                    </body></html>
                    """, "text/html"),
                "/s.css" => (".y { visibility: hidden }", "text/css"),
                _ => ("not found", "text/plain"),
            };
            return Task.FromResult(new HttpResponseMessage(request.RequestUri.AbsolutePath is "/p" or "/s.css" ? HttpStatusCode.OK : HttpStatusCode.NotFound)
            { Content = new StringContent(body, Encoding.UTF8, type) });
        }
    }

    private readonly Pages _pages = new();
    private PlaywrightWebReader? _reader;

    public Task InitializeAsync()
    {
        _reader = new PlaywrightWebReader(new HttpWebReader(new SafeHttp(handler: _pages)));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() { if (_reader is not null) await _reader.DisposeAsync(); }

    [Fact]
    public async Task Renders_offline_without_scripts_and_drops_hidden_text()
    {
        var r = await _reader!.ReadAsync(new WebReadRequest(new Uri("https://site.example.com/p"), TimeSpan.FromSeconds(30)), CancellationToken.None);
        Assert.True(r.Ok, r.Message);
        var c = PageReader.Read(r.Html, new Uri(r.FinalUrl));
        output.WriteLine("U4-READER: text=" + c.AllText.Replace('\n', ' ') + $" hidden={c.HiddenDropped} aborted={_reader.AbortedRequests} fetched={string.Join(",", _pages.Requests)}");
        Assert.Contains("Visible paragraph about opening hours.", c.AllText);
        Assert.DoesNotContain("hidden by an inline stylesheet", c.AllText);
        Assert.DoesNotContain("hidden by an external stylesheet", c.AllText);
        Assert.DoesNotContain("off screen text", c.AllText);
        Assert.DoesNotContain("SCRIPT RAN", c.AllText);                           // JavaScript disabled
        Assert.True(_reader.AbortedRequests >= 2);                                // image and frame refused by the renderer
        Assert.Equal("https://site.example.com/p,https://site.example.com/s.css", string.Join(",", _pages.Requests)); // only through SafeHttp, nothing else
    }

    [Fact]
    public async Task Page_script_reports_a_form_change_detector()
    {
        using var site = new FixtureSite();
        await using var browser = new PlaywrightBrowserController(Path.Combine(Path.GetTempPath(), "voxstride-test-profile-" + Guid.NewGuid().ToString("N")[..8]));
        await browser.OpenForTestAsync(new Uri(site.Base + "form"), CancellationToken.None);
        var before = await browser.ObserveAsync(null, 100, CancellationToken.None);
        Assert.False(string.IsNullOrEmpty(before!.FormState));
        var note = before.Elements.First(e => e.Name == "Note");
        Assert.True((await browser.FillAsync(before, note.Id, "hello", false, CancellationToken.None)).Ok);
        var after = await browser.ObserveAsync(null, 100, CancellationToken.None);
        Assert.NotEqual(before.FormState, after!.FormState);
        output.WriteLine($"U4-FORMSTATE: {before.FormState} -> {after.FormState}");
    }
}
