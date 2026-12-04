using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;

namespace VoxStride.Providers;

/// <summary>
/// Encodes and decodes OpenAI Realtime API (GA, WebSocket) messages. Kept separate from the socket so every message
/// shape is unit-tested without a network. Mirrors <see cref="GeminiLiveCodec"/>: same provider-neutral
/// <see cref="LiveServerEvent"/>s, so the companion's rules (authorization, careful mode, approvals) are identical.
/// </summary>
public static class OpenAIRealtimeCodec
{
    public const string Endpoint = "wss://api.openai.com/v1/realtime";

    /// <summary>Tried in order until one connects; the newest realtime model first.</summary>
    public static readonly string[] DefaultModels = ["gpt-realtime-2.1", "gpt-realtime-2", "gpt-realtime"];

    /// <summary>Speech-to-text for the user's words (the companion's authorization needs them); tried in order.</summary>
    public static readonly string[] TranscriptionModels = ["gpt-transcribe", "gpt-4o-mini-transcribe", "whisper-1"];

    public const int Rate = 24000;
    public const string DefaultVoice = "marin";

    /// <summary>The session configuration: audio in and out (PCM 24 kHz), the server's voice activity detection with the
    /// same timing as Gemini Live (700 ms of silence ends a turn, 200 ms of lead-in), transcription of both sides, and
    /// VoxStride's tools as functions. OpenAI has no built-in web search here: <see cref="LiveSetup.WebSearch"/> is not sent.</summary>
    public static string SessionUpdate(string model, LiveSetup s, string transcriptionModel)
    {
        var tools = new JsonArray(s.Tools.Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["parameters"] = t.ParametersSchema.DeepClone(),
        }).ToArray());
        var session = new JsonObject
        {
            ["type"] = "realtime",
            ["model"] = model,
            ["output_modalities"] = new JsonArray("audio"),
            ["instructions"] = s.SystemInstruction,
            ["audio"] = new JsonObject
            {
                ["input"] = new JsonObject
                {
                    ["format"] = new JsonObject { ["type"] = "audio/pcm", ["rate"] = Rate },
                    ["transcription"] = new JsonObject { ["model"] = transcriptionModel },
                    ["turn_detection"] = new JsonObject
                    {
                        ["type"] = "server_vad",
                        ["silence_duration_ms"] = 700,
                        ["prefix_padding_ms"] = 200,
                        ["create_response"] = true,
                        ["interrupt_response"] = true,
                    },
                },
                ["output"] = new JsonObject
                {
                    ["format"] = new JsonObject { ["type"] = "audio/pcm", ["rate"] = Rate },
                    ["voice"] = s.Voice,
                },
            },
            ["tools"] = tools,
            ["tool_choice"] = "auto",
        };
        return new JsonObject { ["type"] = "session.update", ["session"] = session }.ToJsonString();
    }

    public static string AudioAppend(ReadOnlySpan<byte> pcm24k) =>
        "{\"type\":\"input_audio_buffer.append\",\"audio\":\"" + Convert.ToBase64String(pcm24k) + "\"}";

    public static string Image(byte[] image, string mime) => UserItem(new JsonObject { ["type"] = "input_image", ["image_url"] = $"data:{mime};base64,{Convert.ToBase64String(image)}" });

    public static string Text(string text) => UserItem(new JsonObject { ["type"] = "input_text", ["text"] = text });

    private static string UserItem(JsonObject part) => new JsonObject
    {
        ["type"] = "conversation.item.create",
        ["item"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(part) },
    }.ToJsonString();

    public static string FunctionOutput(LiveToolResponse r) => new JsonObject
    {
        ["type"] = "conversation.item.create",
        ["item"] = new JsonObject { ["type"] = "function_call_output", ["call_id"] = r.Id, ["output"] = r.Response.ToJsonString() },
    }.ToJsonString();

    public static string ResponseCreate() => "{\"type\":\"response.create\"}";
    public static string ResponseCancel() => "{\"type\":\"response.cancel\"}";

    public static string Truncate(string itemId, int audioEndMs) => new JsonObject
    {
        ["type"] = "conversation.item.truncate", ["item_id"] = itemId, ["content_index"] = 0, ["audio_end_ms"] = Math.Max(0, audioEndMs),
    }.ToJsonString();

    /// <summary>One decoded server message. Events that need ordering decisions (function calls, the end of a response,
    /// usage) are returned raw in <see cref="Decoded"/>; the transport sequences them.</summary>
    public sealed record Decoded(string Type, LiveServerEvent? Event = null, string? ItemId = null, string? Text = null,
        IReadOnlyList<LiveFunctionCall>? Calls = null, string? Status = null, LiveUsage? Usage = null, string? ErrorMessage = null, string? ErrorParam = null);

    public static Decoded Parse(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return new Decoded(""); }
        if (root is not JsonObject m) return new Decoded("");
        var type = S(m["type"]);
        switch (type)
        {
            case "response.output_audio.delta":
                try { return new Decoded(type, new LiveAudio(Convert.FromBase64String(S(m["delta"])), Rate), S(m["item_id"])); }
                catch (FormatException) { return new Decoded(""); }
            case "response.output_audio_transcript.delta":
                return S(m["delta"]) is { Length: > 0 } od ? new Decoded(type, new LiveOutputText(od), S(m["item_id"])) : new Decoded("");
            case "conversation.item.input_audio_transcription.delta":
                return new Decoded(type, null, S(m["item_id"]), S(m["delta"]));
            case "conversation.item.input_audio_transcription.completed":
                return new Decoded(type, null, S(m["item_id"]), S(m["transcript"]));
            case "conversation.item.input_audio_transcription.failed":
            case "input_audio_buffer.committed":
            case "input_audio_buffer.speech_started":
            case "input_audio_buffer.speech_stopped":
            case "response.created":
            case "session.created":
            case "session.updated":
                return new Decoded(type, null, S(m["item_id"]));
            case "response.done":
            {
                var resp = m["response"] as JsonObject;
                var calls = new List<LiveFunctionCall>();
                if (resp?["output"] is JsonArray output)
                    foreach (var item in output)
                        if (S(item?["type"]) == "function_call" && S(item?["name"]) is { Length: > 0 } name)
                        {
                            JsonObject args;
                            try { args = JsonNode.Parse(S(item?["arguments"]) is { Length: > 0 } a ? a : "{}") as JsonObject ?? new JsonObject(); }
                            catch (JsonException) { args = new JsonObject(); }
                            calls.Add(new LiveFunctionCall(S(item?["call_id"]) is { Length: > 0 } id ? id : "call-" + Guid.NewGuid().ToString("N")[..8], name, args));
                        }
                LiveUsage? usage = null;
                if (resp?["usage"] is JsonObject u)
                {
                    long N(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var x) ? x : 0;
                    usage = new LiveUsage(N(u["input_tokens"]), N(u["output_tokens"]), N(u["input_token_details"]?["audio_tokens"]), N(u["output_token_details"]?["audio_tokens"]));
                }
                return new Decoded(type, Calls: calls, Status: S(resp?["status"]), Usage: usage);
            }
            case "error":
                return new Decoded(type, ErrorMessage: $"{S(m["error"]?["code"])}: {S(m["error"]?["message"])}", ErrorParam: S(m["error"]?["param"]));
            default:
                return new Decoded(type);
        }
    }

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}

