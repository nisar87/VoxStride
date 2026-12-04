using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VoxStride.Contracts;
using Shape = System.Windows.Shapes.Shape;
using VoxStride.Core.Live;
using VoxStride.Core.Avatar;
using VoxStride.Core.Tools;

namespace VoxStride.Desktop;

/// <summary>
/// The on-screen companion: an original animated character with a talk bar, always on top, draggable and
/// resizable (Ctrl + mouse wheel). It shows clearly whether VoxStride is listening, hearing you, thinking, working or
/// talking: the headset lights, the face (leaning in, looking up, moving its mouth with its own voice) and the status
/// line all follow the live conversation.
/// </summary>
public partial class CompanionWindow : Window, VoxStride.Core.Ux.ICompanionCueView
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);

    private readonly App _app;
    private readonly Random _rng = new();
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly DispatcherTimer _bubbleTimer = new() { Interval = TimeSpan.FromSeconds(9) };
    private readonly DispatcherTimer _frame;
    private LiveCompanion? _companion;
    private CompanionState _state = CompanionState.Off;
    private double _nextBlink = 2, _blinkUntil = -1, _mouth, _micLevel;
    private readonly CompanionMotion _motion = new(Environment.TickCount);
    private string _assistantSoFar = "", _userSoFar = "";
    private double _lastTyping = -10, _lookX, _lookY;
    private CharacterRig? _rig;
    private CinematicCharacter? _cine;
    private InteractiveActor? _actor;
    /// <summary>The Interactive 3D desktop character (null in other modes).</summary>
    internal InteractiveActor? Actor => _actor;
    private ArtisticCharacter? _art;
    private double _artLastFrame = -1;
    public RenderInfoSnapshot? ArtisticInfo => _art is null ? null : new RenderInfoSnapshot(_art.Info.Adapter, _art.Info.Software, _art.Info.Msaa, _art.LastFrameMs);
    private double _cineLastFrame = -1;
    private CinematicCharacter.Quality _quality = CinematicCharacter.QualityFor("auto", false);
    /// <summary>Why the 3D character isn't showing (null when it is, or when Classic was chosen). Shown in the Studio.</summary>
    public string? CinematicStatus { get; private set; }
    public RenderInfoSnapshot? CinematicInfo => _cine is null ? null : new RenderInfoSnapshot(_cine.Info.Adapter, _cine.Info.Software, _cine.Info.Msaa, _cine.LastFrameMs);
    private double _clockOffset; // self-test only: moves the animation clock forward to show a gesture mid-way
    private double Now => DemoTime ?? (DateTime.UtcNow - _start).TotalSeconds + _clockOffset;

    public CompanionWindow(App app)
    {
        _app = app;
        InitializeComponent();
        BuildWave();
        _taskTimer.Tick += (_, _) => { _taskTimer.Stop(); TaskCard.Visibility = Visibility.Collapsed; };
        var s = app.Settings;
        ApplyScale(s.CompanionScale);
        ApplyLook();
        Loaded += (_, _) => PlaceWindow();
        // Animation on a timer rather than every display frame: smooth while talking or listening closely, slow and cheap
        // while idle (CompositionTarget.Rendering kept the CPU busy even when nothing was happening).
        _frame = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        _frame.Tick += Animate;
        IsVisibleChanged += (_, _) => { if (IsVisible) _frame.Start(); else _frame.Stop(); };
        _bubbleTimer.Tick += (_, _) => { _bubbleTimer.Stop(); if (AskButtons.Visibility != Visibility.Visible) HideBubble(); };
        Input.TextChanged += (_, _) =>
        {
            Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Input.Text.Length > 0) { _lastTyping = Now; _motion.OnUserTyping(Now); WakeAnimation(); }
        };
        PreviewMouseWheel += OnWheel;
        LocationChanged += (_, _) => { if (IsLoaded) { _app.Settings.CompanionLeft = Left; _app.Settings.CompanionTop = Top; } };
        ShowUnavailable();
    }

    // ---------------- look ----------------

    /// <summary>Body language for the 3D character's persona and Conversation Style: winks, hand-to-heart, blown kisses and
    /// blushing only for a persona character (scaled by the style; none in Professional, which also drops hearts). Every
    /// other character gets the plain default, so switching away removes Scarlett's body language too.</summary>
    public void ApplyPersonaMotion()
    {
        var s = _app.Settings;
        if (s.CharacterMode != "interactive" || _actor is null) return;
        var persona = _actor.Info.Persona;
        var style = persona is null ? ConversationStyle.Charming : ActiveCharacter.Style(s, _actor.Info);
        var flirt = persona is null ? 0 : ConversationPersona.FlirtLevel(style) * persona.AnimationFrequency;
        // only the persona cues change: everything else about the body language stays exactly as before for every character
        _motion.Style = _motion.Style with { Flirt = flirt, Reserved = persona is not null && style == ConversationStyle.Professional };
        _actor.BlushScale = persona is null ? 0 : ConversationPersona.FlirtLevel(style) * persona.ExpressionIntensity;
        Log.Info("interactive", $"{_actor.Info.Id}: body language flirt={flirt:0.00} style={(persona is null ? "-" : style.ToString())}");
    }

    /// <summary>Shows the chosen character, or the user's own picture when one is set.</summary>
    public void ApplyLook()
    {
        var s = _app.Settings;
        var picture = LoadPicture(s.CompanionImagePath);
        PictureAvatar.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        // while a 3D character is on the desktop the Classic one stays hidden, even for the moment a switch takes
        Character.Visibility = picture is null && !(s.CharacterMode == "interactive" && _actor is not null) ? Visibility.Visible : Visibility.Collapsed;
        if (picture is not null) { DropCinematic(); DropArtistic(); DropInteractive(); PictureImage.Source = picture; return; }
        if (s.CharacterMode == "interactive" && EnsureInteractive(s)) return;
        DropInteractive();

        var c = CompanionCharacters.Get(s.CompanionCharacter);
        var intensity = Math.Clamp(s.AnimationIntensity, 0.5, 1.3) * (s.EffectiveReducedMotion ? 0.6 : 1);
        _motion.Style = c.Style with { Energy = c.Style.Energy * intensity };
        _motion.ReducedMotion = s.EffectiveReducedMotion;
        Topmost = s.CompanionAlwaysOnTop;   // U10: user-controlled always-on-top
        _speakerName = c.Name;
        if (s.CharacterMode == "artistic")
        {
            DropCinematic();
            if (_art?.Id == c.Id) return;
            DropArtistic();
            _art = ArtisticCharacter.TryCreate(c.Id, out var aerr, Environment.GetEnvironmentVariable("VOXSTRIDE_FORCE_WARP") == "1");
            CinematicStatus = aerr ?? (_art!.IsFixture ? "Artistic 2.5D preview: a technical test made from the reference art (not the final Nova artwork)." : null);
            if (_art is not null) { _rig?.Detach(); _rig = null; CharacterHost.Content = _art.View; _artLastFrame = -1; return; }
        }
        else DropArtistic();
        var modelPath = CinematicCharacter.ResolveModel(s, c.Id);
        if (WantCinematic(s.CharacterMode, c.Id, modelPath) is { } why) { CinematicStatus = why.Length == 0 ? null : why; DropCinematic(); }
        else if (_cine?.Id != modelPath)
        {
            DropCinematic();
            var forceSoftware = Environment.GetEnvironmentVariable("VOXSTRIDE_FORCE_WARP") == "1";
            _cine = CinematicCharacter.TryCreateFrom(modelPath!, modelPath!, out var error, forceSoftware, s.CinematicQuality == "economy" ? 1 : 4);
            if (_cine is not null) { _quality = CinematicCharacter.QualityFor(s.CinematicQuality, _cine.Info.Software); _cine.ShadowMapSize = _quality.ShadowMap; }
            if (_cine is not null && s.CharacterMode == "auto" && _cine.Info.Software)
            {
                _cine.Dispose(); _cine = null; error = "Automatic chose Classic: this PC has no usable graphics card for 3D (software rendering only).";
            }
            CinematicStatus = error ?? (_cine is not null ? VoxStride.Core.Ux.CharacterModes.Preview3DNotice : null);   // P6: never shown as the finished design
            if (_cine is not null)
            {
                _cine.ApplyTints(s);
                _rig?.Detach(); _rig = null;
                CharacterHost.Content = _cine.View;
                _cineLastFrame = -1;
                return;
            }
        }
        else { _cine!.ApplyTints(s); return; } // the same 3D character is already showing (colours may have changed)
        var premium = s.CharacterMode == "premium";
        var key = CharacterRig.Key(c.Id, premium);
        if (_rig?.Id != key || CharacterHost.Content != _rig?.Visual)
        {
            _rig?.Detach();
            try { _rig = CharacterRig.Load(c.Id, premium); CharacterRig.Trim(key); }
            catch (Exception ex) when (ex is System.Windows.Markup.XamlParseException or System.Xaml.XamlException or InvalidOperationException or System.IO.IOException)
            {
                Log.Error("ui", "the character art couldn't be loaded", ex);
                _rig = null;
                return;
            }
            CharacterHost.Content = _rig.Visual;
            _rig.Tint(_ledColour);
        }
    }

    /// <summary>Null when the 3D character should be used, otherwise the reason it isn't.</summary>
    private static string? WantCinematic(string? mode, string id, string? modelPath) =>
        VoxStride.Core.Ux.CharacterModes.Why3DNot(mode, CompanionCharacters.Get(id).Name, modelPath, VoxStride.Core.Ux.CharacterModes.ProductionReady3D(id)); // P6

    /// <summary>Rebuilds the character (e.g. a new quality level). An Interactive 3D character is replaced in place, so the
    /// Classic one never flashes up in between.</summary>
    public void RestartCinematic()
    {
        DropCinematic(); DropArtistic();
        _recreateInteractive = true;
        try { ApplyLook(); } finally { _recreateInteractive = false; }
    }
    private bool _recreateInteractive;

    /// <summary>Interactive 3D: the chosen gallery character walks the desktop in its own window; this window keeps the
    /// bar, captions and mic. False (and a reason in CinematicStatus) when no character is chosen or it can't start.</summary>
    private bool EnsureInteractive(AppSettings s)
    {
        var info = InteractiveCharacters.FindOrDefault(s.InteractiveCharacter);
        if (info is null) { DropInteractive(); CinematicStatus = "Interactive 3D: choose a character in Appearance → Interactive 3D characters. Showing the Classic character until then."; return false; }
        if (_actor?.Info.Id != info.Id || _recreateInteractive)
        {
            // switching characters: the new one is loaded first and takes the old one's place; the old one goes only then,
            // so the Classic character never shows in between (owner report 2026-12-03)
            var old = _actor;
            var next = InteractiveActor.TryCreate(info, s, out var error);
            if (next is null) { DropInteractive(); CinematicStatus = error + " Showing the Classic character."; return false; }
            var oldFeet = old?.LastFrame.FeetX;
            _actor = null; old?.Dispose();
            _actor = next;
            _actor.UseSettings(s);
            if (oldFeet is double ox && double.IsFinite(ox) && ox != 0) _actor.PlaceAt(ox, Now, makeHome: false);
            else if (s.InteractiveHomeX is double hx && double.IsFinite(hx)) _actor.PlaceAt(hx, Now, makeHome: false);
            _actor.SetState(_state, Now);
            UpdateCharacterIndicator(_companion?.MicMuted == true || _classicMuted);
            _actor.SettingsChanged += () => _app.Settings.Save();
            _actor.GestureRequested += g => { if (_motion.PerformIdle(g, Now)) WakeAnimation(); };
            _actor.Command += c =>
            {
                if (c == "poke") { _motion.OnPoke(Now); WakeAnimation(); }   // hearts float up around the character
                else if (c == "persona") _ = _app.CharacterIdentityChangedAsync(greet: false);   // Conversation Style changed: applies now
                else _app.ShowMain(c == "credits" ? Pages.System : Pages.Appearance);
            };
            WakeAnimation();                                                 // its first frame now, not at the next slow tick
        }
        else _actor.UseSettings(s);
        ApplyPersonaMotion();
        DropCinematic(); DropArtistic();
        CinematicStatus = info.ValidationOnly ? $"{info.DisplayName} is a technical validation character (not artistically approved)." : null;
        Character.Visibility = Visibility.Collapsed;                         // the character is on the desktop now, not in this window
        return true;
    }

    /// <summary>First use: a home beside this window (never under the bar), once the window has its real place on screen.</summary>
    private void SuggestInteractiveHome()
    {
        var s = _app.Settings;
        if (_actor is null || s.InteractiveHomeX is not null || !double.IsFinite(Left) || ActualWidth <= 0) return;
        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var work = SystemParameters.WorkArea;
        var home = InteractiveActor.SuggestHome(work.Left * dpi, work.Right * dpi, Left * dpi, (Left + ActualWidth) * dpi, s.InteractiveSize * dpi * 0.72);
        if (!double.IsFinite(home)) return;
        s.InteractiveHomeX = home;
        _actor.UseSettings(s);
        _actor.PlaceAt(home, Now, makeHome: false);
    }

    private void DropInteractive()
    {
        if (_actor is null) return;
        _actor.Dispose(); _actor = null;                                     // the previous character's GPU resources go with it
        Character.Visibility = PictureAvatar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DropArtistic()
    {
        if (_art is null) return;
        if (CharacterHost.Content == _art.View) CharacterHost.Content = null;
        _art.Dispose(); _art = null;
    }

    /// <summary>Draws the artistic character; on any failure it falls back to Classic and says why.</summary>
    private void RenderArtistic(CompanionPose pose, double t, double lid, bool busy)
    {
        if (_art is null) return;
        if (t - _artLastFrame < (busy ? 1 / 30.0 : 1 / 15.0) - 0.004) return;     // 30 fps active, 15 fps idle
        var dt = (float)Math.Clamp(_artLastFrame < 0 ? 1 / 30.0 : t - _artLastFrame, 1 / 120.0, 0.25);
        _artLastFrame = t;
        try
        {
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            var size = _app.Settings.CompanionScale * scale;
            // the 2.5D face blinks by itself (natural-motion layer); the window only passes deliberate closures (sleep)
            _art.NaturalBlinks = _forcedMouth is null;
            var blink = (float)Math.Clamp((1 - pose.Lid) / 0.88, 0, 1);
            _art.Apply(pose, t, blink, dt, (float)_lookX, (float)_lookY, (float)_app.Settings.AnimationIntensity);
            _art.Render((int)Math.Round(240 * size), (int)Math.Round(300 * size));
            if (_art.DeviceLost) throw new InvalidOperationException("the graphics device was reset");
        }
        catch (Exception ex)
        {
            Log.Warn("artistic", "artistic rendering failed; switching to Classic", ex);
            CinematicStatus = $"Artistic mode stopped ({ex.Message}); showing the Classic character.";
            DropArtistic();
            var c = CompanionCharacters.Get(_app.Settings.CompanionCharacter);
            try { _rig = CharacterRig.Load(c.Id, false); CharacterHost.Content = _rig.Visual; _rig.Tint(_ledColour); } catch (Exception inner) { Log.Error("ui", "classic fallback failed", inner); }
        }
    }

    /// <summary>Frees the 3D renderer (switching to Classic, another character, or on failure).</summary>
    private void RenderInteractive(CompanionPose pose, double t, double lid)
    {
        if (_actor is null) return;
        SuggestInteractiveHome();
        try { _actor.Frame(pose, t, (float)Math.Clamp((1 - lid) / 0.88, 0, 1), (float)_app.Settings.AnimationIntensity); }
        catch (Exception ex)
        {
            Log.Warn("interactive", "Interactive 3D stopped; showing the Classic character", ex);
            CinematicStatus = $"Interactive 3D stopped ({ex.Message}); showing the Classic character.";
            DropInteractive();
        }
    }

    private void DropCinematic()
    {
        if (_cine is null) return;
        if (CharacterHost.Content == _cine.View) CharacterHost.Content = null;
        _cine.Dispose(); _cine = null;
    }

    /// <summary>Draws the 3D character for this frame; on a lost or failing graphics device it falls back to Classic and says why.</summary>
    private void RenderCinematic(CompanionPose pose, double t, double lid, bool busy)
    {
        if (_cine is null) return;
        if (t - _cineLastFrame < (busy ? _quality.ActiveInterval : _quality.IdleInterval) - 0.004) return;   // frame pacing by quality
        var dt = (float)Math.Clamp(_cineLastFrame < 0 ? 1 / 30.0 : t - _cineLastFrame, 1 / 120.0, 0.25);
        _cineLastFrame = t;
        try
        {
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            var size = _app.Settings.CompanionScale * scale * _quality.Resolution;
            var blink = (float)Math.Clamp((1 - lid) / 0.88, 0, 1);
            _cine.Yaw = (float)(-_lookX * 2.5);                     // the body turns a little toward the mouse
            _cine.Render(pose, t, blink, dt, (int)Math.Round(240 * size), (int)Math.Round(300 * size), (float)_app.Settings.AnimationIntensity);
            if (_cine.DeviceLost) throw new InvalidOperationException("the graphics device was reset");
        }
        catch (Exception ex)
        {
            Log.Warn("cinematic", "3D rendering failed; switching to Classic", ex);
            CinematicStatus = $"3D stopped ({ex.Message}); showing the Classic character. Choose Cinematic again in Appearance to retry.";
            DropCinematic();
            _rig = null;
            var c = CompanionCharacters.Get(_app.Settings.CompanionCharacter);
            try { _rig = CharacterRig.Load(c.Id, _app.Settings.CharacterMode == "premium"); CharacterHost.Content = _rig.Visual; _rig.Tint(_ledColour); } catch (Exception inner) { Log.Error("ui", "classic fallback failed", inner); }
        }
    }

    private static System.Windows.Media.Imaging.BitmapImage? LoadPicture(string? path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
        try
        {
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // don't keep the file locked
            img.UriSource = new Uri(path);
            img.DecodePixelHeight = 600;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or UriFormatException or ArgumentException)
        {
            Log.Warn("ui", "the companion picture couldn't be loaded; showing the drawn character", ex);
            return null;
        }
    }

    // ---------------- wiring ----------------

    public void Attach(LiveCompanion? companion)
    {
        if (_companion is not null)
        {
            _companion.StateChanged -= OnState;
            _companion.Caption -= OnCaption;
            _companion.Activity -= OnActivity;
            _companion.ToolFinished -= OnToolFinished;
            _companion.TaskResult -= OnTaskResult;
            _companion.AudioPathChanged -= OnAudioPath;
        }
        _companion = companion;
        Dispatcher.BeginInvoke(UpdateLiveAudio);
        if (companion is null) { ShowUnavailable(); return; }
        companion.AudioPathChanged += OnAudioPath;
        companion.StateChanged += OnState;
        companion.Caption += OnCaption;
        companion.Activity += OnActivity;
        companion.ToolFinished += OnToolFinished;
        companion.TaskResult += OnTaskResult;
        companion.DictationChanged += app => Dispatcher.BeginInvoke(() => ShowDictation(app));
        Dispatcher.BeginInvoke(() => ApplyState(companion.State));
    }

    private CaptionKind _bubbleKind;
    private void HideBubble() { _bubbleTimer.Stop(); Bubble.Visibility = Visibility.Collapsed; AskButtons.Visibility = Visibility.Collapsed; _bubbleKind = CaptionKind.None; }

    public void ShowQuestion(string question)
    {
        _bubbleKind = CaptionKind.Question;
        BubbleSpeaker.Text = "Needs your OK";
        BubbleDot.SetResourceReference(Shape.FillProperty, "Vx.Warn");
        BubbleText.Text = question;
        RevealBubble();
        AskButtons.Visibility = Visibility.Visible;
        Bubble.Visibility = Visibility.Visible;
        _bubbleTimer.Stop();
    }

    public void ClearQuestion()
    {
        // answered (or no longer asked): the question goes at once, it never lingers as "Needs your OK"
        if (_bubbleKind == CaptionKind.Question || AskButtons.Visibility == Visibility.Visible) HideBubble();
    }

    private void OnState(CompanionState s) => Dispatcher.BeginInvoke(() => ApplyState(s));

    // ---------------- U10: live-audio indicator and background cues ----------------

    private void OnAudioPath() => Dispatcher.BeginInvoke(UpdateLiveAudio);

    /// <summary>Privacy indicator from the live session's real state: visible whenever the microphone is open for Google
    /// Gemini, red "sending" while an utterance is actually being sent. Never hidden by reduced motion or quiet rules.</summary>
    internal void UpdateLiveAudio()
    {
        var c = _companion;
        ShowLiveAudio(VoxStride.Core.Ux.LivePrivacy.Indicator(c?.MicOpenForService == true, c?.SendingAudio == true));
    }

    /// <summary>Draws the indicator for a state. Normally called only by <see cref="UpdateLiveAudio"/> from the live
    /// session's real state; the screenshot mode calls it directly to picture the badge.</summary>
    internal void ShowLiveAudio(VoxStride.Core.Ux.LiveAudioIndicator i)
    {
        LiveAudioBadge.Visibility = i == VoxStride.Core.Ux.LiveAudioIndicator.Off ? Visibility.Collapsed : Visibility.Visible;
        LiveAudioText.Text = VoxStride.Core.Ux.LivePrivacy.IndicatorText(i, _app.Host?.LiveService ?? VoxStride.Core.Ux.LiveService.Gemini);
        LiveAudioDot.Fill = i == VoxStride.Core.Ux.LiveAudioIndicator.Sending ? new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)) : new SolidColorBrush(Color.FromRgb(0xF5, 0xB7, 0x3B));
        System.Windows.Automation.AutomationProperties.SetName(LiveAudioBadge, LiveAudioText.Text);
        _app.OnLiveAudioIndicator(i);
    }

    /// <summary>Background work (tasks): status text only, no gesture, no speech (doesn't distract while the user works).</summary>
    public void ShowBackground(VoxStride.Core.Ux.BackgroundCue cue)
    {
        BackgroundText.Text = cue.Text;
        BackgroundText.Visibility = cue.Kind == VoxStride.Core.Ux.BackgroundCueKind.None ? Visibility.Collapsed : Visibility.Visible;
        BackgroundText.Foreground = cue.Kind switch
        {
            VoxStride.Core.Ux.BackgroundCueKind.AwaitingApproval or VoxStride.Core.Ux.BackgroundCueKind.Partial => new SolidColorBrush(Color.FromRgb(0xF5, 0xB7, 0x3B)),
            VoxStride.Core.Ux.BackgroundCueKind.Error => new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
            _ => (Brush)FindResource("Vx.SubtleText"),
        };
        System.Windows.Automation.AutomationProperties.SetName(BackgroundText, cue.Text);
    }

    private DateTime _lastRealEvent = DateTime.UtcNow;

    private void BackgroundText_Click(object sender, MouseButtonEventArgs e) { _app.ShowMain(Pages.Tasks); _app.DismissTaskCue(); }
    private void OnActivity(string what, bool started) => Dispatcher.BeginInvoke(() => { if (started) { StatusText.Text = what + "…"; _motion.OnToolStarted(Now); WakeAnimation(); } });
    private void OnToolFinished(string tool, bool ok, bool changed) => Dispatcher.BeginInvoke(() => { _motion.OnToolFinished(ok, changed, Now); WakeAnimation(); });

    /// <summary>Captions arrive as growing text; the character reacts to the new part only.</summary>
    private static string NewPart(ref string soFar, string text)
    {
        var part = text.StartsWith(soFar, StringComparison.Ordinal) ? text[soFar.Length..] : text;
        soFar = text;
        return part;
    }

    /// <summary>Draws the next frame now (and at full speed) instead of waiting for the slow idle tick.</summary>
    private void WakeAnimation()
    {
        if (_frame is null) return;                                          // during construction (ApplyLook runs before the timer exists)
        if (_frame.Interval > TimeSpan.FromMilliseconds(40)) _frame.Interval = TimeSpan.FromMilliseconds(40);
    }

    private void OnCaption(CompanionCaption c) => Dispatcher.BeginInvoke(() =>
    {
        _lastRealEvent = DateTime.UtcNow;
        switch (c.Speaker)
        {
            case CaptionSpeaker.User:
                if (Input.Text.Length == 0) Placeholder.Text = "You: " + c.Text;
                if (NewPart(ref _userSoFar, c.Text) is { Length: > 0 } heard) { _motion.OnUserText(heard, Now); WakeAnimation(); }
                _heardTurn = c.Text;
                if (c.TurnEnded) { _userSoFar = ""; _heardTurn = null; TryCharacterCommand(c.Text); }
                break;
            case CaptionSpeaker.Assistant:
                var start = _assistantSoFar.Length == 0 || !c.Text.StartsWith(_assistantSoFar, StringComparison.Ordinal);
                // the user's spoken turn is complete once the reply starts: a movement command in it is done locally now
                // (spoken captions grow word by word, so "sit down" isn't acted on before "…and open Chrome" could follow)
                if (start && _heardTurn is { } spoken) { _heardTurn = null; TryCharacterCommand(spoken); }
                if (NewPart(ref _assistantSoFar, c.Text) is { Length: > 0 } said) { _motion.OnAssistantText(said, start, Now); WakeAnimation(); }
                if (c.TurnEnded) _assistantSoFar = "";
                goto case CaptionSpeaker.System;
            case CaptionSpeaker.System:
                if (AskButtons.Visibility == Visibility.Visible) break;
                if (Bubble.Visibility != Visibility.Visible) RevealBubble();
                BubbleSpeaker.Text = c.Speaker == CaptionSpeaker.Assistant ? _speakerName : "VoxStride";
                BubbleDot.SetResourceReference(Shape.FillProperty, c.Speaker == CaptionSpeaker.Assistant ? "Vx.Accent2" : "Vx.SubtleText");
                BubbleText.Text = c.Text;
                Bubble.Visibility = Visibility.Visible;
                _bubbleKind = c.Speaker == CaptionSpeaker.Assistant ? CaptionKind.Reply : CaptionKind.Notice;
                _bubbleTimer.Stop();
                if (c.TurnEnded) { _bubbleTimer.Interval = CaptionPolicy.ReadTime(c.Text); _bubbleTimer.Start(); }
                break;
        }
    });

    /// <summary>
    /// Offline / classic mode (no Gemini key): the character follows the classic voice pipeline — wake word, dictation
    /// with "VoxStride, execute", local or Ollama AI, and the Windows voice.
    /// </summary>
    public void ShowClassic(AgentState s, string? reply)
    {
        if (_companion is not null) return;
        var mapped = s switch
        {
            AgentState.Listening or AgentState.Finalizing => CompanionState.Hearing,
            AgentState.Committed or AgentState.Planning => CompanionState.Thinking,
            AgentState.Executing or AgentState.Verifying => CompanionState.Working,
            AgentState.AwaitingApproval or AgentState.Clarifying => CompanionState.AwaitingYes,
            AgentState.Speaking => CompanionState.Speaking,
            AgentState.Failed => CompanionState.Error,
            AgentState.Muted => CompanionState.Listening,
            _ => CompanionState.Off,
        };
        ApplyState(mapped);
        StatusText.Text = s switch
        {
            AgentState.Standby => "Say \"Hey VoxStride\" or click the mic",
            AgentState.Listening => "Listening — say \"VoxStride, execute\" when you're done",
            AgentState.Finalizing => "Finishing your sentence…",
            AgentState.Clarifying => "Say \"yes\" to go ahead",
            AgentState.AwaitingApproval => "Needs your OK",
            AgentState.Muted => "Mic muted — click the mic to talk",
            AgentState.Failed => "Couldn't finish that",
            _ => StatusText.Text,
        };
        _classicMuted = s == AgentState.Muted;
        UpdateCharacterIndicator(_classicMuted);
        if (s == AgentState.Muted) SetMic(off: true, muted: true);
        else if (s == AgentState.Standby) { SetMic(off: false, muted: false); MicButton.ToolTip = "Talk (Ctrl+Alt+V)"; }
        if (reply is { Length: > 0 })
        {
            BubbleText.Text = reply;
            AskButtons.Visibility = Visibility.Collapsed;
            Bubble.Visibility = Visibility.Visible;
            _bubbleKind = CaptionKind.Reply;
            _bubbleTimer.Stop(); _bubbleTimer.Interval = CaptionPolicy.ReadTime(reply); _bubbleTimer.Start();
        }
    }

    public void ShowClassicHeard(string text) { if (_companion is null && Input.Text.Length == 0 && text.Length > 0) Placeholder.Text = "You: " + text; }


    private void ShowUnavailable()
    {
        _state = CompanionState.Off;
        _motion.OnState(CompanionState.Off, Now);
        StatusDot.Fill = Brushes.Gray;
        StatusText.Text = _app.Host?.CanTalkLive == true ? "Click the mic to talk" : "Add a Gemini or OpenAI key to talk (click the mic)";
        SetLeds(Color.FromRgb(0x80, 0x80, 0x90));
        UpdateCharacterIndicator(_classicMuted);
    }

    internal void ApplyState(CompanionState s)
    {
        var from = _state;
        _state = s;
        _lastRealEvent = DateTime.UtcNow;
        if (Bubble.Visibility == Visibility.Visible && CaptionPolicy.HideOnState(_bubbleKind, from, s)) HideBubble();
        _motion.OnState(s, Now);
        _actor?.SetState(s, Now);
        if (s is CompanionState.Hearing) _userSoFar = "";
        WakeAnimation();
        var muted = _companion?.MicMuted == true;
        var (text, color) = s switch
        {
            CompanionState.Connecting => ("Connecting…", Color.FromRgb(0xF5, 0xB7, 0x3B)),
            CompanionState.Reconnecting => ("Reconnecting…", Color.FromRgb(0xF5, 0xB7, 0x3B)),
            CompanionState.Listening => (muted ? "Mic muted — click the mic to talk" : "Listening…", muted ? Color.FromRgb(0xE5, 0x48, 0x4D) : Color.FromRgb(0x3C, 0xE0, 0x8C)),
            CompanionState.Hearing => ("I'm listening", Color.FromRgb(0x3C, 0xE0, 0x8C)),
            CompanionState.Thinking => ("Thinking…", Color.FromRgb(0xF5, 0xB7, 0x3B)),
            CompanionState.Speaking => ("Talking — just speak to interrupt", Color.FromRgb(0x4F, 0x9B, 0xFF)),
            CompanionState.Working => ("Working on it…", Color.FromRgb(0xA0, 0x7C, 0xFF)),
            CompanionState.AwaitingYes => ("Say \"yes\" or \"no\"", Color.FromRgb(0xF5, 0xB7, 0x3B)),
            CompanionState.Error => (_companion?.LastFailure?.StatusText ?? "Couldn't connect — click the mic to retry", Color.FromRgb(0xE5, 0x48, 0x4D)), // P1: the real reason
            _ => (_app.Host?.CanTalkLive == true ? "Click the mic to talk" : "Add a Gemini or OpenAI key to talk (click the mic)", Color.FromRgb(0x80, 0x80, 0x90)),
        };
        StatusText.Text = text;
        StatusDot.Fill = new SolidColorBrush(color);
        SetLeds(color);
        SetMic(off: muted || s is CompanionState.Off or CompanionState.Error, muted: muted);
        UpdateCharacterIndicator(muted || _classicMuted);
        MicButton.ToolTip = s is CompanionState.Off or CompanionState.Error ? "Start talking (Ctrl+Alt+V)" : muted ? "Unmute (Ctrl+Alt+M)" : "Mute the mic (Ctrl+Alt+M)";
        ThinkDots.Visibility = s is CompanionState.Thinking or CompanionState.Working or CompanionState.Connecting ? Visibility.Visible : Visibility.Collapsed;
        if (s != CompanionState.AwaitingYes && AskButtons.Visibility == Visibility.Visible) ClearQuestion();
    }

    private bool _classicMuted;

    /// <summary>The Full control badge: shown while it is on, with the time left; a click turns it off.</summary>
    public void ShowFullControl(bool on, DateTimeOffset? until)
    {
        FullControlBadge.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        FullControlText.Text = on && until is { } u ? $"FULL CONTROL · until {u.ToLocalTime():HH:mm}" : "FULL CONTROL";
    }

    private void FullControlBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => _app.Host?.FullControl.TurnOff("badge clicked");

    private void ShowDictation(string? app)
    {
        DictationBadge.Visibility = app is null ? Visibility.Collapsed : Visibility.Visible;
        DictationText.Text = app is null ? "Typing" : $"Typing into {app}";
    }

    /// <summary>The 3D character's own status display, from the real state: an intentional mute (red) is never confused with a
    /// failed connection (amber, with the reason) or a reconnect.</summary>
    private void UpdateCharacterIndicator(bool muted)
    {
        if (_actor is null) return;
        if (muted) _actor.SetIndicator(CharacterIndicator.Muted, "The microphone is muted. Click the mic or press Ctrl+Alt+M to unmute.");
        else if (_state == CompanionState.Error) _actor.SetIndicator(CharacterIndicator.Disconnected, _companion?.LastFailure?.StatusText ?? "Couldn't connect — click the mic to retry");
        else if (_state is CompanionState.Reconnecting) _actor.SetIndicator(CharacterIndicator.Reconnecting, "Reconnecting to the voice service");
        else _actor.SetIndicator(CharacterIndicator.None);
    }

    /// <summary>Mic orb: theme gradient when on, red when muted, quiet glass when off.</summary>
    private void SetMic(bool off, bool muted)
    {
        MicIcon.Data = (Geometry)FindResource(off ? "IconMicOff" : "IconMic");
        MicButton.SetResourceReference(BackgroundProperty, muted ? "Vx.Bad" : off ? "Vx.Button" : "Vx.MicOrb");
        MicIcon.SetResourceReference(Shape.StrokeProperty, off && !muted ? "Vx.Text" : "Vx.OnAccent");
    }

    // ---------------- captions and task cards ----------------

    private string _speakerName = "Nova";
    private double _bubbleShownAt = -10;
    private readonly DispatcherTimer _taskTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    /// <summary>Slides the caption surface in (unless reduced motion is on).</summary>
    private void RevealBubble()
    {
        _bubbleShownAt = _app.Settings.EffectiveReducedMotion ? -10 : Now;
        WakeAnimation();
    }

    private void OnTaskResult(CompanionTaskResult r) => Dispatcher.BeginInvoke(() => ShowTask(r));

    /// <summary>Shows a real tool result in the shared status vocabulary. Only a verified change is shown as done.</summary>
    internal void ShowTask(CompanionTaskResult r)
    {
        const string Tick = "M4,12 L10,18 L20,6", Cross = "M6,6 L18,18 M18,6 L6,18", Bang = "M12,5 L12,14 M12,18.5 L12,19", Half = "M5,12 L19,12";
        var (icon, brush) = r.Status switch
        {
            ExecutionStatus.Verified or ExecutionStatus.Completed => (Tick, "Vx.Ok"),
            ExecutionStatus.PartiallyCompleted => (Half, "Vx.Warn"),
            ExecutionStatus.Unverified => (Bang, "Vx.Warn"),
            ExecutionStatus.Cancelled => (Half, "Vx.Warn"),
            _ => (Cross, "Vx.Bad"),
        };
        var status = ExecutionStatuses.Label(r.Status);
        TaskIcon.Data = Geometry.Parse(icon);
        TaskIcon.SetResourceReference(Shape.StrokeProperty, brush);
        TaskIconBack.SetResourceReference(Shape.FillProperty, brush);
        TaskTitle.Text = r.Title;
        TaskStatus.Text = status;
        TaskDetails.Text = r.Message;
        TaskDetails.Visibility = Visibility.Collapsed;
        TaskCard.Visibility = Visibility.Visible;
        TaskCard.ToolTip = r.Message.Length > 0 ? "Click for details" : null;
        _taskTimer.Stop(); _taskTimer.Start();
    }

    private void TaskCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (TaskDetails.Text.Length == 0) return;
        TaskDetails.Visibility = TaskDetails.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _taskTimer.Stop();
        if (TaskDetails.Visibility != Visibility.Visible) _taskTimer.Start();
    }

    private void TaskClose_Click(object sender, RoutedEventArgs e) => HideTask();
    internal void HideTask() { TaskCard.Visibility = Visibility.Collapsed; _taskTimer.Stop(); }

    // ---------------- waveform ----------------

    private readonly System.Windows.Shapes.Rectangle[] _bars = new System.Windows.Shapes.Rectangle[9];
    private readonly double[] _barLevels = new double[9];
    private double _lastWaveShift;

    private void BuildWave()
    {
        for (var i = 0; i < _bars.Length; i++)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = 3, Height = 3, RadiusX = 1.5, RadiusY = 1.5 };
            r.SetResourceReference(Shape.FillProperty, "Vx.AccentGradient");
            Canvas.SetLeft(r, 1 + i * 5);
            Canvas.SetTop(r, 11.5);
            Wave.Children.Add(r);
            _bars[i] = r;
        }
    }

    /// <summary>The waveform shows the user's real voice while listening and VoxStride's own voice while it talks.</summary>
    private void UpdateWave(double t)
    {
        var level = _state == CompanionState.Speaking || _mouth > 0.03 ? _mouth : _state is CompanionState.Hearing or CompanionState.Listening ? _micLevel * 2.5 : 0;
        if (t - _lastWaveShift >= 0.06)
        {
            _lastWaveShift = t;
            Array.Copy(_barLevels, 1, _barLevels, 0, _barLevels.Length - 1);
            _barLevels[^1] = Math.Min(1, level);
        }
        for (var i = 0; i < _bars.Length; i++)
        {
            var centre = 1 - Math.Abs(i - 4) / 6.0;                      // taller in the middle
            var h = Math.Round(3 + _barLevels[i] * 22 * centre, 0);
            if (_bars[i].Height != h) { _bars[i].Height = h; Canvas.SetTop(_bars[i], Math.Round((26 - h) / 2, 1)); }
        }
    }

    private Color _ledColour = Color.FromRgb(0x9A, 0xF6, 0xFF);
    private void SetLeds(Color c)
    {
        _ledColour = c;
        _rig?.Tint(c);
    }

    /// <summary>Self-test: show a state with a given mouth opening and bubble, then render the window to a bitmap.</summary>
    internal System.Windows.Media.Imaging.BitmapSource Snapshot(CompanionState state, double mouth, string? bubble, bool ask, bool muted = false,
        Action<CompanionMotion, double>? gesture = null, double seconds = 0)
    {
        _forcedMouth = mouth;
        ApplyState(state);
        if (gesture is not null)
        {
            _clockOffset += 4; // let the previous gesture and its effects finish first
            for (var i = 0; i < 25; i++) Animate(null, EventArgs.Empty);
            gesture(_motion, Now);
            for (var i = 0; i < 30; i++) { _clockOffset += seconds / 30; Animate(null, EventArgs.Empty); } // play the gesture up to that moment
        }
        if (muted) { SetMic(off: true, muted: true); StatusText.Text = "Mic muted — click the mic to talk"; StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)); }
        if (ask && bubble is not null) ShowQuestion(bubble);
        else if (bubble is not null)
        {
            AskButtons.Visibility = Visibility.Collapsed; BubbleText.Text = bubble; Bubble.Visibility = Visibility.Visible; _bubbleKind = CaptionKind.Reply;
            BubbleSpeaker.Text = _speakerName; BubbleDot.SetResourceReference(Shape.FillProperty, "Vx.Accent2");
        }
        else HideBubble();
        if (gesture is null) for (var i = 0; i < 40; i++) Animate(null, EventArgs.Empty); // settle the eased animations
        else for (var i = 0; i < 6; i++) Animate(null, EventArgs.Empty);
        UpdateLayout();
        var w = (int)Math.Ceiling(Root.ActualWidth); var h = (int)Math.Ceiling(Root.ActualHeight);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(Root);
        _forcedMouth = null;
        return bmp;
    }

    private double? _forcedMouth;

    // ---------------- animation ----------------

    /// <summary>Moves a value towards its target and snaps when close, so nothing redraws once it has settled.</summary>
    private static double Ease(double current, double target, double rate, double snap = 0.05) =>
        Math.Abs(target - current) < snap ? target : current + (target - current) * rate;

    private void Animate(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        var t = Now;
        // U10: no endless fake thinking — after a while without any real event, stop the dots and say what's happening
        if (_state is CompanionState.Thinking && ThinkDots.Visibility == Visibility.Visible
            && VoxStride.Core.Ux.CompanionCues.ThinkingIsStale(_lastRealEvent, DateTime.UtcNow))
        {
            ThinkDots.Visibility = Visibility.Collapsed;
            StatusText.Text = "Still waiting for the AI service…";
        }
        var classicTalking = _companion is null && _app.Host?.Speech?.IsSpeaking == true; // classic mode: the Windows voice is talking
        var busy = _motion.IsAnimating(t) || classicTalking || _state is CompanionState.Connecting or CompanionState.Reconnecting || t - _lastTyping < 2
            || _art?.WantsSmoothFrames(t) == true // 2.5D: speed up just before a blink or glance, rest in between
            || _actor?.WantsSmoothFrames == true; // Interactive 3D: walking, turning, sitting down, dancing
        var wanted = TimeSpan.FromMilliseconds(busy ? 40 : _actor is not null ? 80 : 150); // 25 fps when something is happening, ~12 fps for a resting 3D character, ~7 fps otherwise
        if (_frame.Interval != wanted) _frame.Interval = wanted;
        if (_forcedMouth is not null) { _blinkUntil = -1; _nextBlink = Math.Max(_nextBlink, t + 5); } // eyes open in snapshots

        // lip sync with VoxStride's own voice
        var level = _forcedMouth ?? (DemoVoice is { } dv ? dv.Level : classicTalking ? 0.25 + 0.35 * Math.Abs(Math.Sin(t * 11) * Math.Sin(t * 4.3))
            : _state == CompanionState.Speaking || _companion?.OutputLevel > 0.02 ? _companion?.OutputLevel ?? 0 : 0);
        _mouth = _forcedMouth ?? Ease(_mouth, level, level > _mouth ? 0.6 : 0.3, 0.02);
        var input = _companion is { IsOn: true, MicMuted: false } ? _companion.InputLevel : 0;
        _micLevel = Ease(_micLevel, input, 0.4, 0.01);

        var brightness = DemoVoice is { } dvb && _forcedMouth is null ? dvb.Bright : _forcedMouth is not null || classicTalking ? 0.3 + 0.4 * Math.Abs(Math.Sin(t * 7.3)) : _companion?.OutputBrightness ?? 0;
        var shape = DemoVoice is { } dvs && _forcedMouth is null ? dvs.Shape : _forcedMouth is not null || classicTalking ? VoiceShape.Unknown : _companion?.OutputShape ?? VoiceShape.Unknown;
        var pose = _motion.Update(t, _mouth, _micLevel, brightness, shape);
        ApplyPose(pose, t);

        // blinking: natural, irregular intervals with the occasional double blink
        if (t >= _nextBlink) { _blinkUntil = t + 0.13 + _rng.NextDouble() * 0.05; _nextBlink = t + 2.2 + _rng.NextDouble() * 4.3; if (_rng.NextDouble() < 0.15) _nextBlink = t + 0.32; }
        var lid = Math.Round(Math.Min(pose.Lid, t < _blinkUntil ? 0.12 : 1.2), 2);
        if (lid < 0.05) lid = 0.05;

        // eyes: where the pose wants, the input bar while the user types, otherwise follow the mouse a little
        double lx = 0, ly = 0;
        if (pose.Look is { } look) { lx = look.X; ly = look.Y; }
        else if (t - _lastTyping < 2) { lx = 0; ly = 4; }
        else if (GetCursorPos(out var p))
        {
            try
            {
                var centre = Character.PointToScreen(new Point(120, 118));
                var dx = p.X - centre.X; var dy = p.Y - centre.Y;
                var d = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                lx = Math.Round(dx / d * Math.Min(3.5, d / 60), 1); ly = Math.Round(dy / d * Math.Min(3, d / 60), 1);
            }
            catch (InvalidOperationException) { }
        }
        _lookX = Ease(_lookX, lx, 0.35, 0.1); _lookY = Ease(_lookY, ly, 0.35, 0.1);

        // captions slide in; the bar is quieter while nothing is happening
        var slide = Math.Round(Math.Max(0, 1 - (t - _bubbleShownAt) / 0.25) * 10, 1);
        if (BubbleSlide.Y != slide) BubbleSlide.Y = slide;
        var active = _state is CompanionState.Hearing or CompanionState.Speaking or CompanionState.AwaitingYes || Input.IsKeyboardFocused || Input.Text.Length > 0 || IsMouseOver;
        var barOpacity = Ease(Bar.Opacity, active ? 1 : 0.8, 0.25, 0.01);
        if (Bar.Opacity != barOpacity) Bar.Opacity = barOpacity;
        // the whole companion can fade a little while idle (Studio setting), never while it is talking or asking
        var rootOpacity = Ease(Root.Opacity, active || _state is CompanionState.Thinking or CompanionState.Working ? 1 : Math.Clamp(_app.Settings.CompanionOpacity, 0.6, 1), 0.2, 0.01);
        if (Root.Opacity != rootOpacity) Root.Opacity = rootOpacity;
        UpdateWave(t);
        var ring = Math.Round(1 + Math.Min(0.12, _micLevel * 0.5), 3);
        if (MicRingScale.ScaleX != ring) { MicRingScale.ScaleX = ring; MicRingScale.ScaleY = ring; }

        // the mic ring and headset lights pulse with the user's voice
        MicRing.Opacity = Math.Round(0.25 + Math.Min(0.75, _micLevel * 3), 2);
        if (!ReferenceEquals(MicRing.Stroke, StatusDot.Fill)) MicRing.Stroke = StatusDot.Fill;
        var ledPulse = _state switch
        {
            CompanionState.Hearing => 0.6 + Math.Min(0.4, _micLevel * 4),
            CompanionState.Thinking or CompanionState.Working or CompanionState.Connecting or CompanionState.Reconnecting or CompanionState.AwaitingYes => 0.55 + 0.45 * Math.Abs(Math.Sin(t * 3)),
            CompanionState.Speaking => 0.6 + _mouth * 0.4,
            CompanionState.Off => 0.35,
            _ => 0.9,
        };
        ledPulse = Math.Round(ledPulse, 2);
        _rig?.Apply(pose, lid, new Pt(_lookX, _lookY), ledPulse);
        RenderCinematic(pose, t, lid, busy);
        RenderArtistic(pose, t, lid, busy);
        RenderInteractive(pose, t, lid);
        var aura = _state switch { CompanionState.Off => 0.25, CompanionState.Hearing or CompanionState.Speaking => Math.Round(0.55 + _micLevel + _mouth * 0.3, 2), _ => 0.55 };
        if (Aura.Opacity != aura) Aura.Opacity = Math.Min(1, aura);

        if (PictureAvatar.Visibility == Visibility.Visible)
        {
            var talk = Math.Round(1 + _mouth * 0.04, 3);
            PictureTalk.ScaleY = Math.Round(talk * pose.Squash, 3); PictureTalk.ScaleX = Math.Round(1 + _mouth * 0.015, 3);
            if (!ReferenceEquals(PictureGlow.Fill, StatusDot.Fill)) PictureGlow.Fill = StatusDot.Fill;
            PictureGlow.Opacity = busy ? Math.Round(0.35 + ledPulse * 0.4, 2) : 0.45;
        }

        if (ThinkDots.Visibility == Visibility.Visible)
        {
            Dot1.Opacity = 0.3 + 0.7 * Math.Max(0, Math.Sin(t * 5));
            Dot2.Opacity = 0.3 + 0.7 * Math.Max(0, Math.Sin(t * 5 - 1));
            Dot3.Opacity = 0.3 + 0.7 * Math.Max(0, Math.Sin(t * 5 - 2));
        }
    }

    /// <summary>Puts the motion engine's pose on the drawing (and on the user's picture, when one is used).</summary>
    private void ApplyPose(CompanionPose p, double t)
    {
        if (_cine is not null || _art is not null) { Breath.Y = 0; BodyLean.Angle = 0; BodySquash.ScaleY = 1; BodySquash.ScaleX = 1; } // the 3D rig moves its own body
        else
        {
            Breath.Y = Ease(Breath.Y, p.BodyY, 0.5, 0.1);
            BodyLean.Angle = Ease(BodyLean.Angle, p.BodyLean, 0.5, 0.1);
            BodySquash.ScaleY = p.Squash; BodySquash.ScaleX = Math.Round(2 - p.Squash, 3);
        }
        if (PictureAvatar.Visibility == Visibility.Visible)
        {
            PictureBreath.Y = Math.Round(Breath.Y + p.HeadNod * 0.5, 1);
            PictureLean.Angle = Math.Round(BodyLean.Angle + p.HeadTilt * 0.4, 1);
        }
        ShowFx(p.Fx, p.FxProgress, t);
    }

    /// <summary>Hearts, sparkles or "?": on the Interactive 3D character's own window when one is on the desktop (so they
    /// appear where it stands), otherwise on the Classic character here.</summary>
    private void ShowFx(string? fx, double k, double t)
    {
        if (_actor is not null) { _actor.ShowFx(fx, k, t); fx = null; }
        CompanionFx.Apply([Fx1, Fx2, Fx3], fx, k, t);
    }

    // ---------------- interaction ----------------

    private void Character_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { _ = _app.ToggleCompanionAsync(); return; }
        var (left, top) = (Left, Top);
        try { DragMove(); } catch (InvalidOperationException) { }
        if (Math.Abs(Left - left) < 2 && Math.Abs(Top - top) < 2) { _motion.OnPoke(Now); WakeAnimation(); return; } // a click, not a drag: tickle!
        _app.Settings.CompanionLeft = Left; _app.Settings.CompanionTop = Top;
        _app.Settings.Save();
    }

    /// <summary>Drag the bar (its handle, status chip or empty parts) to any monitor; buttons and the text box keep their clicks.</summary>
    private void Bar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        e.Handled = true;
        _app.Settings.CompanionLeft = Left; _app.Settings.CompanionTop = Top;
        _app.Settings.Save();
        Log.Info("companion", "bar moved by dragging");
    }

    private void Character_RightClick(object sender, MouseButtonEventArgs e) => ShowMenu();
    private void Menu_Click(object sender, RoutedEventArgs e) => ShowMenu();

    private void ShowMenu()
    {
        var on = _companion?.IsOn == true;
        var menu = new ContextMenu();
        void Add(string header, Action a) { var i = new MenuItem { Header = header }; i.Click += (_, _) => a(); menu.Items.Add(i); }
        Add(on ? "End conversation" : "Start talking", () => _ = _app.ToggleCompanionAsync());
        if (on) Add(_companion!.MicMuted ? "Unmute microphone" : "Mute microphone", () => _app.ToggleCompanionMute());
        Add(_app.Settings.LiveUsingSpeakers ? "✓ I'm using speakers (no headset)" : "I'm using speakers (no headset)", () =>
        {
            _app.Settings.LiveUsingSpeakers = !_app.Settings.LiveUsingSpeakers; _app.Settings.Save();
            if (on) _ = _app.RestartCompanionAsync();
        });
        var chars = new MenuItem { Header = "Character" };
        foreach (var ch in CompanionCharacters.All)
        {
            var item = new MenuItem { Header = ch.ToString(), IsChecked = _app.Settings.CompanionImagePath is null && _app.Settings.CompanionCharacter == ch.Id };
            item.Click += (_, _) => _ = _app.ChooseCharacterAsync(ch.Id);
            chars.Items.Add(item);
        }
        chars.Items.Add(new Separator());
        var pic = new MenuItem { Header = "Use my own picture…" };
        pic.Click += (_, _) => _ = _app.ChooseCompanionPictureAsync();
        chars.Items.Add(pic);
        menu.Items.Add(chars);
        menu.Items.Add(new Separator());
        // Signature UI: grouped instead of one long list (window placement in its own submenu)
        var place = new MenuItem { Header = "Size & position" };
        void AddTo(MenuItem parent, string header, Action a) { var i = new MenuItem { Header = header }; i.Click += (_, _) => a(); parent.Items.Add(i); }
        AddTo(place, _app.Settings.CompanionAlwaysOnTop ? "✓ Keep on top of other windows" : "Keep on top of other windows", () =>
        {
            _app.Settings.CompanionAlwaysOnTop = !_app.Settings.CompanionAlwaysOnTop; _app.Settings.Save();
            Topmost = _app.Settings.CompanionAlwaysOnTop;
        });
        if (MonitorWorkAreas().Count > 1) AddTo(place, "Move to the next screen", MoveToNextScreen);
        AddTo(place, "Bigger", () => ApplyScale(_app.Settings.CompanionScale + 0.15, save: true));
        AddTo(place, "Smaller", () => ApplyScale(_app.Settings.CompanionScale - 0.15, save: true));
        menu.Items.Add(place);
        if (_app.Host?.FullControl is { } fc)
            Add(fc.IsOn ? $"Turn off Full control (on until {fc.Until?.ToLocalTime():HH:mm})" : "Full control…", () =>
            {
                if (fc.IsOn) fc.TurnOff("companion menu");
                else _app.ShowMain(Pages.FullControl);
            });
        menu.Items.Add(new Separator());
        Add("Companions", () => _app.ShowMain(Pages.Studio));
        Add("Settings", () => _app.ShowMain(Pages.Appearance));
        Add("Hide character (open from the tray)", () => { _app.Settings.CompanionVisible = false; _app.Settings.Save(); Hide(); });
        menu.IsOpen = true;
    }

    private void Mic_Click(object sender, RoutedEventArgs e) => _app.MicPressed("companion");

    /// <summary>P1: a short line in the status bar (a start in progress, why a start can't happen).</summary>
    public void ShowStatusNotice(string text)
    {
        StatusText.Text = text;
        StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0xB7, 0x3B));
    }

    private void Send_Click(object sender, RoutedEventArgs e) => SendTyped();

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SendTyped(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Input.Text = ""; e.Handled = true; }
    }

    /// <summary>
    /// Movement commands for the Interactive 3D character ("come here", "sit down", "stand up", "dance", "stay there",
    /// "baith jao", "idhar aao"…), handled here without the AI. Returns the acknowledgement, or null when the text is not
    /// such a command or no 3D character is on screen (the text then goes to the assistant as usual).
    /// </summary>
    private string? _heardTurn;

    internal string? TryCharacterCommand(string text)
    {
        var line = _app.TryLocalSelfCommand(text, _actor?.Info.DisplayName, _actor is not null);
        if (line is not null) ShowStatusNotice(line);
        return line;
    }

    /// <summary>
    /// The character's own actions (P1 2026-12-04: one implementation for a spoken/typed command, the assistant's
    /// companion_control tool and the menu). Runs on the UI thread; says exactly why when movement is paused or Stationary,
    /// and checks the result by reading the character's state back.
    /// </summary>
    internal CompanionActionResult RunCharacterAction(CompanionAction action, string? value)
    {
        var s = _app.Settings; var now = Now;
        CompanionActionResult Result(bool done, bool verified, string message, string? code = null) =>
            new(done, verified, message, code, _app.Status());
        if (_actor is not { } actor) return Result(false, false, "The 3D character isn't on screen.", "no_3d_character");
        var stationaryLevel = s.InteractiveMovementLevel == "stationary";
        const string StationaryWhy = "Character movement is set to Stationary. Say \"movement level relaxed\" or change it in the character's right-click menu.";
        const string PausedWhy = "Movement is paused. Say \"move around\" first.";
        void Paused(bool paused) { if (s.InteractiveStationary == paused) return; s.InteractiveStationary = paused; actor.UseSettings(s); s.Save(); }
        var activity = actor.Behaviour.Activity;
        CompanionActionResult r;
        switch (action)
        {
            case CompanionAction.ComeHere:
                Paused(false);
                if (stationaryLevel) { r = Result(false, false, StationaryWhy, "movement_stationary"); break; }
                actor.ComeHome(now);
                r = Result(true, true, CharacterCommands.Acknowledge(CharacterCommand.ComeHere));
                break;
            case CompanionAction.Walk:
                if (stationaryLevel) { r = Result(false, false, StationaryWhy, "movement_stationary"); break; }
                if (s.InteractiveStationary) { r = Result(false, false, PausedWhy, "movement_paused"); break; }
                r = actor.Behaviour.WalkSomewhere(now)
                    ? Result(true, true, CharacterCommands.Acknowledge(CharacterCommand.Walk))
                    : Result(false, false, "There's no room to walk on this screen.", "no_room");
                break;
            case CompanionAction.Sit:
                actor.Behaviour.SitNow(now);
                r = Result(true, true, CharacterCommands.Acknowledge(CharacterCommand.SitDown));
                break;
            case CompanionAction.Stand:
                actor.Behaviour.StandNow(now);
                r = Result(true, true, CharacterCommands.Acknowledge(CharacterCommand.StandUp));
                break;
            case CompanionAction.Dance:
                if (stationaryLevel) { r = Result(false, false, StationaryWhy, "movement_stationary"); break; }
                if (s.InteractiveStationary) { r = Result(false, false, PausedWhy, "movement_paused"); break; }
                actor.Behaviour.DanceNow(now);
                r = Result(true, true, CharacterCommands.Acknowledge(CharacterCommand.Dance));
                break;
            case CompanionAction.Wave:
                actor.Behaviour.GestureNow(Gesture.Wave, now);
                r = Result(true, true, CharacterCommands.Acknowledge(CharacterCommand.Wave));
                break;
            case CompanionAction.PauseMovement:
                Paused(true);
                r = Result(true, s.InteractiveStationary, CharacterCommands.Acknowledge(CharacterCommand.StayThere));
                break;
            case CompanionAction.ResumeMovement:
                Paused(false);
                r = stationaryLevel ? Result(false, false, StationaryWhy, "movement_stationary")
                    : Result(true, !s.InteractiveStationary, CharacterCommands.Acknowledge(CharacterCommand.MoveFreely));
                break;
            case CompanionAction.MovementLevel when value is "stationary" or "relaxed" or "active" or "energetic":
                s.InteractiveMovementLevel = value;
                if (value != "stationary") s.InteractiveStationary = false;
                actor.UseSettings(s); s.Save();
                r = Result(true, s.InteractiveMovementLevel == value, $"Movement level: {char.ToUpperInvariant(value[0])}{value[1..]}.");
                break;
            default:
                r = Result(false, false, "That isn't one of the character's actions.", "unknown_action");
                break;
        }
        WakeAnimation();
        if (r.Done) ShowStatusNotice(r.Message);
        Log.Info("interactive", $"character {action} from {activity}: {(r.Done ? "done" : r.ErrorCode)}");
        return r;
    }

    private async void SendTyped()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Text = "";
        if (TryCharacterCommand(text) is not null) return;                  // "sit down", "idhar aao"…: done locally, no AI
        if (!_app.LiveEnabled) { await _app.ClassicTypedAsync(text); return; }   // live off (or no live key): classic, default provider
        if (_companion?.IsOn != true) await _app.StartCompanionAsync();
        if (_companion is { IsOn: true } c && await c.SendTextAsync(text)) return;
        // P7: not sent (reconnecting or no connection): the text goes back into the box instead of disappearing
        if (Input.Text.Length == 0) Input.Text = text;
        ShowStatusNotice(_companion?.State == CompanionState.Reconnecting ? "Reconnecting… your message is still in the box" : "Not sent — your message is still in the box");
    }

    private void Yes_Click(object sender, RoutedEventArgs e) { _app.Host?.LiveApprovals.AnswerByVoice(true); ClearQuestion(); }
    private void No_Click(object sender, RoutedEventArgs e) { _app.Host?.LiveApprovals.AnswerByVoice(false); ClearQuestion(); }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ApplyScale(_app.Settings.CompanionScale + (e.Delta > 0 ? 0.08 : -0.08), save: true);
        e.Handled = true;
    }

    internal void ApplyScale(double scale, bool save = false)
    {
        scale = Math.Clamp(scale, 0.55, 1.8);
        RootScale.ScaleX = scale; RootScale.ScaleY = scale;
        Width = 360 * scale; Height = 560 * scale;
        _app.Settings.CompanionScale = scale;
        if (save) _app.Settings.Save();
    }

    /// <summary>U10: keeps the saved position only if enough of the window is on a monitor that exists now (monitors get
    /// unplugged or rearranged), pulled fully inside it; otherwise bottom-right of the primary work area.</summary>
    private void PlaceWindow()
    {
        var area = SystemParameters.WorkArea;
        var primary = new VoxStride.Core.Ux.ScreenRect(area.Left, area.Top, area.Width, area.Height);
        var areas = MonitorWorkAreas();
        var (left, top) = VoxStride.Core.Ux.WindowPlacement.Place(_app.Settings.CompanionLeft, _app.Settings.CompanionTop, Width, Height, areas.Count > 0 ? areas : [primary], primary);
        Left = left; Top = top;
    }

    /// <summary>"Show the companion" while it is already shown: un-minimize, back onto an existing screen, to the front,
    /// and the desktop character comes home so the user can see where it is.</summary>
    internal void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        PlaceWindow();
        Activate();
        _actor?.ComeHome(Now);
        WakeAnimation();
    }

    private void MoveToNextScreen()
    {
        if (VoxStride.Core.Ux.WindowPlacement.NextMonitor(new VoxStride.Core.Ux.ScreenRect(Left, Top, Width, Height), MonitorWorkAreas()) is not { } p) return;
        Left = p.Left; Top = p.Top;
        _app.Settings.CompanionLeft = Left; _app.Settings.CompanionTop = Top; _app.Settings.Save();
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    /// <summary>Work areas of all monitors, in this window's device-independent units (pixels / this window's DPI scale;
    /// approximate across monitors with different scales, which the clamp tolerates).</summary>
    private List<VoxStride.Core.Ux.ScreenRect> MonitorWorkAreas()
    {
        var list = new List<VoxStride.Core.Ux.ScreenRect>();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(m, ref info))
                    list.Add(new VoxStride.Core.Ux.ScreenRect(info.rcWork.Left / scale, info.rcWork.Top / scale, (info.rcWork.Right - info.rcWork.Left) / scale, (info.rcWork.Bottom - info.rcWork.Top) / scale));
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return list;
    }

    protected override void OnClosed(EventArgs e)
    {
        _frame.Stop();
        DropInteractive();
        base.OnClosed(e);
    }
}
