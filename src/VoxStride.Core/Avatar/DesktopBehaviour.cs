using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;

namespace VoxStride.Core.Avatar;

/// <summary>A monitor as seen by the companion: its work area (screen minus taskbar) in physical pixels and its DPI scale.
/// Filled from read-only Windows APIs; VoxStride never moves or resizes other windows.</summary>
public readonly record struct DesktopMonitor(double Left, double Top, double Width, double Height, double Scale)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y <= Bottom;
}

public enum DesktopActivity { Standing, Turning, Walking, SittingDown, Sitting, StandingUp, Dancing, Sleeping }

/// <summary>How much a character does on its own (Appearance and the character's right-click menu). Energetic means more
/// natural activity, never faster playback.</summary>
public enum MovementLevel { Stationary, Relaxed, Active, Energetic }

/// <summary>A character's behavioural personality for the shared engine: how it likes to spend idle time (weights for
/// walking, sitting and dancing) and its pace (gap between ideas ×). No per-character code.</summary>
public sealed record BehaviourProfile(string Name, double Walk, double Sit, double Dance, double Pace)
{
    public static readonly BehaviourProfile Default = new("default", 0.55, 0.30, 0.15, 1.0);
    private static readonly Dictionary<string, BehaviourProfile> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["graceful"] = new("graceful", 0.45, 0.30, 0.25, 1.0),     // Nova: graceful, expressive
        ["playful"] = new("playful", 0.40, 0.15, 0.45, 0.8),       // Zara: cheerful, playful
        ["confident"] = new("confident", 0.55, 0.30, 0.15, 1.1),   // Ayaan: confident, professional
        ["energetic"] = new("energetic", 0.60, 0.10, 0.30, 0.7),   // Kai: adventurous, energetic
        ["calm"] = new("calm", 0.25, 0.65, 0.10, 1.4),             // Sage: elegant, calm, thoughtful
        ["composed"] = new("composed", 0.40, 0.50, 0.10, 1.25),    // Rehan: composed, sophisticated
        ["curious"] = new("curious", 0.55, 0.20, 0.25, 0.85),      // Vela: friendly, curious
    };
    public static BehaviourProfile For(string? name) => name is not null && Known.TryGetValue(name, out var p) ? p : Default;

    /// <summary>Wander frequency (0 = never … 1 = lively) for a movement level.</summary>
    public static double Frequency(MovementLevel level) => level switch
    {
        MovementLevel.Stationary => 0, MovementLevel.Relaxed => 0.15, MovementLevel.Energetic => 0.85, _ => 0.4,
    };

    public static MovementLevel ParseLevel(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "stationary" => MovementLevel.Stationary, "relaxed" => MovementLevel.Relaxed, "energetic" => MovementLevel.Energetic, _ => MovementLevel.Active,
    };
}

/// <summary>User controls (Appearance → On your desktop). Movement frequency 0 = never wanders, 1 = lively.</summary>
public sealed record DesktopBehaviourSettings
{
    public MovementLevel Level { get; init; } = MovementLevel.Active;
    public BehaviourProfile Profile { get; init; } = BehaviourProfile.Default;
    /// <summary>False = an almost completely still character (no idle body animation; blinking, lip-sync and expressions stay).</summary>
    public bool IdleAnimations { get; init; } = true;
    public bool Interactive { get; init; } = true;
    public bool Stationary { get; init; }
    public double MoveFrequency { get; init; } = 0.4;
    /// <summary>Character height on screen in device-independent pixels (scaled per monitor).</summary>
    public double SizeDip { get; init; } = 320;
    /// <summary>Preferred (home) position: feet point in physical pixels.</summary>
    public double HomeX { get; init; } = double.NaN;
    /// <summary>Optional movement limits (physical pixels, left/right); null = the whole work area of the monitor.</summary>
    public (double Left, double Right)? Bounds { get; init; }
    public double SleepAfterSeconds { get; init; } = 600;
}

/// <summary>What the window and the 3D character should do this frame.</summary>
public readonly record struct DesktopFrame(
    DesktopActivity Activity, string Clip, double FeetX, double FeetY, double FacingYawDeg, double SpeedPx, float ArmsProcedural, bool Sleepy, bool Teleport);

