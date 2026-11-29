using VoxStride.Contracts;

namespace VoxStride.Core.Live;

/// <summary>
/// Involuntary, "alive" motion layered under every deliberate pose: spontaneous blinks, gaze behaviour, head drift and
/// speech beats, and breathing. Each part follows how people actually move, so nothing repeats on a fixed cycle:
/// <list type="bullet">
/// <item>Blinks: irregular (log-normal) intervals whose mean depends on what the character is doing (fewer while
/// attentively listening, more while talking), occasional double blinks, an asymmetric lid profile (fast close, slower
/// open), blinks that accompany large gaze shifts, and none during surprise.</item>
/// <item>Gaze: fixations with fast saccades and small micro-saccades; looks away while thinking and at the start of
/// what it says, then returns to the user; occasional glances while idle.</item>
/// <item>Head: follows the eyes with a lag, drifts with low-frequency noise (several incommensurate frequencies, so no
/// visible loop), and gives small nods on stressed syllables while speaking. Moved by critically damped springs.</item>
/// <item>Breathing: rate depends on the state and varies per cycle; an inhale is quick and the exhale slower; a breath is
/// taken in pauses while speaking.</item>
/// </list>
/// Pure and seeded: the same inputs give the same motion, so it is unit-tested. Output units: blink 0..1 (1 closed);
/// gaze, head yaw/pitch/roll in −1..1 rig units (added to the deliberate pose); breath 0..1.
/// </summary>
public sealed class NaturalMotion
{
    private readonly Random _rng;
    public NaturalMotion(int seed = 11) { _rng = new Random(seed); _nextBlink = 1.2 + _rng.NextDouble() * 2; _nextGlance = 3; _noisePhase = [_rng.NextDouble() * 6.28, _rng.NextDouble() * 6.28, _rng.NextDouble() * 6.28, _rng.NextDouble() * 6.28, _rng.NextDouble() * 6.28, _rng.NextDouble() * 6.28]; }

    /// <summary>Spontaneous blinks on/off (off for still snapshots).</summary>
    public bool Blinks { get; set; } = true;

    public float Blink { get; private set; }
    public float GazeX { get; private set; }
    public float GazeY { get; private set; }
    public float HeadYaw { get; private set; }
    public float HeadPitch { get; private set; }
    public float HeadRoll { get; private set; }
    public float Breath { get; private set; }
    public int BlinkCount { get; private set; }
    /// <summary>True when something in the involuntary motion is changing fast (a blink or a saccade): the renderer should not skip frames.</summary>
    public bool Fast { get; private set; }
    /// <summary>True when smooth frames are needed now or within <paramref name="horizon"/> seconds (a blink, saccade or glance
    /// is due), so a host that ticks slowly at rest can speed up just in time instead of drawing every frame all the time.</summary>
    public bool WantsSmoothFrames(double t, double horizon = 0.2) =>
        Fast || (Blinks && _nextBlink - t < horizon) || (_nextGlance - t < horizon) || Math.Abs(t - _avertUntil) < horizon || t - _lastSaccade < 0.3;

    // blink
    private double _nextBlink, _blinkStart = -10, _blinkClose = 0.075, _blinkHold = 0.04, _blinkOpen = 0.15, _lastBlink = -10;
    private double _noBlinkUntil;
    // gaze
    private float _fixX, _fixY, _avertX, _avertY, _microX, _microY;
    private double _avertUntil = -1, _nextGlance, _nextMicro, _lastSaccade = -10;
    private CompanionState _state = CompanionState.Off;
    private double _stateSince;
    private float _prevTargetX, _prevTargetY;
    // head
    private Spring _yaw, _pitch, _roll, _beat;
    private readonly double[] _noisePhase;
    private float _voiceSlow;
    private double _lastBeat = -10, _lastVoice = -10;
    // breath
    private double _breathPhase, _breathRate = 0.23, _inhaleUntil = -1;

    public static double MeanBlinkInterval(CompanionState s) => s switch
    {
        CompanionState.Hearing => 4.6,           // attentive listening: fewer blinks
        CompanionState.Speaking => 2.8,          // talking: more
        CompanionState.Thinking or CompanionState.Working => 3.2,
        _ => 3.8,
    };

