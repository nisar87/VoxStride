using VoxStride.Tests.Intelligence;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Owner report 2026-12-05: with "Use live conversation" off, clicking the mic (or typing in the character's bar)
/// still started Gemini/OpenAI live, so Ollama could never be reached by voice. Both entry points now go through
/// App.LiveEnabled (setting on AND a live key), and MicButtonPolicy returns ClassicTalk when it is false.</summary>
public sealed class LiveOffUsesClassicTests
{
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine([Benchmark.RepoRoot, "src", "VoxStride.Desktop", .. parts]));

    [Fact]
    public void Mic_button_and_typed_bar_respect_the_live_setting()
    {
        var app = Src("App.Companion.cs");
        Assert.Contains("public bool LiveEnabled => Settings.LiveMode && Host?.CanTalkLive == true;", app);
        Assert.Contains("MicButtonPolicy.Decide(LiveEnabled,", app);
        Assert.Contains("if (!_app.LiveEnabled) { await _app.ClassicTypedAsync(text); return; }", Src("CompanionWindow.xaml.cs"));
        Assert.Equal(VoxStride.Core.Ux.MicAction.ClassicTalk, VoxStride.Core.Ux.MicButtonPolicy.Decide(canTalkLive: false, hasProvider: true, null, false));
    }
}
