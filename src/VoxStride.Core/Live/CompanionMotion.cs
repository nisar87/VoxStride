using VoxStride.Contracts;

namespace VoxStride.Core.Live;

/// <summary>A point in the character's 240×300 drawing.</summary>
public readonly record struct Pt(double X, double Y)
{
    public static Pt Lerp(Pt a, Pt b, double k) => new(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k);
}

/// <summary>Feelings the character can show. Set from what is said, then fade back to neutral.</summary>
public enum Mood { Neutral, Happy, Laugh, Sad, Curious, Surprised, Love }

/// <summary>Finger poses (the art has one hand layer per shape).</summary>
public enum HandShape { Relaxed, Open, Thumb, Point, Fist }

/// <summary>How a character celebrates a verified result.</summary>
public enum Celebration { Satisfied, ThumbsUp, Fists, Hop }

/// <summary>
/// A character's body language: how big and how fast it moves, how much it talks with its hands, how it celebrates,
/// and what it does when idle. The same events then look different on each character.
/// </summary>
public sealed record MotionStyle(double Energy = 1.0, double Tempo = 1.0, double TalkHands = 1.0, double HeadTilt = 0,
    Celebration Celebrates = Celebration.Fists, Gesture IdleHabit = Gesture.Glance, double Smile = 0.35)
{
    public static readonly MotionStyle Default = new();
    /// <summary>0 … 1: flirtatious body language (winks, hand to heart, a blown kiss, blushing) for a character with a
    /// persona, scaled by its Conversation Style. 0 for every other character, so nothing changes for them.</summary>
    public double Flirt { get; init; }
    /// <summary>Professional style of a persona character: no hearts, heart hands or other romantic cues at all.</summary>
    public bool Reserved { get; init; }
}

/// <summary>Short body animations played on top of the current state.</summary>
public enum Gesture { None, Wave, Nod, Hop, Shrug, Celebrate, ThumbsUp, Giggle, Yawn, Stretch, Glance, HeartHands, HeadTilt, Think, Wink, BlowKiss, HandToHeart }

/// <summary>Everything the window needs to draw one frame. Angles in degrees, positions in drawing units.</summary>
public readonly record struct CompanionPose
{
    public double BodyY { get; init; }        // up/down (negative is up)
    public double BodyLean { get; init; }     // degrees, around the feet
    public double Squash { get; init; }       // 1 = normal, below 1 squashed, above 1 stretched
    public double HeadTilt { get; init; }
    public double HeadNod { get; init; }      // head moves down by this much
    public double BrowL { get; init; }        // negative raises
    public double BrowR { get; init; }
    public Pt? Look { get; init; }            // where the pupils look (−4..4); null = follow the mouse
    public double Lid { get; init; }          // 1 open, 0 closed (blinking is added by the window)
    public bool HappyEyes { get; init; }      // ^ ^ eyes
    public double Smile { get; init; }        // −1 frown … 0 neutral … 1.5 big smile
    public double Blush { get; init; }        // 0..1
    public double WinkL { get; init; }        // 0..1: the character's left eye closes (a wink), on top of blinking
    public double WinkR { get; init; }
    public double ShoulderL { get; init; }    // arm angles (two-joint, solved from hand targets)
    public double ElbowL { get; init; }
    public double ShoulderR { get; init; }
    public double ElbowR { get; init; }
    public HandShape HandL { get; init; }
    public HandShape HandR { get; init; }
    public bool ThumbR => HandR == HandShape.Thumb; // thumb up on the right hand
    public Viseme Mouth { get; init; }        // mouth shape
    public double MouthOpen { get; init; }    // 0..1, how far an open shape opens (from the real voice level)
    public double HairSway { get; init; }     // degrees: hair follows head movement with a little lag
    public double BrowTiltL { get; init; }    // degrees: positive lifts the inner end (worried, sad)
    public double BrowTiltR { get; init; }
    public string? Fx { get; init; }          // "hearts", "sparkles", "question" or null
    public double FxProgress { get; init; }   // 0..1 for rising effects
    public Gesture Gesture { get; init; }
    public Mood Mood { get; init; }
    /// <summary>The conversation state this pose was made for (drives blink rate, gaze and breathing in the 2.5D motion).</summary>
    public CompanionState State { get; init; }
    /// <summary>Phonetic class of the voice playing (Unknown when not measured).</summary>
    public VoiceShape Shape { get; init; }
}

/// <summary>
/// Decides how the companion character moves: gestures (wave, nod, shrug, celebrate…), moods read from what is said,
/// active-listening nods while the user talks, talking hands, idle life and sleep. Pure logic driven by the time and by
/// events, so it is the same on screen, in the self-test and in unit tests. The window only draws the pose.
/// </summary>
public sealed class CompanionMotion
{
    // drawing geometry (see CompanionWindow.xaml)
    public static readonly Pt ShoulderLeft = new(74, 222), ShoulderRight = new(166, 222);
    public const double UpperArm = 34, Forearm = 32;
    private static readonly Pt RestL = new(79, 287), RestR = new(161, 287); // arms hang almost straight, hands just in front of the body (an outward elbow read as hands on hips)

