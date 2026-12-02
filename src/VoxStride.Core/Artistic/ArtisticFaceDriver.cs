using System;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Core.Artistic;

/// <summary>
/// Turns the shared <see cref="CompanionPose"/> (the same one every companion mode reads) into the named channels an
/// artwork-driven 2.5D rig understands. Pure and deterministic (seeded), so it is unit-tested without a renderer.
///
/// Speech honesty: VoxStride's visemes come from the audio that is actually playing (loudness + brightness classes),
/// not from phoneme timing, so this is synchronised amplitude-driven lip movement with shape hints, not phoneme-accurate
/// lip sync. It never reads the microphone and never delays audio; when playback stops the mouth closes on its release.
///
/// Channels (a rig uses the ones it defines; unknown names are ignored by <see cref="ArtisticPose.Set"/>):
/// headYaw, headPitch, headRoll, breath, blink, blinkL, blinkR, gazeX, gazeY, browRaise, browConcern, smile, surprise,
/// mouthOpen, jawOpen and the painted mouth shapes mouthA, mouthE, mouthO, mouthF, mouthM, mouthSmileOpen. Those six are
/// stacking opacities for parts drawn in that order (see <see cref="StackContributions"/>): drawn one over another they
/// show each shape at its weight (<see cref="ShapeWeight"/>, together at most 1; open shapes scaled by how open the mouth is).
/// </summary>
public sealed class ArtisticFaceDriver
{
    public static readonly string[] Channels =
    [
        "headYaw", "headPitch", "headRoll", "breath", "blink", "blinkL", "blinkR", "gazeX", "gazeY", "browRaise", "browConcern",
        "browRaiseL", "browRaiseR", "confusion", "smile", "surprise", "eyeSquint", "shoulderLift", "mouthOpen", "jawOpen", "mouthA", "mouthE", "mouthO", "mouthF", "mouthM", "mouthSmileOpen",
        // body (for the body kit): arm angles in degrees exactly as CompanionMotion solves them for every gesture, hair sway
        // and body lean in degrees, body rise in drawing units, and one weight per painted hand shape
        "shoulderL", "elbowL", "shoulderR", "elbowR", "hairSway", "bodyLean", "bodyY", "pendantSwing",
        "handL.relaxed", "handL.open", "handL.thumb", "handL.point", "handL.fist",
        "handR.relaxed", "handR.open", "handR.thumb", "handR.point", "handR.fist",
    ];
    /// <summary>Painted hand shapes, in <see cref="HandShape"/> order.</summary>
    public static readonly string[] HandShapes = ["relaxed", "open", "thumb", "point", "fist"];
    /// <summary>A hand drawing stays at least this long before it may swap again (no flicker), and swaps over this cross-fade.</summary>
    public const float HandHold = 0.12f, HandFade = 0.06f;
    public static readonly string[] VisemeChannels = ["mouthA", "mouthE", "mouthO", "mouthF", "mouthM", "mouthSmileOpen"];

    // smoothing rates (1/s): speech opens fast and closes a little slower so syllables don't flicker
    public const float AttackRate = 32, ReleaseRate = 16, StopRate = 40, ShapeRate = 20, ExpressionRate = 5, HeadRate = 6;
    /// <summary>Below this level the voice counts as silence and the mouth closes.</summary>
    public const float SilenceGate = 0.035f;

    private readonly float[] _values = new float[Channels.Length];
    private readonly float[] _shape = new float[VisemeChannels.Length];
    private readonly float[] _weight = new float[VisemeChannels.Length];
    private float _open, _yawT, _pitchT, _rollT;
    private Viseme _shapeTarget = Viseme.Rest;
    private int _shown = -1, _previous = -1; private float _swap = 1; private bool _visible;
    /// <summary>Painted shapes swap over this time: one opaque shape at a time, cut like hand-drawn mouth sprites. On the
    /// production art a 50 ms dissolve left one or two frames per swap where two lip outlines showed at once (independent
    /// review, 2026-11-30); 20 ms is under one frame at 30 fps and at most one 83/17 frame at 60 fps. The geometry
    /// (mouthOpen/jawOpen) stays continuous, so the opening itself never jumps.</summary>
    public const float ShapeFade = 0.02f;
    /// <summary>An open painted shape appears above this mouth opening and disappears below <see cref="HideOpen"/> (hysteresis).</summary>
    public const float ShowOpen = 0.12f, HideOpen = 0.07f;

