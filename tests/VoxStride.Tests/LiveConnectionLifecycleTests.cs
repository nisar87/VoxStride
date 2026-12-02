using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// Owner correction phase 2026-12-02, priority 1: "Couldn't connect — click the mic to retry", and clicking the mic did
/// not bring the voice back. These tests reproduce the lifecycle defects found in the code: a single failed reconnect
/// attempt ended the session, an expired resume handle was reused for every attempt, a failed quiet resume after an idle
/// close went straight to Error, the microphone stayed captured behind the Error state, a microphone that couldn't open
/// left "Listening" over a dead mic, and every cause showed the same message.
/// </summary>
public sealed class LiveConnectionLifecycleTests : IAsyncDisposable
{
    private sealed class Mic(bool broken = false) : IAudioCaptureDevice
    {
        public string Label => "test mic";
        public int SampleRate => 16000;
        public event Action<byte[]>? DataAvailable;
        public event Action<string>? Error;
        public void Start() { if (broken) throw new InvalidOperationException("No microphone device is available (device not found)."); _ = DataAvailable; _ = Error; }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class NeverApproves : IUserApproval
    {
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<Approval?>(null);
    }

    private readonly FakeTransports _transports = new();
    private readonly AudioHub _hub;
    private readonly List<LiveCompanion> _made = [];
    private readonly List<CompanionState> _states = [];

    public LiveConnectionLifecycleTests() => _hub = new AudioHub(() => new Mic()) { AutoGainEnabled = false };

    private LiveCompanion Make(AudioHub? hub = null, int backoffMs = 5)
    {
        var registry = new ToolRegistry();
        var authority = new RunAuthority(TimeProvider.System);
        var approval = new LiveApproval(new NeverApproves(), TimeProvider.System);
        var broker = new ToolBroker(registry, authority, new InMemoryJournal(), approval, new NoStandingRules(), new RecordingSink(), TimeProvider.System);
        var c = new LiveCompanion(_transports.Create, hub ?? _hub, new FakeSpeaker(), registry, broker, authority, approval, null,
            new LiveOptions { ReconnectBackoff = TimeSpan.FromMilliseconds(backoffMs), MaxReconnects = 3 }, TimeProvider.System);
        c.StateChanged += s => { lock (_states) _states.Add(s); };
        _made.Add(c);
        return c;
    }

    public async ValueTask DisposeAsync() { foreach (var c in _made) await c.DisposeAsync(); }

    private static async Task Until(Func<bool> condition, int ms = 3000)
    {
        for (var i = 0; i < ms / 10 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "condition not reached in time");
    }

    private static LiveConnectException Fails(LiveFailureKind k, string detail = "x") => new(new LiveFailure(k, detail));