/// <summary>
/// Shared desktop behaviour for every Interactive 3D character (no per-character code): wanders along the bottom of the
/// work area (standing on the taskbar), sits on its edge, dances now and then, sleeps after a long quiet time, and
/// walks back home and faces the user as soon as a conversation starts. Speed comes from the clip's measured root motion
/// × the character's on-screen hip height, so the feet never slide. Never generates AI requests; pure logic, testable.
/// </summary>
public sealed class DesktopBehaviour
{
    public const string Idle = "Idle_Loop", Talk = "Idle_Talking_Loop", Walk = "Walk_Loop", SitDown = "Sitting_Enter", Sit = "Sitting_Idle_Loop",
        SitTalk = "Sitting_Talking_Loop", StandUp = "Sitting_Exit", Dance = "Dance_Loop";
    private const double TurnSeconds = 0.35, HipShare = 0.53;               // hip height ≈ 53 % of standing height

    private readonly Random _rng;
    private readonly IReadOnlyDictionary<string, (double Duration, double Speed)> _clips;
    private DesktopBehaviourSettings _s;
    private List<DesktopMonitor> _monitors = [new DesktopMonitor(0, 0, 1920, 1040, 1)];
    private DesktopActivity _act = DesktopActivity.Standing;
    private double _x = double.NaN, _target, _actT, _nextIdea, _quietSince, _yaw, _turnFrom, _turnTo, _arms = 1;
    private int _mon;
    private bool _conversation, _userBusy, _teleport;
    private DesktopActivity _afterTurn;

    /// <param name="clips">Duration (s) and root-motion speed (hip heights/s) of the library clips, by name.</param>
    public DesktopBehaviour(DesktopBehaviourSettings settings, IReadOnlyDictionary<string, (double Duration, double Speed)> clips, int seed = 1)
    {
        _s = settings; _clips = clips; _rng = new Random(seed); _nextIdea = 20;
    }

    public DesktopActivity Activity => _act;
    public DesktopBehaviourSettings Settings => _s;

    public void SetMonitors(IEnumerable<DesktopMonitor> monitors)
    {
        var m = monitors.Where(x => x.Width > 0 && x.Height > 0 && x.Scale > 0).ToList();
        if (m.Count > 0) { _monitors = m; if (!double.IsNaN(_x)) _mon = MonitorAt(_x); }
    }

    public void SetSettings(DesktopBehaviourSettings s)
    {
        _s = s;
        if (double.IsPositiveInfinity(_nextIdea) && s.MoveFrequency > 0) _nextIdea = 0;   // a livelier level starts now, not after a restart
        if ((!s.Interactive || s.Stationary) && _act is DesktopActivity.Walking or DesktopActivity.Turning or DesktopActivity.Dancing) Begin(DesktopActivity.Standing, 0);
    }

    /// <summary>True while the user is busy (full-screen app, presenting, typing fast): no wandering, no dancing.</summary>
    public void SetUserBusy(bool busy) => _userBusy = busy;

    /// <summary>Called on every companion state change (and mute/unmute): conversation states bring the character home.</summary>
    public void SetState(CompanionState state, double now)
    {
        var talk = state is CompanionState.Listening or CompanionState.Hearing or CompanionState.Thinking or CompanionState.Speaking or CompanionState.Working or CompanionState.AwaitingYes;
        if (talk && !_conversation) { _quietSince = now; if (_act == DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now); }
        if (!talk && _conversation) _quietSince = now;
        _conversation = talk;
    }

    /// <summary>The user dragged the character: stop, stay where dropped (the window code moves it), make that home if asked.</summary>
    /// <summary>The preferred position in use (the setting, or the default at the right of the primary work area).</summary>
    public double HomeX => Home();

    public void Dragged(double feetX, double now, bool makeHome)
    {
        if (!double.IsFinite(feetX)) return;
        _x = feetX; _mon = MonitorAt(_x); _target = _x; _quietSince = now;
        if (makeHome) _s = _s with { HomeX = feetX };
        if (_act is DesktopActivity.Walking or DesktopActivity.Turning or DesktopActivity.Dancing) Begin(DesktopActivity.Standing, now);
    }

    /// <summary>Pointer over the character: a walk pauses and the character faces the user.</summary>
    public void PointerOver(double now)
    {
        _quietSince = now;
        if (_act is DesktopActivity.Walking) StartTurn(0, DesktopActivity.Standing, now);
        if (_act == DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now);
    }

    // direct requests (the user's own words or menu, and QA scripts); each only starts from a state where it makes sense
    public void WalkTo(double feetX, double now) { _quietSince = now; GoTo(feetX, now); }
    public void SitNow(double now) { _quietSince = now; if (_act == DesktopActivity.Standing) Begin(DesktopActivity.SittingDown, now); }
    public void StandNow(double now) { _quietSince = now; if (_act is DesktopActivity.Sitting or DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now); }
    public void DanceNow(double now) { _quietSince = now; if (_act == DesktopActivity.Standing && !_conversation && _s.Interactive) Begin(DesktopActivity.Dancing, now); }
    public void SleepNow(double now) { if (_act == DesktopActivity.Sitting && !_conversation) Begin(DesktopActivity.Sleeping, now); }