    private readonly Random _rng;
    private CompanionState _state = CompanionState.Off;
    private double _stateSince;
    private Gesture _gesture = Gesture.None;
    private double _gestureSize = 1;
    private double _gestureStart, _gestureEnd;
    private Mood _mood = Mood.Neutral;
    private double _moodUntil;
    private string? _fx;
    private double _fxStart, _fxEnd;
    private double _nextIdle = 12;
    private readonly List<string> _idleHistory = [];     // newest last; the picker never repeats one of the last two
    /// <summary>The idle behaviours chosen so far (newest last, at most 16): for tests and diagnostics.</summary>
    public IReadOnlyList<string> IdleHistory => _idleHistory;
    private double _lastUserActivity;
    private double _heardSince = -1, _lastLoud = -1, _lastNod = -10;
    private double _typingUntil = -1;
    private Pt _handL = RestL, _handR = RestR;
    private Pt _velL, _velR;                              // hand springs: a little overshoot, then settle (follow-through)
    private double _sway, _swayVel, _lastTilt;            // hair spring
    private double _prevVoice;
    private double _last = -1;
    private bool _greetedThisTurn;

    public CompanionMotion(int seed = 7) => _rng = new Random(seed);

    /// <summary>The current character's body language (set when the character changes).</summary>
    public MotionStyle Style { get; set; } = MotionStyle.Default;
    /// <summary>Reduced motion (accessibility): no idle gestures or floating effects, gentler movement.</summary>
    public bool ReducedMotion { get; set; }
    private int _celebrations;

    public Gesture CurrentGesture(double t) => t < _gestureEnd ? _gesture : Gesture.None;
    public Mood CurrentMood(double t) => t < _moodUntil ? _mood : Mood.Neutral;

    /// <summary>True while something moves, so the window draws smoothly; false when the character is at rest.</summary>
    public bool IsAnimating(double t) => t < _gestureEnd || t < _fxEnd || t < _typingUntil || t < _moodUntil
        || _state is CompanionState.Hearing or CompanionState.Speaking or CompanionState.Thinking or CompanionState.Working or CompanionState.AwaitingYes
        || Distance(_handL, RestL) > 0.5 || Distance(_handR, RestR) > 0.5 || Math.Abs(_sway) > 0.05;

    // ---------------- events ----------------

    public void OnState(CompanionState s, double t)
    {
        if (s == _state) return;
        var was = _state;
        _state = s; _stateSince = t;
        _lastUserActivity = t;
        // a state change wins at once: stop a gesture that no longer fits (e.g. a celebration when an error arrives)
        if (CurrentGesture(t) is var g && g != Gesture.None && GesturePolicy.StopsOnEnter(g, s)) _gestureEnd = t;
        if (was is CompanionState.Connecting or CompanionState.Off or CompanionState.Error && s == CompanionState.Listening) Play(Gesture.Wave, t, 1.8, force: true); // hello!
        if (s == CompanionState.Hearing) { _heardSince = t; _greetedThisTurn = false; }
        if (s == CompanionState.Error) SetMood(Mood.Sad, t, 4);
    }

    /// <summary>What the user said (or typed).</summary>
    /// <param name="text">The new part of what the user said (captions arrive in pieces).</param>
    public void OnUserText(string text, double t)
    {
        _lastUserActivity = t;
        if (Style.Flirt > 0 && Compliment(text)) { ReactToCompliment(t); return; }
        switch (Classify(text))
        {
            case Mood.Love when Style.Reserved: SetMood(Mood.Happy, t, 2.5); break;   // Professional: a friendly smile, nothing romantic
            case Mood.Love: SetMood(Mood.Love, t, 3.5); Effect("hearts", t, 2.2); if (CurrentGesture(t) == Gesture.None) Play(Gesture.HeartHands, t, 1.6); break;
            case Mood.Laugh: SetMood(Mood.Laugh, t, 2.5); Play(Gesture.Giggle, t, 1.2); break;
            case Mood.Sad: SetMood(Mood.Sad, t, 3); break; // sympathy
            case Mood.Happy when !_greetedThisTurn && Greeting(text): _greetedThisTurn = true; Play(Gesture.Wave, t, 1.6); break;
        }
    }

    /// <summary>What the companion is saying. Its words set the mood and gestures, like a person talking.</summary>
    /// <param name="text">The new part of the reply (captions arrive in pieces).</param>
    /// <param name="turnStart">True for the first piece of a reply (a greeting only counts at the start).</param>
    public void OnAssistantText(string text, bool turnStart, double t)
    {
        var mood = Classify(text);
        if (mood == Mood.Love && Style.Reserved) mood = Mood.Happy;
        if (mood != Mood.Neutral) SetMood(mood, t, mood == Mood.Laugh ? 2.2 : 3.5);
        if (turnStart && !_greetedThisTurn && (Greeting(text) || Style.Flirt > 0 && Goodbye(text)) && CurrentGesture(t) is Gesture.None or Gesture.Nod)
        {
            _greetedThisTurn = true;
            // a warm goodbye from a Bold character may end with a blown kiss (rare: long cooldown); otherwise an elegant wave
            if (Style.Flirt >= 0.9 && Goodbye(text) && Chance(0.5)) { Play(Gesture.BlowKiss, t, 1.9); Effect("hearts", t, 1.8); }
            else Play(Gesture.Wave, t, 1.6);
        }
        else if (Style.Flirt > 0 && turnStart && Affectionate(text) && CurrentGesture(t) is Gesture.None or Gesture.Nod && Chance(0.25 + 0.45 * Style.Flirt))
            Play(Gesture.Wink, t, 0.9);                                       // "darling", "handsome": now and then a playful wink
        else if (mood == Mood.Laugh && CurrentGesture(t) == Gesture.None) Play(Gesture.Giggle, t, 1.2);
        else if (mood == Mood.Love) Effect("hearts", t, 2.2);
        else if (IsCelebration(text) && CurrentGesture(t) == Gesture.None) { Play(Gesture.ThumbsUp, t, 1.4); Effect("sparkles", t, 1.4); }
        else if (mood == Mood.Sad && Apology(text) && CurrentGesture(t) == Gesture.None) Play(Gesture.Shrug, t, 1.3);
    }