/// <summary>
/// Converts the microphone's 16 kHz 16-bit mono PCM to the 24 kHz the Realtime API takes (linear interpolation, exact
/// 2:3 ratio, continuous across chunks so there are no clicks at chunk boundaries).
/// </summary>
public sealed class Pcm16kTo24k
{
    private short _last;
    private bool _haveLast;
    private int _posThirds; // position of the next output sample, in thirds of an input sample, relative to _last

    public byte[] Convert(ReadOnlySpan<byte> pcm16k)
    {
        var n = pcm16k.Length / 2;
        if (n == 0) return [];
        // working buffer: the carried last sample (if any) followed by the new samples
        var count = n + (_haveLast ? 1 : 0);
        var s = new short[count];
        var o = 0;
        if (_haveLast) s[o++] = _last;
        for (var i = 0; i < n; i++) s[o++] = (short)(pcm16k[2 * i] | (pcm16k[2 * i + 1] << 8));
        var outSamples = new List<short>(n * 3 / 2 + 2);
        // an output sample between two inputs needs both; one exactly on the last input needs only that one
        while (_posThirds / 3 < count - 1 || (_posThirds / 3 == count - 1 && _posThirds % 3 == 0))
        {
            var i = _posThirds / 3; var frac = _posThirds % 3;
            var v = frac == 0 ? s[i] : (short)Math.Round(s[i] + (s[i + 1] - s[i]) * frac / 3.0);
            outSamples.Add(v);
            _posThirds += 2;
        }
        _posThirds -= (count - 1) * 3; // carry the position relative to the new last sample
        _last = s[count - 1]; _haveLast = true;
        var bytes = new byte[outSamples.Count * 2];
        for (var i = 0; i < outSamples.Count; i++) { bytes[2 * i] = (byte)outSamples[i]; bytes[2 * i + 1] = (byte)(outSamples[i] >> 8); }
        return bytes;
    }
}