    public void Update(double t, float dt, CompanionState state, Mood mood, float voice, float targetX, float targetY, float intensity)
    {
        dt = Math.Clamp(dt, 0, 0.25f);
        if (state != _state) { OnStateChange(_state, state, t); _state = state; _stateSince = t; }
        var asleep = state == CompanionState.Off;

        // ---------- gaze ----------
        var targetShift = MathF.Abs(targetX - _prevTargetX) + MathF.Abs(targetY - _prevTargetY);
        _prevTargetX = targetX; _prevTargetY = targetY;
        if (!asleep && t >= _nextGlance && t >= _avertUntil)
        {
            switch (state)
            {
                case CompanionState.Listening: Avert(t, 0.6 + _rng.NextDouble() * 0.8, 0.35f, 0.2f); _nextGlance = t + 4 + _rng.NextDouble() * 6; break;
                case CompanionState.Speaking: Avert(t, 0.5 + _rng.NextDouble() * 0.9, 0.3f, 0.2f); _nextGlance = t + 3 + _rng.NextDouble() * 4; break;
                case CompanionState.Hearing: if (_rng.NextDouble() < 0.25) Avert(t, 0.4 + _rng.NextDouble() * 0.4, 0.2f, 0.12f); _nextGlance = t + 4 + _rng.NextDouble() * 4; break;
                default: _nextGlance = t + 3 + _rng.NextDouble() * 3; break;
            }
        }
        var avert = t < _avertUntil;
        var wantX = (avert ? _avertX : targetX) * intensity;
        var wantY = (avert ? _avertY : targetY) * intensity;
        if (MathF.Abs(wantX - _fixX) + MathF.Abs(wantY - _fixY) > 0.02f)
        {
            if (MathF.Abs(wantX - _fixX) + MathF.Abs(wantY - _fixY) > 0.35f) OnSaccade(t);
            _fixX = wantX; _fixY = wantY;            // saccades are near-instant (20–60 ms): one frame
        }
        if (t >= _nextMicro)
        {
            _microX = (float)(_rng.NextDouble() * 2 - 1) * 0.05f * intensity;
            _microY = (float)(_rng.NextDouble() * 2 - 1) * 0.03f * intensity;
            _nextMicro = t + 0.6 + _rng.NextDouble() * 2.0;
        }
        if (targetShift > 0.35f) OnSaccade(t);

        // ---------- blinks ----------
        if (mood == Mood.Surprised) _noBlinkUntil = Math.Max(_noBlinkUntil, t + 0.8);
        if (Blinks && !asleep && t >= _nextBlink && t >= _noBlinkUntil) StartBlink(t);
        var b = 0.0;
        if (Blinks)
        {
            var u = t - _blinkStart;
            if (u >= 0 && u < _blinkClose) b = EaseIn(u / _blinkClose);
            else if (u >= _blinkClose && u < _blinkClose + _blinkHold) b = 1;
            else if (u >= _blinkClose + _blinkHold && u < _blinkClose + _blinkHold + _blinkOpen) b = 1 - EaseOut((u - _blinkClose - _blinkHold) / _blinkOpen);
        }
        Blink = (float)b;
        var eyesMoving = b < 0.3;
        GazeX = Math.Clamp(_fixX + (eyesMoving ? _microX : 0), -1, 1);
        GazeY = Math.Clamp(_fixY + (eyesMoving ? _microY : 0), -1, 1);

        // ---------- head ----------
        var tt = t;
        float N(int i, double f) => (float)Math.Sin(tt * f + _noisePhase[i]);
        var drift = asleep ? 0.3f : 1f;
        var noiseYaw = (0.55f * N(0, 0.41) + 0.3f * N(1, 0.83) + 0.15f * N(2, 1.37)) * 0.07f * drift;
        var noisePitch = (0.6f * N(3, 0.53) + 0.4f * N(4, 1.11)) * 0.05f * drift;
        var noiseRoll = (0.7f * N(5, 0.37) + 0.3f * N(0, 0.97)) * 0.05f * drift;
        // speech beats: a small nod on a stressed syllable (a jump in loudness above its running average)
        _voiceSlow += (voice - _voiceSlow) * (1 - MathF.Exp(-4 * dt));
        if (voice > 0.05f) _lastVoice = t;
        if (state == CompanionState.Speaking && voice - _voiceSlow > 0.22f && t - _lastBeat > 0.55 && _rng.NextDouble() < 0.6)
        { _beat.V += 3.0f; _lastBeat = t; }
        _beat.Step(0, dt, 9);
        _yaw.Step((GazeX * 0.35f + noiseYaw) * intensity, dt, 5);
        _pitch.Step((GazeY * 0.25f + noisePitch + _beat.X * 0.8f) * intensity, dt, 5);
        _roll.Step(noiseRoll * intensity, dt, 4);
        HeadYaw = _yaw.X; HeadPitch = _pitch.X; HeadRoll = _roll.X;

        // ---------- breathing ----------
        var rate = state switch { CompanionState.Speaking => 0.3, CompanionState.Hearing => 0.25, CompanionState.Off => 0.18, _ => 0.23 };
        if (state == CompanionState.Speaking && voice < 0.03f && t - _lastVoice > 0.3 && t - _lastVoice < 0.35 && t > _inhaleUntil)
            _inhaleUntil = t + 0.35;                 // a breath in the pause
        var phaseBefore = _breathPhase;
        _breathPhase += dt * (t < _inhaleUntil ? 1.2 : _breathRate);
        if (Math.Floor(_breathPhase) > Math.Floor(phaseBefore)) _breathRate = rate * (0.85 + _rng.NextDouble() * 0.3); // each cycle a little different
        var ph = _breathPhase - Math.Floor(_breathPhase);
        Breath = (float)(ph < 0.4 ? EaseInOut(ph / 0.4) : 1 - EaseInOut((ph - 0.4) / 0.6)) * Math.Clamp(intensity, 0.2f, 1f);

        Fast = b > 0 || t - _lastSaccade < 0.15 || MathF.Abs(_beat.V) > 0.05f;
    }

