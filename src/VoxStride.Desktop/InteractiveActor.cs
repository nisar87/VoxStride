using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

/// <summary>
/// Interactive 3D: a full-body character that lives on the desktop in its own transparent, topmost, click-through window
/// (only the character's own pixels take the mouse). The same pieces drive every character: the shared clip library
/// (HumanoidClipPlayer), the shared desktop behaviour (DesktopBehaviour), the conversation animator (face, lip sync,
/// gestures) mixed on top (HumanoidMotionMixer) and the shared Direct3D renderer. Voice and tasks run elsewhere (the
/// companion and its bar); this window only follows their state, so moving never blocks listening, speaking or work.
/// Monitor work areas are read with read-only Windows APIs; no other window is ever moved or resized.
/// </summary>
public sealed class InteractiveActor : IDisposable
{
    private const float FootMargin = 0.04f;
    private readonly CinematicCharacter _cine;
    private readonly HumanoidClipLibrary _lib;
    private readonly HumanoidClipPlayer _player;
    private readonly DesktopBehaviour _behaviour;
    private readonly Window _win;
    private readonly float _bodyHeight, _standDrop, _seatDrop;
    private IntPtr _hwnd;
    private double _last = -1, _lastMonitors = -100, _dragStartX, _dragFeetX;
    private Point _dragCursor;
    private bool _dragging, _clickThrough = true, _menuOpen;
    private (int X, int Y, int W, int H) _rect;
    private CinematicCharacter.Quality _quality;

    public InteractiveCharacterInfo Info { get; }
    public DesktopFrame LastFrame { get; private set; }
    public double LastFrameMs => _cine.LastFrameMs;
    public RenderInfoSnapshot RenderInfo => new(_cine.Info.Adapter, _cine.Info.Software, _cine.Info.Msaa, _cine.LastFrameMs);
    public (int X, int Y, int W, int H) WindowRect => _rect;
    public long FramesDrawn { get; private set; }
    /// <summary>Raised when the user changes a movement control from the character's own menu (the app saves settings).</summary>
    public event Action? SettingsChanged;
    /// <summary>Raised when the desktop behaviour starts a small idle gesture (the window's gesture system plays it).</summary>
    public event Action<Gesture>? GestureRequested;
    /// <summary>Raised when the user asks to open the companion or the gallery from the character's menu.</summary>
    public event Action<string>? Command;