    public void OnToolStarted(double t) => _typingUntil = t + 30;

    /// <summary>A tool finished. A change that worked is celebrated; a look-up gets a small nod; a failure a shrug.</summary>
    public void OnToolFinished(bool ok, bool changedSomething, double t)
    {
        _typingUntil = -1;
        if (ok && !changedSomething) { Play(Gesture.Nod, t, 0.7); return; }
        if (ok && Style.Flirt >= 0.6 && _celebrations % 3 == 2 && Chance(0.6))
        { _celebrations++; Play(Gesture.Wink, t, 0.9); SetMood(Mood.Happy, t, 3); Effect("sparkles", t, 1.2); return; }   // "impressed yet?"
        if (ok)
        {
            // vary it: mostly the character's own way, sometimes a quieter satisfied smile, never the same twice in a row
            var kind = (_celebrations++ % 3) switch { 0 => Style.Celebrates, 1 => Celebration.Satisfied, _ => Style.Celebrates == Celebration.ThumbsUp ? Celebration.Fists : Celebration.ThumbsUp };
            switch (kind)
            {
                case Celebration.Satisfied: Play(Gesture.Nod, t, 0.8); SetMood(Mood.Happy, t, 3); return;
                case Celebration.ThumbsUp: Play(Gesture.ThumbsUp, t, 1.4); Effect("sparkles", t, 1.2); SetMood(Mood.Happy, t, 3); return;
                case Celebration.Hop: Play(Gesture.Hop, t, 0.8); Effect("sparkles", t, 1.2); SetMood(Mood.Happy, t, 3); return;
            }
        }
        if (ok) { Play(Gesture.Celebrate, t, 1.4); Effect("sparkles", t, 1.4); SetMood(Mood.Happy, t, 3); }
        else { Play(Gesture.Shrug, t, 1.3); SetMood(Mood.Sad, t, 2.5); }
    }

    /// <summary>Preview only (Companion Studio): show the sleeping pose straight away.</summary>
    public void SleepNow(double t) { _state = CompanionState.Off; _stateSince = t - 61; _gestureEnd = 0; }

    /// <summary>The user clicked the character (without dragging it).</summary>
    public void OnPoke(double t)
    {
        _lastUserActivity = t; Play(Gesture.Giggle, t, 1.0); SetMood(Mood.Laugh, t, 1.6);
        if (!Style.Reserved) Effect("hearts", t, 1.4);
    }

    /// <summary>A compliment to a persona character: a charming smile, a gentle tilt and a blush; a flirtier style may add a
    /// hand to the heart or a wink (cooldowns and the expressive budget keep it from repeating).</summary>
    private void ReactToCompliment(double t)
    {
        if (Style.Reserved) { SetMood(Mood.Happy, t, 2.5); Play(Gesture.Nod, t, 0.7); return; }
        SetMood(Mood.Love, t, 3.5);
        var roll = _rng.NextDouble();
        var g = Style.Flirt >= 0.6 && roll < 0.35 ? Gesture.HandToHeart : Style.Flirt >= 0.6 && roll < 0.6 ? Gesture.Wink : Gesture.HeadTilt;
        if (g == Gesture.HeadTilt) _tiltSide = _rng.NextDouble() < 0.5 ? -1 : 1;
        if (CurrentGesture(t) is Gesture.None or Gesture.Nod) Play(g, t, g == Gesture.HandToHeart ? 1.8 : g == Gesture.Wink ? 0.9 : 1.6);
        if (Style.Flirt >= 0.6) Effect("hearts", t, 1.6);
    }

    private bool Chance(double p) => _rng.NextDouble() < Math.Clamp(p, 0, 1);

    public void OnUserTyping(double t) => _lastUserActivity = t;

    // ---------------- frame ----------------

    /// <summary>The pose for time <paramref name="t"/> (seconds). <paramref name="voice"/>: the companion's own voice level; <paramref name="mic"/>: the user's.</summary>
    public CompanionPose Update(double t, double voice, double mic) => Update(t, voice, mic, 0.3);

    /// <param name="brightness">Brightness of the voice playing right now (see <see cref="LipSync"/>): chooses the mouth shape.</param>
    public CompanionPose Update(double t, double voice, double mic, double brightness) => Update(t, voice, mic, brightness, VoiceShape.Unknown);

