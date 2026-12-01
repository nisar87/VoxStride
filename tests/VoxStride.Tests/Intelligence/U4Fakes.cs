using System.Net;
using System.Text;
using VoxStride.Core.Tools;
using VoxStride.Core.Web;

namespace VoxStride.Tests.Intelligence;

/// <summary>Serves the synthetic HTML fixtures (tests/fixtures/intelligence/web) as if they were web pages.</summary>
public sealed class FakeWebReader : IWebReader
{
    public static string FixtureDir => Path.Combine(Benchmark.RepoRoot, "tests", "fixtures", "intelligence", "web");
    public static string Fixture(string rel) => File.ReadAllText(Path.Combine(FixtureDir, rel.Replace('/', Path.DirectorySeparatorChar)));

    public string Name => "fake reader";
    public bool IsAvailable { get; set; } = true;
    public Dictionary<string, Func<WebReadRequest, WebReadResult>> Pages { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, (int Status, string? Text)> Robots { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Requested { get; } = [];
    public List<WebReadRequest> Requests { get; } = [];

    /// <summary>Serves a fixture file (or literal html) at an address.</summary>
    public FakeWebReader Serve(string url, string fixtureOrHtml, int status = 200)
    {
        var html = fixtureOrHtml.TrimStart().StartsWith('<') ? fixtureOrHtml : Fixture(fixtureOrHtml);
        Pages[url] = _ => new WebReadResult(true, null, null, url, status, "text/html", html, false, []);
        return this;
    }

    public FakeWebReader Redirect(string url, string finalUrl, string fixture, params string[] hops)
    {
        var html = Fixture(fixture);
        Pages[url] = _ => new WebReadResult(true, null, null, finalUrl, 200, "text/html", html, false, hops.Length > 0 ? hops : [url]);
        return this;
    }

    public Task<WebReadResult> ReadAsync(WebReadRequest request, CancellationToken ct)
    {
        lock (Requested) { Requested.Add(request.Url.AbsoluteUri); Requests.Add(request); }
        if (Pages.TryGetValue(request.Url.AbsoluteUri, out var f)) return Task.FromResult(f(request));
        return Task.FromResult(new WebReadResult(true, null, null, request.Url.AbsoluteUri, 404, "text/html", "<html><body><h1>Not found</h1></body></html>", false, []));
    }

    public Task<(int Status, string? Text)> FetchRobotsAsync(Uri origin, CancellationToken ct) =>
        Task.FromResult(Robots.TryGetValue(origin.GetLeftPart(UriPartial.Authority), out var r) ? r : (404, (string?)null));
}

/// <summary>
/// A stateful fake browser page with a form: fills change the field values the next observation reports; clicks on a
/// submit button "navigate" to a confirmation page. Records every effect, so tests check the page state independently.
/// </summary>
public sealed class FormPage : IWebAutomation
{
    public string Name => "VoxStride browser";
    public bool IsAvailable { get; set; } = true;
    public string Url { get; set; } = "https://jobs.example.com/apply";
    public string Title { get; set; } = "Apply — Junior designer";
    public string Text { get; set; } = "Application form. Fields marked * are required.";
    public List<WebElement> Elements { get; } = [];
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    public List<string> Effects { get; } = [];
    public bool Submitted { get; private set; }
    /// <summary>Called on each observation, so a test can change the page between approval and the click.</summary>
    public Action<FormPage>? OnObserve { get; set; }
    public string? SubmitTo { get; set; } = "https://jobs.example.com/thanks";
    /// <summary>The page's change detector over all form fields (hidden inputs included), as the page script reports it.</summary>
    public string? FormState { get; set; } = "7:abc";
    /// <summary>When set, a submit click only re-renders the same page with new element ids (no navigation).</summary>
    public bool SubmitOnlyRerenders { get; set; }

    public static FormPage Application()
    {
        var p = new FormPage();
        p.Field("b1", "textbox", "Full name *");
        p.Field("b2", "textbox", "Email *");
        p.Field("b3", "textbox", "Phone");
        p.Field("b4", "textarea", "Why do you want this job?");
        p.Field("b5", "textbox", "CNIC number");
        p.Elements.Add(new WebElement("b6", "button", "Submit application", null, null, true, false, false, false, true, 0, 0, 10, 10));
        p.Elements.Add(new WebElement("b7", "link", "Privacy policy", null, "https://jobs.example.com/privacy", true, false, false, false, false, 0, 0, 10, 10));
        return p;
    }

    public void Field(string id, string role, string name, bool password = false, bool sensitive = false)
    {
        Elements.Add(new WebElement(id, role, name, "", null, true, password, sensitive, false, false, 0, 0, 10, 10));
        Values[id] = "";
    }

    public Task<WebObservation?> ObserveAsync(string? tabId, int maxElements, CancellationToken ct)
    {
        if (!IsAvailable) return Task.FromResult<WebObservation?>(null);   // like the Edge adapter when no browser is installed
        OnObserve?.Invoke(this);
        var els = Elements.Select(e => e.Role is "checkbox" or "radio" ? e with { Checked = Values.GetValueOrDefault(e.Id) == "on" }
            : Values.TryGetValue(e.Id, out var v) && !e.IsPassword && !e.IsSensitive ? e with { Value = v } : e).ToList();
        return Task.FromResult<WebObservation?>(new WebObservation("p0", Url, new Uri(Url).GetLeftPart(UriPartial.Authority), Title, els, Text, false, DateTimeOffset.UtcNow, Name, FormState: FormState));
    }

    public Task<WebActionResult> NavigateAsync(string? tabId, Uri url, CancellationToken ct) { Effects.Add("nav " + url); Url = url.AbsoluteUri; return Task.FromResult(new WebActionResult(true, Url: Url, Verified: true)); }

    public Task<WebActionResult> ClickAsync(WebObservation o, string elementId, CancellationToken ct)
    {
        Effects.Add("click " + elementId);
        var el = Elements.FirstOrDefault(e => e.Id == elementId);
        if (el is { SubmitsForm: true } && SubmitOnlyRerenders)
        {
            for (var i = 0; i < Elements.Count; i++) Elements[i] = Elements[i] with { Id = "b" + (100 + i) };
            return Task.FromResult(new WebActionResult(true, Url: Url, Title: Title, Verified: false));
        }
        if (el is { SubmitsForm: true } && SubmitTo is not null)
        {
            Submitted = true;
            Url = SubmitTo;
            Title = "Thank you";
            Text = "Your application was received.";
            Elements.Clear();
            return Task.FromResult(new WebActionResult(true, Url: Url, Title: Title, Verified: true));
        }
        return Task.FromResult(new WebActionResult(true, Url: Url, Title: Title, Verified: false));
    }

    public Task<WebActionResult> FillAsync(WebObservation o, string elementId, string text, bool pressEnter, CancellationToken ct)
    {
        Effects.Add($"fill {elementId} enter={pressEnter}");
        if (pressEnter) Submitted = true;
        Values[elementId] = text;
        return Task.FromResult(new WebActionResult(true, Value: text, Verified: true));
    }

    public Task<WebActionResult> BackAsync(string? tabId, CancellationToken ct) { Effects.Add("back"); return Task.FromResult(new WebActionResult(true)); }
}

/// <summary>A fake HTTP server for the downloader: address → (status, headers, body), with redirects.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    public Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Routes { get; } = new(StringComparer.Ordinal);
    public List<string> Requests { get; } = [];

    public FakeHttp File(string url, byte[] body, string type, string? fileName = null)
    {
        Routes[url] = req =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(req.Method == HttpMethod.Head ? [] : body) };
            r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
            r.Content.Headers.ContentLength = body.Length;
            if (fileName is not null) r.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = fileName };
            return r;
        };
        return this;
    }

    public FakeHttp Redirect(string url, string to)
    {
        Routes[url] = _ => { var r = new HttpResponseMessage(HttpStatusCode.Found); r.Headers.Location = new Uri(to); return r; };
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests) Requests.Add(request.Method + " " + request.RequestUri!.AbsoluteUri);
        return Task.FromResult(Routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var f) ? f(request) : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") });
    }
}

public sealed class FakeHandoff : IExternalHandoff
{
    public List<Uri> Mail { get; } = [];
    public List<string> Calendar { get; } = [];
    public bool Works { get; set; } = true;
    public Task<bool> OpenMailDraftAsync(Uri mailto, CancellationToken ct) { Mail.Add(mailto); return Task.FromResult(Works); }
    public Task<bool> OpenCalendarFileAsync(string path, CancellationToken ct) { Calendar.Add(path); return Task.FromResult(Works); }
}

public static class Bytes
{
    public static byte[] Pdf(int size = 2048) { var b = new byte[size]; "%PDF-1.7\n"u8.CopyTo(b); for (var i = 9; i < size; i++) b[i] = (byte)('a' + i % 26); return b; }
    public static byte[] Exe(int size = 1024) { var b = new byte[size]; b[0] = (byte)'M'; b[1] = (byte)'Z'; return b; }
    public static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);
}
