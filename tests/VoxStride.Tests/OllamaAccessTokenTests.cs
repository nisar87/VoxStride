using System.Net;
using System.Text;
using VoxStride.Contracts;
using VoxStride.Providers;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Optional access token for Ollama on another PC behind an access gate (owner request 2026-12-05): sent as a
/// Bearer header on every request only when set; a refused or missing token is explained instead of "Ollama answered 401".</summary>
public sealed class OllamaAccessTokenTests
{
    private sealed class Handler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<(string Url, string? Auth)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private const string Tags = """{"models":[{"name":"qwen3.5:9b-q4_K_M"}]}""";

    [Fact]
    public async Task The_token_is_sent_on_the_check_and_on_chat_to_the_servers_native_api()
    {
        var h = new Handler(HttpStatusCode.OK, Tags);
        var check = await ProviderFactory.Create(new ProviderSettings(ProviderKind.Ollama, "qwen3.5:9b-q4_K_M", "https://example-tunnel.ngrok-free.dev/v1", AccessToken: "tok123"), h).CheckAsync(CancellationToken.None);
        Assert.True(check.Ok, check.Message);
        Assert.Equal("https://example-tunnel.ngrok-free.dev/api/tags", h.Requests[0].Url);   // "/v1" typed by the user is ignored
        Assert.Equal("Bearer tok123", h.Requests[0].Auth);
        var chat = new Handler(HttpStatusCode.OK, """{"message":{"role":"assistant","content":"hi"},"done":true,"done_reason":"stop"}""");
        var conv = ProviderFactory.Create(new ProviderSettings(ProviderKind.Ollama, "qwen3.5:9b-q4_K_M", "https://example-tunnel.ngrok-free.dev", AccessToken: "tok123"), chat).StartConversation("sys", [Fixtures.FreeSpace]);
        conv.AddUserText("hello");
        await Fixtures.Collect(conv);
        Assert.Equal("https://example-tunnel.ngrok-free.dev/api/chat", chat.Requests[0].Url);
        Assert.Equal("Bearer tok123", chat.Requests[0].Auth);
    }

    [Fact]
    public async Task No_token_means_no_header_and_a_401_is_explained()
    {
        var local = new Handler(HttpStatusCode.OK, Tags);
        await ProviderFactory.Create(new ProviderSettings(ProviderKind.Ollama, "qwen3.5:9b-q4_K_M", "http://localhost:11434"), local).CheckAsync(CancellationToken.None);
        Assert.Null(local.Requests[0].Auth);                                                     // unchanged for Ollama on this PC
        var missing = await ProviderFactory.Create(new ProviderSettings(ProviderKind.Ollama, "m", "https://x.example"), new Handler(HttpStatusCode.Unauthorized, "")).CheckAsync(CancellationToken.None);
        Assert.False(missing.Ok);
        Assert.Contains("needs an access token", missing.Message);
        var wrong = await ProviderFactory.Create(new ProviderSettings(ProviderKind.Ollama, "m", "https://x.example", AccessToken: "bad"), new Handler(HttpStatusCode.Unauthorized, "")).CheckAsync(CancellationToken.None);
        Assert.Contains("refused the access token", wrong.Message);
        Assert.Equal(ProviderErrorKind.Unauthorized, wrong.Error);
    }
}