    private InteractiveActor(InteractiveCharacterInfo info, CinematicCharacter cine, HumanoidClipLibrary lib, AppSettings s)
    {
        Info = info; _cine = cine; _lib = lib;
        _player = new HumanoidClipPlayer(cine.Model);
        _bodyHeight = _player.HipHeight / 0.53f;
        // the seat lift is measured between the sitting clip's standing start and its seated pose (metres for this character)
        _standDrop = -(lib[DesktopBehaviour.SitDown]?.Hips[0].Y ?? 0) * _player.HipHeight;
        _seatDrop = -(lib[DesktopBehaviour.Sit]?.Hips[0].Y ?? 0) * _player.HipHeight;
        var clips = lib.Clips.ToDictionary(kv => kv.Key, kv => (kv.Value.Duration, (double)kv.Value.Speed));
        _behaviour = new DesktopBehaviour(Settings(s), clips, Environment.TickCount);
        _quality = CinematicCharacter.QualityFor(s.CinematicQuality, cine.Info.Software);
        cine.ShadowMapSize = 0;                                               // no floor to cast on: shadows cost without showing
        _win = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            Topmost = true, ResizeMode = ResizeMode.NoResize, ShowActivated = false, Title = $"VoxStride — {info.DisplayName}",
            Width = 10, Height = 10, Left = -10000, Top = -10000, Focusable = false,
        };
        // status badge above the head: symbol + text (not colour alone); never takes the mouse
        _badgeText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold };
        _badge = new Border
        {
            Child = _badgeText, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_badge, System.Windows.Automation.AutomationLiveSetting.Polite);
        var root = new Grid();
        // hearts, sparkles and "?" float around the character itself (scaled with it), wherever it is on the desktop
        var fx = new Viewbox { Stretch = Stretch.Uniform, IsHitTestVisible = false, Child = CompanionFx.CreateLayer(out _fx) };
        root.Children.Add(cine.View); root.Children.Add(fx); root.Children.Add(_badge);
        _win.Content = root;
        AutomationPropertiesHelper(info);
        _win.SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(_win).Handle;
            // the window's size is set in physical pixels every frame; WPF still believes it is 10×10 and would shrink it to
            // that on a DPI change (moving between monitors with different scaling): a tiny, unclickable character. Keep WPF out.
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            var ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
            SetWindowLong(_hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED);
        };
        _win.MouseLeftButtonDown += (_, e) => { _dragging = true; CursorPos(out var p); _dragCursor = new Point(p.X, p.Y); _dragStartX = _rect.X; _dragFeetX = LastFrame.FeetX; _win.CaptureMouse(); e.Handled = true; };
        _win.MouseLeftButtonUp += (_, _) => EndDrag();
        _win.LostMouseCapture += (_, _) => EndDrag();
        _win.MouseEnter += (_, _) => _behaviour.PointerOver(_last);
        _win.MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };
        _win.Show();
    }

    private void AutomationPropertiesHelper(InteractiveCharacterInfo info) =>
        System.Windows.Automation.AutomationProperties.SetName(_win, $"{info.DisplayName}, Interactive 3D character");

    /// <summary>Loads the character (validated VRM 1.0) and the shared clip library; null and a reason on any failure.</summary>
    public static InteractiveActor? TryCreate(InteractiveCharacterInfo info, AppSettings s, out string? error)
    {
        error = null;
        CinematicCharacter? cine = null;
        try
        {
            var libPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Animations", "ual_standard.vxanim.json.gz");
            var lib = HumanoidClipLibrary.Load(libPath);
            var soft = Environment.GetEnvironmentVariable("VOXSTRIDE_FORCE_WARP") == "1";
            cine = CinematicCharacter.TryCreateFrom(info.ModelPath, info.Id, out error, soft, s.CinematicQuality == "economy" ? 1 : 4);
            if (cine is null) return null;
            Log.Info("interactive", $"{info.Id}: {lib.Clips.Count} shared clips; adapter {cine.Info.Adapter} (software={cine.Info.Software})");
            return new InteractiveActor(info, cine, lib, s);
        }
        catch (Exception ex)
        {
            cine?.Dispose();
            error = $"Interactive 3D couldn't start ({ex.GetType().Name}: {ex.Message})";
            Log.Warn("interactive", $"{info.Id}: not started", ex);
            return null;
        }
    }

    private DesktopBehaviourSettings Settings(AppSettings s) => new()
    {
        Interactive = s.InteractiveBehaviour,
        Level = BehaviourProfile.ParseLevel(s.InteractiveMovementLevel),
        Stationary = s.InteractiveStationary || s.InteractiveMovementLevel == "stationary",
        MoveFrequency = s.InteractiveMovementLevel == "scripted" ? 0 : BehaviourProfile.Frequency(BehaviourProfile.ParseLevel(s.InteractiveMovementLevel)),
        Profile = BehaviourProfile.For(Info.Behaviour), IdleAnimations = s.InteractiveIdleAnimations,
        SizeDip = Math.Clamp(s.InteractiveSize, 160, 700) / 1.12, HomeX = s.InteractiveHomeX ?? double.NaN,   // body = 1/1.12 of the window (FullBodyView)
    };

    public void ApplySettings(AppSettings s)
    {
        _behaviour.SetSettings(Settings(s));
        _quality = CinematicCharacter.QualityFor(s.CinematicQuality, _cine.Info.Software);
    }

    public void SetState(CompanionState state, double now) => _behaviour.SetState(state, now);

    private readonly Border _badge;
    private readonly TextBlock[] _fx;

    /// <summary>Draws the companion's current effect (hearts on a click, sparkles on a success, "?" while asking) on this
    /// character's window.</summary>
    public void ShowFx(string? fx, double progress, double t) => CompanionFx.Apply(_fx, fx, progress, t);
    private readonly TextBlock _badgeText;
    private float _tintTarget;
    /// <summary>How much the conversation's blush shows on this character's glowing parts (0 for characters without a persona).</summary>
    public double BlushScale { get; set; }

    /// <summary>Microphone / connection status shown on the character, from the real app state: muted = the digital face and
    /// light accents turn red (skin and cloth never change; a "mic off" badge only on a character without glowing parts); not connected = amber badge with the
    /// reason; reconnecting = a quiet badge. None = original colours.</summary>
    public void SetIndicator(CharacterIndicator kind, string? reason = null)
    {
        _tintTarget = kind == CharacterIndicator.Muted && _cine.HasLuminousParts ? 1f : 0f;
        string? text = null; var bg = Colors.Transparent;
        switch (kind)
        {
            // muted: the glowing face and accents turn red, no label (owner 2026-12-03); a character with no glowing parts
            // would show nothing, so only that one keeps the "Mic off" label
            case CharacterIndicator.Muted when !_cine.HasLuminousParts: text = "\uEC54|Mic off"; bg = Color.FromArgb(0xE6, 0xC8, 0x2A, 0x30); break;
            // a character whose own glow is already rose or red (Scarlett): the red face alone could read as normal, so the
            // crossed-mic symbol is shown too (symbol only, no words, as the owner asked for the muted look)
            case CharacterIndicator.Muted when _cine.LuminousLooksRed: text = "\uEC54|"; bg = Color.FromArgb(0xF0, 0xC8, 0x10, 0x18); break;
            case CharacterIndicator.Disconnected: text = "\uE7BA|Not connected"; bg = Color.FromArgb(0xE6, 0xB0, 0x6A, 0x00); break;
            case CharacterIndicator.Reconnecting: text = "\uE72C|Reconnecting…"; bg = Color.FromArgb(0xB4, 0x50, 0x50, 0x60); break;
        }
        System.Windows.Automation.AutomationProperties.SetHelpText(_win, kind == CharacterIndicator.Muted ? "Microphone off" : "");   // screen readers still hear it
        _badge.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is null) return;
        // icon from Windows' own symbol font (mic off, warning, refresh), then the words: symbol + text, not colour alone
        var parts = text.Split('|');
        _badgeText.Inlines.Clear();
        _badgeText.Inlines.Add(new System.Windows.Documents.Run(parts[0]) { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), BaselineAlignment = BaselineAlignment.Center });
        if (parts[1].Length > 0) _badgeText.Inlines.Add(new System.Windows.Documents.Run(" " + parts[1]));
        text = parts[1].Length > 0 ? parts[1] : "Microphone off";
        _badge.Background = new SolidColorBrush(bg);
        _badge.ToolTip = reason;
        System.Windows.Automation.AutomationProperties.SetName(_badge, reason is null ? text : $"{text}: {reason}");
    }
    public void ComeHome(double now) => _behaviour.ComeHome(now);
    public bool HasExpression(string name) => _cine.Model.Expressions.ContainsKey(name);
    public void SetUserBusy(bool busy) => _behaviour.SetUserBusy(busy);
    /// <summary>For QA scripts (demo recordings): drop the character at a position as if the user dragged it there.</summary>
    internal void PlaceAt(double feetX, double now, bool makeHome) => _behaviour.Dragged(feetX, now, makeHome);
    internal DesktopBehaviour Behaviour => _behaviour;

    /// <summary>True while walking, turning, sitting down/standing up or dancing: the caller keeps frames smooth.</summary>
    public bool WantsSmoothFrames => LastFrame.Activity is not (DesktopActivity.Standing or DesktopActivity.Sitting or DesktopActivity.Sleeping) || _player.Current is { Loop: false };

    /// <summary>One frame: behaviour → clip → mix with the conversation pose → render → place the window.</summary>
    public void Frame(CompanionPose pose, double t, float blink, float intensity)
    {
        if (_hwnd == IntPtr.Zero) return;
        var dt = _last < 0 ? 1 / 30.0 : Math.Clamp(t - _last, 0, 0.25);
        _last = t;
        if (t - _lastMonitors > 5) { _behaviour.SetMonitors(Monitors()); _lastMonitors = t; }
        var f = _behaviour.Update(t, dt);
        LastFrame = f;
        if (f.Gesture != Gesture.None) GestureRequested?.Invoke(f.Gesture);
        if (_lib[f.Clip] is { } clip && !ReferenceEquals(clip, _player.Current)) _player.Play(clip, f.Clip == DesktopBehaviour.Walk ? 0.3 : 0.4);   // into the walk matches the 0.3 s step ease-in
        // "Disable idle animations": the idle loop holds still (blinking, lip-sync and expressions still run)
        var still = !_behaviour.Settings.IdleAnimations && f.Activity is DesktopActivity.Standing or DesktopActivity.Sitting or DesktopActivity.Sleeping && _player.Current is { Loop: true };
        _player.Update(still ? 0 : dt);
        var clipPose = new AvatarRigPose(); _player.Apply(clipPose);
        var sleepyBlink = f.Sleepy ? 1f : blink;
        _cine.StatusTint += (_tintTarget - _cine.StatusTint) * (float)Math.Min(1, dt / 0.25);   // a short fade, no flashing
        // a persona character blushes with its glowing parts (never while muted: red then means only "mic off")
        var blushTarget = _tintTarget > 0 ? 0f : (float)Math.Clamp(pose.Blush * BlushScale, 0, 1);
        _cine.Blush += (blushTarget - _cine.Blush) * (float)Math.Min(1, dt / 0.35);
        var mixed = HumanoidMotionMixer.Compose(clipPose, _cine.ProceduralPose(pose, t, sleepyBlink, intensity), f.ArmsProcedural);
        // facing: the whole body turns about the hips (+90° = toward the screen's right), hips offset turns with it
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(f.FacingYawDeg * Math.PI / 180));
        mixed.Bones["hips"] = yaw * (mixed.Bones.TryGetValue("hips", out var h) ? h : Quaternion.Identity);
        mixed.HipsOffset = Vector3.Transform(mixed.HipsOffset, yaw);
        if (f.Activity is not DesktopActivity.Standing) { mixed.LookYaw *= 0.3f; mixed.LookPitch *= 0.3f; }

        // window size and place (physical pixels): the feet stand on the work-area bottom; seated, the seat is the taskbar edge
        var scale = MonitorScaleAt(f.FeetX);
        var hPx = (int)Math.Round(Math.Clamp(SettingsSnapshot?.InteractiveSize ?? 300, 160, 700) * scale);
        var wPx = (int)Math.Round(hPx * 0.72);
        var pxPerM = hPx / (_bodyHeight * 1.12);
        var drop = Math.Max(0, -clipPose.HipsOffset.Y);
        var sit = DesktopBehaviour.SeatBlend(f.Activity, drop, _standDrop, _seatDrop);
        var seat = Math.Max(0, _player.HipHeight - drop - 0.12 * _player.HipHeight);
        var feetY = f.FeetY + sit * seat * pxPerM;
        var x = _dragging ? _rect.X : (int)Math.Round(f.FeetX - wPx / 2.0);
        var y = (int)Math.Round(feetY + FootMargin * hPx - hPx);
        var rw = (int)Math.Round(wPx * _quality.Resolution); var rh = (int)Math.Round(hPx * _quality.Resolution);
        _cine.RenderRig(mixed, (float)dt, rw, rh, CinematicCharacter.FullBodyView(_bodyHeight, wPx / (float)hPx, FootMargin));
        FramesDrawn++;
        if (_dragging && CursorPos(out var c)) x = (int)Math.Round(_dragStartX + c.X - _dragCursor.X);
        if (++_rectCheck % 30 == 0 && GetWindowRect(_hwnd, out var real)
            && (real.Left, real.Top, real.Right - real.Left, real.Bottom - real.Top) != _rect)
        {
            Log.Warn("interactive", $"window was resized behind our back to {real.Right - real.Left}x{real.Bottom - real.Top}; restoring {_rect.W}x{_rect.H}");
            _rect = default;                                                  // self-heal: placed again just below
        }
        if ((x, y, wPx, hPx) != _rect)
        {
            _rect = (x, y, wPx, hPx);
            // while its menu is open the window keeps its place in the z-order, so the menu stays on top and readable
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, wPx, hPx, SWP_NOACTIVATE | SWP_NOOWNERZORDER | (_menuOpen ? SWP_NOZORDER : 0));
        }
        UpdateClickThrough(rw, rh);
    }

    /// <summary>The settings this actor was last given (null until <see cref="UseSettings"/>).</summary>
    public AppSettings? SettingsSnapshot { get; private set; }
    public void UseSettings(AppSettings s) { SettingsSnapshot = s; ApplySettings(s); }

    // only the character's own (non-transparent) pixels take the mouse; everything around it clicks through to the desktop
    private void UpdateClickThrough(int rw, int rh)
    {
        if (_dragging || !CursorPos(out var p)) return;
        var inside = p.X >= _rect.X && p.X < _rect.X + _rect.W && p.Y >= _rect.Y && p.Y < _rect.Y + _rect.H;
        var opaque = false;
        if (inside)
        {
            var px = (int)((p.X - _rect.X) * (double)rw / _rect.W); var py = (int)((p.Y - _rect.Y) * (double)rh / _rect.H);
            var buf = _cine.Pixels;
            var i = (py * rw + px) * 4 + 3;
            opaque = i >= 0 && i < buf.Length && buf[i] > 40;
        }
        if (opaque == !_clickThrough) return;
        _clickThrough = !opaque;
        var ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, _clickThrough ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT);
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        if (_win.IsMouseCaptured) _win.ReleaseMouseCapture();
        var feetX = _rect.X + _rect.W / 2.0;
        if (Math.Abs(feetX - _dragFeetX) < 4) { Command?.Invoke("poke"); return; }    // a click, not a drag
        _behaviour.Dragged(feetX, _last, makeHome: true);
        if (SettingsSnapshot is { } s) { s.InteractiveHomeX = feetX; SettingsChanged?.Invoke(); }
    }

    private void ShowMenu()
    {
        var s = SettingsSnapshot ?? new AppSettings();
        var menu = new ContextMenu();
        void Add(string header, Action a, bool check = false) { var i = new MenuItem { Header = header, IsCheckable = check, IsChecked = check }; i.Click += (_, _) => a(); menu.Items.Add(i); }
        Add("Come back", () => _behaviour.ComeHome(_last));
        Add(s.InteractiveStationary ? "▶ Resume movement" : "⏸ Pause movement", () => { s.InteractiveStationary = !s.InteractiveStationary; Changed(s); });
        var level = new MenuItem { Header = "Character movement" };
        foreach (var (name, v, tip) in new[]
        {
            ("Stationary", "stationary", "Stays where you put it: no walking, dancing or extra gestures"),
            ("Relaxed", "relaxed", "Gentle, infrequent movement"),
            ("Active (default)", "active", "Natural, regular movement"),
            ("Energetic", "energetic", "More walking, gestures, dancing and celebrations"),
        })
        {
            var i = new MenuItem { Header = name, IsCheckable = true, IsChecked = s.InteractiveMovementLevel == v, ToolTip = tip };
            i.Click += (_, _) => { s.InteractiveMovementLevel = v; Changed(s); };
            level.Items.Add(i);
        }
        level.Items.Add(new Separator());
        var idle = new MenuItem { Header = "Idle animations", IsCheckable = true, IsChecked = s.InteractiveIdleAnimations, ToolTip = "Off = an almost still character" };
        idle.Click += (_, _) => { s.InteractiveIdleAnimations = idle.IsChecked; Changed(s); };
        level.Items.Add(idle);
        menu.Items.Add(level);
        if (Info.Persona is not null)
        {
            // Conversation Style (independent of movement): saved for this character, applied at once (no app restart)
            var current = ActiveCharacter.Style(s, Info);
            var talk = new MenuItem { Header = "Conversation style" };
            foreach (var st in new[] { ConversationStyle.Charming, ConversationStyle.Flirty, ConversationStyle.Bold, ConversationStyle.Professional })
            {
                var i = new MenuItem { Header = st + (st == Info.Persona.DefaultStyle ? $" ({Info.DisplayName}'s default)" : ""), IsCheckable = true, IsChecked = st == current, ToolTip = ConversationPersona.Describe(st) };
                i.Click += (_, _) => { s.CharacterStyles[Info.Id] = st.ToString(); Changed(s); Command?.Invoke("persona"); };
                talk.Items.Add(i);
            }
            talk.Items.Add(new Separator());
            var names = new MenuItem { Header = "Affectionate names", IsCheckable = true, IsChecked = ActiveCharacter.Nicknames(s, Info), ToolTip = "Off: keeps the personality without darling, handsome and similar" };
            names.Click += (_, _) =>
            {
                s.CharacterNicknamesOff.RemoveAll(x => string.Equals(x, Info.Id, StringComparison.OrdinalIgnoreCase));
                if (!names.IsChecked) s.CharacterNicknamesOff.Add(Info.Id);
                Changed(s); Command?.Invoke("persona");
            };
            talk.Items.Add(names);
            menu.Items.Add(talk);
        }
        var size = new MenuItem { Header = "Size" };
        foreach (var (name, v) in new[] { ("Small", 220.0), ("Medium", 300.0), ("Large", 420.0) })
        { var i = new MenuItem { Header = name, IsCheckable = true, IsChecked = Math.Abs(s.InteractiveSize - v) < 1 }; i.Click += (_, _) => { s.InteractiveSize = v; Changed(s); }; size.Items.Add(i); }
        menu.Items.Add(size);
        menu.Items.Add(new Separator());
        Add("Choose a character…", () => Command?.Invoke("gallery"));
        Add("Credits and licence", () => Command?.Invoke("credits"));
        // beside the character, not over it (WPF flips it to the other side at the screen edge)
        menu.PlacementTarget = _win; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        menu.IsOpen = true;
    }

    private void Changed(AppSettings s) { UseSettings(s); SettingsChanged?.Invoke(); }

    public void Dispose()
    {
        SettingsChanged = null; Command = null;                             // nothing outside keeps a closed actor alive
        try { _win.Content = null; _win.Close(); } catch (InvalidOperationException) { }
        _cine.Dispose();                                                     // GPU buffers, textures and the bitmap go with it
    }

    /// <summary>A first home next to the companion bar (never on top of it): left of it when there is room, else right.</summary>
    internal static double SuggestHome(double workLeft, double workRight, double barLeft, double barRight, double charWidth) =>
        barLeft - workLeft > charWidth * 1.3 ? barLeft - charWidth * 0.65
        : Math.Min(workRight - charWidth * 0.6, barRight + charWidth * 0.65);

    // ---------------- monitors (read-only) ----------------
    private readonly List<DesktopMonitor> _mons = [];
    private double MonitorScaleAt(double x) { foreach (var m in _mons) if (x >= m.Left && x < m.Right) return m.Scale; return _mons.Count > 0 ? _mons[0].Scale : 1; }

    private List<DesktopMonitor> Monitors()
    {
        var list = new List<(bool Primary, DesktopMonitor M)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(h, ref mi))
            {
                double sc = 1;
                try { if (GetDpiForMonitor(h, 0, out var dx, out _) == 0 && dx > 0) sc = dx / 96.0; } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
                var w = mi.rcWork;
                list.Add(((mi.dwFlags & 1) != 0, new DesktopMonitor(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top, sc)));
            }
            return true;
        }, IntPtr.Zero);
        _mons.Clear(); _mons.AddRange(list.OrderByDescending(m => m.Primary).Select(m => m.M));   // the primary monitor first: home defaults there
        return [.. _mons];
    }

    private int _rectCheck;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DPICHANGED) { handled = true; _rect = default; }      // we size the window ourselves on the next frame
        return IntPtr.Zero;
    }

    // ---------------- Win32 ----------------
    private const int WM_DPICHANGED = 0x02E0;
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    private const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hMonitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    private static bool CursorPos(out Point p) { var ok = GetCursorPos(out POINT q); p = new Point(q.X, q.Y); return ok; }
}

/// <summary>What the character shows about the microphone and connection.</summary>
public enum CharacterIndicator { None, Muted, Disconnected, Reconnecting }
