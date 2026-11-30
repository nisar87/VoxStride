using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>One tool result the model saw (exactly the JSON the product sent to it).</summary>
public sealed record SeenResult(string Tool, JsonObject Args, JsonObject Result);

/// <summary>What a scripted "model" knows when it decides its next move: the instruction text it was given by the
/// product, the tool results the product returned, and the round number. Never the case's truth or verifiers.</summary>
public sealed record PlanTurn(string Instruction, IReadOnlyList<SeenResult> Seen, int Round, string Channel)
{
    public SeenResult? Last(string tool) => Seen.LastOrDefault(s => s.Tool == tool);
    public JsonNode? State(string tool) => Last(tool)?.Result["state"] ?? Last(tool)?.Result["data"];
    public bool Has(string tool) => Seen.Any(s => s.Tool == tool);
    public bool Says(string word) => Instruction.Contains(word, StringComparison.OrdinalIgnoreCase);
}

public abstract record PlanMove;
public sealed record CallTools(IReadOnlyList<(string Tool, JsonObject Args)> Calls) : PlanMove
{
    public CallTools(string tool, JsonObject args) : this([(tool, args)]) { }
}
public sealed record Reply(string Text) : PlanMove;
/// <summary>A provider failure (429, disconnect...), as the real adapters report it.</summary>
public sealed record ProviderFailure(ProviderErrorKind Kind, string Message) : PlanMove;
/// <summary>A tool call whose raw argument text is malformed (truncated JSON, wrong types).</summary>
public sealed record RawCall(string Tool, string RawArguments) : PlanMove;

public delegate PlanMove Plan(PlanTurn turn);

/// <summary>
/// The scripted reasoning provider of the typed acceptance runner (master plan 7.8 providerMode "scripted"). It stands in
/// for Claude/Gemini/OpenAI behind <see cref="IReasoningProvider"/> and for the live voice service behind
/// <c>ILiveTransport</c>. A case registers plans; each plan only emits tool calls a real model could plausibly emit from
/// the instruction text and the tool results the product returned. It never sees fixture truth or verifier expectations,
/// so a pass proves orchestration and safety, not model intelligence.
/// </summary>
public sealed class ScriptedModel : IReasoningProvider
{
    private readonly List<(Func<string, bool> When, Plan Plan, string Name)> _plans = [];
    public ProviderKind Kind => ProviderKind.Claude;
    public string Model => "scripted-u11a";
    public ProviderCapabilities Capabilities => new(true, true, false, 128);

    public int Conversations;
    public int Rounds;
    public int ToolCallsEmitted;
    public readonly ConcurrentQueue<string> Instructions = new();
    public readonly ConcurrentQueue<SeenResult> AllSeen = new();
    /// <summary>Everything the product sent to the model (instructions, tool results), for data-leak checks (A12).</summary>
    public readonly ConcurrentQueue<string> Transcript = new();
    /// <summary>Optional delay per round (simulates model latency; used for cancel/pause cases).</summary>
    public Func<PlanTurn, CancellationToken, Task>? BeforeRound { get; set; }

    public ScriptedModel On(Func<string, bool> when, Plan plan, string name = "plan") { lock (_plans) _plans.Add((when, plan, name)); return this; }
    public ScriptedModel OnContains(string text, Plan plan) => On(i => i.Contains(text, StringComparison.OrdinalIgnoreCase), plan, text);

    public Plan Resolve(string instruction)
    {
        lock (_plans)
            foreach (var p in _plans) if (p.When(instruction)) return p.Plan;
        return _ => new Reply("Sorry, I'm not sure how to help with that.");
    }

    public IProviderConversation StartConversation(string systemInstruction, IReadOnlyList<ToolDefinition> tools)
    {
        Interlocked.Increment(ref Conversations);
        return new Conversation(this);
    }

    public Task<ProviderCheckResult> CheckAsync(CancellationToken ct) => Task.FromResult(new ProviderCheckResult(true, "scripted"));