    /// <summary>Return to the preferred position now (menu command "Come back").</summary>
    public void ComeHome(double now) { _quietSince = now; GoTo(Home(), now); }

    public DesktopFrame Update(double now, double dt)
    {
        dt = Math.Clamp(dt, 0, 0.25);
        var m = _monitors[Math.Clamp(_mon, 0, _monitors.Count - 1)];
        if (double.IsNaN(_x)) { _x = Home(); _mon = MonitorAt(_x); m = _monitors[_mon]; _target = _x; }
        var hipPx = _s.SizeDip * m.Scale * HipShare;
        var speed = 0.0;
        var canMove = _s.Interactive && !_s.Stationary;

        // conversation: home and facing the user beats everything else
        if (_conversation)
        {
            if (_act is DesktopActivity.Dancing) Begin(DesktopActivity.Standing, now);
            if (canMove && Math.Abs(_x - Home()) > hipPx * 0.4 && _act is DesktopActivity.Standing) GoTo(Home(), now);
            else if (canMove && _act is DesktopActivity.Walking && Math.Abs(_target - Home()) > 1)
            {
                if (Math.Sign(Home() - _x) == Math.Sign(_target - _x)) _target = Home();   // same direction: keep walking, new goal
                else GoTo(Home(), now);                                                  // turn round
            }
        }
        // stationary or paused takes effect at once: no walking or dancing continues
        if (!canMove && _act is DesktopActivity.Walking or DesktopActivity.Turning) { _yaw = 0; Begin(DesktopActivity.Standing, now); }
        if (_act is DesktopActivity.Dancing && (_s.Stationary || _s.Level == MovementLevel.Stationary)) Begin(DesktopActivity.Standing, now);

        switch (_act)
        {
            case DesktopActivity.Turning:
                var u = Math.Clamp((now - _actT) / TurnSeconds, 0, 1);
                _yaw = _turnFrom + (_turnTo - _turnFrom) * Smooth(u);
                if (u >= 1) Begin(_afterTurn, now);
                break;
            case DesktopActivity.Walking:
                var full = Clip(Walk).Speed * hipPx;
                var ease = Math.Min(1, (now - _actT) / 0.3);                 // matches the 0.3 s clip crossfade into the walk
                speed = full * ease;
                var dir = Math.Sign(_target - _x);
                var step = speed * dt;
                if (Math.Abs(_target - _x) <= step) { _x = _target; StartTurn(0, DesktopActivity.Standing, now); }
                else _x += dir * step;
                break;
            case DesktopActivity.SittingDown:
                if (now - _actT >= Clip(SitDown).Duration) Begin(DesktopActivity.Sitting, now);
                break;
            case DesktopActivity.StandingUp:
                if (now - _actT >= Clip(StandUp).Duration) Begin(DesktopActivity.Standing, now);
                break;
            case DesktopActivity.Dancing:
                if (now - _actT >= 8 || _userBusy || _conversation) Begin(DesktopActivity.Standing, now);
                break;
            case DesktopActivity.Sitting when _conversation && canMove && Math.Abs(_x - Home()) > hipPx * 0.4:
                Begin(DesktopActivity.StandingUp, now);
                break;
            case DesktopActivity.Sleeping when _conversation || _userBusy:
                Begin(DesktopActivity.Sitting, now);                          // attentive at once when the user turns to it
                break;
            case DesktopActivity.Sitting when !_conversation && now - _quietSince > _s.SleepAfterSeconds:
                Begin(DesktopActivity.Sleeping, now);
                break;
            case DesktopActivity.Sitting when !_conversation && _s.Interactive && !_userBusy && _s.MoveFrequency > 0 && now >= _nextIdea:
                Begin(DesktopActivity.StandingUp, now);                       // an idle sit ends after a while
                _nextIdea = _s.MoveFrequency <= 0 ? double.PositiveInfinity : now + 8 + _rng.NextDouble() * 15;   // "never wanders" stays never
                break;
            case DesktopActivity.Standing when !_conversation && _s.Interactive && !_userBusy && now >= _nextIdea:
                Idea(now, hipPx, canMove);
                break;
        }

        var clip = _act switch
        {
            DesktopActivity.Walking => Walk,
            DesktopActivity.SittingDown => SitDown,
            DesktopActivity.Sitting => _conversation ? SitTalk : Sit,
            DesktopActivity.Sleeping => Sit,
            DesktopActivity.StandingUp => StandUp,
            DesktopActivity.Dancing => Dance,
            _ => _conversation ? Talk : Idle,
        };
        // arms: the conversation gestures (wave, thumbs-up, celebrate, talking hands) only while standing still; a stationary
        // character keeps only small talking hands (no unnecessary body gestures)
        var armsTarget = _act is DesktopActivity.Standing or DesktopActivity.Turning ? (_s.Level == MovementLevel.Stationary ? 0.35f : 1f) : 0f;
        _arms += (armsTarget - _arms) * (float)Math.Min(1, dt / 0.3);
        var lo = _s.Bounds?.Left ?? m.Left; var hi = _s.Bounds?.Right ?? m.Right;
        _x = Math.Clamp(_x, lo + hipPx * 0.5, Math.Max(lo + hipPx * 0.5, hi - hipPx * 0.5));
        var tp = _teleport; _teleport = false;
        return new DesktopFrame(_act, clip, _x, m.Bottom, _yaw, speed, (float)_arms, _act == DesktopActivity.Sleeping, tp);
    }