    /// <param name="shape">Phonetic class of the voice (see <see cref="SpeechShapes"/>); Unknown falls back to brightness.</param>
    public CompanionPose Update(double t, double voice, double mic, double brightness, VoiceShape shape)
    {
        var dt = _last < 0 ? 0.04 : Math.Clamp(t - _last, 0, 0.25);
        _last = t;
        var g = CurrentGesture(t);
        var gp = g == Gesture.None ? 0 : Math.Clamp((t - _gestureStart) / Math.Max(0.01, _gestureEnd - _gestureStart), 0, 1);
        var mood = CurrentMood(t);

        // active listening: a small nod when the user pauses after a stretch of speech
        if (_state == CompanionState.Hearing)
        {
            if (mic > 0.05) _lastLoud = t;
            if (_lastLoud > 0 && t - _lastLoud is > 0.25 and < 0.6 && t - _heardSince > 1.2 && t - _lastNod > 2.2 && g == Gesture.None)
            { Play(Gesture.Nod, t, 0.7); _lastNod = t; g = Gesture.Nod; gp = 0; }
        }

        // idle life: now and then glance, stretch or yawn; fall asleep when switched off for a while
        var asleep = _state is CompanionState.Off && t - _stateSince > 60;
        if (_state is CompanionState.Listening && !ReducedMotion && g == Gesture.None && t >= _nextIdle) // only while a conversation is on: when off it rests (and the CPU too)
        {
            PlayIdle(t, t - _lastUserActivity);
            _nextIdle = t + 9 + _rng.NextDouble() * 12;
            g = CurrentGesture(t); gp = 0;
        }

        double bodyY = 0, lean = 0, squash = 1, tilt = Style.HeadTilt, nod = 0, browL = 0, browR = 0, lid = 1, smile = Style.Smile, blush = 0;
        Pt? look = null;
        var happyEyes = false; var thumb = false; double winkL = 0, winkR = 0;
        HandShape shapeL = HandShape.Relaxed, shapeR = HandShape.Relaxed;
        double browTiltL = 0, browTiltR = 0;
        var targetL = RestL; var targetR = RestR;

        // ---- the state sets the base posture ----
        switch (_state)
        {
            case CompanionState.Hearing:
                tilt = -5; browL = browR = -3; lean = -2; smile = 0.45;
                break;
            case CompanionState.Thinking:
                tilt = 5; browR = -4; look = new Pt(2, -3.5); smile = 0.1;
                targetR = new Pt(176, 194); shapeR = HandShape.Point; // a raised finger: "let me think"
                break;
            case CompanionState.Working:
                tilt = 3; look = new Pt(0, 3.5); smile = 0.2;
                var k = Math.Sin(t * 15);
                targetL = new Pt(102, 262 + 3 * k); targetR = new Pt(138, 262 - 3 * k); // typing
                break;
            case CompanionState.AwaitingYes:
                tilt = -7; browL = browR = -4; smile = 0.3;
                targetL = new Pt(112, 250); targetR = new Pt(128, 250); // hands together, asking
                break;
            case CompanionState.Speaking:
                tilt = Math.Sin(t * 2.3) * 2.5;
                nod = voice * 2.2;                      // small head bob on the voice
                smile = 0.45;
                // talking hands: a slow, natural sweep that grows with the voice
                var a = (0.35 + Math.Min(1, voice * 2.2)) * Style.TalkHands;
                targetR = new Pt(184 + 12 * a * Smooth(t * 0.9, 1), 246 + 14 * a * Smooth(t * 1.1, 2));
                if (Smooth(t * 0.35, 5) > 0.2) targetL = new Pt(58 - 10 * a * Smooth(t * 0.8, 3), 250 + 12 * a * Smooth(t * 1.2, 4));
                if (a > 0.7) shapeR = HandShape.Open;                // an open, explaining hand on emphasis
                browL += -voice * 2.5; browR += -voice * 2.5;       // brows lift on emphasis
                break;
            case CompanionState.Error:
                smile = -0.5; browL = browR = 2;
                break;
            case CompanionState.Connecting or CompanionState.Reconnecting:
                look = new Pt(3 * Math.Sin(t * 2), -2);
                break;
        }
        // resting after a long quiet time: relaxed posture, eyes gently closed, no floating symbols (owner decision 2026-12-03)
        if (asleep) { lid = 0; tilt = 8; nod = 4; smile = 0.15; }

        // ---- the mood colours the face ----
        switch (mood)
        {
            case Mood.Happy: smile = Math.Max(smile, 1.0); blush = 0.4; break;
            case Mood.Laugh: smile = 1.4; happyEyes = true; blush = 0.6; break;
            case Mood.Love: smile = 1.2; happyEyes = true; blush = 1.0; break;
            case Mood.Sad: smile = -0.6; browL = 1.5; browR = 1.5; browTiltL = 9; browTiltR = 9; tilt -= 3; break;
            case Mood.Curious: tilt = -9; browR = -5; break;
            case Mood.Surprised: browL = browR = -6; lid = 1.15; smile = 0.1; break;
        }

        // ---- gestures on top ----
        var env = Math.Sin(Math.PI * gp) * Math.Clamp(Style.Energy, 0.5, 1.4) * _gestureSize; // 0 → 1 → 0 over the gesture, sized by the character's energy (and varied per play)
        env = Math.Min(env, 1.2);
        switch (g)
        {
            case Gesture.Wave:
                targetR = new Pt(192 + 7 * Math.Sin(t * 13), 166);
                targetR = Pt.Lerp(targetR, RestR, 1 - Math.Min(1, env * 2.2));
                smile = Math.Max(smile, 1.0); browL = browR = -2; tilt = -4; shapeR = HandShape.Open;
                break;
            case Gesture.Nod:
                nod = Math.Max(nod, 4.5 * Math.Sin(Math.PI * Math.Min(1, gp * 2)) * (gp < 0.5 ? 1 : 0.5));
                break;
            case Gesture.Hop:
                bodyY = -14 * env; squash = gp < 0.15 ? 1 - gp * 0.6 : 1 + 0.05 * env;
                break;
            case Gesture.Shrug:
                targetL = Pt.Lerp(RestL, new Pt(42, 232), env); targetR = Pt.Lerp(RestR, new Pt(198, 232), env);
                browL = browR = -4 * env; tilt = 6 * env; smile = Math.Min(smile, 0.1); shapeL = shapeR = HandShape.Open;
                browTiltL = browTiltR = 6 * env;
                break;
            case Gesture.Celebrate:
                targetL = Pt.Lerp(RestL, new Pt(48, 166), env); targetR = Pt.Lerp(RestR, new Pt(192, 166), env);
                bodyY = -10 * Math.Abs(Math.Sin(Math.PI * gp * 2)); smile = 1.4; happyEyes = env > 0.4;
                shapeL = shapeR = env > 0.3 ? HandShape.Fist : HandShape.Relaxed; // little victory fists
                break;
            case Gesture.ThumbsUp:
                targetR = Pt.Lerp(RestR, new Pt(190, 204), env); thumb = env > 0.5; targetL = RestL; smile = Math.Max(smile, 1.1);
                if (thumb) shapeR = HandShape.Thumb;
                break;
            case Gesture.Giggle:
                lean = 4 * Math.Sin(t * 22) * env; bodyY = -2 * env; happyEyes = true; smile = 1.4; blush = Math.Max(blush, 0.7);
                targetL = Pt.Lerp(RestL, new Pt(110, 238), env); targetR = Pt.Lerp(RestR, new Pt(130, 238), env);
                break;
            case Gesture.HeartHands:
                targetL = Pt.Lerp(RestL, new Pt(110, 232), env); targetR = Pt.Lerp(RestR, new Pt(130, 232), env); happyEyes = true; smile = 1.3;
                shapeL = shapeR = HandShape.Open;
                break;
            case Gesture.Yawn:
                lid = 1 - 0.8 * env; smile = -0.2; tilt = -6 * env;
                targetR = Pt.Lerp(RestR, new Pt(128, 174), env); shapeR = HandShape.Open; // hand to the mouth
                break;
            case Gesture.Stretch:
                targetL = Pt.Lerp(RestL, new Pt(62, 160), env); targetR = Pt.Lerp(RestR, new Pt(178, 160), env); bodyY = -4 * env; lid = 1 - 0.5 * env;
                shapeL = shapeR = HandShape.Fist;
                break;
            case Gesture.Glance:
                look = new Pt((gp < 0.5 ? -3.5 : 3.5) * env * 1.6, -1);
                tilt = (gp < 0.5 ? -5 : 5) * env;
                break;
            case Gesture.HeadTilt:                                                       // a curious, friendly tilt to one side
                tilt = _tiltSide * 17 * env; lean = _tiltSide * 1.5 * env; browL = browR = -2.5 * env; smile = Math.Max(smile, 0.5);
                look = new Pt(_tiltSide * 1.2 * env, -0.5);
                break;
            case Gesture.Wink:                                                           // a quick, playful wink with a smile and a little tilt
            {
                var shut = Math.Clamp(1 - Math.Abs(gp - 0.45) / 0.3, 0, 1);
                if (_winkSide < 0) winkL = shut; else winkR = shut;
                tilt = _winkSide * 6 * env; smile = Math.Max(smile, 1.0); browL = _winkSide < 0 ? 1.5 * shut : -2 * env; browR = _winkSide > 0 ? 1.5 * shut : -2 * env;
                blush = Math.Max(blush, 0.35 * Style.Flirt);
                break;
            }
            case Gesture.BlowKiss:                                                       // fingertips to the lips, then sent toward the user
                targetR = gp < 0.5 ? Pt.Lerp(RestR, new Pt(126, 176), Math.Min(1, gp * 3)) : Pt.Lerp(new Pt(126, 176), new Pt(196, 196), Math.Min(1, (gp - 0.5) * 2.5));
                if (gp > 0.85) targetR = Pt.Lerp(targetR, RestR, (gp - 0.85) / 0.15);
                shapeR = HandShape.Open; smile = Math.Max(smile, 0.9); tilt = -5 * env; blush = Math.Max(blush, 0.6 * Style.Flirt);
                if (gp is > 0.45 and < 0.75) winkR = Math.Sin(Math.PI * (gp - 0.45) / 0.3);
                break;
            case Gesture.HandToHeart:                                                    // a touched hand over the heart, soft eyes
                targetR = Pt.Lerp(RestR, new Pt(132, 236), Math.Min(1, env * 1.6)); shapeR = HandShape.Open;
                tilt = 7 * env; lid = 1 - 0.2 * env; smile = Math.Max(smile, 1.1); blush = Math.Max(blush, 0.8 * Style.Flirt); browTiltL = browTiltR = 3 * env;
                break;
            case Gesture.Think:                                                          // hand to the chin, eyes up and aside
                targetR = Pt.Lerp(RestR, new Pt(128, 176), env); shapeR = HandShape.Relaxed;
                targetL = Pt.Lerp(RestL, new Pt(112, 236), env * 0.8);                  // the other arm across the waist
                tilt = 5 * env; look = new Pt(2.5 * env, -3 * env); browL = -3 * env; smile = Math.Min(smile, 0.3);
                break;
        }

        // gentle breathing (only while something is happening, so the CPU rests when the character does)
        if (IsAnimating(t)) bodyY += Math.Sin(t * 2 * Math.PI / 3.6) * 1.8;

        // hands move on springs: they lead, overshoot a touch and settle (follow-through), never snap
        (_handL, _velL) = Spring(_handL, _velL, targetL, dt);
        (_handR, _velR) = Spring(_handR, _velR, targetR, dt);

        // hair follows the head with a little lag and bounce (secondary motion)
        var tiltSpeed = dt > 0 ? (tilt - _lastTilt) / dt : 0;
        _lastTilt = tilt;
        var swayTarget = Math.Clamp(-tiltSpeed * 0.12 - lean * 0.6, -7, 7);
        var swaySteps = Math.Max(1, (int)Math.Ceiling(dt / 0.02)); // small steps: stable on slow frames
        for (var i = 0; i < swaySteps; i++)
        {
            _swayVel += ((swayTarget - _sway) * 90 - _swayVel * 9) * (dt / swaySteps);
            _sway += _swayVel * (dt / swaySteps);
        }
        _sway = Math.Clamp(_sway, -9, 9);
        if (Math.Abs(_sway) < 0.05 && Math.Abs(_swayVel) < 0.05) { _sway = 0; _swayVel = 0; }

        // the mouth: the real voice picks the shape while talking, the mood when not
        Viseme mouth;
        var talking = voice > 0.02 || _state == CompanionState.Speaking && voice > 0;
        if (g == Gesture.Yawn && lid < 0.6) mouth = Viseme.Yawn;
        else if (g == Gesture.BlowKiss && gp is > 0.2 and < 0.6 && !talking) mouth = Viseme.O;   // a small pucker
        else if (talking) mouth = mood == Mood.Laugh && voice > 0.15 ? Viseme.Laugh
            : shape == VoiceShape.Unknown ? LipSync.Choose(voice, brightness, _prevVoice, smile) : LipSync.FromShape(shape, voice, _prevVoice, smile);
        else if (happyEyes && smile >= 1.3) mouth = Viseme.Laugh;
        else if (mood == Mood.Surprised) mouth = Viseme.O;
        else if (smile < -0.2) mouth = Viseme.Sad;
        else if (smile >= 1.25) mouth = Viseme.Big;
        else if (smile >= 0.8) mouth = Viseme.Smile;
        else mouth = Viseme.Rest;
        _prevVoice = voice;
        var (sl, el) = SolveArm(ShoulderLeft, _handL, elbowOut: -1);
        var (sr, er) = SolveArm(ShoulderRight, _handR, elbowOut: +1);

        string? fx = null; double fxp = 0;
        if (ReducedMotion && _fx is "hearts" or "sparkles") _fxEnd = 0; // no floating effects
        if (_fx is not null && t >= _fxStart && t < _fxEnd)
        {
            fx = _fx;
            fxp = _fxEnd == double.MaxValue ? (t - _fxStart) % 3.0 / 3.0 : Math.Clamp((t - _fxStart) / (_fxEnd - _fxStart), 0, 1);
        }
        if (fx is null && _state == CompanionState.AwaitingYes) { fx = "question"; fxp = (t - _stateSince) % 2.0 / 2.0; }

        return new CompanionPose
        {
            BodyY = Round(bodyY), BodyLean = Round(lean), Squash = Math.Round(squash, 3), HeadTilt = Round(tilt), HeadNod = Round(nod),
            BrowL = Round(browL), BrowR = Round(browR), Look = look, Lid = Math.Round(lid, 2), HappyEyes = happyEyes, Smile = Math.Round(smile, 2),
            Blush = Math.Round(blush, 2), WinkL = Math.Round(winkL, 2), WinkR = Math.Round(winkR, 2), ShoulderL = Round(sl), ElbowL = Round(el), ShoulderR = Round(sr), ElbowR = Round(er),
            HandL = shapeL, HandR = shapeR, Mouth = mouth, MouthOpen = Math.Round(Math.Clamp(voice * 1.7, 0, 1), 2),
            HairSway = Round(_sway), BrowTiltL = Round(browTiltL), BrowTiltR = Round(browTiltR),
            Fx = fx, FxProgress = Math.Round(fxp, 3), Gesture = g, Mood = mood, State = _state, Shape = shape,
        };
    }

