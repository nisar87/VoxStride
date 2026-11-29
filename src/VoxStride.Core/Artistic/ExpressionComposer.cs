using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Core.Artistic;

/// <summary>
/// Whole-body expressions: an emotion or a conversation state is never one isolated feature. Each target combines eyes
/// (squint, gaze), brows, mouth, head (pitch/roll) and shoulders/posture, the way people show it: a real smile narrows the
/// eyes and lifts the cheeks; concern raises the inner brows, lowers the head and gaze and lets the shoulders sink;
/// surprise lifts brows and shoulders and pulls the head back; confusion tilts the head with one brow up and the eyes
/// looking aside; attentive listening leans in slightly. Values are offsets in rig units, kept subtle, blended with
/// critically damped springs so changes start and settle smoothly. Laughter adds a small shoulder bounce.
/// </summary>
public sealed class ExpressionComposer
{
    public readonly record struct Targets(float Smile = 0, float Squint = 0, float BrowRaise = 0, float Concern = 0, float BrowR = 0,
        float HeadPitch = 0, float HeadRoll = 0, float GazeX = 0, float GazeY = 0, float Shoulders = 0, float Lean = 0);

    public static Targets For(Mood mood, CompanionState state)
    {
        var t = mood switch
        {
            Mood.Happy => new Targets(Smile: 0.35f, Squint: 0.35f, BrowRaise: 0.2f, HeadPitch: -0.05f, HeadRoll: 0.15f, Shoulders: 0.12f),
            Mood.Laugh => new Targets(Smile: 0.5f, Squint: 0.7f, BrowRaise: 0.3f, HeadPitch: -0.25f, HeadRoll: 0.1f, Shoulders: 0.3f),
            Mood.Love => new Targets(Smile: 0.45f, Squint: 0.5f, BrowRaise: 0.3f, HeadRoll: 0.3f, Shoulders: 0.15f),
            Mood.Sad => new Targets(Concern: 0.5f, HeadPitch: 0.25f, GazeY: 0.25f, Shoulders: -0.3f, Lean: 0.1f),
            Mood.Surprised => new Targets(BrowRaise: 0.3f, HeadPitch: -0.2f, Shoulders: 0.3f),
            Mood.Curious => new Targets(BrowR: 0.5f, HeadRoll: -0.2f, GazeX: 0.25f, GazeY: -0.15f),   // the pose already tilts the head
            _ => default,
        };
        // the conversation state adds its own posture (moods win where they overlap)
        var s = state switch
        {
            CompanionState.Hearing => new Targets(Smile: 0.1f, BrowRaise: 0.15f, HeadPitch: 0.05f, Lean: 0.35f),          // attentive, leaning in
            CompanionState.Thinking or CompanionState.Working => new Targets(BrowRaise: -0.35f, HeadRoll: 0.2f),       // concentration
            CompanionState.AwaitingYes => new Targets(Smile: 0.15f, BrowRaise: 0.35f, HeadRoll: 0.25f, Lean: 0.15f),   // inquiring
            CompanionState.Error => new Targets(Concern: 0.4f, HeadPitch: 0.15f, Shoulders: -0.15f),
            CompanionState.Off => new Targets(HeadPitch: 0.3f, Shoulders: -0.1f),
            _ => default,
        };
        static float Pick(float m, float st) => m != 0 ? m : st;
        return new Targets(t.Smile + s.Smile, Pick(t.Squint, s.Squint), Pick(t.BrowRaise, s.BrowRaise), Math.Max(t.Concern, s.Concern), Pick(t.BrowR, s.BrowR),
            Pick(t.HeadPitch, s.HeadPitch), Pick(t.HeadRoll, s.HeadRoll), t.GazeX, Pick(t.GazeY, s.GazeY), Pick(t.Shoulders, s.Shoulders), Pick(t.Lean, s.Lean));
    }

    private NaturalMotion.Spring _smile, _squint, _brow, _concern, _browR, _pitch, _roll, _gx, _gy, _sh, _lean;
    public Targets Current { get; private set; }
    private Targets _eased;

    public Targets Update(Mood mood, CompanionState state, double t, float dt, float intensity)
    {
        var raw = For(mood, state);
        // targets are eased first, then followed by springs: a change of mood never kicks the head or shoulders
        var k = 1 - MathF.Exp(-6 * dt);
        _eased = new Targets(Lerp(_eased.Smile, raw.Smile), Lerp(_eased.Squint, raw.Squint), Lerp(_eased.BrowRaise, raw.BrowRaise), Lerp(_eased.Concern, raw.Concern),
            Lerp(_eased.BrowR, raw.BrowR), Lerp(_eased.HeadPitch, raw.HeadPitch), Lerp(_eased.HeadRoll, raw.HeadRoll), Lerp(_eased.GazeX, raw.GazeX),
            Lerp(_eased.GazeY, raw.GazeY), Lerp(_eased.Shoulders, raw.Shoulders), Lerp(_eased.Lean, raw.Lean));
        float Lerp(float a, float b) => a + (b - a) * k;
        var g = _eased;
        const float w = 5;
        _smile.Step(g.Smile, dt, w); _squint.Step(g.Squint, dt, w + 2); _brow.Step(g.BrowRaise, dt, w + 2); _concern.Step(g.Concern, dt, w);
        _browR.Step(g.BrowR, dt, w + 2); _pitch.Step(g.HeadPitch * intensity, dt, w - 1); _roll.Step(g.HeadRoll * intensity, dt, w - 1);
        _gx.Step(g.GazeX, dt, w + 3); _gy.Step(g.GazeY, dt, w + 3); _sh.Step(g.Shoulders * intensity, dt, w - 1); _lean.Step(g.Lean * intensity, dt, w - 2);
        var bounce = mood == Mood.Laugh ? (float)(0.12 * Math.Max(0, Math.Sin(t * 2 * Math.PI * 4.2))) * intensity : 0;   // shoulders bob with the laugh
        Current = new Targets(_smile.X, _squint.X, _brow.X, _concern.X, _browR.X, _pitch.X, _roll.X, _gx.X, _gy.X, _sh.X + bounce, _lean.X);
        return Current;
    }
}