/// <summary>
/// One OpenAI Realtime session over a WebSocket, behaving like <see cref="GeminiLiveTransport"/> for the companion:
/// <list type="bullet">
/// <item>The API key goes in the Authorization header, never in the URL or the log.</item>
/// <item>The newest realtime model is tried first; a model or transcription model that is refused falls back to the next,
/// and the first that works is remembered. A rejected key, quota or network problem stops at once (same for every model).</item>
/// <item>The user's words come from OpenAI's transcription, which finishes shortly AFTER the user stops speaking (Gemini
/// streams it during speech). The companion authorizes tools only from the user's words, so function calls and the end
/// of the reply are held until the transcription of the user's speech has arrived (at most <see cref="TranscriptWait"/>):
/// the companion sees the same order as with Gemini — words, then tool calls, then turn complete. Audio is never held.</item>
/// <item>Interruption: when the user starts talking over the reply, the companion is told at once (playback stops) and the
/// unplayed part of the reply is cut from the conversation (conversation.item.truncate), as OpenAI requires on WebSockets.</item>
/// <item>A session lasts at most 60 minutes: shortly before that, a go-away is reported so the companion reconnects.</item>
/// </list>
/// </summary>
public sealed class OpenAIRealtimeTransport(string apiKey, IReadOnlyList<string>? models = null, Uri? endpoint = null) : ILiveTransport
{
    private static string? _workingModel;
    private static string? _workingTranscription;
    public static TimeSpan TranscriptWait { get; set; } = TimeSpan.FromSeconds(4);
    public static TimeSpan SessionLimit { get; set; } = TimeSpan.FromMinutes(55);

    private readonly IReadOnlyList<string> _models = models ?? OpenAIRealtimeCodec.DefaultModels;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly Lock _gate = new();
    private readonly Pcm16kTo24k _resampler = new();
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _receive;
    private Timer? _timer;
    private DateTime _openedAt;
    private bool _goAwaySent;
    private string _model = "";
    private long _sentAudioBytes, _receivedAudioBytes;

    // sequencing (under _gate)
    private readonly HashSet<string> _pendingTranscripts = new(StringComparer.Ordinal);  // committed user speech whose transcript hasn't arrived
    private readonly HashSet<string> _streamedTranscripts = new(StringComparer.Ordinal); // items whose transcript came as deltas
    private readonly List<LiveServerEvent> _held = [];
    private DateTime _heldSince;
    private bool _responseActive;
    private string? _audioItem;          // the reply item whose audio is playing
    private DateTime _audioStartedAt;
    private long _audioItemBytes;
    private long _turnIn, _turnOut, _turnAudioIn, _turnAudioOut;
    private readonly List<(byte[] Image, string Mime)> _imagesAfterOutputs = [];
    private int _awaitingOutputs;

    public string Name => "OpenAI Realtime " + _model;
    public bool IsOpen => _ws?.State == WebSocketState.Open;
    public event Action<LiveServerEvent>? Received;

    public async Task ConnectAsync(LiveSetup setup, CancellationToken ct)
    {
        var order = _workingModel is { } wm ? new[] { wm }.Concat(_models.Where(m => m != wm)).ToList() : _models.ToList();
        var transcribers = _workingTranscription is { } wt ? new[] { wt }.Concat(OpenAIRealtimeCodec.TranscriptionModels.Where(m => m != wt)).ToList() : OpenAIRealtimeCodec.TranscriptionModels.ToList();
        var failures = new List<LiveFailure>();
        foreach (var model in order)
        {
            foreach (var transcriber in transcribers)
            {
                var (ok, error, retryTranscriber) = await TryConnectAsync(model, transcriber, setup, ct).ConfigureAwait(false);
                if (ok) { _workingModel = model; _workingTranscription = transcriber; return; }
                var f = LiveFailures.Classify(error);
                failures.Add(f);
                Log.Warn("live", $"OpenAI Realtime setup failed for {model} (transcription {transcriber}): {f.Kind}: {f.Detail}");
                if (!retryTranscriber) break;
            }
            if (failures.Count > 0 && failures[^1].Kind is LiveFailureKind.KeyRejected or LiveFailureKind.QuotaReached or LiveFailureKind.Network) break;
        }
        var worst = LiveFailures.MostInformative(failures);
        Log.Warn("live", $"OpenAI Realtime: no model connected ({failures.Count} attempts); reason {worst.Kind}: {worst.Detail}");
        throw new LiveConnectException(failures.Count > 0 ? worst : new LiveFailure(LiveFailureKind.ModelUnavailable, "no live model available"));
    }