    // ---------------- helpers ----------------

    private void Play(Gesture g, double t, double seconds, bool force = false)
    {
        if (!Policy.Allow(g, CurrentGesture(t), _state, t, force)) return;
        Policy.Started(g, t);
        // never the same twice: each play is a little faster or slower and bigger or smaller (±15 %)
        _gestureSize = 0.85 + 0.3 * _rng.NextDouble();
        var speed = 0.87 + 0.26 * _rng.NextDouble();
        if (g == Gesture.Wink) _winkSide = _rng.NextDouble() < 0.5 ? -1 : 1;   // left or right, never always the same eye
        _gesture = g; _gestureStart = t; _gestureEnd = t + seconds / Math.Clamp(Style.Tempo, 0.6, 1.6) / speed;
    }

    /// <summary>An idle gesture chosen by the desktop behaviour for an Interactive 3D character that is not in a conversation
    /// (wave, stretch, look around, head tilt, celebrate, think). The usual policy applies: cooldowns, the expressive budget,
    /// never the same idle habit twice running, nothing with reduced motion. True when it started.</summary>
    public bool PerformIdle(Gesture g, double t) => PerformIdle(g, t, force: false);

    /// <param name="force">QA scripts only: ignore cooldowns and the expressive budget (Professional still refuses romantic cues).</param>
    public bool PerformIdle(Gesture g, double t, bool force)
    {
        if (ReducedMotion || g == Gesture.None) return false;
        var seconds = g switch
        {
            Gesture.Wave => 1.8, Gesture.Stretch => 2.2, Gesture.Glance => 2.4, Gesture.HeadTilt => 1.8, Gesture.Think => 3.2,
            Gesture.Celebrate => 1.4, Gesture.Wink => 0.9, Gesture.BlowKiss => 1.9, Gesture.HandToHeart => 1.8, _ => 1.6,
        };
        var end = _gestureEnd;
        if (g == Gesture.HeadTilt) _tiltSide = _rng.NextDouble() < 0.5 ? -1 : 1;
        if (Style.Reserved && g is Gesture.Wink or Gesture.BlowKiss or Gesture.HandToHeart or Gesture.HeartHands) return false;
        Play(g, t, seconds, force);
        return _gestureEnd != end;
    }
    private double _tiltSide = 1;
    private double _winkSide = 1;