    /// <summary>Which painted shape (index into <see cref="VisemeChannels"/>, −1 = the closed mouth of the base art) shows a viseme.</summary>
    public static int PaintedShape(Viseme v, float smile) => v switch
    {
        Viseme.A => 0, Viseme.E => 1, Viseme.O or Viseme.Yawn => 2, Viseme.F => 3, Viseme.M => 4,
        Viseme.Laugh => 5, Viseme.Big => smile > 0.6f ? 5 : 0,
        _ => -1,
    };
    private double _shapeSince = -10;
    /// <summary>Minimum time a mouth shape is held before another replaces it.</summary>
    public const double ShapeHold = 0.1;
    private NaturalMotion.Spring _yaw, _pitch, _roll, _smile, _brow, _concern, _surprise, _browL, _browR, _confusion;
    private readonly NaturalMotion _natural;
    private readonly ExpressionComposer _expr = new();
    public ExpressionComposer.Targets Expression => _expr.Current;

    public ArtisticFaceDriver(int seed = 7) { _natural = new NaturalMotion(seed + 4); }

    /// <summary>Spontaneous blinks (off for still snapshots).</summary>
    public bool NaturalBlinks { get => _natural.Blinks; set => _natural.Blinks = value; }
    /// <summary>The involuntary layer is mid-blink or mid-saccade: render this frame even if little else moved.</summary>
    public bool Fast => _natural.Fast;
    public NaturalMotion Natural => _natural;
    public bool WantsSmoothFrames(double t) => _natural.WantsSmoothFrames(t);

    public float this[string channel] => _values[Array.IndexOf(Channels, channel)];

    /// <summary>Pendant (or any hanging accessory a package binds to <c>pendantSwing</c>): a short-chain pendulum, about
    /// 1.4 Hz and lightly damped, lagging the chest's sideways movement. Degrees relative to the chest; a still body leaves it hanging.</summary>
    public const float PendantHz = 1.4f, PendantDamping = 0.12f, PendantMax = 15f;
    private float _pend, _pendV, _leanPrev; private bool _leanInit;
    public ReadOnlySpan<float> Values => _values;

    /// <summary>Weights (0..1) of each painted mouth shape for a viseme class. Closed classes have none.</summary>
    public static void ShapeTargets(Viseme v, Span<float> w)
    {
        w.Clear();
        switch (v)
        {
            case Viseme.A: w[0] = 1; break;
            case Viseme.E: w[1] = 1; break;
            case Viseme.O: w[2] = 1; break;
            case Viseme.F: w[3] = 1; break;
            case Viseme.M: w[4] = 1; break;          // lips pressed together (m/b/p)
            case Viseme.Big: w[0] = 0.5f; w[5] = 0.5f; break;
            case Viseme.Laugh: w[5] = 1; break;
            case Viseme.Yawn: w[0] = 0.4f; w[2] = 0.6f; break;
            default: break;                          // Rest, Smile, Sad: closed mouth; smile comes from the smile channel
        }
    }

    /// <summary>How far the mouth should open (0..1) for this frame, before smoothing.</summary>
    public static float OpenTarget(Viseme v, double level)
    {
        var l = (float)Math.Clamp(level, 0, 1);
        return v switch
        {
            Viseme.M or Viseme.Rest or Viseme.Smile or Viseme.Sad => 0f,
            Viseme.F => 0.25f * l,
            Viseme.Laugh or Viseme.Big or Viseme.Yawn => Math.Max(0.6f, l),
            _ => l < SilenceGate ? 0f : l,
        };
    }

