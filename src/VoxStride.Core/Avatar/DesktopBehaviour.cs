using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Live;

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
/// walking, sitting and dancing), its pace (gap between ideas ×) and its favourite small gestures while standing idle
/// (wave, stretch, look around, head tilt, celebrate, think). No per-character code.</summary>
public sealed record BehaviourProfile(string Name, double Walk, double Sit, double Dance, double Pace)
{
    /// <summary>Idle gesture weights (wave, stretch, look around, head tilt, celebrate, think).</summary>
    public IReadOnlyDictionary<Gesture, double> Gestures { get; init; } = Even;
    private static readonly Dictionary<Gesture, double> Even = new()
    {
        [Gesture.Wave] = 1, [Gesture.Stretch] = 1, [Gesture.Glance] = 1, [Gesture.HeadTilt] = 1, [Gesture.Celebrate] = 0.5, [Gesture.Think] = 1,
    };
    private static Dictionary<Gesture, double> G(double wave, double stretch, double look, double tilt, double celebrate, double think) => new()
    {
        [Gesture.Wave] = wave, [Gesture.Stretch] = stretch, [Gesture.Glance] = look, [Gesture.HeadTilt] = tilt, [Gesture.Celebrate] = celebrate, [Gesture.Think] = think,
    };

    public static readonly BehaviourProfile Default = new("default", 0.55, 0.30, 0.15, 1.0);
    private static readonly Dictionary<string, BehaviourProfile> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        //                                                                         wave stretch look tilt celebrate think
        ["graceful"] = new("graceful", 0.45, 0.30, 0.25, 1.0) { Gestures = G(0.30, 0.20, 0.20, 0.20, 0.05, 0.10) },    // Nova: graceful, expressive
        ["playful"] = new("playful", 0.40, 0.15, 0.45, 0.8) { Gestures = G(0.25, 0.10, 0.15, 0.25, 0.20, 0.05) },      // Zara: cheerful, playful
        ["confident"] = new("confident", 0.55, 0.30, 0.15, 1.1) { Gestures = G(0.15, 0.20, 0.25, 0.05, 0.05, 0.30) },  // Ayaan: confident, professional
        ["energetic"] = new("energetic", 0.60, 0.10, 0.30, 0.7) { Gestures = G(0.15, 0.30, 0.25, 0.05, 0.20, 0.05) },  // Kai: adventurous, energetic
        ["calm"] = new("calm", 0.25, 0.65, 0.10, 1.4) { Gestures = G(0.05, 0.15, 0.20, 0.25, 0.00, 0.35) },            // Sage: elegant, calm, thoughtful
        ["composed"] = new("composed", 0.40, 0.50, 0.10, 1.25) { Gestures = G(0.10, 0.15, 0.30, 0.15, 0.00, 0.30) },   // Rehan: composed, sophisticated
        ["curious"] = new("curious", 0.55, 0.20, 0.25, 0.85) { Gestures = G(0.15, 0.05, 0.35, 0.30, 0.05, 0.10) },     // Vela: friendly, curious
        // Scarlett: confident and playful; graceful waves, head tilts, hand-to-chin poses and a glance around, the odd dance.
        // No idle winks or kisses: those need a conversation to answer (owner: no flirtatious cues without context)
        ["flirtatious"] = new("flirtatious", 0.45, 0.25, 0.30, 0.95) { Gestures = G(0.25, 0.05, 0.20, 0.30, 0.05, 0.15) },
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
    DesktopActivity Activity, string Clip, double FeetX, double FeetY, double FacingYawDeg, double SpeedPx, float ArmsProcedural, bool Sleepy, bool Teleport)
{
    /// <summary>A small idle gesture to start this frame (one-shot; None almost always). Played by the procedural gesture
    /// system on top of the idle clip, so every character shares it.</summary>
    public Gesture Gesture { get; init; }
}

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
    // a quarter turn takes 0.32 s and a half turn twice as long (no snap-round); walking starts during the turn and stops
    // during the turn back to the user, so the window always moves exactly as fast as the stepping feet (see Velocity)
    private const double QuarterTurnSeconds = 0.32, StartSeconds = 0.3, HipShare = 0.53;

    private readonly Random _rng;
    private readonly IReadOnlyDictionary<string, (double Duration, double Speed)> _clips;
    private DesktopBehaviourSettings _s;
    private List<DesktopMonitor> _monitors = [new DesktopMonitor(0, 0, 1920, 1040, 1)];
    private DesktopActivity _act = DesktopActivity.Standing;
    private double _x = double.NaN, _target, _actT, _nextIdea, _quietSince, _yaw, _turnFrom, _turnTo, _turnLen = QuarterTurnSeconds, _arms = 1;
    private double _walkT, _stopV;                                          // when the steps began; velocity when stopping began
    private int _mon;
    private bool _conversation, _userBusy, _teleport, _stopping, _pendingGoal, _userHeld, _listeningOnly;
    private double _lastExchange = double.NegativeInfinity;

    /// <summary>Live mode keeps the conversation open between turns (Listening for minutes). Only an exchange in progress (the
    /// user speaking; thinking, speaking, working, asking) and the next <see cref="QuietSeconds"/> hold the character home
    /// and attentive; after that quiet gap it has its own idle life again (gestures, short walks near home, sitting, dancing)
    /// until the user speaks.</summary>
    public const double QuietSeconds = 15;
    private bool Engaged(double now) => _conversation && !(_listeningOnly && now - _lastExchange > QuietSeconds);
    private DesktopActivity _pendingAct = DesktopActivity.Standing;   // Standing = nothing pending
    private DesktopActivity _afterTurn;
    private double _actNow;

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
        if (talk && !_conversation) { _quietSince = now; _userHeld = false; if (_act == DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now); }
        if (!talk && _conversation) { _quietSince = now; _userHeld = false; }
        if (talk && state != CompanionState.Listening) _lastExchange = now;  // someone is talking, thinking or working right now
        else if (talk && !_conversation) _lastExchange = now;
        _conversation = talk;
        _listeningOnly = state == CompanionState.Listening;
    }

    /// <summary>The user dragged the character: stop, stay where dropped (the window code moves it), make that home if asked.</summary>
    /// <summary>The preferred position in use (the setting, or the default at the right of the primary work area).</summary>
    public double HomeX => Home();

    public void Dragged(double feetX, double now, bool makeHome)
    {
        if (!double.IsFinite(feetX)) return;
        _x = feetX; _mon = MonitorAt(_x); _target = _x; _quietSince = now;
        if (makeHome) _s = _s with { HomeX = feetX };
        _stopping = _pendingGoal = false; _vx = 0; _pendingAct = DesktopActivity.Standing;
        if (_act is DesktopActivity.Walking or DesktopActivity.Turning or DesktopActivity.Dancing) StartTurn(0, DesktopActivity.Standing, now);   // put down facing the user
    }

    /// <summary>Pointer over the character: a walk pauses and the character faces the user.</summary>
    public void PointerOver(double now)
    {
        _quietSince = now;
        if (_act is DesktopActivity.Walking) StopSoon();                    // a natural stop (a step or so), not a skid
        if (_act == DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now);
    }

    // direct requests (the user's own words or menu, and QA scripts); each only starts from a state where it makes sense
    // A request made during a conversation holds: the character is not pulled back home (or out of a dance or a seat) until
    // the user says "come here" or the conversation ends. If it is walking, it finishes the step and then sits or dances.
    public void WalkTo(double feetX, double now) { _quietSince = now; _userHeld = true; _pendingAct = DesktopActivity.Standing; GoTo(feetX, now); }
    /// <summary>P1 (owner report 2026-12-04, "walk" did nothing: there was no walk command at all): "walk" with no place
    /// named is a short stroll of about a quarter of the screen toward the side with more room, then it stands. False when
    /// movement is paused or set to Stationary (the caller says so instead of pretending).</summary>
    public bool WalkSomewhere(double now)
    {
        if (!_s.Interactive || _s.Stationary || _s.Level == MovementLevel.Stationary) return false;
        if (double.IsNaN(_x)) { _x = Home(); _mon = MonitorAt(_x); _target = _x; }
        var m = _monitors[_mon];
        var lo = Math.Max(m.Left, _s.Bounds?.Left ?? m.Left); var hi = Math.Min(m.Right, _s.Bounds?.Right ?? m.Right);
        if (hi - lo < 50) return false;
        var step = (hi - lo) * 0.25;
        WalkTo(_x - lo > hi - _x ? _x - step : _x + step, now);
        return true;
    }
    public void SitNow(double now)
    {
        _quietSince = now; _userHeld = true;
        if (_act == DesktopActivity.Standing) Begin(DesktopActivity.SittingDown, now);
        else if (_act is DesktopActivity.Walking or DesktopActivity.Turning or DesktopActivity.Dancing) { _pendingAct = DesktopActivity.SittingDown; _pendingGoal = false; if (_act == DesktopActivity.Walking) StopSoon(); else if (_act == DesktopActivity.Dancing) Begin(DesktopActivity.Standing, now); }
    }
    public void StandNow(double now) { _quietSince = now; _pendingAct = DesktopActivity.Standing; if (_act is DesktopActivity.Sitting or DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now); }
    public void DanceNow(double now)
    {
        _quietSince = now;
        if (!_s.Interactive || _s.Stationary || _s.Level == MovementLevel.Stationary) return;
        _userHeld = true;
        if (_act == DesktopActivity.Standing) Begin(DesktopActivity.Dancing, now);
        else
        {
            _pendingAct = DesktopActivity.Dancing; _pendingGoal = false;
            if (_act == DesktopActivity.Walking) StopSoon();
            else if (_act is DesktopActivity.Sitting or DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now);
        }
    }
    public void SleepNow(double now) { if (_act == DesktopActivity.Sitting && !_conversation) Begin(DesktopActivity.Sleeping, now); }

    /// <summary>Return to the preferred position now (menu command "Come back").</summary>
    public void ComeHome(double now)
    {
        _quietSince = now; _userHeld = false; _pendingAct = DesktopActivity.Standing;
        if (_act == DesktopActivity.Dancing) Begin(DesktopActivity.Standing, now);
        if (Math.Abs(_x - Home()) < 1 && _act is DesktopActivity.Sitting or DesktopActivity.Sleeping) { Begin(DesktopActivity.StandingUp, now); return; }   // already home: stands up to talk
        GoTo(Home(), now);
    }

    public DesktopFrame Update(double now, double dt)
    {
        dt = Math.Clamp(dt, 0, 0.25);
        _actNow = now;
        var m = _monitors[Math.Clamp(_mon, 0, _monitors.Count - 1)];
        if (double.IsNaN(_x)) { _x = Home(); _mon = MonitorAt(_x); m = _monitors[_mon]; _target = _x; }
        var hipPx = _s.SizeDip * m.Scale * HipShare;
        var speed = 0.0;
        var canMove = _s.Interactive && !_s.Stationary;

        // conversation: home and facing the user beats everything else
        var engaged = Engaged(now);
        if (engaged)
        {
            if (_act is DesktopActivity.Dancing && !_userHeld) Begin(DesktopActivity.Standing, now);
            if (canMove && !_userHeld && Math.Abs(_x - Home()) > hipPx * 0.4 && _act is DesktopActivity.Standing && _pendingAct == DesktopActivity.Standing) GoTo(Home(), now);
            else if (canMove && !_userHeld && _act is DesktopActivity.Walking && Math.Abs(_target - Home()) > 1)
            {
                if (Math.Sign(Home() - _x) == Math.Sign(_target - _x)) _target = Home();   // same direction: keep walking, new goal
                else GoTo(Home(), now);                                                  // turn round
            }
        }
        // stationary or paused takes effect at once: no walking or dancing continues
        if (!canMove && _act is DesktopActivity.Walking or DesktopActivity.Turning) { _yaw = 0; _stopping = _pendingGoal = false; Begin(DesktopActivity.Standing, now); }
        if (_act is DesktopActivity.Dancing && (_s.Stationary || _s.Level == MovementLevel.Stationary)) Begin(DesktopActivity.Standing, now);

        switch (_act)
        {
            case DesktopActivity.Turning:
                var u = Math.Clamp((now - _actT) / _turnLen, 0, 1);
                _yaw = _turnFrom + (_turnTo - _turnFrom) * Smooth(u);
                if (_afterTurn == DesktopActivity.Walking) { speed = Step(Velocity(now, hipPx), dt); if (Arrived()) break; }
                else if (_stopping) speed = Step(_stopV * (1 - u), dt);     // slows to a halt as it turns to face the user
                if (u >= 1)
                {
                    if (_stopping) { _x = _target; _stopping = false; }
                    Begin(_afterTurn, now);
                }
                break;
            case DesktopActivity.Walking:
                speed = Step(Velocity(now, hipPx), dt);
                Arrived();
                break;
            case DesktopActivity.SittingDown:
                if (now - _actT >= Clip(SitDown).Duration) Begin(DesktopActivity.Sitting, now);
                break;
            case DesktopActivity.StandingUp:
                if (now - _actT >= Clip(StandUp).Duration)
                {
                    Begin(DesktopActivity.Standing, now);
                    if (_pendingGoal) { _pendingGoal = false; GoTo(_target, now); }   // "come here" while seated: stand, then walk
                }
                break;
            case DesktopActivity.Dancing:
                if (now - _actT >= 8 || _userBusy || (engaged && !_userHeld)) Begin(DesktopActivity.Standing, now);
                break;
            case DesktopActivity.Sitting when engaged && !_userHeld && canMove && Math.Abs(_x - Home()) > hipPx * 0.4:
                Begin(DesktopActivity.StandingUp, now);
                break;
            case DesktopActivity.Sleeping when _conversation || _userBusy:
                Begin(DesktopActivity.Sitting, now);                          // attentive at once when the user turns to it
                break;
            case DesktopActivity.Sitting when !_conversation && now - _quietSince > _s.SleepAfterSeconds:
                Begin(DesktopActivity.Sleeping, now);
                break;
            case DesktopActivity.Sitting when !engaged && _s.Interactive && !_userBusy && _s.MoveFrequency > 0 && now >= _nextIdea:
                Begin(DesktopActivity.StandingUp, now);                       // an idle sit ends after a while
                _nextIdea = _s.MoveFrequency <= 0 ? double.PositiveInfinity : now + 8 + _rng.NextDouble() * 15;   // "never wanders" stays never
                break;
            case DesktopActivity.Standing when _pendingAct != DesktopActivity.Standing:
                var next = _pendingAct; _pendingAct = DesktopActivity.Standing;
                if (next == DesktopActivity.Dancing && (!_s.Interactive || _s.Stationary)) break;
                Begin(next, now);
                break;
            case DesktopActivity.Standing when !engaged && _s.Interactive && !_userBusy && now >= _nextIdea:
                Idea(now, hipPx, canMove);
                break;
        }

        var clip = _act switch
        {
            DesktopActivity.Walking => Walk,
            DesktopActivity.Turning when _afterTurn == DesktopActivity.Walking => Walk,  // steps through the turn (no spinning on the spot)
            DesktopActivity.SittingDown => SitDown,
            DesktopActivity.Sitting => engaged ? SitTalk : Sit,
            DesktopActivity.Sleeping => Sit,
            DesktopActivity.StandingUp => StandUp,
            DesktopActivity.Dancing => Dance,
            _ => engaged ? Talk : Idle,
        };
        // arms: the conversation gestures (wave, thumbs-up, celebrate, talking hands) only while standing still; a stationary
        // character keeps only small talking hands (no unnecessary body gestures)
        var armsTarget = _act is DesktopActivity.Standing or DesktopActivity.Turning ? (_s.Level == MovementLevel.Stationary ? 0.35f : 1f) : 0f;
        _arms += (armsTarget - _arms) * (float)Math.Min(1, dt / 0.3);
        var lo = _s.Bounds?.Left ?? m.Left; var hi = _s.Bounds?.Right ?? m.Right;
        _x = Math.Clamp(_x, lo + hipPx * 0.5, Math.Max(lo + hipPx * 0.5, hi - hipPx * 0.5));
        var tp = _teleport; _teleport = false;
        var gesture = IdleGesture(now);
        return new DesktopFrame(_act, clip, _x, m.Bottom, _yaw, speed, (float)_arms, _act == DesktopActivity.Sleeping, tp) { Gesture = gesture };
    }

    /// <summary>Between bigger ideas a character standing idle does small things in its own style: waves, stretches, looks
    /// around, tilts its head, thinks, now and then celebrates. Relaxed is rarer, Energetic more often; never in a conversation
    /// (the conversation has its own gestures), while the user is busy, when stationary or with idle animations off.</summary>
    private Gesture IdleGesture(double now)
    {
        if (_pendingGesture != Gesture.None && _act is DesktopActivity.Standing)   // asked for (voice, menu, QA script): plays even in a conversation
        { var p = _pendingGesture; _pendingGesture = Gesture.None; return p; }
        if (_act != DesktopActivity.Standing || Engaged(now) || _userBusy || !_s.Interactive || !_s.IdleAnimations
            || _s.Level == MovementLevel.Stationary || _s.MoveFrequency <= 0) { if (_nextGesture < now + 4) _nextGesture = now + 4; return Gesture.None; }
        if (now < _nextGesture) return Gesture.None;
        var gap = _s.Level switch { MovementLevel.Relaxed => 40, MovementLevel.Energetic => 12, _ => 22 };
        _nextGesture = now + (gap + _rng.NextDouble() * gap) * _s.Profile.Pace;
        var options = _s.Profile.Gestures.Where(kv => kv.Value > 0 && kv.Key != _lastGesture).ToList();
        if (options.Count == 0) return Gesture.None;
        var roll = _rng.NextDouble() * options.Sum(kv => kv.Value);
        foreach (var (g, w) in options) { if ((roll -= w) <= 0) return _lastGesture = g; }
        return _lastGesture = options[^1].Key;
    }
    private double _nextGesture = 8;
    private Gesture _pendingGesture;

    /// <summary>A gesture asked for directly (the user's words or a QA script): played once the character is standing.</summary>
    public void GestureNow(Gesture g, double now) { _quietSince = now; _pendingGesture = g; }
    private Gesture _lastGesture;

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
            if (_conversation) { var h = Home(); lo = Math.Max(lo, h - m.Width * 0.2); hi = Math.Min(hi, h + m.Width * 0.2); }   // Live is on: never far from the bar
            if (hi > lo) GoTo(lo + _rng.NextDouble() * (hi - lo), now);
        }
        else if (roll < walk + sit) Begin(DesktopActivity.SittingDown, now);
        else if (dance > 0) Begin(DesktopActivity.Dancing, now);
    }

    private void GoTo(double x, double now)
    {
        if (!_s.Interactive || _s.Stationary) return;
        var tm = MonitorAt(x);
        if (tm != _mon) { _x = x; _mon = tm; _target = x; _teleport = true; _stopping = false; StartTurn(0, DesktopActivity.Standing, now); return; }   // never walks across monitors
        _target = x;
        if (Math.Abs(_target - _x) < 1) return;
        if (_act is DesktopActivity.Sitting or DesktopActivity.Sleeping or DesktopActivity.SittingDown or DesktopActivity.StandingUp)
        {
            _pendingGoal = true;                                              // walks there once standing
            if (_act is DesktopActivity.Sitting or DesktopActivity.Sleeping) Begin(DesktopActivity.StandingUp, now);
            return;
        }
        var moving = _act == DesktopActivity.Walking || (_act == DesktopActivity.Turning && (_afterTurn == DesktopActivity.Walking || _stopping));
        if (!moving) _walkT = now;                                            // steps begin now (eased in); a walk in progress keeps its pace
        _stopping = false;
        var to = _target > _x ? 90 : -90;                                     // +90 = walking to the screen's right
        if (_act == DesktopActivity.Walking && Math.Abs(_yaw - to) < 1) return;
        StartTurn(to, DesktopActivity.Walking, now);
    }

    private void StartTurn(double to, DesktopActivity then, double now, double? seconds = null)
    {
        _turnFrom = _yaw; _turnTo = to; _afterTurn = then;
        if (Math.Abs(to - _yaw) < 1 && seconds is null) { _yaw = to; Begin(then, now); return; }
        _turnLen = seconds ?? Math.Max(0.2, QuarterTurnSeconds * Math.Abs(to - _yaw) / 90);
        Begin(DesktopActivity.Turning, now);
    }

    /// <summary>Signed screen velocity (px/s) of the stepping feet: the clip's root-motion pace × the on-screen hip height ×
    /// how side-on the body is (sin of the facing angle), eased in over the walk crossfade. A U-turn passes through zero.</summary>
    private double Velocity(double now, double hipPx) =>
        Clip(Walk).Speed * hipPx * Math.Min(1, (now - _walkT) / StartSeconds) * Math.Sin(_yaw * Math.PI / 180);

    private double Step(double v, double dt) { _x += v * dt; _vx = v; return Math.Abs(v); }
    private double _vx;

    private void StopSoon() { _target = _x + Math.Sign(_vx) * Math.Abs(_vx) * QuarterTurnSeconds / 2; Arrived(); }

    /// <summary>Near the goal: turn back toward the user while slowing to a halt, timed to stop exactly on the goal.</summary>
    private bool Arrived()
    {
        var remaining = (_target - _x) * Math.Sign(_vx);
        if (Math.Abs(_vx) < 1e-6 || remaining > Math.Abs(_vx) * QuarterTurnSeconds / 2) return false;
        if (remaining < 0 && _act == DesktopActivity.Turning) return false;    // mid U-turn: still heading away, not there yet
        if (remaining <= 0) { _x = _target; _vx = 0; }
        var len = remaining <= 0 ? 0.2 : Math.Clamp(2 * remaining / Math.Abs(_vx), 0.2, 0.6);   // v·(1−u) over len covers exactly 'remaining'
        _stopV = remaining <= 0 ? 0 : 2 * remaining / len * Math.Sign(_vx);
        _stopping = true;
        StartTurn(0, DesktopActivity.Standing, _actNow, len);
        return true;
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

    /// <summary>
    /// How far the character is seated (0 standing … 1 on the seat) for placing the window: only while sitting down, seated,
    /// asleep or standing up, measured from the clip's own hips drop between its standing start and its seated pose. Standing,
    /// walking and dancing never move the window vertically, so the feet stay on the work-area edge (the old rule read the
    /// idle's slight knee bend and the walk's hip bob as "sitting" and sank or bounced the whole character).
    /// </summary>
    public static float SeatBlend(DesktopActivity activity, float drop, float standingDrop, float seatedDrop)
    {
        if (activity is not (DesktopActivity.SittingDown or DesktopActivity.Sitting or DesktopActivity.Sleeping or DesktopActivity.StandingUp)) return 0;
        if (seatedDrop - standingDrop < 1e-4f) return activity is DesktopActivity.Sitting or DesktopActivity.Sleeping ? 1 : 0;
        return Math.Clamp((drop - standingDrop) / (seatedDrop - standingDrop), 0, 1);
    }

    private (double Duration, double Speed) Clip(string name) => _clips.TryGetValue(name, out var c) ? c : (1.0, 0.0);
    private static double Smooth(double u) => u * u * (3 - 2 * u);
}