    private void OnStateChange(CompanionState from, CompanionState to, double t)
    {
        switch (to)
        {
            case CompanionState.Thinking or CompanionState.Working:
                Avert(t, 1.2 + _rng.NextDouble() * 1.5, 0.45f, -0.45f, upward: true); break;   // looking up/away while thinking
            case CompanionState.Speaking when from != CompanionState.Speaking:
                if (_rng.NextDouble() < 0.6) Avert(t + 0.05, 0.4 + _rng.NextDouble() * 0.6, 0.3f, 0.2f); break; // speakers look away as they start
            case CompanionState.Hearing:
                _avertUntil = -1; break;                                                          // the user started talking: look at them
        }
        if (to is CompanionState.Hearing or CompanionState.Listening && from == CompanionState.Off) _nextBlink = Math.Min(_nextBlink, t + 0.1); // a blink on waking up
    }

    private void Avert(double t, double seconds, float x, float y, bool upward = false)
    {
        var side = _rng.NextDouble() < 0.5 ? -1 : 1;
        _avertX = side * x * (0.7f + (float)_rng.NextDouble() * 0.6f);
        _avertY = upward ? y : (float)(_rng.NextDouble() * 2 - 1) * y;
        _avertUntil = t + seconds;
    }

    private void OnSaccade(double t)
    {
        _lastSaccade = t;
        // large gaze shifts are often accompanied by a blink (eye–head coordination)
        if (Blinks && t - _lastBlink > 1.0 && t >= _noBlinkUntil && _rng.NextDouble() < 0.35) StartBlink(t);
    }

    private void StartBlink(double t)
    {
        if (t - _blinkStart < _blinkClose + _blinkHold + _blinkOpen) return;
        _blinkStart = t; _lastBlink = t; BlinkCount++;
        var v = 0.8 + _rng.NextDouble() * 0.4;
        _blinkClose = 0.075 * v; _blinkHold = 0.03 + _rng.NextDouble() * 0.03; _blinkOpen = 0.15 * v;
        var mean = MeanBlinkInterval(_state);
        // log-normal interval (σ = 0.45), clamped; 12 % double blinks
        var z = Math.Sqrt(-2 * Math.Log(1 - _rng.NextDouble())) * Math.Cos(2 * Math.PI * _rng.NextDouble());
        var next = Math.Clamp(mean * Math.Exp(0.45 * z - 0.1), 0.9, 10);
        if (_rng.NextDouble() < 0.12) next = 0.32 + _rng.NextDouble() * 0.1;
        _nextBlink = t + next;
    }

    private static double EaseIn(double x) => x * x;
    private static double EaseOut(double x) => 1 - (1 - x) * (1 - x);
    private static double EaseInOut(double x) => x * x * (3 - 2 * x);

    /// <summary>Critically damped spring: smooth starts and stops without overshoot (no velocity jumps).</summary>
    public struct Spring
    {
        public float X, V;
        public void Step(float target, float dt, float omega)
        {
            var steps = Math.Max(1, (int)Math.Ceiling(dt / 0.02f)); var h = dt / steps;
            for (var i = 0; i < steps; i++)
            {
                var a = omega * omega * (target - X) - 2 * omega * V;
                V += a * h; X += V * h;
            }
        }
    }
}