    /// <param name="blink">0 open … 1 closed, from the window's blink timer (already varied fast/slow).</param>
    /// <param name="look">gaze target −4..4 (the pose's Look, or the mouse).</param>
    /// <param name="intensity">0..1 motion amount (reduced motion lowers it).</param>
    public void Update(in CompanionPose p, double t, float dt, float blink, float lookX, float lookY, float intensity)
    {
        dt = Math.Clamp(dt, 0, 0.25f);
        static float Ease(float cur, float target, float dt, float rate) => cur + (target - cur) * (1 - MathF.Exp(-rate * dt));
        var look = p.Look is { } l ? ((float)l.X, (float)l.Y) : (lookX, lookY);

        // involuntary layer: blinks, gaze behaviour, head drift and beats, breathing (see NaturalMotion)
        _natural.Update(t, dt, p.State, p.Mood, (float)p.MouthOpen, look.Item1 / 4f, look.Item2 / 4f, intensity);

        // deliberate head pose (tilt and nod from the state/gesture), springy, plus the natural layer
        // targets are eased first, then followed by springs: a state change never kicks the head (no sudden acceleration)
        _yawT = Ease(_yawT, Math.Clamp((float)p.HeadTilt / 14f * 0.35f, -1, 1) * intensity, dt, 6);
        _pitchT = Ease(_pitchT, Math.Clamp((float)p.HeadNod / 5f, -1, 1) * intensity, dt, 8);
        _rollT = Ease(_rollT, Math.Clamp((float)p.HeadTilt / 14f, -1, 1) * intensity, dt, 6);
        _yaw.Step(_yawT, dt, 6); _pitch.Step(_pitchT, dt, 7); _roll.Step(_rollT, dt, 6);

        // mouth: attack/release envelope on the playing voice level; closes on silence
        // the user took the turn (barge-in) or the session failed: the companion's speech is cut, so speech shapes close at
        // once instead of following the smoothed level down (speech also plays while Working or asking, and Studio previews
        // play speech while Off, so those keep the normal behaviour)
        var cut = p.State is CompanionState.Hearing or CompanionState.Error && p.Mouth is Viseme.A or Viseme.E or Viseme.O or Viseme.F or Viseme.M or Viseme.Big;
        var openTarget = cut ? 0f : OpenTarget(p.Mouth, p.MouthOpen);
        var release = cut || p.State is CompanionState.Listening or CompanionState.Thinking ? StopRate : ReleaseRate;
        _open = Ease(_open, openTarget, dt, openTarget > _open ? AttackRate : release);
        if (openTarget == 0 && _open < 0.01f) _open = 0;
        // coarticulation: a new mouth shape only replaces the current one after it has been held for ShapeHold (real mouths
        // blend through short sounds instead of snapping every 40 ms window); closing on silence is the envelope's job
        if (p.Mouth != _shapeTarget && (t - _shapeSince >= ShapeHold || _shapeTarget is Viseme.Rest or Viseme.Smile or Viseme.Sad))
        { _shapeTarget = p.Mouth; _shapeSince = t; }
        // painted mouth shapes are never shown half-transparent (that reads as a ghost of two mouths): exactly one shape is
        // opaque at a time and swaps over ShapeFade; how far the mouth is open is shown by the shape's geometry (the rig
        // squashes it with mouthOpen/jawOpen), and a shape only appears once the mouth is open enough to need it
        var want = PaintedShape(_shapeTarget, (float)p.Smile);
        if (want >= 0 && want != 4)
        {
            if (_open >= ShowOpen) _visible = true; else if (_open < HideOpen) _visible = false;
            if (!_visible) want = -1;
        }
        if (want != _shown) { _previous = _shown; _shown = want; _swap = 0; }
        _swap = Math.Min(1, _swap + dt / ShapeFade);
        for (var i = 0; i < _shape.Length; i++) _shape[i] = i == _shown ? _swap : i == _previous ? 1 - _swap : 0;

        // expressions: critically damped springs, so changes of emotion start and settle smoothly
        var smileBoost = p.Mouth is Viseme.Smile or Viseme.Laugh ? 0.5f : 0f;
        _smile.Step(Math.Clamp((float)p.Smile / 1.2f + smileBoost, 0, 1), dt, 6);
        _brow.Step(Math.Clamp(-(float)(p.BrowL + p.BrowR) / 6f, -1, 1), dt, 9);
        _concern.Step(Math.Clamp((float)(p.BrowTiltL + p.BrowTiltR) / 12f + (p.Mood == Mood.Sad ? 0.5f : 0), 0, 1), dt, 5);
        _surprise.Step(p.Mood == Mood.Surprised ? 1 : 0, dt, 8);
        _browL.Step(Math.Clamp(-(float)p.BrowL / 5f, -1, 1), dt, 9);       // per side: a single raised brow reads as puzzled
        _browR.Step(Math.Clamp(-(float)p.BrowR / 5f, -1, 1), dt, 9);
        _confusion.Step(p.Mood == Mood.Curious ? 1 : 0, dt, 6);

        var x = _expr.Update(p.Mood, p.State, t, dt, intensity);   // whole-body expression (eyes, brows, mouth, head, shoulders)
        var b = Math.Clamp(Math.Max(p.HappyEyes ? Math.Max(blink, 0.45f) : blink, _natural.Blink), 0, 1);
        // layers add up; a soft limit (not a hard clamp) keeps the head inside its range without a kink at the edge
        Set("headYaw", SoftLimit(_yaw.X + _natural.HeadYaw)); Set("headPitch", SoftLimit(_pitch.X + _natural.HeadPitch + x.HeadPitch));
        Set("headRoll", SoftLimit(_roll.X + _natural.HeadRoll + x.HeadRoll));
        Set("eyeSquint", Math.Clamp(x.Squint, 0, 1)); Set("shoulderLift", Math.Clamp(x.Shoulders, -1, 1));
        Set("breath", _natural.Breath);
        Set("blink", b); Set("blinkL", b); Set("blinkR", b);
        Set("gazeX", Math.Clamp(_natural.GazeX + x.GazeX, -1, 1)); Set("gazeY", Math.Clamp(_natural.GazeY + x.GazeY, -1, 1));
        Set("browRaise", Math.Clamp(_brow.X + x.BrowRaise, -1, 1)); Set("browConcern", Math.Clamp(_concern.X + x.Concern, 0, 1)); Set("smile", Math.Clamp(_smile.X + x.Smile, 0, 1)); Set("surprise", Math.Clamp(_surprise.X, 0, 1));
        Set("browRaiseL", Math.Clamp(_browL.X, -1, 1)); Set("browRaiseR", Math.Clamp(_browR.X + x.BrowR, -1, 1)); Set("confusion", Math.Clamp(_confusion.X, 0, 1));
        Set("mouthOpen", _open); Set("jawOpen", _open);
        UpdateBody(p, t, dt, intensity);
        for (var i = 0; i < _shape.Length; i++) _weight[i] = _shape[i];
        // Painted shapes are drawn on top of each other in the order of VisemeChannels, each "over" the ones below.
        // Convert weights to stacking opacities so the visible mix is exactly the weights (no closed mouth showing
        // through a 50/50 blend): o_last = w_last, o_i = w_i / (1 − Σ_{j>i} w_j).
        float above = 0;
        for (var i = _shape.Length - 1; i >= 0; i--)
        {
            var o = 1 - above <= 1e-6f ? 0 : Math.Clamp(_weight[i] / (1 - above), 0, 1);
            Set(VisemeChannels[i], o);
            above += _weight[i];
        }
    }