    /// <summary>Gesture priorities, cooldowns and state rules (see <see cref="GesturePolicy"/>).</summary>
    public GesturePolicy Policy { get; } = new();
    /// <summary>One idle behaviour, weighted, never one of the last two (so nothing visibly loops). Face-only behaviours (a soft
    /// smile, a curious tilt) need no arm art, so every character and every mode gets variety.</summary>
    private void PlayIdle(double t, double quiet)
    {
        var habit = Style.IdleHabit;
        (string Name, double Weight)[] options =
        [
            ("habit", 0.22), ("glance", 0.18), ("stretch", 0.14), ("nod", 0.10), ("smile", 0.18), ("curious", 0.18),
            ("yawn", quiet > 90 ? 0.30 : 0),
        ];
        var recent = _idleHistory.Skip(Math.Max(0, _idleHistory.Count - 2)).ToHashSet();
        var allowed = options.Where(o => o.Weight > 0 && !recent.Contains(o.Name) && !(o.Name == "habit" && recent.Contains(HabitName(habit)))).ToArray();
        var pick = _rng.NextDouble() * allowed.Sum(o => o.Weight); var name = allowed[^1].Name;
        foreach (var o in allowed) { if ((pick -= o.Weight) <= 0) { name = o.Name; break; } }
        switch (name)
        {
            case "habit": Play(habit, t, habit == Gesture.Stretch ? 1.8 : 1.6); name = HabitName(habit); break;   // the character's own habit
            case "glance": Play(Gesture.Glance, t, 1.6); break;
            case "stretch": Play(Gesture.Stretch, t, 1.8); break;
            case "nod": Play(Gesture.Nod, t, 0.6); break;
            case "yawn": Play(Gesture.Yawn, t, 2.2); break;
            case "smile": SetMood(Mood.Happy, t, 2.2 + _rng.NextDouble()); break;                                   // a quiet, content smile
            case "curious": SetMood(Mood.Curious, t, 1.6 + _rng.NextDouble()); break;                               // a small thoughtful tilt
        }
        _idleHistory.Add(name);
        if (_idleHistory.Count > 16) _idleHistory.RemoveAt(0);
    }

