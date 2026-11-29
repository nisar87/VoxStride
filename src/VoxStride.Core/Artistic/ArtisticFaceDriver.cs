using System;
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
/// mouthOpen, jawOpen and the viseme weights mouthA, mouthE, mouthO, mouthF, mouthM, mouthSmileOpen (each 0..1,
/// together at most 1; an open shape's weight is scaled by how open the mouth is).
/// </summary>
public sealed class ArtisticFaceDriver
{
    public static readonly string[] Channels =
    [
        "headYaw", "headPitch", "headRoll", "breath", "blink", "blinkL", "blinkR", "gazeX", "gazeY", "browRaise", "browConcern",
        "smile", "surprise", "mouthOpen", "jawOpen", "mouthA", "mouthE", "mouthO", "mouthF", "mouthM", "mouthSmileOpen",
    ];
    public static readonly string[] VisemeChannels = ["mouthA", "mouthE", "mouthO", "mouthF", "mouthM", "mouthSmileOpen"];

    // smoothing rates (1/s): speech opens fast and closes a little slower so syllables don't flicker
    public const float AttackRate = 32, ReleaseRate = 16, ShapeRate = 20, ExpressionRate = 5, HeadRate = 6;
    /// <summary>Below this level the voice counts as silence and the mouth closes.</summary>
    public const float SilenceGate = 0.035f;

    private readonly Random _rng;
    private readonly float[] _values = new float[Channels.Length];
    private readonly float[] _shape = new float[VisemeChannels.Length];
    private float _open, _yaw, _pitch, _roll, _smile, _brow, _concern, _surprise;
    private float _saccadeX, _saccadeY; private double _nextSaccade;

    public ArtisticFaceDriver(int seed = 7) { _rng = new Random(seed); }

    public float this[string channel] => _values[Array.IndexOf(Channels, channel)];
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

        // head: follows gaze a little, plus the pose's tilt and nod
        _yaw = Ease(_yaw, Math.Clamp(look.Item1 / 4f * 0.55f + (float)p.HeadTilt / 14f * 0.35f, -1, 1) * intensity, dt, HeadRate);
        _pitch = Ease(_pitch, Math.Clamp((float)p.HeadNod / 5f + look.Item2 / 4f * 0.3f, -1, 1) * intensity, dt, HeadRate);
        _roll = Ease(_roll, Math.Clamp((float)p.HeadTilt / 14f, -1, 1) * intensity, dt, HeadRate);

        // micro-saccades: small held jumps every 0.6–2.6 s while the eyes are open; not continuous jitter
        if (t >= _nextSaccade)
        {
            _saccadeX = (float)(_rng.NextDouble() * 2 - 1) * 0.06f * intensity;
            _saccadeY = (float)(_rng.NextDouble() * 2 - 1) * 0.04f * intensity;
            _nextSaccade = t + 0.6 + _rng.NextDouble() * 2.0;
        }

        // mouth: attack/release envelope on the playing voice level; closes on silence
        var openTarget = OpenTarget(p.Mouth, p.MouthOpen);
        _open = Ease(_open, openTarget, dt, openTarget > _open ? AttackRate : ReleaseRate);
        if (openTarget == 0 && _open < 0.01f) _open = 0;
        Span<float> target = stackalloc float[VisemeChannels.Length];
        ShapeTargets(p.Mouth, target);
        float sum = 0;
        for (var i = 0; i < _shape.Length; i++) { _shape[i] = Ease(_shape[i], target[i], dt, ShapeRate); sum += _shape[i]; }
        if (sum > 1) for (var i = 0; i < _shape.Length; i++) _shape[i] /= sum;

        // expressions (slow, eased)
        var smileBoost = p.Mouth is Viseme.Smile or Viseme.Laugh ? 0.5f : 0f;
        _smile = Ease(_smile, Math.Clamp((float)p.Smile / 1.2f + smileBoost, 0, 1), dt, ExpressionRate);
        _brow = Ease(_brow, Math.Clamp(-(float)(p.BrowL + p.BrowR) / 6f, -1, 1), dt, ExpressionRate * 2);
        _concern = Ease(_concern, Math.Clamp((float)(p.BrowTiltL + p.BrowTiltR) / 12f + (p.Mood == Mood.Sad ? 0.5f : 0), 0, 1), dt, ExpressionRate);
        _surprise = Ease(_surprise, p.Mood == Mood.Surprised ? 1 : 0, dt, ExpressionRate * 1.5f);

        var b = Math.Clamp(p.HappyEyes ? Math.Max(blink, 0.45f) : blink, 0, 1);
        Set("headYaw", _yaw); Set("headPitch", _pitch); Set("headRoll", _roll);
        Set("breath", 0.5f + 0.5f * MathF.Sin((float)t * 1.7f) * intensity);
        Set("blink", b); Set("blinkL", b); Set("blinkR", b);
        Set("gazeX", Math.Clamp(look.Item1 / 4f + (b < 0.3f ? _saccadeX : 0), -1, 1));
        Set("gazeY", Math.Clamp(look.Item2 / 4f + (b < 0.3f ? _saccadeY : 0), -1, 1));
        Set("browRaise", _brow); Set("browConcern", _concern); Set("smile", _smile); Set("surprise", _surprise);
        Set("mouthOpen", _open); Set("jawOpen", _open);
        for (var i = 0; i < _shape.Length; i++)
            Set(VisemeChannels[i], i == 4 ? _shape[i] : _shape[i] * Math.Min(1, _open * 1.6f)); // closed m/b/p needs no opening
    }

    /// <summary>Writes every channel into a pose (names the rig doesn't define are ignored).</summary>
    public void ApplyTo(ArtisticPose pose)
    {
        for (var i = 0; i < Channels.Length; i++) pose.Set(Channels[i], _values[i]);
    }

    private void Set(string name, float v) => _values[Array.IndexOf(Channels, name)] = v;
}