    private async Task<(bool Ok, string? Error, bool TryTranscriber)> TryConnectAsync(string model, string transcriber, LiveSetup setup, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", "Bearer " + apiKey);
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        ws.Options.CollectHttpResponseDetails = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var uri = new Uri((endpoint?.ToString() ?? OpenAIRealtimeCodec.Endpoint) + "?model=" + Uri.EscapeDataString(model));
            try { await ws.ConnectAsync(uri, timeout.Token).ConfigureAwait(false); }
            catch (WebSocketException ex) when (ws.HttpStatusCode != 0)
            {
                // the handshake was refused with an HTTP status: say it in the words LiveFailures understands
                var code = (int)ws.HttpStatusCode;
                var why = code switch { 401 or 403 => "unauthorized: API key not valid", 429 => "rate limit / quota (429)", 404 => "model not found (404)", >= 500 => "Internal server error", _ => ex.Message };
                ws.Dispose();
                return (false, $"HTTP {code}: {why}", false);
            }
            var created = await ReadMessageAsync(ws, timeout.Token).ConfigureAwait(false);
            var first = created is null ? null : OpenAIRealtimeCodec.Parse(created);
            if (first is null || first.Type != "session.created")
            {
                var reason = first?.ErrorMessage ?? ws.CloseStatusDescription ?? ws.CloseStatus?.ToString() ?? "unexpected first message";
                ws.Dispose();
                return (false, reason, false);
            }
            await ws.SendAsync(Encoding.UTF8.GetBytes(OpenAIRealtimeCodec.SessionUpdate(model, setup, transcriber)), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
            while (true)
            {
                var msg = await ReadMessageAsync(ws, timeout.Token).ConfigureAwait(false);
                if (msg is null) { var r = ws.CloseStatusDescription ?? "closed"; ws.Dispose(); return (false, r, false); }
                var d = OpenAIRealtimeCodec.Parse(msg);
                if (d.Type == "session.updated") break;
                if (d.Type == "error")
                {
                    ws.Dispose();
                    var transcriptionProblem = (d.ErrorParam ?? "").Contains("transcription", StringComparison.OrdinalIgnoreCase) || (d.ErrorMessage ?? "").Contains("transcri", StringComparison.OrdinalIgnoreCase);
                    return (false, d.ErrorMessage, transcriptionProblem);
                }
            }
            _ws = ws; _model = model; _openedAt = DateTime.UtcNow;
            _cts = new CancellationTokenSource();
            _receive = Task.Run(() => ReceiveLoopAsync(ws, _cts.Token));
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
            Log.Info("live", $"connected to OpenAI Realtime {model} (transcription {transcriber}, {setup.Tools.Count} tools, voice {setup.Voice}) in {sw.ElapsedMilliseconds} ms");
            Emit(new LiveSetupComplete(model));
            return (true, null, false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or HttpRequestException)
        {
            ws.Dispose();
            if (ct.IsCancellationRequested) throw;
            return (false, ex.Message, false);
        }
    }

    private static async Task<string?> ReadMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var ms = new MemoryStream();
            while (true)
            {
                var r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, r.Count);
                if (ms.Length > 16 * 1024 * 1024) throw new InvalidDataException("live message too large");
                if (r.EndOfMessage) return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        string closeReason = "closed", detail = "";
        var error = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var msg = await ReadMessageAsync(ws, ct).ConfigureAwait(false);
                if (msg is null) { closeReason = ws.CloseStatusDescription ?? ws.CloseStatus?.ToString() ?? "closed by server"; error = ws.CloseStatus is not WebSocketCloseStatus.NormalClosure; break; }
                await HandleAsync(OpenAIRealtimeCodec.Parse(msg), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            closeReason = "connection lost"; detail = LiveFailures.SafeDetail(ex.GetType().Name + ": " + ex.Message); error = true;
        }
        lock (_gate) FlushHeld(force: true);
        Log.Info("live", $"OpenAI Realtime connection ended: {closeReason} {detail} (sent {_sentAudioBytes / 48000.0:0.0}s audio, received {_receivedAudioBytes / 48000.0:0.0}s)");
        Emit(new LiveClosed(closeReason, error));
    }