    [Fact]
    public async Task FailedStartShowsTheRealReasonAndHoldsNothing()
    {
        _transports.Fail = (_, _) => Fails(LiveFailureKind.KeyRejected, "API key not valid");
        var c = Make();
        await c.StartAsync();
        Assert.Equal(CompanionState.Error, c.State);
        Assert.False(c.IsOn);
        Assert.Equal(LiveFailureKind.KeyRejected, c.LastFailure!.Kind);
        Assert.Equal(0, _hub.LeaseCount);                       // the mic is not captured behind "Couldn't connect"
        Assert.False(c.MicOpenForService);
        Assert.Contains("key", c.LastFailure.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ClickingTheMicAfterAFailureConnects()
    {
        // what the mic button does in the Error state: dispose the failed companion and start a new one
        _transports.Fail = (n, _) => n == 0 ? Fails(LiveFailureKind.Network, "No such host is known") : null;
        var first = Make();
        await first.StartAsync();
        Assert.Equal(CompanionState.Error, first.State);
        await first.DisposeAsync();
        var second = Make();
        await second.StartAsync();
        Assert.Equal(CompanionState.Listening, second.State);
        Assert.Null(second.LastFailure);
        Assert.Equal(1, _hub.LeaseCount);
    }

    [Fact]
    public async Task TheSameCompanionCanStartAgainAfterAFailure()
    {
        _transports.Fail = (n, _) => n == 0 ? Fails(LiveFailureKind.ServiceError, "503 UNAVAILABLE") : null;
        var c = Make();
        await c.StartAsync();
        Assert.Equal(CompanionState.Error, c.State);
        await c.StartAsync();
        Assert.Equal(CompanionState.Listening, c.State);
        Assert.Equal(1, _hub.LeaseCount);
    }

    [Fact]
    public async Task RepeatedMuteTogglingKeepsOneSessionAndOneMicLease()
    {
        var c = Make();
        await c.StartAsync();
        for (var i = 0; i < 50; i++) c.SetMicMuted(i % 2 == 0);
        Assert.False(c.MicMuted);
        Assert.Equal(CompanionState.Listening, c.State);
        Assert.Equal(1, _transports.Count);
        Assert.Equal(1, _hub.LeaseCount);
        Assert.True(c.MicOpenForService);
    }

    [Fact]
    public async Task OneFailedReconnectAttemptIsRetried()
    {
        var c = Make();
        await c.StartAsync();
        _transports.Fail = (n, _) => n == 1 ? Fails(LiveFailureKind.Network, "Unable to connect to the remote server") : null;
        _transports[^1].Raise(new LiveClosed("connection lost", true));
        await Until(() => _transports.Count == 3 && c.State == CompanionState.Listening);
        lock (_states) Assert.DoesNotContain(CompanionState.Error, _states);   // before the fix: Error after the first failed attempt
        Assert.Equal(1, _hub.LeaseCount);
    }

    [Fact]
    public async Task AnExpiredResumeHandleIsDroppedAfterAnIdleClose()
    {
        // The service closes a muted, silent session ("client inactivity"); the saved handle has expired meanwhile.
        var c = Make();
        await c.StartAsync();
        _transports[^1].Raise(new LiveResumeHandle("old-handle"));
        await Task.Delay(50);
        _transports.Fail = (_, setup) => setup.ResumeHandle is not null ? new InvalidOperationException("Session resumption handle is invalid or expired") : null;
        _transports[^1].Raise(new LiveClosed("Session closed due to client inactivity.", true));
        await Until(() => c.State == CompanionState.Listening && _transports.Count >= 2 && _transports[^1].IsOpen);
        Assert.Null(_transports[^1].Setup!.ResumeHandle);                  // a fresh session, not the dead handle again
        lock (_states) Assert.DoesNotContain(CompanionState.Error, _states); // before the fix: Error at once
    }

    [Fact]
    public async Task ARejectedKeyDuringReconnectStopsAtOnce()
    {
        var c = Make();
        await c.StartAsync();
        _transports.Fail = (_, _) => Fails(LiveFailureKind.KeyRejected, "API_KEY_INVALID");
        _transports[^1].Raise(new LiveClosed("connection lost", true));
        await Until(() => c.State == CompanionState.Error);
        Assert.Equal(LiveFailureKind.KeyRejected, c.LastFailure!.Kind);
        Assert.Equal(2, _transports.Count);                                  // one attempt: no calls burned on a dead key
        Assert.Equal(0, _hub.LeaseCount);
    }

    [Fact]
    public async Task DropsThatNeverRecoverEndInErrorAndReleaseTheMic()
    {
        var c = Make();
        await c.StartAsync();
        _transports.Fail = (_, _) => Fails(LiveFailureKind.Network, "connection reset");
        _transports[^1].Raise(new LiveClosed("connection lost", true));
        await Until(() => c.State == CompanionState.Error);
        Assert.Equal(1 + 3, _transports.Count);                             // MaxReconnects attempts, then stop (no endless retries)
        Assert.Equal(LiveFailureKind.KeepsDropping, c.LastFailure!.Kind);
        Assert.Equal(0, _hub.LeaseCount);                                    // before the fix the mic stayed captured
        Assert.False(c.MicOpenForService);
    }

    [Fact]
    public async Task AMicrophoneThatCannotOpenIsAnErrorNotListening()
    {
        var brokenHub = new AudioHub(() => new Mic(broken: true)) { AutoGainEnabled = false };
        var c = Make(brokenHub);
        await c.StartAsync();                                               // before the fix: the exception escaped, "Listening" stayed
        Assert.Equal(CompanionState.Error, c.State);
        Assert.Equal(LiveFailureKind.MicrophoneUnavailable, c.LastFailure!.Kind);
        Assert.True(_transports[^1].Disposed);                              // the session to Google is closed again
        Assert.Equal(0, brokenHub.LeaseCount);
    }

    [Fact]
    public async Task StoppingWhileReconnectingEndsOffNotError()
    {
        var c = Make(backoffMs: 2000);
        await c.StartAsync();
        _transports.Fail = (_, _) => Fails(LiveFailureKind.Network, "timed out");
        _transports[^1].Raise(new LiveClosed("connection lost", true));
        await Task.Delay(100);                                               // waiting before the first attempt
        await c.StopAsync("user");
        Assert.Equal(CompanionState.Off, c.State);
        Assert.Equal(0, _hub.LeaseCount);
    }

    [Fact]
    public async Task ADeadConnectionAfterSleepIsReplaced()
    {
        // after sleep/wake the socket is gone and the transport reports a close: the companion reconnects on its own
        var c = Make();
        await c.StartAsync();
        _transports[^1].Raise(new LiveClosed("connection lost", true));
        await Until(() => _transports.Count == 2 && c.State == CompanionState.Listening);
        Assert.True(_transports[0].Disposed);
    }
}

public sealed class LiveFailureTests
{
    [Theory]
    [InlineData("API key not valid. Please pass a valid API key.", LiveFailureKind.KeyRejected)]
    [InlineData("PERMISSION_DENIED: the caller does not have permission", LiveFailureKind.KeyRejected)]
    [InlineData("You exceeded your current quota, please check your plan and billing details.", LiveFailureKind.QuotaReached)]
    [InlineData("RESOURCE_EXHAUSTED", LiveFailureKind.QuotaReached)]
    [InlineData("models/gemini-x-live is not found for API version v1beta, or is not supported for bidiGenerateContent.", LiveFailureKind.ModelUnavailable)]
    [InlineData("No such host is known. (generativelanguage.googleapis.com:443)", LiveFailureKind.Network)]
    [InlineData("The operation was canceled.", LiveFailureKind.Network)]
    [InlineData("Internal error encountered.", LiveFailureKind.ServiceError)]
    [InlineData("Session resumption handle is invalid", LiveFailureKind.ResumeExpired)]
    [InlineData("something odd", LiveFailureKind.Unknown)]
    public void ClassifiesCommonGeminiErrors(string message, LiveFailureKind kind) => Assert.Equal(kind, LiveFailures.Classify(message).Kind);

    [Fact]
    public void AKeyProblemIsNotHiddenByTheLastModelsNotFound()
    {
        var worst = LiveFailures.MostInformative([LiveFailures.Classify("API key not valid"), LiveFailures.Classify("model is not found")]);
        Assert.Equal(LiveFailureKind.KeyRejected, worst.Kind);
    }

    [Fact]
    public void DiagnosticsNeverCarryTheKey()
    {
        var key = "AIza" + new string('Q', 35);   // built at run time (gitleaks)
        var f = LiveFailures.Classify($"API key not valid: {key}");
        Assert.DoesNotContain(key, f.Detail);
        Assert.True(f.Detail.Length <= 160);
    }

    [Fact]
    public void OnlyCausesThatCanClearOnTheirOwnAreRetried()
    {
        Assert.False(new LiveFailure(LiveFailureKind.KeyRejected, "").Retryable);
        Assert.False(new LiveFailure(LiveFailureKind.QuotaReached, "").Retryable);
        Assert.False(new LiveFailure(LiveFailureKind.ModelUnavailable, "").Retryable);
        Assert.True(new LiveFailure(LiveFailureKind.Network, "").Retryable);
        Assert.True(new LiveFailure(LiveFailureKind.ResumeExpired, "").Retryable);
    }
}

public sealed class MicButtonPolicyTests
{
    [Theory]
    [InlineData(CompanionState.Error, VoxStride.Core.Ux.MicAction.Start)]       // the reported case: click = retry
    [InlineData(CompanionState.Off, VoxStride.Core.Ux.MicAction.Start)]
    [InlineData(CompanionState.Listening, VoxStride.Core.Ux.MicAction.ToggleMute)]
    [InlineData(CompanionState.Speaking, VoxStride.Core.Ux.MicAction.ToggleMute)]
    [InlineData(CompanionState.Reconnecting, VoxStride.Core.Ux.MicAction.ToggleMute)] // the user can always cut the mic
    public void EveryLiveStateHasAClearAction(CompanionState s, VoxStride.Core.Ux.MicAction a) =>
        Assert.Equal(a, VoxStride.Core.Ux.MicButtonPolicy.Decide(true, true, s, starting: false));

    [Fact]
    public void NoCompanionYetStarts() => Assert.Equal(VoxStride.Core.Ux.MicAction.Start, VoxStride.Core.Ux.MicButtonPolicy.Decide(true, true, null, false));

    [Fact]
    public void AClickDuringAStartIsAnsweredNotIgnored() =>
        Assert.Equal(VoxStride.Core.Ux.MicAction.StillConnecting, VoxStride.Core.Ux.MicButtonPolicy.Decide(true, true, CompanionState.Error, starting: true));

    [Fact]
    public void WithoutGeminiTheClassicVoiceOrSetupOpens()
    {
        Assert.Equal(VoxStride.Core.Ux.MicAction.ClassicTalk, VoxStride.Core.Ux.MicButtonPolicy.Decide(false, true, null, false));
        Assert.Equal(VoxStride.Core.Ux.MicAction.OpenProviders, VoxStride.Core.Ux.MicButtonPolicy.Decide(false, false, null, false));
    }
}

public sealed class MuteAcrossRestartTests
{
    [Theory]
    [InlineData(false, true, true, true)]    // muted, then sleep/wake: still muted
    [InlineData(false, false, true, false)]  // muted, then the user clicks the mic: they want to talk
    [InlineData(true, false, false, true)]   // the whole app is muted
    [InlineData(false, true, false, false)]  // wasn't muted: not muted
    public void ADeliberateMuteSurvivesAnAutomaticRestart(bool appMuted, bool automatic, bool mutedBefore, bool expected) =>
        Assert.Equal(expected, VoxStride.Core.Ux.MicButtonPolicy.StartMuted(appMuted, automatic, mutedBefore));
}

public sealed class TypedTextWhileDisconnectedTests : IAsyncDisposable
{
    private sealed class NeverApproves : IUserApproval
    {
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<Approval?>(null);
    }

    private sealed class Mic : IAudioCaptureDevice
    {
        public string Label => "m"; public int SampleRate => 16000;
        public event Action<byte[]>? DataAvailable; public event Action<string>? Error;
        public void Start() { _ = DataAvailable; _ = Error; } public void Stop() { } public void Dispose() { }
    }

    private readonly FakeTransports _t = new();
    private readonly LiveCompanion _c;

    public TypedTextWhileDisconnectedTests()
    {
        var reg = new ToolRegistry(); var auth = new RunAuthority(TimeProvider.System); var ap = new LiveApproval(new NeverApproves(), TimeProvider.System);
        _c = new LiveCompanion(_t.Create, new AudioHub(() => new Mic()) { AutoGainEnabled = false }, new FakeSpeaker(), reg,
            new ToolBroker(reg, auth, new InMemoryJournal(), ap, new NoStandingRules(), new RecordingSink(), TimeProvider.System), auth, ap, null, new LiveOptions(), TimeProvider.System);
    }

    public async ValueTask DisposeAsync() => await _c.DisposeAsync();

    [Fact]
    public async Task TextIsReportedAsNotSentWhenThereIsNoConnection()
    {
        _t.Fail = (_, _) => new LiveConnectException(new LiveFailure(LiveFailureKind.Network, "offline"));
        await _c.StartAsync();
        Assert.False(await _c.SendTextAsync("make a pdf"));                // before: silently dropped
    }

    [Fact]
    public async Task TextIsSentWhenConnected()
    {
        await _c.StartAsync();
        Assert.True(await _c.SendTextAsync("hello"));
        Assert.Contains("text:hello", _t[^1].Sent);
    }
}