    private static string HabitName(Gesture g) => g switch { Gesture.Glance => "glance", Gesture.Stretch => "stretch", Gesture.Nod => "nod", Gesture.Yawn => "yawn", _ => "habit" };

    private void SetMood(Mood m, double t, double seconds) { _mood = m; _moodUntil = t + seconds; }
    private void Effect(string fx, double t, double seconds) { if (Style.Reserved && fx == "hearts") return; _fx = fx; _fxStart = t; _fxEnd = t + seconds; }

    private static double Round(double v) => Math.Round(v, 1);
    private static double Distance(Pt a, Pt b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    /// <summary>A slightly under-damped spring (about 10 % overshoot), settling in roughly half a second.</summary>
    private static (Pt Pos, Pt Vel) Spring(Pt pos, Pt vel, Pt target, double dt)
    {
        const double k = 160, c = 18;
        if (Distance(pos, target) < 0.3 && Math.Abs(vel.X) + Math.Abs(vel.Y) < 0.5) return (target, default);
        var steps = Math.Max(1, (int)Math.Ceiling(dt / 0.02)); // small steps keep the spring stable on slow frames
        var h = dt / steps;
        for (var i = 0; i < steps; i++)
        {
            vel = new Pt(vel.X + ((target.X - pos.X) * k - vel.X * c) * h, vel.Y + ((target.Y - pos.Y) * k - vel.Y * c) * h);
            pos = new Pt(pos.X + vel.X * h, pos.Y + vel.Y * h);
        }
        return (pos, vel);
    }

    /// <summary>A smooth wobble between −1 and 1 (two sines, so it doesn't look mechanical).</summary>
    private static double Smooth(double x, int seed) => 0.6 * Math.Sin(x * 2.1 + seed * 1.7) + 0.4 * Math.Sin(x * 3.3 + seed * 0.9);

    /// <summary>
    /// Two-joint arm: the shoulder and elbow angles (WPF RotateTransform degrees, 0 = hanging straight down, positive =
    /// clockwise) that put the hand on <paramref name="hand"/>. The elbow bends outwards (<paramref name="elbowOut"/> −1 left, +1 right).
    /// </summary>
    public static (double Shoulder, double Elbow) SolveArm(Pt shoulder, Pt hand, int elbowOut)
    {
        var dx = hand.X - shoulder.X; var dy = hand.Y - shoulder.Y;
        var d = Math.Clamp(Math.Sqrt(dx * dx + dy * dy), Math.Abs(UpperArm - Forearm) + 0.5, UpperArm + Forearm - 0.01);
        var toHand = Math.Atan2(-dx, dy);                                                 // angle that points "down" at the hand
        var inner = Math.Acos(Math.Clamp((UpperArm * UpperArm + d * d - Forearm * Forearm) / (2 * UpperArm * d), -1, 1));
        double best = 0, bestScore = double.NegativeInfinity, bestElbow = 0;
        foreach (var sign in new[] { -1, 1 })
        {
            var upper = toHand + sign * inner;
            var ex = shoulder.X - Math.Sin(upper) * UpperArm; var ey = shoulder.Y + Math.Cos(upper) * UpperArm;
            var score = (ex - shoulder.X) * elbowOut + ey * 0.01; // prefer the elbow outwards (and a bit lower)
            if (score > bestScore)
            {
                bestScore = score; best = upper;
                bestElbow = Math.Atan2(-(hand.X - ex), hand.Y - ey) - upper;
            }
        }
        static double Deg(double r) { var a = r * 180 / Math.PI; while (a > 180) a -= 360; while (a < -180) a += 360; return a; }
        return (Deg(best), Deg(bestElbow));
    }

    /// <summary>Where the hand ends up for the given angles (used by tests to check <see cref="SolveArm"/>).</summary>
    public static Pt HandAt(Pt shoulder, double shoulderDeg, double elbowDeg)
    {
        var u = shoulderDeg * Math.PI / 180; var f = (shoulderDeg + elbowDeg) * Math.PI / 180;
        var ex = shoulder.X - Math.Sin(u) * UpperArm; var ey = shoulder.Y + Math.Cos(u) * UpperArm;
        return new Pt(ex - Math.Sin(f) * Forearm, ey + Math.Cos(f) * Forearm);
    }

    private static readonly string[] LoveWords = ["love you", "i love", "you're the best", "you are the best", "you're amazing", "you are amazing", "thank you so much", "thanks a lot", "so sweet", "shukriya", "shukria", "bohat shukriya", "mashallah", "jazakallah", "great job", "well done", "awesome job", "❤", "😍", "🥰"];
    private static readonly string[] LaughWords = ["haha", "hehe", "lol", "lmao", "😂", "🤣", "that's funny", "so funny", "hilarious", "funny"];
    private static readonly string[] SadWords = ["sorry", "unfortunately", "i can't", "i cannot", "i couldn't", "couldn't", "sad", "bad news", "failed", "didn't work", "not able", "afsos", "😢", "😞"];
    private static readonly string[] HappyWords = ["great", "awesome", "wonderful", "fantastic", "amazing", "nice", "glad", "happy", "love", "perfect", "excellent", "yay", "cool", "good to hear", "brilliant", "wah", "zabardast", "😊", "😄", "🙂", "🎉"];
    private static readonly string[] SurpriseWords = ["wow", "whoa", "oh!", "really?", "no way", "omg", "😮", "😲"];

    /// <summary>A rough feeling for a sentence, from common words in English and Roman Urdu.</summary>
    public static Mood Classify(string text)
    {
        var s = " " + text.ToLowerInvariant().Replace('’', '\'') + " ";
        if (LoveWords.Any(s.Contains)) return Mood.Love;
        if (LaughWords.Any(s.Contains)) return Mood.Laugh;
        if (SadWords.Any(s.Contains)) return Mood.Sad;
        if (SurpriseWords.Any(s.Contains)) return Mood.Surprised;
        if (HappyWords.Any(w => s.Contains(w, StringComparison.Ordinal)) || s.TrimEnd().EndsWith('!') || Greeting(text)) return Mood.Happy;
        if (s.TrimEnd().EndsWith('?')) return Mood.Curious;
        return Mood.Neutral;
    }

    public static bool Greeting(string text)
    {
        var s = text.TrimStart().ToLowerInvariant();
        string[] hello = ["hello", "hi ", "hi!", "hi,", "hi.", "hey", "good morning", "good afternoon", "good evening", "assalam", "salam", "aoa", "welcome back", "bye", "goodbye", "see you", "good night", "allah hafiz", "khuda hafiz"];
        return hello.Any(h => s.StartsWith(h, StringComparison.Ordinal)) || s == "hi";
    }

    private static bool IsCelebration(string text)
    {
        var s = text.ToLowerInvariant();
        string[] done = ["done", "all set", "i've created", "i created", "i have created", "i've made", "here you go", "finished", "it's ready", "is ready", "saved", "i've moved", "i moved", "opened"];
        return done.Any(s.Contains);
    }

    private static readonly string[] ComplimentWords = ["you look", "you're beautiful", "you are beautiful", "beautiful", "pretty", "gorgeous", "cute", "lovely", "stunning",
        "you're amazing", "you are amazing", "you're smart", "you are smart", "you're the best", "good job", "great job", "well done", "you're so", "i like you", "i love you",
        "khoobsurat", "khubsurat", "pyari", "piyari", "bohat achi", "bahut achi", "kamaal", "zabardast", "😍", "😘", "❤"];
    /// <summary>The user paid the companion a compliment (English, Roman Urdu, emoji).</summary>
    public static bool Compliment(string text)
    {
        var s = " " + text.ToLowerInvariant().Replace('’', '\'') + " ";
        return ComplimentWords.Any(s.Contains);
    }

    private static readonly string[] AffectionWords = ["darling", "handsome", "sweetheart", "gorgeous", " love,", " love.", " love!", "my love", "jaan", "janab"];
    /// <summary>The reply calls the user something affectionate.</summary>
    public static bool Affectionate(string text) { var s = " " + text.ToLowerInvariant() + " "; return AffectionWords.Any(s.Contains); }

    public static bool Goodbye(string text)
    {
        var s = text.TrimStart().ToLowerInvariant();
        return new[] { "bye", "goodbye", "see you", "good night", "take care", "allah hafiz", "khuda hafiz" }.Any(h => s.Contains(h, StringComparison.Ordinal));
    }

    private static bool Apology(string text) => text.Contains("sorry", StringComparison.OrdinalIgnoreCase) || text.Contains("can't", StringComparison.OrdinalIgnoreCase) || text.Contains("couldn't", StringComparison.OrdinalIgnoreCase);
}
