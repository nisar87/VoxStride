using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using VoxStride.Core.Ux;
using VoxStride.Core.Voice;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U10 / owner decision 2026-12-01 (privacy audit P-1): Live mode streams microphone audio to Google Gemini, so it
/// needs a separate consent (also after an upgrade), shows a real-state indicator, and no text may claim otherwise.</summary>
public sealed class U10LivePrivacyTests : IAsyncDisposable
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
        public void Emit(short amplitude, int bytes = 1600)
        {
            var b = new byte[bytes];
            for (var i = 0; i < bytes / 2; i++) { var s = (short)(i % 2 == 0 ? amplitude : -amplitude); b[2 * i] = (byte)(s & 0xFF); b[2 * i + 1] = (byte)((s >> 8) & 0xFF); }
            DataAvailable?.Invoke(b);
            _ = Error;
        }
    }

    private readonly Mic _mic = new();
    private readonly List<FakeLiveTransport> _transports = [];
    private bool _consent;
    private readonly LiveCompanion _c;

    public U10LivePrivacyTests()
    {
        var reg = new ToolRegistry();
        var auth = new RunAuthority(TimeProvider.System);
        var broker = new ToolBroker(reg, auth, new InMemoryJournal(), new AutoApprove(), new NoStandingRules(), new RecordingSink(), TimeProvider.System);
        _c = new LiveCompanion(() => { var t = new FakeLiveTransport(); _transports.Add(t); return t; }, new AudioHub(() => _mic) { AutoGainEnabled = false }, new FakeSpeaker(),
            reg, broker, auth, null, null, new LiveOptions { Hangover = TimeSpan.FromMilliseconds(50), MayStreamAudio = () => _consent }, TimeProvider.System);
    }

    public async ValueTask DisposeAsync() => await _c.DisposeAsync();

    private static async Task Until(Func<bool> c, int ms = 3000) { for (var i = 0; i < ms / 20 && !c(); i++) await Task.Delay(20); Assert.True(c(), "condition not reached in time"); }

    private int Chunks => _transports.Sum(t => t.AudioChunks);

    [Fact]
    public async Task No_audio_reaches_the_service_before_consent_and_none_after_it_is_withdrawn()
    {
        await _c.StartAsync();                                         // no consent: the session never opens
        Assert.Empty(_transports);
        Assert.Equal(CompanionState.Off, _c.State);
        Assert.False(_c.MicOpenForService);
        for (var i = 0; i < 5; i++) _mic.Emit(8000);
        await Task.Delay(100);
        Assert.Equal(0, Chunks);

        _consent = true;
        var changes = 0;
        _c.AudioPathChanged += () => Interlocked.Increment(ref changes);
        await _c.StartAsync();
        Assert.True(_c.MicOpenForService);
        Assert.Equal(LiveAudioIndicator.MicOpen, LivePrivacy.Indicator(_c.MicOpenForService, _c.SendingAudio));
        for (var i = 0; i < 3; i++) _mic.Emit(8000);
        Assert.True(_c.SendingAudio);                                   // the indicator follows the real send state
        Assert.Equal(LiveAudioIndicator.Sending, LivePrivacy.Indicator(_c.MicOpenForService, _c.SendingAudio));
        await Until(() => Chunks > 0);
        Assert.True(changes > 0);

        _consent = false;                                              // withdrawn mid-utterance
        var before = Chunks;
        for (var i = 0; i < 5; i++) _mic.Emit(8000);
        Assert.False(_c.SendingAudio);
        await Task.Delay(150);
        Assert.Equal(before, Chunks);

        _consent = true;
        _c.SetMicMuted(true);
        Assert.False(_c.MicOpenForService);
        Assert.Equal(LiveAudioIndicator.Off, LivePrivacy.Indicator(_c.MicOpenForService, _c.SendingAudio));
        _c.SetMicMuted(false);
        await _c.StopAsync("test");
        Assert.False(_c.MicOpenForService);
        Assert.False(_c.SendingAudio);
    }

    [Fact]
    public void Upgraded_installs_are_asked_once_and_never_stream_silently()
    {
        const int OldSettingsFileValue = default;                      // settings.json from before U10 has no consent field
        Assert.False(LivePrivacy.MayStream(OldSettingsFileValue));
        Assert.True(LivePrivacy.MustAsk(liveMode: true, hasGeminiKey: true, OldSettingsFileValue));
        Assert.False(LivePrivacy.MustAsk(liveMode: true, hasGeminiKey: false, OldSettingsFileValue));   // no key: nothing can stream
        Assert.False(LivePrivacy.MustAsk(liveMode: true, hasGeminiKey: true, LivePrivacy.ConsentVersion));
        Assert.Contains("microphone audio is sent to Google Gemini", LivePrivacy.ConsentText);
        Assert.Contains("no wake word", LivePrivacy.ConsentText);
    }

    [Fact]
    public void Review_fix_1_after_a_no_a_wake_word_never_reopens_the_dialog_and_classic_keeps_the_words()
    {
        const int none = 0;
        // never asked (upgrade path): the automatic start asks once; a wake word never opens a modal (classic takes the words)
        Assert.Equal(LiveStart.Ask, LivePrivacy.Decide(LiveTrigger.Automatic, none, askedBefore: false));
        Assert.Equal(LiveStart.UseClassic, LivePrivacy.Decide(LiveTrigger.WakeWord, none, askedBefore: false));
        // declined: automatic starts stay off quietly, wake words go to classic, only an explicit request asks again
        Assert.Equal(LiveStart.Skip, LivePrivacy.Decide(LiveTrigger.Automatic, none, askedBefore: true));
        Assert.Equal(LiveStart.UseClassic, LivePrivacy.Decide(LiveTrigger.WakeWord, none, askedBefore: true));
        Assert.Equal(LiveStart.Ask, LivePrivacy.Decide(LiveTrigger.Explicit, none, askedBefore: true));
        foreach (var t in Enum.GetValues<LiveTrigger>()) Assert.Equal(LiveStart.Start, LivePrivacy.Decide(t, LivePrivacy.ConsentVersion, true));
        // the app wires the wake word through this decision and returns false (classic handles the command)
        var app = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "App.Companion.cs"));
        Assert.Contains("LiveTrigger.WakeWord", app);
        Assert.Contains("MessageBox.Show(owner,", app);                 // review fix 2: the dialog has a topmost owner
    }

    [Fact]
    public async Task Review_fix_3_indicator_turns_off_when_consent_is_withdrawn_even_in_silence_and_queued_frames_are_dropped()
    {
        _consent = true;
        await _c.StartAsync();
        Assert.True(_c.MicOpenForService);
        _consent = false;
        _c.ConsentChanged();
        Assert.False(_c.MicOpenForService);                             // badge truthful without waiting for a frame
        Assert.Equal(LiveAudioIndicator.Off, LivePrivacy.Indicator(_c.MicOpenForService, _c.SendingAudio));
        var before = Chunks;
        for (var i = 0; i < 20; i++) _mic.Emit(8000);
        await Task.Delay(150);
        Assert.Equal(before, Chunks);
        var wizard = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "SetupWizard.xaml.cs"));
        Assert.Contains("StopCompanionAsync(\"live-audio consent withdrawn in setup\")", wizard);
    }

    /// <summary>The wording test: no UI text or user document claims audio never leaves the PC while Live mode exists.</summary>
    [Fact]
    public void No_user_facing_text_claims_audio_never_leaves_the_pc()
    {
        var root = Benchmark.RepoRoot;
        var files = Directory.EnumerateFiles(Path.Combine(root, "src", "VoxStride.Desktop"), "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".xaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Append(Path.Combine(root, "docs", "user-manual.md")).ToList();
        Assert.True(files.Count > 10);
        var hits = new List<string>();
        foreach (var f in files)
        {
            var text = Regex.Replace(File.ReadAllText(f).Replace("&quot;", "\"").Replace("&amp;", "&").Replace("’", "'"), @"\s+", " ").ToLowerInvariant();
            foreach (var claim in LivePrivacy.ForbiddenClaims)
                if (text.Contains(claim, StringComparison.Ordinal)) hits.Add($"{Path.GetFileName(f)}: \"{claim}\"");
        }
        Assert.True(hits.Count == 0, "Untrue privacy claims: " + string.Join("; ", hits));
        // and the accurate statements are actually there
        var wizard = File.ReadAllText(Path.Combine(root, "src", "VoxStride.Desktop", "SetupWizard.xaml.cs"));
        Assert.Contains("LivePrivacy.ConsentText", wizard);
        var main = File.ReadAllText(Path.Combine(root, "src", "VoxStride.Desktop", "MainWindow.xaml"));
        Assert.Contains("LiveAudioConsentBox", main);
        Assert.Contains("microphone audio is sent to Google Gemini", main);
    }
}
