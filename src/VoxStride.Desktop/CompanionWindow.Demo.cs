using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoxStride.Contracts;

namespace VoxStride.Desktop;

/// <summary>
/// Demo recording (QA only, never used in normal runs): drives the real companion window frame by frame on a fixed
/// clock, with a scripted voice and the same event handlers the live companion uses, and renders each frame. Nothing
/// here talks to a provider, the microphone or the speakers.
/// </summary>
public partial class CompanionWindow
{
    internal double? DemoTime;
    internal (double Level, double Bright, VoiceShape Shape)? DemoVoice;

    internal void DemoBegin() { _frame.Stop(); DemoTime = 0; }
    internal void DemoState(CompanionState s) { OnState(s); Pump(); }
    internal void DemoCaption(CaptionSpeaker who, string text, bool turnEnded) { OnCaption(new CompanionCaption(who, text, turnEnded)); Pump(); }
    internal void DemoToolStarted(string what) { OnActivity(what, true); Pump(); }
    internal void DemoToolFinished(bool ok, bool changed) { OnToolFinished("demo", ok, changed); Pump(); }
    internal void DemoPoke() => _motion.OnPoke(Now);
    /// <summary>QA: what the user said / the companion says, through the same local reaction code as a real conversation.</summary>
    internal void DemoUserSays(string text) => _motion.OnUserText(text, Now);
    internal void DemoAssistantSays(string text) => _motion.OnAssistantText(text, true, Now);
    internal bool DemoGesture(VoxStride.Core.Live.Gesture g) { var ok = _motion.PerformIdle(g, Now, force: true); Pump(); return ok; }

    /// <summary>Advances to <paramref name="t"/>, animates one frame exactly as the live window does, and renders it.</summary>
    internal BitmapSource DemoFrame(double t, (double Level, double Bright, VoiceShape Shape) voice)
    {
        DemoTime = t; DemoVoice = voice;
        Animate(null, EventArgs.Empty);
        UpdateLayout();
        var w = (int)Math.Ceiling(Root.ActualWidth); var h = (int)Math.Ceiling(Root.ActualHeight);
        var bmp = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(Root);
        return bmp;
    }

    /// <summary>Advances to <paramref name="t"/> and animates one frame exactly as the live window does (no snapshot).</summary>
    internal void DemoTick(double t, (double Level, double Bright, VoiceShape Shape) voice) { DemoTime = t; DemoVoice = voice; Animate(null, EventArgs.Empty); }

    internal (long Drawn, long Skipped)? DemoArtisticFrames => _art?.FrameStats;
    internal float? DemoArtisticChannel(string name) => _art?.Channel(name);
    internal bool BubbleShown => Bubble.Visibility == Visibility.Visible;
    internal string BubbleLabel => BubbleSpeaker.Text;

    private void Pump() => Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
}
