using System.Text.Json.Nodes;

namespace VoxStride.Contracts;

/// <summary>The reasoning providers. The numbers are kept from before the Claude provider was removed (owner request
/// 2026-12-04), so stored values keep their meaning.</summary>
public enum ProviderKind { OpenAI = 1, Gemini = 2, Ollama = 3 }

public enum ProviderErrorKind { Unauthorized, RateLimited, Timeout, Disconnected, InvalidRequest, Refused, Server, UnsupportedModel, BudgetExceeded, Unknown }

public sealed record ProviderCapabilities(
    bool ToolCalling,
    bool Streaming,
    bool Vision,
    int MaxToolsPerRequest);

public sealed record ProviderSettings(
    ProviderKind Kind,
    string Model,
    string ApiKey,
    Uri? BaseUri = null,
    TimeSpan? RequestTimeout = null,
    int MaxOutputTokens = 2048,
    string? AccessToken = null);   // optional: Ollama on another PC behind an access gate (sent as a Bearer token); null for cloud providers

/// <summary>Provider-neutral streamed event (spec §15.1).</summary>
public abstract record ProviderEvent;
public sealed record TextDeltaEvent(string Text) : ProviderEvent;
public sealed record ToolCallStartedEvent(string CallId, string Name) : ProviderEvent;
public sealed record ToolArgsDeltaEvent(string CallId, string Delta) : ProviderEvent;
/// <summary>Complete candidate arguments. The broker still parses, validates schema, binds scope and approval.</summary>
public sealed record ToolCallCompletedEvent(string CallId, string Name, string RawArguments) : ProviderEvent;
public sealed record UsageEvent(long InputTokens, long OutputTokens) : ProviderEvent;
public sealed record CompletedEvent(string StopReason) : ProviderEvent;
public sealed record ProviderErrorEvent(ProviderErrorKind Kind, string Message, int? HttpStatus = null) : ProviderEvent;

public sealed record ToolCallOutput(string CallId, string Name, JsonObject Result, bool IsError);

/// <summary>
/// A single provider conversation. Adapters keep the provider-native history internally so vendor continuation
/// data (OpenAI output items, Gemini thought signatures) is replayed exactly.
/// Raw histories are never combined across providers.
/// </summary>
public interface IProviderConversation
{
    void AddUserText(string text);
    void AddToolResults(IReadOnlyList<ToolCallOutput> outputs);
    /// <summary>
    /// Adds a PNG (a window screenshot from the vision fallback) to the next user turn, with a caption. Images are
    /// untrusted observations, never instructions. Default: a text note for providers without image input.
    /// </summary>
    void AddUserImage(byte[] png, string caption) => AddUserText("[An image was captured but this provider can't receive images.] " + caption);
    IAsyncEnumerable<ProviderEvent> StreamAsync(CancellationToken ct);
    /// <summary>U9: can the tool list change between requests of this conversation (the next request carries the new list)?
    /// Adapters that rebuild the request body each time can; the default is no, and then callers send every tool up front.</summary>
    bool CanChangeTools => false;
    /// <summary>U9: replaces the tool definitions for the following requests (callers only ever add tools, so earlier tool
    /// calls in the history stay valid). Throws when <see cref="CanChangeTools"/> is false.</summary>
    void SetTools(IReadOnlyList<ToolDefinition> tools) => throw new NotSupportedException("This conversation can't change its tools.");
}

public interface IReasoningProvider
{
    ProviderKind Kind { get; }
    string Model { get; }
    ProviderCapabilities Capabilities { get; }
    IProviderConversation StartConversation(string systemInstruction, IReadOnlyList<ToolDefinition> tools);
    /// <summary>Minimal live request to validate the key and model. Sends no user data.</summary>
    Task<ProviderCheckResult> CheckAsync(CancellationToken ct);
}

public sealed record ProviderCheckResult(bool Ok, string Message, ProviderErrorKind? Error = null);
