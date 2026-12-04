using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using VoxStride.Tests.Intelligence;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// Owner request 2026-12-04 (log 04:23–04:26: "start typing into …" never typed; the companion kept asking for "the
/// specific words"): dictation is recognised by the app, every following utterance is typed verbatim into the named
/// window until "stop typing", and "send it" presses Enter only after the usual confirmation.
/// </summary>
public sealed class DictationTests : IAsyncDisposable
{
    [Theory]
    [InlineData("Start typing into Notepad", DictationKind.Start, "notepad")]
    [InlineData("okay, start typing in WhatsApp please", DictationKind.Start, "whatsapp")]
    [InlineData("please begin dictation into the Word app", DictationKind.Start, "word")]
    [InlineData("type what I say into notepad", DictationKind.Start, "notepad")]
    [InlineData("notepad mein likhna shuru karo", DictationKind.Start, "notepad")]
    [InlineData("start typing", DictationKind.Start, null)]
    [InlineData("Stop typing.", DictationKind.Stop, null)]
    [InlineData("typing band karo", DictationKind.Stop, null)]
    [InlineData("Send it!", DictationKind.Send, null)]
    [InlineData("bhej do", DictationKind.Send, null)]
    [InlineData("I will send it tomorrow to my brother", DictationKind.None, null)]
    [InlineData("please don't stop typing your notes", DictationKind.None, null)]
    public void Phrases_are_recognised_locally(string said, DictationKind kind, string? app)
    {
        var c = DictationCommands.Classify(said);
        Assert.Equal(kind, c.Kind);
        Assert.Equal(app, c.App);
    }

    private sealed class Mic : IAudioCaptureDevice
    {
        public string Label => "test mic";
        public int SampleRate => 16000;
        public event Action<byte[]>? DataAvailable;
        public event Action<string>? Error;
        public void Start() { _ = DataAvailable; _ = Error; }
        public void Stop() { }
        public void Dispose() { }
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

    private readonly FakeDesktop _desk = new();
    private readonly FakeTransports _transports = new();
    private readonly FakeSpeaker _speaker = new();
    private readonly NoClick _click = new();
    private readonly LiveApproval _approval;
    private readonly LiveCompanion _c;
    private readonly List<string> _captions = [];

    public DictationTests()
    {
        _desk.Add("notepad", "Untitled - Notepad", 0x10, new FakeDesktop.Ctl("document", "Text Editor") { Rect = new(0, 0, 700, 500) });
        _desk.Add("explorer", "Downloads", 0x20, new FakeDesktop.Ctl("edit", "Search") { Rect = new(0, 0, 100, 20) });
        var registry = new ToolRegistry().Add(new DictationTypeTool(new UiSession(_desk)));
        var authority = new RunAuthority(TimeProvider.System);
        _approval = new LiveApproval(_click, TimeProvider.System);
        var broker = new ToolBroker(registry, authority, new InMemoryJournal(), _approval, new NoStandingRules(), new RecordingSink(), TimeProvider.System);
        var mic = new Mic();
        _c = new LiveCompanion(_transports.Create, new AudioHub(() => mic) { AutoGainEnabled = false }, _speaker, registry, broker, authority, _approval, null,
            new LiveOptions { TranscriptGrace = TimeSpan.FromMilliseconds(200), Hangover = TimeSpan.FromMilliseconds(100), AnswerGuard = TimeSpan.FromMilliseconds(50) }, TimeProvider.System);
        _c.Caption += c => { lock (_captions) _captions.Add(c.Text); };
    }

    public async ValueTask DisposeAsync() => await _c.DisposeAsync();

    private FakeLiveTransport T => _transports[^1];

    private static async Task Until(Func<bool> condition, int ms = 3000)
    {
        for (var i = 0; i < ms / 20 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition(), "condition not reached in time");
    }

    private async Task Utter(string words)
    {
        T.Raise(new LiveInputText(words));
        T.Raise(new LiveTurnComplete());
        await Task.Delay(60);
    }

    [Fact]
    public async Task Every_utterance_after_start_is_typed_verbatim_until_stop_typing()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("Start typing into Notepad"));
        T.Raise(new LiveAudio(new byte[320], 24000));                  // the model's "what should I type?" is not played
        T.Raise(new LiveTurnComplete());
        await Until(() => _c.DictationApp == "notepad");
        Assert.Equal(0, _speaker.Chunks);
        Assert.Empty(_desk.Inputs);                                    // the start phrase itself is never typed

        await Utter("Dear Ahmed, the meeting is moved to Friday.");
        await Until(() => _desk.Inputs.Count == 1);
        await Utter("Please bring the reports");
        await Until(() => _desk.Inputs.Count == 2);
        var typed = _desk.Inputs.ToArray();
        Assert.Equal("set Text Editor=Dear Ahmed, the meeting is moved to Friday. ", typed[0]);
        Assert.Equal("set Text Editor=Please bring the reports ", typed[1]);
        Assert.All(_desk.InputWindows, w => Assert.Equal(_desk.Windows[0].Id, w));   // the big Notepad field, never Explorer's search box

        await Utter("Stop typing.");
        await Until(() => _c.DictationApp is null);
        await Utter("what's the weather");
        await Task.Delay(150);
        Assert.Equal(2, _desk.Inputs.Count);                          // after stop, nothing more is typed
    }

    [Fact]
    public async Task While_dictating_the_models_tool_calls_are_refused_and_it_stays_silent()
    {
        await _c.StartAsync();
        await Utter("start typing into notepad");
        await Until(() => _c.DictationApp is not null);
        T.Raise(new LiveInputText("delete all my files"));
        T.Raise(new LiveToolCall([new LiveFunctionCall("c1", "dictation_type", new JsonObject { ["app"] = "explorer", ["text"] = "x" })]));
        T.Raise(new LiveAudio(new byte[320], 24000));
        await Until(() => T.ToolResponses.Count == 1);
        Assert.Equal("dictation_on", T.ToolResponses[0].Response["error"]!.GetValue<string>());
        Assert.Equal(0, _speaker.Chunks);
        T.Raise(new LiveTurnComplete());
        await Until(() => _desk.Inputs.Count == 1);
        Assert.Equal("set Text Editor=delete all my files ", _desk.Inputs.Single());   // it is just text, typed where the user asked
    }

    [Fact]
    public async Task Send_it_asks_before_pressing_Enter()
    {
        await _c.StartAsync();
        await Utter("start typing into notepad");
        await Until(() => _c.DictationApp is not null);
        await Utter("hello there");
        await Until(() => _desk.Inputs.Count == 1);
        T.Raise(new LiveInputText("send it"));
        T.Raise(new LiveTurnComplete());
        await Until(() => _click.Asked == 1);
        Assert.Single(_desk.Inputs);                                   // nothing sent without a yes
    }

    [Fact]
    public async Task Start_without_an_app_asks_which_and_a_missing_app_is_reported()
    {
        await _c.StartAsync();
        await Utter("start typing");
        await Until(() => { lock (_captions) return _captions.Any(c => c.Contains("Which app")); });
        Assert.Null(_c.DictationApp);

        await Utter("start typing into WhatsApp");
        await Until(() => _c.DictationApp == "whatsapp");
        await Utter("hi");
        await Until(() => _c.DictationApp is null);                    // WhatsApp isn't open: dictation stops and says why
        lock (_captions) Assert.Contains(_captions, c => c.Contains("can't find whatsapp open", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(_desk.Inputs);
    }
}