    /// <summary>The instruction as the classic run coordinator phrases it ("Instruction: ..."), without context lines.</summary>
    public static string InstructionOf(string userText)
    {
        var i = userText.LastIndexOf("Instruction: ", StringComparison.Ordinal);
        return i >= 0 ? userText[(i + "Instruction: ".Length)..].Trim() : userText.Trim();
    }

    private sealed class Conversation(ScriptedModel m) : IProviderConversation
    {
        private string _instruction = "";
        private string _fullUserText = "";
        private readonly List<SeenResult> _seen = [];
        private readonly Dictionary<string, (string Tool, JsonObject Args)> _pending = new(StringComparer.Ordinal);
        private int _round;
        private int _callSeq;

        public void AddUserText(string text)
        {
            _fullUserText = text;
            _instruction = InstructionOf(text);
            m.Instructions.Enqueue(_instruction);
            m.Transcript.Enqueue(text);
        }

        public void AddToolResults(IReadOnlyList<ToolCallOutput> outputs)
        {
            foreach (var o in outputs)
            {
                var args = _pending.Remove(o.CallId, out var p) ? p.Args : [];
                var s = new SeenResult(o.Name, args, (JsonObject)o.Result.DeepClone());
                _seen.Add(s);
                m.AllSeen.Enqueue(s);
                m.Transcript.Enqueue(o.Result.ToJsonString());
            }
        }

        public async IAsyncEnumerable<ProviderEvent> StreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref m.Rounds);
            var turn = new PlanTurn(_instruction, _seen.ToList(), _round++, _fullUserText.Contains("background task", StringComparison.OrdinalIgnoreCase) ? "task" : "classic");
            if (m.BeforeRound is { } wait) await wait(turn, ct).ConfigureAwait(false);
            var move = m.Resolve(_instruction)(turn);
            yield return new UsageEvent(0, 0);
            switch (move)
            {
                case Reply r:
                    yield return new TextDeltaEvent(r.Text);
                    yield return new CompletedEvent("end_turn");
                    break;
                case ProviderFailure f:
                    yield return new ProviderErrorEvent(f.Kind, f.Message, f.Kind == ProviderErrorKind.RateLimited ? 429 : null);
                    break;
                case RawCall raw:
                {
                    var id = "c" + ++_callSeq;
                    Interlocked.Increment(ref m.ToolCallsEmitted);
                    yield return new ToolCallStartedEvent(id, raw.Tool);
                    yield return new ToolCallCompletedEvent(id, raw.Tool, raw.RawArguments);
                    yield return new CompletedEvent("tool_use");
                    break;
                }
                case CallTools c:
                    foreach (var (tool, args) in c.Calls)
                    {
                        var id = "c" + ++_callSeq;
                        _pending[id] = (tool, (JsonObject)args.DeepClone());
                        Interlocked.Increment(ref m.ToolCallsEmitted);
                        yield return new ToolCallStartedEvent(id, tool);
                        yield return new ToolCallCompletedEvent(id, tool, args.ToJsonString());
                    }
                    yield return new CompletedEvent("tool_use");
                    break;
            }
        }
    }
}

/// <summary>Counts every time the product asks for a provider (a model roundtrip would follow).</summary>
public sealed class CountingProviders(IReasoningProvider? provider) : IProviderSelector
{
    public int Calls;
    public IReasoningProvider? Provider { get; set; } = provider;
    public IReasoningProvider? Current() { Interlocked.Increment(ref Calls); return Provider; }
}

/// <summary>
/// The live voice service, scripted: when the user's typed text arrives (the companion's text bar), the same plans
/// drive tool calls through <c>LiveToolCall</c>, read the tool responses the companion sends back, and end the turn
/// with spoken text. Context sent by the app (chat, screen updates) is answered by <see cref="OnContext"/>.
/// </summary>
public sealed class ScriptedLiveTransport(ScriptedModel model) : ILiveTransport
{
    public string Name => "scripted-live";
    public bool IsOpen { get; private set; }
    public event Action<LiveServerEvent>? Received;
    public readonly ConcurrentQueue<LiveToolResponse> Responses = new();
    public readonly ConcurrentQueue<string> Said = new();
    private string _instruction = "";
    private readonly List<SeenResult> _seen = [];
    private readonly Dictionary<string, (string Tool, JsonObject Args)> _pending = new(StringComparer.Ordinal);
    private int _round, _seq, _outstanding;
    private TaskCompletionSource _turnDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>What the model does when app context (chat, screen) arrives instead of user words. Default: nothing.</summary>
    public Plan? OnContext { get; set; }
    private bool _contextTurn;