    private readonly HandState _handL = new(), _handR = new();

    private sealed class HandState
    {
        public HandShape Shown = HandShape.Relaxed, Previous = HandShape.Relaxed;
        public double Since = -10;
        public float Fade = 1;
        public void Update(HandShape wanted, double t, float dt)
        {
            if (wanted != Shown && t - Since >= HandHold) { Previous = Shown; Shown = wanted; Since = t; Fade = 0; }
            Fade = Math.Min(1, Fade + dt / HandFade);
        }
    }

    /// <summary>The rig's arm calibration (set by the host from <see cref="ArtisticRig.Arms"/>); null = drive the
    /// companion's own solved angles directly.</summary>
    public ArtisticArmCalibration? Arms { get; set; }
    private NaturalMotion.Spring _poseBlend;
    private Gesture _poseGesture;
    private static readonly (string Name, float At)[] CompanionRest = RestAngles();
    private static (string, float)[] RestAngles()
    {
        var (sl, el) = CompanionMotion.SolveArm(CompanionMotion.ShoulderLeft, new Pt(79, 287), -1);
        var (sr, er) = CompanionMotion.SolveArm(CompanionMotion.ShoulderRight, new Pt(161, 287), +1);
        return [("shoulderL", (float)sl), ("elbowL", (float)el), ("shoulderR", (float)sr), ("elbowR", (float)er)];
    }

