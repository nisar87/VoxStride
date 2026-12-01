using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// U9 golden path: the native live voice path stays the baseline. These pin barge-in, captions, the approval lifecycle,
/// "no proceed" in live mode, that long work never blocks the voice, multilingual and corrected requests, and per-turn
/// latency marks. All with a scripted transport and synthetic audio: real speech, accents and noise are owner checks.
/// </summary>
public sealed class U9LiveGoldenPathTests : IAsyncDisposable
{
    private sealed class Mic : IAudioCaptureDevice
    {
        public string Label => "test mic";
        public int SampleRate => 16000;
        public event Action<byte[]>? DataAvailable;
        public event Action<string>? Error;
        public void Start() { _ = Error; }
        public void Stop() { }
        public void Dispose() { }
        public void Emit(short a) { var b = new byte[1600]; for (var i = 0; i < 800; i++) { var s = (short)(i % 2 == 0 ? a : -a); b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8); } DataAvailable?.Invoke(b); }
    }

    private sealed class SlowTool : ToolBase
    {
        public TaskCompletionSource Gate { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Started, Cancelled;
        public override ToolDefinition Definition { get; } = new("test_slow", "long job", Schema.Object(), RiskTier.LowReversible, true);
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            Interlocked.Increment(ref Started);
            try { await Gate.Task.WaitAsync(ct); }
            catch (OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
            return ToolResult.Ok(new JsonObject(), "Done.", true);
        }
    }

    private sealed class WriteTool : ToolBase
    {
        public int Runs;
        public override ToolDefinition Definition { get; } = new("test_write", "write", Schema.Object(), RiskTier.LowReversible, true);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) { Interlocked.Increment(ref Runs); return ValueTask.FromResult(ToolResult.Ok(new JsonObject(), "Created.", true)); }
    }

    private sealed class ReadTool : ToolBase
    {
        public override ToolDefinition Definition { get; } = new("system_test_read", "read the user's own PC state", Schema.Object(), RiskTier.Read, false);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) => ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["free"] = "120 GB" }, "120 GB free.", true));
    }

    private sealed class DeleteTool : ToolBase
    {
        public int Runs;
        public override ToolDefinition Definition { get; } = new("test_delete", "delete", Schema.Object(), RiskTier.High, true);
        public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, "test_delete", "files.recycle", "digest-1", "Move 12 files to the Recycle Bin?", ["12 files"], RiskTier.High)));
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) { Runs++; return ValueTask.FromResult(ToolResult.Ok(new JsonObject(), "Recycled.", true)); }
    }

    private sealed class NoClick : IUserApproval
    {
        public int Asked;
        public async Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct)
        {
            Asked++;
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return null;
        }
    }

    private readonly Mic _mic = new();
    private readonly FakeSpeaker _speaker = new();
    private readonly List<FakeLiveTransport> _transports = [];
    private readonly ToolRegistry _registry = new();
    private readonly SlowTool _slow = new();
    private readonly WriteTool _write = new();
    private readonly DeleteTool _delete = new();
    private readonly NoClick _click = new();
    private readonly LiveApproval _approval;
    private readonly LiveCompanion _c;
    private readonly List<LiveTurnTiming> _timings = [];
    private readonly List<CompanionCaption> _captions = [];

    public U9LiveGoldenPathTests()
    {
        _registry.Add(_slow).Add(_write).Add(new ReadTool()).Add(_delete);
        var authority = new RunAuthority(TimeProvider.System);
        _approval = new LiveApproval(_click, TimeProvider.System);
        var broker = new ToolBroker(_registry, authority, new InMemoryJournal(), _approval, new NoStandingRules(), new RecordingSink(), TimeProvider.System);
        _c = new LiveCompanion(() => { var t = new FakeLiveTransport(); _transports.Add(t); return t; }, new AudioHub(() => _mic) { AutoGainEnabled = false }, _speaker,
            _registry, broker, authority, _approval, null,
            new LiveOptions { TranscriptGrace = TimeSpan.FromMilliseconds(200), Hangover = TimeSpan.FromMilliseconds(100), AnswerGuard = TimeSpan.FromMilliseconds(50), AnswerSettle = TimeSpan.FromMilliseconds(400) }, TimeProvider.System);
        _c.TurnTimed += t => { lock (_timings) _timings.Add(t); };
        _c.Caption += c => { lock (_captions) _captions.Add(c); };
    }

    public async ValueTask DisposeAsync() => await _c.DisposeAsync();
    private FakeLiveTransport T => _transports[^1];
    private static async Task Until(Func<bool> condition, int ms = 5000)
    {
        for (var i = 0; i < ms / 10 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "condition not reached in time");
    }
    private int Responses { get { lock (T.Sent) return T.ToolResponses.Count; } }

    [Fact]
    public async Task TheLiveSessionKeepsEveryToolAndNoLoader()
    {
        // decision: the Gemini Live API takes its tools once per connection; a narrowed set could hide a tool for the rest
        // of a long conversation, so the live path keeps every definition (see U09.md)
        await _c.StartAsync();
        Assert.Equal(_registry.Definitions.Count, T.Setup!.Tools.Count);
        Assert.DoesNotContain(T.Setup.Tools, t => t.Name == VoxStride.Core.Agent.ToolSelector.LoaderName);
        Assert.Contains("Do not ask \"shall I proceed?\"", T.Setup.SystemInstruction);
    }

    [Fact]
    public async Task ALongToolNeverBlocksTheVoiceOrAnInterruption()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("start the long job please"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_slow", new JsonObject())]));
        await Until(() => _slow.Started == 1);
        // the tool is still running: the voice keeps playing, captions keep updating, and an interruption stops it at once
        T.Raise(new LiveOutputText("Sure, give me a second."));
        T.Raise(new LiveAudio(new byte[4800], 24000));
        await Until(() => _speaker.Chunks > 0);
        T.Raise(new LiveInterrupted());
        // the companion stops the voice FIRST and only then closes the caption (LiveCompanion, case LiveInterrupted), on the
        // transport's thread: waiting for the speaker alone raced with the caption (CI 46627088875 attempt 1). Wait for both
        // effects of the interruption, then check them.
        bool CaptionClosed() { lock (_captions) return _captions.Any(c => c is { Speaker: CaptionSpeaker.Assistant, TurnEnded: true, Text: "Sure, give me a second." }); }
        await Until(() => _speaker.Clears > 0 && CaptionClosed());
        Assert.False(_speaker.IsPlaying);
        Assert.Equal(0, Responses);                               // the job is still running, untouched by the interruption
        Assert.True(CaptionClosed());
        _slow.Gate.SetResult();
        await Until(() => Responses == 1);
        Assert.Equal("Success", T.ToolResponses[0].Response["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task StopDuringWorkCancelsTheToolAndTheConversationGoesOn()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("do the long job"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_slow", new JsonObject())]));
        await Until(() => _slow.Started == 1);
        _c.Hush();                                                 // the Stop hotkey / "stop"
        await Until(() => _slow.Cancelled == 1 && Responses == 1);
        Assert.NotEqual("Success", T.ToolResponses[0].Response["outcome"]!.GetValue<string>());
        Assert.True(_c.IsOn);
        await _c.SendTextAsync("ok, what's the free space?");
        T.Raise(new LiveToolCall([new LiveFunctionCall("c2", "system_test_read", new JsonObject())]));
        await Until(() => Responses == 2);
        Assert.Equal("Success", T.ToolResponses[1].Response["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("Excel file bana do aaj ke mausam ki")]                  // Roman Urdu
    [InlineData("آج کے موسم کی ایکسل فائل بنا دو")]                      // Urdu script
    [InlineData("yaar please weather wali Excel sheet bana do na")]      // mixed English/Urdu
    [InlineData("uh, umm, make, no wait, make a NEW Excel file for the weather")] // fillers and a self-correction
    public async Task WordsInAnyLanguageAuthorizeTheReversibleActionWithoutProceed(string words)
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText(words));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_write", new JsonObject())]));
        await Until(() => Responses == 1);
        Assert.Equal(1, _write.Runs);
        Assert.Equal(0, _click.Asked);                             // nobody was asked to say "proceed"
    }

    [Theory]
    [InlineData("haan", 1)]
    [InlineData("جی ہاں", 1)]
    [InlineData("ہاں کر دو", 1)]
    [InlineData("nahi", 0)]
    [InlineData("نہیں", 0)]
    [InlineData("نہیں رہنے دو", 0)]
    public async Task AnIrreversibleActionWaitsForAYesInUrduOrEnglish(string answer, int runs)
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("purane screenshots delete kar do"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_delete", new JsonObject())]));
        await Until(() => _approval.IsWaitingForVoice);
        Assert.Equal(CompanionState.AwaitingYes, _c.State);
        T.Raise(new LiveTurnComplete());
        await Task.Delay(80);
        for (var i = 0; i < 3; i++) _mic.Emit(4000);               // the user starts answering after the question
        T.Raise(new LiveInputText(answer));
        await Until(() => Responses == 1);
        Assert.Equal(runs, _delete.Runs);
        Assert.False(_approval.IsWaitingForVoice);                 // the question is closed either way
    }

    private async Task AskDelete()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("purane screenshots delete kar do"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_delete", new JsonObject())]));
        await Until(() => _approval.IsWaitingForVoice);
        T.Raise(new LiveTurnComplete());
        await Task.Delay(80);
        for (var i = 0; i < 3; i++) _mic.Emit(4000);
    }

    /// <summary>Review 1: transcription arrives in pieces. A first piece that looks like "yes" must never run the
    /// irreversible action when the rest of the answer says no.</summary>
    [Theory]
    [InlineData("جی", " نہیں")]
    [InlineData("haan", " nahi ruko")]
    [InlineData("ji", " nahi")]
    [InlineData("yes", " no wait")]
    [InlineData("ہاں", " مت کرو")]
    public async Task AYesFollowedByANoInPiecesIsANo(string first, string rest)
    {
        await AskDelete();
        T.Raise(new LiveInputText(first));
        T.Raise(new LiveInputText(rest));
        await Until(() => Responses == 1);
        Assert.Equal(0, _delete.Runs);
    }

    [Fact]
    public async Task AYesCountsOnlyAfterTheUserStopsTalkingAndNoMoreWordsCome()
    {
        await AskDelete();
        T.Raise(new LiveInputText("haan"));
        for (var i = 0; i < 20; i++) { _mic.Emit(4000); await Task.Delay(20); }  // still talking: the yes is not taken yet
        Assert.Equal(0, _delete.Runs);
        Assert.True(_approval.IsWaitingForVoice);
        await Until(() => Responses == 1);                                     // quiet now: the complete answer was yes
        Assert.Equal(1, _delete.Runs);
    }

    [Fact]
    public async Task ABareJiIsNotAYesForAnIrreversibleAction()
    {
        await AskDelete();
        T.Raise(new LiveInputText("جی"));
        await Task.Delay(500);                                                 // well past the settle time
        Assert.True(_approval.IsWaitingForVoice);                              // still asking ("ji?" can mean "pardon?")
        Assert.Equal(0, _delete.Runs);
        T.Raise(new LiveInputText(" ہاں"));                                    // "جی ہاں" = yes
        await Until(() => Responses == 1);
        Assert.Equal(1, _delete.Runs);
    }

    [Fact]
    public async Task ACorrectionAfterTheQuestionCancelsIt()
    {
        // "delete them... no wait, don't" — even if the model already asked to delete, the user's correction wins
        await _c.StartAsync();
        T.Raise(new LiveInputText("delete the old screenshots"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_delete", new JsonObject())]));
        await Until(() => _approval.IsWaitingForVoice);
        T.Raise(new LiveTurnComplete());
        await Task.Delay(80);
        for (var i = 0; i < 3; i++) _mic.Emit(4000);
        T.Raise(new LiveInputText("no wait"));
        await Until(() => Responses == 1);
        Assert.Equal(0, _delete.Runs);
    }

    [Fact]
    public async Task TurnLatencyIsMeasuredFromTheEndOfSpeechAndFromTypedText()
    {
        await _c.StartAsync();
        for (var i = 0; i < 4; i++) _mic.Emit(4000);              // speech
        await Task.Delay(150);
        for (var i = 0; i < 3; i++) _mic.Emit(10);                // silence after the hangover ends the user's turn
        await Until(() => T.StreamEnds == 1);
        T.Raise(new LiveInputText("what's the time"));
        T.Raise(new LiveAudio(new byte[4800], 24000));
        T.Raise(new LiveTurnComplete());
        await Until(() => _timings.Count == 1);
        Assert.NotNull(_timings[0].FirstAudioMs);
        Assert.False(_timings[0].Interrupted);

        await _c.SendTextAsync("and the free space?");
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "system_test_read", new JsonObject())]));
        await Until(() => Responses == 1);
        T.Raise(new LiveAudio(new byte[4800], 24000));
        T.Raise(new LiveInterrupted());
        T.Raise(new LiveTurnComplete());
        await Until(() => _timings.Count == 2);
        Assert.Equal(1, _timings[1].ToolCalls);
        Assert.NotNull(_timings[1].FirstToolCallMs);
        Assert.True(_timings[1].Interrupted);
    }

    [Fact]
    public async Task AContextOnlyTurnIsNotTimedAsAUserTurn()
    {
        await _c.StartAsync();
        await _c.SendContextAsync("(screen update)", fromVoxStride: true);
        T.Raise(new LiveAudio(new byte[4800], 24000));
        T.Raise(new LiveTurnComplete());
        await Task.Delay(100);
        Assert.Empty(_timings);
    }

    /// <summary>Exit criterion: 30+ varied mock turns including stop during work, interruptions, reads, changes and chat.
    /// No lost requests (every tool call answered exactly once), no stuck state, every user turn timed.</summary>
    [Fact]
    public async Task ThirtyTwoVariedTurnsLoseNothing()
    {
        await _c.StartAsync();
        var calls = 0;
        var firstAudio = new List<double>();
        for (var turn = 0; turn < 32; turn++)
        {
            var kind = turn % 6;
            await _c.SendTextAsync(kind switch
            {
                0 => "hi, how are you?",
                1 => "kitni jagah bachi hai C drive par?",
                2 => "make a new note for me",
                3 => "start the long job",
                4 => "tell me a long story",
                _ => "ایکسل فائل بنا دو",
            });
            switch (kind)
            {
                case 1:
                    T.Raise(new LiveToolCall([new LiveFunctionCall("r" + turn, "system_test_read", new JsonObject())])); calls++;
                    break;
                case 2 or 5:
                    T.Raise(new LiveToolCall([new LiveFunctionCall("w" + turn, "test_write", new JsonObject())])); calls++;
                    break;
                case 3:
                    _slow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var started = _slow.Started;
                    T.Raise(new LiveToolCall([new LiveFunctionCall("s" + turn, "test_slow", new JsonObject())])); calls++;
                    await Until(() => _slow.Started == started + 1);
                    if (turn % 2 == 1) _c.Hush(); else _slow.Gate.SetResult();   // stop during work, or let it finish
                    break;
            }
            var expected = calls;
            await Until(() => Responses == expected);
            T.Raise(new LiveAudio(new byte[4800], 24000));
            if (kind == 4) T.Raise(new LiveInterrupted());         // the user talks over a long answer
            T.Raise(new LiveTurnComplete());
            await Until(() => { lock (_timings) return _timings.Count == turn + 1; });
            lock (_timings) if (_timings[^1].FirstAudioMs is { } ms) firstAudio.Add(ms);
            _speaker.Clear();
        }
        Assert.Equal(calls, T.ToolResponses.Select(r => r.Id).Distinct().Count());   // every call answered exactly once
        Assert.Equal(calls, T.ToolResponses.Count);
        Assert.Equal(32, _timings.Count);
        Assert.True(_c.State is CompanionState.Listening or CompanionState.Speaking, _c.State.ToString());
        Assert.False(_approval.IsWaitingForVoice);
        firstAudio.Sort();
        Console.WriteLine($"U9-LIVE-MOCK turns=32 toolCalls={calls} localFirstAudioMs p50={firstAudio[firstAudio.Count / 2]:0.0} p95={firstAudio[(int)(firstAudio.Count * 0.95)]:0.0} " +
            "(scripted transport: local pipeline only, no network or model time)");
    }

    [Fact]
    public void TheLiveCodecReadsTheAudioPartOfUsage()
    {
        var u = Assert.IsType<LiveUsage>(Assert.Single(VoxStride.Providers.GeminiLiveCodec.Parse(
            """{"usageMetadata":{"promptTokenCount":1200,"responseTokenCount":300,"promptTokensDetails":[{"modality":"AUDIO","tokenCount":900},{"modality":"TEXT","tokenCount":300}],"responseTokensDetails":[{"modality":"AUDIO","tokenCount":280}]}}""", "m")));
        Assert.Equal((1200, 300, 900, 280), (u.InputTokens, u.OutputTokens, u.AudioInputTokens, u.AudioOutputTokens));
    }
}