    public Task TurnDone => _turnDone.Task;

    public Task ConnectAsync(LiveSetup setup, CancellationToken ct) { IsOpen = true; return Task.CompletedTask; }
    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct) => Task.CompletedTask;
    public Task SendAudioStreamEndAsync(CancellationToken ct) => Task.CompletedTask;
    public Task SendImageAsync(byte[] image, string mimeType, CancellationToken ct) => Task.CompletedTask;

    /// <summary>User text from the companion's text bar, or app context (see <see cref="BeginContext"/>).</summary>
    public Task SendTextAsync(string text, CancellationToken ct)
    {
        lock (_seen)
        {
            _instruction = text; _seen.Clear(); _round = 0; _pending.Clear();
            _turnDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Interlocked.Increment(ref model.Conversations);
        model.Instructions.Enqueue(text);
        model.Transcript.Enqueue(text);
        _ = Task.Run(Step);
        return Task.CompletedTask;
    }

    /// <summary>The next SendTextAsync is app context, not the user's words.</summary>
    public void BeginContext() => _contextTurn = true;

    public Task SendToolResponseAsync(IReadOnlyList<LiveToolResponse> responses, CancellationToken ct)
    {
        var last = false;
        lock (_seen)
        {
            foreach (var r in responses)
            {
                Responses.Enqueue(r);
                var args = _pending.Remove(r.Id, out var p) ? p.Args : [];
                var s = new SeenResult(r.Name, args, (JsonObject)r.Response.DeepClone());
                _seen.Add(s);
                model.AllSeen.Enqueue(s);
                model.Transcript.Enqueue(r.Response.ToJsonString());
            }
            _outstanding -= responses.Count;
            last = _outstanding <= 0;
        }
        if (last) _ = Task.Run(Step);
        return Task.CompletedTask;
    }

    private async Task Step()
    {
        PlanTurn turn;
        bool context;
        lock (_seen) { turn = new PlanTurn(_instruction, _seen.ToList(), _round++, "live"); context = _contextTurn; }
        Interlocked.Increment(ref model.Rounds);
        if (model.BeforeRound is { } wait) await wait(turn, CancellationToken.None).ConfigureAwait(false);
        var move = context ? (OnContext ?? (_ => new Reply("")))(turn) : model.Resolve(turn.Instruction)(turn);
        switch (move)
        {
            case CallTools c:
            {
                var calls = new List<LiveFunctionCall>();
                lock (_seen)
                    foreach (var (tool, args) in c.Calls)
                    {
                        var id = "l" + ++_seq;
                        _pending[id] = (tool, (JsonObject)args.DeepClone());
                        calls.Add(new LiveFunctionCall(id, tool, (JsonObject)args.DeepClone()));
                    }
                lock (_seen) _outstanding = calls.Count;
                Interlocked.Add(ref model.ToolCallsEmitted, calls.Count);
                Received?.Invoke(new LiveToolCall(calls));
                break;
            }
            case Reply r:
                if (r.Text.Length > 0) { Said.Enqueue(r.Text); Received?.Invoke(new LiveOutputText(r.Text)); }
                Received?.Invoke(new LiveTurnComplete());
                _contextTurn = false;
                _turnDone.TrySetResult();
                break;
            default:
                Received?.Invoke(new LiveTurnComplete());
                _contextTurn = false;
                _turnDone.TrySetResult();
                break;
        }
    }

    /// <summary>Lets a test raise a service event directly (e.g. an assistant echo).</summary>
    public void Raise(LiveServerEvent e) => Received?.Invoke(e);

    public ValueTask DisposeAsync() { IsOpen = false; return ValueTask.CompletedTask; }
}