    private void Idea(double now, double hipPx, bool canMove)
    {
        var f = Math.Clamp(_s.MoveFrequency, 0, 1);
        var p = _s.Profile;
        _nextIdea = now + (f <= 0 ? double.PositiveInfinity : (25 + 60 * (1 - f) + _rng.NextDouble() * 30) * p.Pace);
        if (f <= 0) return;                                                   // never wanders: no spontaneous walking, sitting or dancing
        if (now - _quietSince > _s.SleepAfterSeconds) { Begin(DesktopActivity.SittingDown, now); return; }
        // the character's own taste (profile) shaped by the level: Relaxed rarely walks and never dances, Energetic dances more
        var walk = canMove ? p.Walk * _s.Level switch { MovementLevel.Relaxed => 0.4, MovementLevel.Energetic => 1.2, _ => 1.0 } : 0;
        var dance = _userBusy ? 0 : p.Dance * _s.Level switch { MovementLevel.Relaxed => 0, MovementLevel.Energetic => 1.6, _ => 1.0 };
        var sit = p.Sit;
        var roll = _rng.NextDouble() * (walk + sit + dance);
        if (roll < walk)
        {
            var m = _monitors[_mon]; var lo = Math.Max(m.Left, _s.Bounds?.Left ?? m.Left) + hipPx; var hi = Math.Min(m.Right, _s.Bounds?.Right ?? m.Right) - hipPx;
            if (hi > lo) GoTo(lo + _rng.NextDouble() * (hi - lo), now);
        }
        else if (roll < walk + sit) Begin(DesktopActivity.SittingDown, now);
        else if (dance > 0) Begin(DesktopActivity.Dancing, now);
    }

    private void GoTo(double x, double now)
    {
        if (!_s.Interactive || _s.Stationary) return;
        var tm = MonitorAt(x);
        if (tm != _mon) { _x = x; _mon = tm; _target = x; _teleport = true; StartTurn(0, DesktopActivity.Standing, now); return; }   // never walks across monitors
        _target = x;
        if (Math.Abs(_target - _x) < 1) return;
        if (_act is DesktopActivity.Sitting or DesktopActivity.Sleeping) { Begin(DesktopActivity.StandingUp, now); return; }
        StartTurn(_target > _x ? 90 : -90, DesktopActivity.Walking, now);  // +90 = walking to the screen's right
    }

    private void StartTurn(double to, DesktopActivity then, double now)
    {
        _turnFrom = _yaw; _turnTo = to; _afterTurn = then;
        if (Math.Abs(to - _yaw) < 1) { _yaw = to; Begin(then, now); return; }
        Begin(DesktopActivity.Turning, now);
    }

    private void Begin(DesktopActivity a, double now)
    {
        _act = a; _actT = now;
        if (a is DesktopActivity.SittingDown or DesktopActivity.Sitting or DesktopActivity.Sleeping) _yaw = 0;   // sits facing the user
    }

    private double Home()
    {
        var m = _monitors[0];
        var x = !double.IsFinite(_s.HomeX) ? m.Right - _s.SizeDip * m.Scale * 0.6 : _s.HomeX;
        return x;
    }

    private int MonitorAt(double x)
    {
        for (var i = 0; i < _monitors.Count; i++) if (x >= _monitors[i].Left && x < _monitors[i].Right) return i;
        return 0;
    }

    private (double Duration, double Speed) Clip(string name) => _clips.TryGetValue(name, out var c) ? c : (1.0, 0.0);
    private static double Smooth(double u) => u * u * (3 - 2 * u);
}
