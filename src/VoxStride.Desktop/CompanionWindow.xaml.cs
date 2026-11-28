using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

/// <summary>
/// The on-screen companion: an original animated character with a talk bar, always on top, draggable and
/// resizable (Ctrl + mouse wheel). It shows clearly whether VoxStride is listening, hearing you, thinking, working or
/// talking: the headset lights, the face (leaning in, looking up, moving its mouth with its own voice) and the status
/// line all follow the live conversation.
/// </summary>
public partial class CompanionWindow : Window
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
    private double _smileDrawn = double.NaN, _lastTyping = -10;
    private double _clockOffset; // self-test only: moves the animation clock forward to show a gesture mid-way
    private double Now => (DateTime.UtcNow - _start).TotalSeconds + _clockOffset;

    public CompanionWindow(App app)
    {
        _app = app;
        InitializeComponent();
        var s = app.Settings;
        ApplyScale(s.CompanionScale);
        ApplyLook();
        Loaded += (_, _) => PlaceWindow();
        // Animation on a timer rather than every display frame: smooth while talking or listening closely, slow and cheap
        // while idle (CompositionTarget.Rendering kept the CPU busy even when nothing was happening).
        _frame = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        _frame.Tick += Animate;
        IsVisibleChanged += (_, _) => { if (IsVisible) _frame.Start(); else _frame.Stop(); };
        _bubbleTimer.Tick += (_, _) => { _bubbleTimer.Stop(); if (AskButtons.Visibility != Visibility.Visible) Bubble.Visibility = Visibility.Collapsed; };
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

    /// <summary>Shows the chosen character, or the user's own picture when one is set.</summary>
    public void ApplyLook()
    {
        var s = _app.Settings;
        var picture = LoadPicture(s.CompanionImagePath);
        PictureAvatar.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        Character.Visibility = picture is null ? Visibility.Visible : Visibility.Collapsed;
        if (picture is not null) { PictureImage.Source = picture; return; }

        var c = CompanionCharacters.Get(s.CompanionCharacter);
        Resources["Skin"] = new SolidColorBrush(c.Skin);
        Resources["SkinShade"] = new SolidColorBrush(c.SkinShade);
        Resources["Iris"] = new SolidColorBrush(c.Iris);
        Resources["Hair"] = new LinearGradientBrush(c.HairTop, c.HairBottom, 90);
        Resources["Hoodie"] = new LinearGradientBrush(c.HoodieA, c.HoodieB, 45);
        void Show(UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Show(BackHairShort, c.Hair is HairStyle.Bangs or HairStyle.SideSwept or HairStyle.Spiky);
        Show(BackHairLong, c.Hair is HairStyle.Long or HairStyle.LongWithBun);
        Show(BackHairCrop, c.Hair is HairStyle.Crop);
        Show(HairBun, c.Hair is HairStyle.LongWithBun);
        Show(FringeBangs, c.Hair is HairStyle.Bangs or HairStyle.Long or HairStyle.LongWithBun);
        Show(FringeSide, c.Hair is HairStyle.SideSwept);
        Show(FringeSpiky, c.Hair is HairStyle.Spiky);
        Show(FringeCrop, c.Hair is HairStyle.Crop);
        Show(Glasses, c.Glasses);
        Show(Beard, c.Beard);
        Show(Freckles, c.Freckles);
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
        }
        _companion = companion;
        if (companion is null) { ShowUnavailable(); return; }
        companion.StateChanged += OnState;
        companion.Caption += OnCaption;
        companion.Activity += OnActivity;
        companion.ToolFinished += OnToolFinished;
        Dispatcher.BeginInvoke(() => ApplyState(companion.State));
    }

    public void ShowQuestion(string question)
    {
        BubbleText.Text = question;
        AskButtons.Visibility = Visibility.Visible;
        Bubble.Visibility = Visibility.Visible;
        _bubbleTimer.Stop();
    }

    public void ClearQuestion()
    {
        AskButtons.Visibility = Visibility.Collapsed;
        _bubbleTimer.Stop(); _bubbleTimer.Start();
    }

    private void OnState(CompanionState s) => Dispatcher.BeginInvoke(() => ApplyState(s));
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
        if (_frame.Interval > TimeSpan.FromMilliseconds(40)) _frame.Interval = TimeSpan.FromMilliseconds(40);
    }

    private void OnCaption(CompanionCaption c) => Dispatcher.BeginInvoke(() =>
    {
        switch (c.Speaker)
        {
            case CaptionSpeaker.User:
                if (Input.Text.Length == 0) Placeholder.Text = "You: " + c.Text;
                if (NewPart(ref _userSoFar, c.Text) is { Length: > 0 } heard) { _motion.OnUserText(heard, Now); WakeAnimation(); }
                if (c.TurnEnded) _userSoFar = "";
                break;
            case CaptionSpeaker.Assistant:
                var start = _assistantSoFar.Length == 0 || !c.Text.StartsWith(_assistantSoFar, StringComparison.Ordinal);
                if (NewPart(ref _assistantSoFar, c.Text) is { Length: > 0 } said) { _motion.OnAssistantText(said, start, Now); WakeAnimation(); }
                if (c.TurnEnded) _assistantSoFar = "";
                goto case CaptionSpeaker.System;
            case CaptionSpeaker.System:
                if (AskButtons.Visibility == Visibility.Visible) break;
                BubbleText.Text = c.Text;
                Bubble.Visibility = Visibility.Visible;
                _bubbleTimer.Stop();
                if (c.TurnEnded) _bubbleTimer.Start();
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
        if (s == AgentState.Muted) { MicButton.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)); MicGlyph.Text = "\uEC54"; }
        else if (s == AgentState.Standby) { MicButton.Background = new SolidColorBrush(Color.FromRgb(0x7C, 0x5C, 0xFF)); MicGlyph.Text = "\uE720"; MicButton.ToolTip = "Talk (Ctrl+Alt+V)"; }
        if (reply is { Length: > 0 })
        {
            BubbleText.Text = reply;
            AskButtons.Visibility = Visibility.Collapsed;
            Bubble.Visibility = Visibility.Visible;
            _bubbleTimer.Stop(); _bubbleTimer.Start();
        }
    }

    public void ShowClassicHeard(string text) { if (_companion is null && Input.Text.Length == 0 && text.Length > 0) Placeholder.Text = "You: " + text; }


    private void ShowUnavailable()
    {
        _state = CompanionState.Off;
        _motion.OnState(CompanionState.Off, Now);
        StatusDot.Fill = Brushes.Gray;
        StatusText.Text = _app.Host?.CanTalkLive == true ? "Click the mic to talk" : "Add a Gemini key to talk (click the mic)";
        SetLeds(Color.FromRgb(0x80, 0x80, 0x90));
    }

    internal void ApplyState(CompanionState s)
    {
        _state = s;
        _motion.OnState(s, Now);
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
            CompanionState.Error => ("Couldn't connect — click the mic to retry", Color.FromRgb(0xE5, 0x48, 0x4D)),
            _ => (_app.Host?.CanTalkLive == true ? "Click the mic to talk" : "Add a Gemini key to talk (click the mic)", Color.FromRgb(0x80, 0x80, 0x90)),
        };
        StatusText.Text = text;
        StatusDot.Fill = new SolidColorBrush(color);
        SetLeds(color);
        MicGlyph.Text = muted || s is CompanionState.Off or CompanionState.Error ? "" : ""; // mic off / mic
        MicButton.Background = new SolidColorBrush(muted ? Color.FromRgb(0xE5, 0x48, 0x4D) : s is CompanionState.Off or CompanionState.Error ? Color.FromRgb(0x55, 0x55, 0x66) : Color.FromRgb(0x7C, 0x5C, 0xFF));
        MicButton.ToolTip = s is CompanionState.Off or CompanionState.Error ? "Start talking (Ctrl+Alt+V)" : muted ? "Unmute (Ctrl+Alt+M)" : "Mute the mic (Ctrl+Alt+M)";
        ThinkDots.Visibility = s is CompanionState.Thinking or CompanionState.Working or CompanionState.Connecting ? Visibility.Visible : Visibility.Collapsed;
        if (s != CompanionState.AwaitingYes && AskButtons.Visibility == Visibility.Visible) ClearQuestion();
    }

    private void SetLeds(Color c)
    {
        var b = new SolidColorBrush(c);
        LedL.Fill = b; LedR.Fill = b;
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
        if (muted) { MicButton.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)); MicGlyph.Text = "\uEC54"; StatusText.Text = "Mic muted — click the mic to talk"; StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)); }
        if (ask && bubble is not null) ShowQuestion(bubble);
        else if (bubble is not null) { AskButtons.Visibility = Visibility.Collapsed; BubbleText.Text = bubble; Bubble.Visibility = Visibility.Visible; }
        else Bubble.Visibility = Visibility.Collapsed;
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
        var classicTalking = _companion is null && _app.Host?.Speech?.IsSpeaking == true; // classic mode: the Windows voice is talking
        var busy = _motion.IsAnimating(t) || classicTalking || _state is CompanionState.Connecting or CompanionState.Reconnecting || t - _lastTyping < 2;
        var wanted = TimeSpan.FromMilliseconds(busy ? 40 : 150); // 25 fps when something is happening, ~7 fps at rest
        if (_frame.Interval != wanted) _frame.Interval = wanted;
        if (_forcedMouth is not null) { _blinkUntil = -1; _nextBlink = Math.Max(_nextBlink, t + 5); } // eyes open in snapshots

        // lip sync with VoxStride's own voice
        var level = _forcedMouth ?? (classicTalking ? 0.25 + 0.35 * Math.Abs(Math.Sin(t * 11) * Math.Sin(t * 4.3))
            : _state == CompanionState.Speaking || _companion?.OutputLevel > 0.02 ? _companion?.OutputLevel ?? 0 : 0);
        _mouth = _forcedMouth ?? Ease(_mouth, level, level > _mouth ? 0.6 : 0.3, 0.02);
        var input = _companion is { IsOn: true, MicMuted: false } ? _companion.InputLevel : 0;
        _micLevel = Ease(_micLevel, input, 0.4, 0.01);

        var pose = _motion.Update(t, _mouth, _micLevel);
        ApplyPose(pose, t);

        if (_mouth > 0.04)
        {
            Smile.Visibility = Visibility.Collapsed;
            MouthOpen.Visibility = Visibility.Visible;
            MouthOpen.Height = Math.Round(3 + _mouth * 17, 1);
            MouthOpen.Width = Math.Round(15 + _mouth * 7 + Math.Max(0, pose.Smile) * 4, 1); // a happy voice talks wider
            Canvas.SetLeft(MouthOpen, 120 - MouthOpen.Width / 2);
            Canvas.SetTop(MouthOpen, Math.Round(149 - _mouth * 3, 1));
        }
        else
        {
            MouthOpen.Visibility = pose.Gesture == Gesture.Yawn && pose.Lid < 0.6 ? Visibility.Visible : Visibility.Collapsed; // a yawn opens wide
            if (MouthOpen.Visibility == Visibility.Visible) { MouthOpen.Width = 18; MouthOpen.Height = 18; Canvas.SetLeft(MouthOpen, 111); Canvas.SetTop(MouthOpen, 145); }
            Smile.Visibility = MouthOpen.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            var smile = Math.Round(pose.Smile * 20) / 20;
            if (smile != _smileDrawn)
            {
                // the curve's middle goes down for a smile, up for a frown; a big smile is a little wider too
                var w = 12 + Math.Max(0, smile) * 3;
                Smile.Data = Geometry.Parse(string.Create(CultureInfo.InvariantCulture, $"M {120 - w:0.#},152 Q 120,{152 + smile * 11:0.#} {120 + w:0.#},152"));
                _smileDrawn = smile;
            }
        }

        // blinking (on top of the pose's own eyelids)
        if (t >= _nextBlink) { _blinkUntil = t + 0.15; _nextBlink = t + 2.5 + _rng.NextDouble() * 3.5; if (_rng.NextDouble() < 0.15) _nextBlink = t + 0.35; }
        var lid = Math.Round(Math.Min(pose.Lid, t < _blinkUntil ? 0.12 : 1.2), 2);
        if (lid < 0.05) lid = 0.05;
        BlinkL.ScaleY = lid; BlinkR.ScaleY = lid;
        var closed = !pose.HappyEyes && lid <= 0.15;
        HappyEyes.Visibility = pose.HappyEyes ? Visibility.Visible : Visibility.Collapsed;
        ClosedEyes.Visibility = closed ? Visibility.Visible : Visibility.Collapsed;
        EyeL.Visibility = EyeR.Visibility = pose.HappyEyes || closed ? Visibility.Hidden : Visibility.Visible;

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
        LookL.X = Ease(LookL.X, lx, 0.35, 0.1); LookL.Y = Ease(LookL.Y, ly, 0.35, 0.1);
        LookR.X = LookL.X; LookR.Y = LookL.Y;

        // the mic ring and headset lights pulse with the user's voice
        MicRing.Opacity = Math.Round(0.25 + Math.Min(0.75, _micLevel * 3), 2);
        if (!ReferenceEquals(MicRing.Stroke, StatusDot.Fill)) MicRing.Stroke = StatusDot.Fill;
        var ledPulse = _state switch
        {
            CompanionState.Hearing => 0.6 + Math.Min(0.4, _micLevel * 4),
            CompanionState.Thinking or CompanionState.Working or CompanionState.Connecting or CompanionState.Reconnecting or CompanionState.AwaitingYes => 0.55 + 0.45 * Math.Abs(Math.Sin(t * 3)),
            CompanionState.Speaking => 0.6 + _mouth * 0.4,
            _ => 0.9,
        };
        ledPulse = Math.Round(ledPulse, 2);
        LedL.Opacity = ledPulse; LedR.Opacity = ledPulse;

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
        Breath.Y = Ease(Breath.Y, p.BodyY, 0.5, 0.1);
        BodyLean.Angle = Ease(BodyLean.Angle, p.BodyLean, 0.5, 0.1);
        BodySquash.ScaleY = p.Squash; BodySquash.ScaleX = Math.Round(2 - p.Squash, 3);
        HeadTilt.Angle = Ease(HeadTilt.Angle, p.HeadTilt, 0.25, 0.1);
        HeadDrop.Y = Ease(HeadDrop.Y, p.HeadNod, 0.5, 0.1);
        BrowLUp.Y = Ease(BrowLUp.Y, p.BrowL, 0.3, 0.1);
        BrowRUp.Y = Ease(BrowRUp.Y, p.BrowR, 0.3, 0.1);
        ShoulderL.Angle = p.ShoulderL; ElbowL.Angle = p.ElbowL;
        ShoulderR.Angle = p.ShoulderR; ElbowR.Angle = p.ElbowR;
        ThumbR.Visibility = p.ThumbR ? Visibility.Visible : Visibility.Collapsed;
        var cheek = Math.Round(0.33 + 0.55 * p.Blush, 2);
        CheekL.Opacity = cheek; CheekR.Opacity = cheek;
        if (PictureAvatar.Visibility == Visibility.Visible)
        {
            PictureBreath.Y = Breath.Y + HeadDrop.Y * 0.5;
            PictureLean.Angle = Math.Round(BodyLean.Angle + HeadTilt.Angle * 0.4, 1);
        }
        ShowFx(p.Fx, p.FxProgress, t);
    }

    /// <summary>Hearts float up, sparkles twinkle, Zzz drift away while asleep, a "?" bobs while asking.</summary>
    private void ShowFx(string? fx, double k, double t)
    {
        TextBlock[] all = [Fx1, Fx2, Fx3];
        if (fx is null) { foreach (var f in all) if (f.Visibility != Visibility.Collapsed) f.Visibility = Visibility.Collapsed; return; }
        (string Glyph, Color Colour, double X, double Y, double Delay)[] parts = fx switch
        {
            "hearts" => [("♥", Color.FromRgb(0xFF, 0x5C, 0x8A), 62, 196, 0), ("♥", Color.FromRgb(0xFF, 0x86, 0xA8), 176, 190, 0.18), ("♥", Color.FromRgb(0xFF, 0x3E, 0x6C), 120, 40, 0.34)],
            "sparkles" => [("✦", Color.FromRgb(0xFF, 0xD1, 0x4A), 40, 70, 0), ("✦", Color.FromRgb(0x9B, 0x8C, 0xFF), 196, 54, 0.2), ("✧", Color.FromRgb(0xFF, 0xE5, 0x8A), 206, 150, 0.4)],
            "zzz" => [("Z", Color.FromRgb(0x9A, 0xA4, 0xC8), 176, 70, 0), ("z", Color.FromRgb(0x9A, 0xA4, 0xC8), 190, 50, 0.33), ("z", Color.FromRgb(0x9A, 0xA4, 0xC8), 202, 32, 0.66)],
            "question" => [("?", Color.FromRgb(0xF5, 0xB7, 0x3B), 186, 30, 0), ("", Colors.Transparent, 0, 0, 0), ("", Colors.Transparent, 0, 0, 0)],
            _ => [],
        };
        for (var i = 0; i < all.Length; i++)
        {
            var f = all[i];
            if (i >= parts.Length || parts[i].Glyph.Length == 0) { f.Visibility = Visibility.Collapsed; continue; }
            var (glyph, colour, x, y, delay) = parts[i];
            var q = fx == "zzz" ? (k + delay) % 1.0 : Math.Clamp((k - delay) / (1 - delay), 0, 1);
            if (fx == "zzz") q = Math.Round(q * 6) / 6; // the Zzz move in small steps: cheap to draw while asleep
            double dx = 0, dy = 0, opacity, size = 1;
            switch (fx)
            {
                case "hearts": dy = -60 * q; dx = 6 * Math.Sin(q * 9 + i); opacity = q is > 0 and < 1 ? Math.Sin(Math.PI * q) : 0; size = 0.8 + 0.4 * q; break;
                case "sparkles": opacity = q is > 0 and < 1 ? Math.Abs(Math.Sin(Math.PI * q * 2)) : 0; size = 0.7 + 0.6 * Math.Sin(Math.PI * q); break;
                case "zzz": dx = 14 * q; dy = -20 * q; opacity = Math.Sin(Math.PI * q) * 0.9; size = 0.8 + 0.5 * q; break;
                default: dy = -4 * Math.Abs(Math.Sin(t * 3)); opacity = 1; break; // question mark bobs
            }
            if (f.Text != glyph) f.Text = glyph;
            if (f.Foreground is not SolidColorBrush b || b.Color != colour) f.Foreground = new SolidColorBrush(colour);
            Canvas.SetLeft(f, Math.Round(x + dx, 1)); Canvas.SetTop(f, Math.Round(y + dy, 1));
            f.Opacity = Math.Round(Math.Max(0, opacity), 2);
            var sz = Math.Round(size, 2);
            if (f.Tag is not double was || was != sz) { f.Tag = sz; f.RenderTransform = Math.Abs(sz - 1) < 0.02 ? Transform.Identity : new ScaleTransform(sz, sz); } // only when it changes
            f.Visibility = f.Opacity > 0.01 ? Visibility.Visible : Visibility.Hidden;
        }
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
        Add("Bigger", () => ApplyScale(_app.Settings.CompanionScale + 0.15, save: true));
        Add("Smaller", () => ApplyScale(_app.Settings.CompanionScale - 0.15, save: true));
        Add("Settings", () => _app.ShowMain(2));
        Add("Hide character (open from the tray)", () => { _app.Settings.CompanionVisible = false; _app.Settings.Save(); Hide(); });
        menu.IsOpen = true;
    }

    private void Mic_Click(object sender, RoutedEventArgs e)
    {
        if (_app.Host?.CanTalkLive != true)
        {
            if (_app.Settings.ActiveProvider is null) { _app.ShowMain(3); return; } // nothing to talk to yet
            _app.ClassicTalk();                                                     // offline / classic voice mode
            return;
        }
        if (_companion?.IsOn == true) _app.ToggleCompanionMute();
        else _ = _app.StartCompanionAsync();
    }

    private void Send_Click(object sender, RoutedEventArgs e) => SendTyped();

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SendTyped(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Input.Text = ""; e.Handled = true; }
    }

    private async void SendTyped()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Text = "";
        if (_app.Host?.CanTalkLive != true) { await _app.ClassicTypedAsync(text); return; }
        if (_companion?.IsOn != true) await _app.StartCompanionAsync();
        if (_companion is { IsOn: true } c) await c.SendTextAsync(text);
    }

    private void Yes_Click(object sender, RoutedEventArgs e) { _app.Host?.LiveApprovals.AnswerByVoice(true); ClearQuestion(); }
    private void No_Click(object sender, RoutedEventArgs e) { _app.Host?.LiveApprovals.AnswerByVoice(false); ClearQuestion(); }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ApplyScale(_app.Settings.CompanionScale + (e.Delta > 0 ? 0.08 : -0.08), save: true);
        e.Handled = true;
    }

    private void ApplyScale(double scale, bool save = false)
    {
        scale = Math.Clamp(scale, 0.55, 1.8);
        RootScale.ScaleX = scale; RootScale.ScaleY = scale;
        Width = 360 * scale; Height = 560 * scale;
        _app.Settings.CompanionScale = scale;
        if (save) _app.Settings.Save();
    }

    private void PlaceWindow()
    {
        var area = SystemParameters.WorkArea;
        var s = _app.Settings;
        if (s.CompanionLeft is { } l && s.CompanionTop is { } t && double.IsFinite(l) && double.IsFinite(t)
            && l > SystemParameters.VirtualScreenLeft - 50 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80
            && t > SystemParameters.VirtualScreenTop - 50 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80)
        { Left = l; Top = t; return; }
        Left = area.Right - Width - 12;
        Top = area.Bottom - Height;
    }

    protected override void OnClosed(EventArgs e)
    {
        _frame.Stop();
        base.OnClosed(e);
    }
}
