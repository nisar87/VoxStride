using System.Diagnostics;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Voice;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §5/§14 responsiveness (2026-12-04): stopping and muting must work at once while something is running, measured here
/// against a tool that would otherwise run for 30 s (FIXTURE: fake transport and microphone, real companion, broker and
/// approvals). The times are printed (RESPONSIVE …) and bounded generously so a slow CI machine doesn't flake.
/// </summary>
public sealed class ResponsivenessTests : IAsyncDisposable
{
    private sealed class Mic : IAudioCaptureDevice
    {
        public string Label => "test mic";
        public int SampleRate => 16000;
        public event Action<byte[]>? DataAvailable;
        public event Action<string>? Error;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public void Emit(short amplitude)
        {
            var b = new byte[1600];
            for (var i = 0; i < 800; i++) { var s = (short)(i % 2 == 0 ? amplitude : -amplitude); b[2 * i] = (byte)(s & 0xFF); b[2 * i + 1] = (byte)((s >> 8) & 0xFF); }
            DataAvailable?.Invoke(b);
            _ = Error;
        }
    }

    /// <summary>A step that takes 30 s unless cancelled (a slow download, a long UI job).</summary>
    private sealed class SlowTool : ToolBase
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Stopwatch SinceCancel = new();
        public long CancelSeenMs = -1;
        public bool Finished;
        public override ToolDefinition Definition { get; } = new("test_slow", "A slow reversible job for tests.", Schema.Object(), RiskTier.LowReversible, true);
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            Started.TrySetResult();
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException) { CancelSeenMs = SinceCancel.ElapsedMilliseconds; throw; }
            Finished = true;
            return ToolResult.Ok(new JsonObject(), "done", true);
        }
    }

    /// <summary>Released on demand: a job that is still running while the user mutes.</summary>
    private sealed class GatedTool : ToolBase
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ToolDefinition Definition { get; } = new("test_gated", "A job that runs until released, for tests.", Schema.Object(), RiskTier.LowReversible, true);
        public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return ToolResult.Ok(new JsonObject(), "done", true);
        }
    }

    private sealed class Asks : ToolBase
    {
        public int Runs;
        public override ToolDefinition Definition { get; } = new("test_irreversible", "An irreversible step that asks first, for tests.", Schema.Object(), RiskTier.High, true);
        public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
            ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "test.irreversible", "d", "Delete it?", [], RiskTier.High)));
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) { Runs++; return ValueTask.FromResult(ToolResult.Ok(new JsonObject(), "deleted", true)); }
    }

    private sealed class NoClick : IUserApproval
    {
        public async Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct)
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return null;
        }
    }

    private readonly Mic _mic = new();
    private readonly FakeSpeaker _speaker = new();
    private readonly FakeTransports _transports = new();
    private readonly SlowTool _slow = new();
    private readonly GatedTool _gated = new();
    private readonly Asks _asks = new();
    private readonly LiveCompanion _c;

    public ResponsivenessTests()
    {
        var hub = new AudioHub(() => _mic) { AutoGainEnabled = false };
        var registry = new ToolRegistry().Add(_slow).Add(_gated).Add(_asks);
        var authority = new RunAuthority(TimeProvider.System);
        var approval = new LiveApproval(new NoClick(), TimeProvider.System);
        var broker = new ToolBroker(registry, authority, new InMemoryJournal(), approval, new NoStandingRules(), new RecordingSink(), TimeProvider.System);
        _c = new LiveCompanion(_transports.Create, hub, _speaker, registry, broker, authority, approval, null,
            new LiveOptions { TranscriptGrace = TimeSpan.FromMilliseconds(200), Hangover = TimeSpan.FromMilliseconds(100), AnswerGuard = TimeSpan.FromMilliseconds(50) }, TimeProvider.System);
    }

    public async ValueTask DisposeAsync() => await _c.DisposeAsync();

    private FakeLiveTransport T => _transports[^1];

    private static async Task Until(Func<bool> condition, int ms = 5000)
    {
        for (var i = 0; i < ms / 10 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "condition not reached in time");
    }

    [Fact]
    public async Task StopCancelsARunningJobAtOnceAndTheModelIsToldItWasCancelled()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("download the big file"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_slow", new JsonObject())]));
        await _slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        T.Raise(new LiveAudio(new byte[4800], 24000));      // it is talking too
        await Until(() => _speaker.Chunks > 0);
        _slow.SinceCancel.Start();
        _c.Hush();                                           // the Stop hotkey, and now a spoken "stop" (StopPhrases)
        await Until(() => T.ToolResponses.Count == 1);
        var responded = _slow.SinceCancel.ElapsedMilliseconds;
        Console.WriteLine($"RESPONSIVE stop: job saw cancellation after {_slow.CancelSeenMs} ms, model told after {responded} ms");
        Assert.InRange(_slow.CancelSeenMs, 0, 1000);
        Assert.InRange(responded, 0, 2000);
        Assert.False(_slow.Finished);
        Assert.False(_speaker.IsPlaying);                    // the voice stopped too
        Assert.Equal("cancelled", T.ToolResponses[0].Response["error"]?.GetValue<string>());
        Assert.True(_c.IsOn);                                // the conversation stays open
        Assert.NotEqual(CompanionState.Error, _c.State);
    }

    [Fact]
    public async Task MutingWhileAJobRunsTakesEffectAtOnceAndDoesNotStopTheJob()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("organize my downloads"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_gated", new JsonObject())]));
        await _gated.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var sw = Stopwatch.StartNew();
        _c.SetMicMuted(true);
        var muteMs = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"RESPONSIVE mute during a job: {muteMs:0.0} ms");
        Assert.True(_c.MicMuted);
        Assert.InRange(muteMs, 0, 500);
        var before = T.AudioChunks;
        for (var i = 0; i < 10; i++) _mic.Emit(5000);      // the user keeps talking: nothing is sent
        await Task.Delay(100);
        Assert.Equal(before, T.AudioChunks);
        _gated.Release.TrySetResult();                       // the job itself carries on and finishes
        await Until(() => T.ToolResponses.Count == 1);
        Assert.Equal("Success", T.ToolResponses[0].Response["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task StopWhileWaitingForAYesDeclinesAndNothingHappens()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("delete the old backups"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "test_irreversible", new JsonObject())]));
        await Until(() => _c.State == CompanionState.AwaitingYes);
        var sw = Stopwatch.StartNew();
        _c.Hush();
        await Until(() => T.ToolResponses.Count == 1);
        Console.WriteLine($"RESPONSIVE stop during a question: answered after {sw.ElapsedMilliseconds} ms");
        Assert.InRange(sw.ElapsedMilliseconds, 0, 2000);
        Assert.Equal(0, _asks.Runs);
        Assert.Equal("approval_declined", T.ToolResponses[0].Response["error"]?.GetValue<string>());
    }
}