    private void UpdateBody(in CompanionPose p, double t, float dt, float intensity)
    {
        float[] solved = [(float)p.ShoulderL, (float)p.ElbowL, (float)p.ShoulderR, (float)p.ElbowR];
        if (Arms is { } arms)
        {
            // the art's own rest pose + the companion's movement relative to its rest; during a gesture that has a drawn
            // pose, blend into the drawn arm (in 0.25 s, out 0.3 s) so the gesture looks as authored
            var g = p.Gesture.ToString();
            var hasPose = p.Gesture != Gesture.None && arms.Poses.ContainsKey(g);
            if (hasPose) _poseGesture = p.Gesture;
            _poseBlend.Step(hasPose ? 1 : 0, dt, hasPose ? 12 : 10);
            arms.Poses.TryGetValue(_poseGesture.ToString(), out var drawn);
            for (var i = 0; i < 4; i++)
            {
                var (name, crest) = CompanionRest[i];
                var art = (arms.Rest.TryGetValue(name, out var r) ? r : crest) + (solved[i] - crest);
                if (drawn is not null && drawn.TryGetValue(name, out var target))
                {
                    var wobble = p.Gesture == Gesture.Wave && name == "elbowR" ? 14f * MathF.Sin((float)t * 13) : 0f;   // the wave's hand swing
                    art += (target + wobble - art) * Math.Clamp(_poseBlend.X, 0, 1);
                }
                solved[i] = art;
            }
        }
        Set("shoulderL", solved[0]); Set("elbowL", solved[1]); Set("shoulderR", solved[2]); Set("elbowR", solved[3]);
        var lean = (float)p.BodyLean * intensity + _expr.Current.Lean * 4f;
        Set("hairSway", (float)p.HairSway * intensity); Set("bodyLean", lean); Set("bodyY", (float)p.BodyY * intensity);
        Set("pendantSwing", StepPendant(lean, dt));
        _handL.Update(p.HandL, t, dt); _handR.Update(p.HandR, t, dt);
        for (var i = 0; i < HandShapes.Length; i++)
        {
            var shape = (HandShape)i;
            Set("handL." + HandShapes[i], _handL.Shown == shape ? _handL.Fade : _handL.Previous == shape ? 1 - _handL.Fade : 0);
            Set("handR." + HandShapes[i], _handR.Shown == shape ? _handR.Fade : _handR.Previous == shape ? 1 - _handR.Fade : 0);
        }
    }

    /// <summary>Visible share (0..1) of each painted mouth shape, in <see cref="VisemeChannels"/> order; sums to at most 1.</summary>
    public float ShapeWeight(int i) => _weight[i];

    /// <summary>What a stack of shapes drawn with the given opacities shows of each (used by tests and the art tools).</summary>
    public static void StackContributions(ReadOnlySpan<float> opacities, Span<float> contribution)
    {
        float through = 1;
        for (var i = opacities.Length - 1; i >= 0; i--) { contribution[i] = opacities[i] * through; through *= 1 - opacities[i]; }
    }

    /// <summary>Writes every channel into a pose (names the rig doesn't define are ignored).</summary>
    public void ApplyTo(ArtisticPose pose)
    {
        for (var i = 0; i < Channels.Length; i++) pose.Set(Channels[i], _values[i]);
    }

    /// <summary>Identity up to ±0.7, then eases smoothly towards ±1 (continuous slope: no visible kink).</summary>
    public static float SoftLimit(float v)
    {
        var a = MathF.Abs(v);
        return a <= 0.7f ? v : MathF.Sign(v) * (0.7f + 0.3f * MathF.Tanh((a - 0.7f) / 0.3f));
    }

    private float StepPendant(float lean, float dt)
    {
        // The pendant's own (absolute) angle u is pulled towards the chest's angle by gravity and damped; what the rig shows
        // is u relative to the chest. Only positions are used (the chest's lean, interpolated across small sub-steps), so
        // the swing is the same at any frame rate and a dropped frame cannot kick it.
        if (!_leanInit || dt <= 0) { _leanPrev = lean; _pend = lean; _pendV = 0; _leanInit = true; return 0; }
        var w = 2 * MathF.PI * PendantHz; var steps = Math.Max(1, (int)MathF.Ceiling(dt / 0.004f)); var h = dt / steps;
        for (var i = 1; i <= steps; i++)
        {
            var chest = _leanPrev + (lean - _leanPrev) * i / steps;
            _pendV += (-w * w * (_pend - chest) - 2 * PendantDamping * w * _pendV) * h;
            _pend += _pendV * h;
        }
        _leanPrev = lean;
        var rel = _pend - lean;
        if (MathF.Abs(rel) > PendantMax) { _pend = lean + Math.Clamp(rel, -PendantMax, PendantMax); _pendV *= 0.5f; rel = _pend - lean; }
        return rel;
    }

    private void Set(string name, float v) => _values[Array.IndexOf(Channels, name)] = v;
}