    /// <summary>Applies one decoded message (internal so tests can drive the sequencing without a socket).</summary>
    internal async Task HandleAsync(OpenAIRealtimeCodec.Decoded d, CancellationToken ct)
    {
        string? truncate = null; var truncateMs = 0;
        lock (_gate)
        {
            switch (d.Type)
            {
                case "input_audio_buffer.speech_started":
                {
                    // the user talks over the reply: stop playback now (only when a reply is being generated or still playing)
                    var playedMs = _audioItem is null ? 0 : (int)Math.Min((DateTime.UtcNow - _audioStartedAt).TotalMilliseconds, _audioItemBytes / 48.0);
                    var stillPlaying = _audioItem is not null && playedMs < _audioItemBytes / 48.0 - 20;
                    if (_responseActive || stillPlaying)
                    {
                        Emit(new LiveInterrupted());
                        if (_audioItem is { } item && stillPlaying) { truncate = item; truncateMs = playedMs; }
                    }
                    _audioItem = null; _audioItemBytes = 0;
                    break;
                }
                case "input_audio_buffer.committed":
                    if (d.ItemId is { Length: > 0 } c) _pendingTranscripts.Add(c);
                    break;
                case "conversation.item.input_audio_transcription.delta":
                    if (d.ItemId is { Length: > 0 } di && d.Text is { Length: > 0 } dt) { _streamedTranscripts.Add(di); Emit(new LiveInputText(dt)); }
                    break;
                case "conversation.item.input_audio_transcription.completed":
                    if (d.ItemId is { Length: > 0 } ci)
                    {
                        if (!_streamedTranscripts.Remove(ci) && d.Text is { Length: > 0 } t) Emit(new LiveInputText(t));
                        _pendingTranscripts.Remove(ci);
                    }
                    FlushHeld(force: false);
                    break;
                case "conversation.item.input_audio_transcription.failed":
                    if (d.ItemId is { Length: > 0 } fi) { _pendingTranscripts.Remove(fi); _streamedTranscripts.Remove(fi); }
                    Log.Warn("live", "OpenAI transcription of the user's speech failed");
                    FlushHeld(force: false);
                    break;
                case "response.created":
                    _responseActive = true;
                    break;
                case "response.output_audio.delta" when d.Event is LiveAudio a:
                    if (_audioItem != d.ItemId) { _audioItem = d.ItemId; _audioStartedAt = DateTime.UtcNow; _audioItemBytes = 0; }
                    _audioItemBytes += a.Pcm.Length; _receivedAudioBytes += a.Pcm.Length;
                    Emit(a);
                    break;
                case "response.done":
                {
                    _responseActive = false;
                    if (d.Usage is { } u)
                    {
                        _turnIn += u.InputTokens; _turnOut += u.OutputTokens; _turnAudioIn += u.AudioInputTokens; _turnAudioOut += u.AudioOutputTokens;
                        Hold(new LiveUsage(_turnIn, _turnOut, _turnAudioIn, _turnAudioOut)); // running total of the turn, as Gemini reports it
                    }
                    if (d.Status == "cancelled") break;            // interrupted: the user's new words start the next turn
                    if (d.Calls is { Count: > 0 } calls) { _awaitingOutputs += calls.Count; Hold(new LiveToolCall(calls)); }
                    else { Hold(new LiveTurnComplete()); }
                    FlushHeld(force: false);
                    break;
                }
                case "error":
                    Log.Warn("live", "OpenAI Realtime error: " + LiveFailures.SafeDetail(d.ErrorMessage ?? ""));
                    break;
                default:
                    if (d.Event is { } e) Emit(e);
                    break;
            }
        }
        if (truncate is not null) await SendAsync(OpenAIRealtimeCodec.Truncate(truncate, truncateMs), ct).ConfigureAwait(false);
    }

    private void Hold(LiveServerEvent e)
    {
        if (_held.Count == 0) _heldSince = DateTime.UtcNow;
        _held.Add(e);
    }

    /// <summary>Releases held events once the user's words have arrived (or after <see cref="TranscriptWait"/>).</summary>
    private void FlushHeld(bool force)
    {
        if (_held.Count == 0) return;
        if (!force && _pendingTranscripts.Count > 0 && DateTime.UtcNow - _heldSince < TranscriptWait) return;
        if (_pendingTranscripts.Count > 0) Log.Info("live", $"OpenAI transcription still pending after {TranscriptWait.TotalSeconds:0.#} s: releasing the reply without it");
        _pendingTranscripts.Clear();
        foreach (var e in _held)
        {
            Emit(e);
            if (e is LiveTurnComplete) { _turnIn = _turnOut = _turnAudioIn = _turnAudioOut = 0; }
        }
        _held.Clear();
    }

    private void Tick()
    {
        try
        {
            lock (_gate) FlushHeld(force: false);
            if (!_goAwaySent && IsOpen && DateTime.UtcNow - _openedAt > SessionLimit)
            {
                _goAwaySent = true;
                Emit(new LiveGoAway(TimeSpan.FromMinutes(60) - (DateTime.UtcNow - _openedAt)));
            }
        }
        catch (Exception ex) { Log.Debug("live", "OpenAI realtime tick: " + ex.Message); }
    }

    private void Emit(LiveServerEvent e)
    {
        lock (_gate) Received?.Invoke(e); // one at a time, in order (the receive loop and the timer both emit)
    }

    private async Task SendAsync(string json, CancellationToken ct)
    {
        var ws = _ws;
        if (ws is not { State: WebSocketState.Open }) return;
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct).ConfigureAwait(false); }
        finally { _send.Release(); }
    }

    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct)
    {
        _sentAudioBytes += pcm16k.Length * 3 / 2;
        byte[] pcm;
        lock (_resampler) pcm = _resampler.Convert(pcm16k.Span);
        return pcm.Length == 0 ? Task.CompletedTask : SendAsync(OpenAIRealtimeCodec.AudioAppend(pcm), ct);
    }

    /// <summary>The microphone stream paused (local silence). Like Gemini's audioStreamEnd: half a second of silence lets
    /// the server's voice detection close the turn even though the microphone stops sending.</summary>
    public Task SendAudioStreamEndAsync(CancellationToken ct) => SendAsync(OpenAIRealtimeCodec.AudioAppend(new byte[OpenAIRealtimeCodec.Rate]), ct); // 0.5 s of 16-bit silence

    public Task SendImageAsync(byte[] image, string mimeType, CancellationToken ct)
    {
        lock (_gate)
        {
            // a picture that belongs with tool results (a screenshot) goes after the function outputs, so a call and its
            // output stay next to each other in the conversation
            if (_awaitingOutputs > 0) { _imagesAfterOutputs.Add((image, mimeType)); return Task.CompletedTask; }
        }
        return SendAsync(OpenAIRealtimeCodec.Image(image, mimeType), ct);
    }

    public async Task SendTextAsync(string text, CancellationToken ct)
    {
        bool active;
        lock (_gate) active = _responseActive;
        if (active) await SendAsync(OpenAIRealtimeCodec.ResponseCancel(), ct).ConfigureAwait(false); // the user's typed words replace the reply in progress
        await SendAsync(OpenAIRealtimeCodec.Text(text), ct).ConfigureAwait(false);
        await SendAsync(OpenAIRealtimeCodec.ResponseCreate(), ct).ConfigureAwait(false);
    }

    public async Task SendToolResponseAsync(IReadOnlyList<LiveToolResponse> responses, CancellationToken ct)
    {
        Log.Debug("live", $"tool response {string.Join(",", responses.Select(r => r.Name + ":" + r.Response["outcome"]))}");
        foreach (var r in responses) await SendAsync(OpenAIRealtimeCodec.FunctionOutput(r), ct).ConfigureAwait(false);
        List<(byte[] Image, string Mime)> images;
        lock (_gate) { _awaitingOutputs = Math.Max(0, _awaitingOutputs - responses.Count); images = [.. _imagesAfterOutputs]; _imagesAfterOutputs.Clear(); }
        foreach (var (img, mime) in images) await SendAsync(OpenAIRealtimeCodec.Image(img, mime), ct).ConfigureAwait(false);
        await SendAsync(OpenAIRealtimeCodec.ResponseCreate(), ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_timer is not null) await _timer.DisposeAsync().ConfigureAwait(false);
        var ws = _ws; _ws = null;
        if (ws is not null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", t.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
            ws.Dispose();
        }
        try { if (_receive is not null) await _receive.ConfigureAwait(false); } catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
        _send.Dispose();
    }
}
