using VoxStride.Contracts;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public sealed class CompanionMotionTests
{
    private static CompanionPose Run(CompanionMotion m, double from, double to, double voice = 0, double mic = 0)
    {
        CompanionPose p = default;
        for (var t = from; t <= to + 1e-9; t += 0.04) p = m.Update(t, voice, mic);
        return p;
    }

    [Theory]
    [InlineData(64, 284)]   // resting at the side
    [InlineData(192, 166)]  // waving
    [InlineData(140, 194)]  // hand under the chin
    [InlineData(120, 250)]  // hands together
    [InlineData(190, 204)]  // thumbs up
    public void ArmReachesItsTarget(double x, double y)
    {
        var shoulder = x < 120 ? CompanionMotion.ShoulderLeft : CompanionMotion.ShoulderRight;
        var (s, e) = CompanionMotion.SolveArm(shoulder, new Pt(x, y), x < 120 ? -1 : 1);
        var hand = CompanionMotion.HandAt(shoulder, s, e);
        Assert.InRange(hand.X, x - 0.6, x + 0.6);
        Assert.InRange(hand.Y, y - 0.6, y + 0.6);
    }

    [Fact]
    public void ItWavesHelloWhenTheConversationStarts()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Connecting, 0);
        m.OnState(CompanionState.Listening, 1);
        var p = Run(m, 1, 1.7);
        Assert.Equal(Gesture.Wave, p.Gesture);
        Assert.True(p.ShoulderR < -90, $"right arm should be raised, was {p.ShoulderR}"); // raised outwards
        Assert.True(p.Smile >= 1);
    }

    [Fact]
    public void ItNodsWhileTheUserTalksAndPauses()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Listening, 0);
        Run(m, 0, 2);       // let the hello wave finish
        m.OnState(CompanionState.Hearing, 3);
        Run(m, 3, 4.6, mic: 0.3);                 // the user speaks for a while
        var nodded = false;
        for (var t = 4.64; t < 5.5; t += 0.04) nodded |= m.Update(t, 0, 0).Gesture == Gesture.Nod; // …and pauses
        Assert.True(nodded);
    }

    [Fact]
    public void ADoneChangeIsCelebratedAndAFailureShrugged()
    {
        var m = new CompanionMotion();
        m.OnToolStarted(0);
        m.OnToolFinished(true, true, 0.1);
        var p = Run(m, 0.1, 0.8);
        Assert.Equal(Gesture.Celebrate, p.Gesture);
        Assert.Equal("sparkles", p.Fx);
        m.OnToolFinished(false, true, 2);
        Assert.Equal(Gesture.Shrug, Run(m, 2, 2.5).Gesture);
        m.OnToolFinished(true, false, 4);                       // a look-up: just a nod
        Assert.Equal(Gesture.Nod, Run(m, 4, 4.2).Gesture);
    }

    [Fact]
    public void ThanksBringsHeartsAndAJokeALaugh()
    {
        var m = new CompanionMotion();
        m.OnUserText("thank you so much, you're the best", 0);
        var p = Run(m, 0, 0.6);
        Assert.Equal("hearts", p.Fx);
        Assert.Equal(Mood.Love, p.Mood);
        Assert.True(p.HappyEyes);
        m.OnAssistantText("Haha, that's a good one!", true, 5);
        Assert.Equal(Mood.Laugh, Run(m, 5, 5.3).Mood);
    }

    [Theory]
    [InlineData("Hello there! How's your day going?", Mood.Happy)]
    [InlineData("I'm sorry, I couldn't find that file.", Mood.Sad)]
    [InlineData("Wow, that's a lot of space!", Mood.Surprised)]
    [InlineData("What would you like to call it?", Mood.Curious)]
    [InlineData("It is 21 degrees in Paris.", Mood.Neutral)]
    [InlineData("bohat shukriya", Mood.Love)]
    [InlineData("hahaha", Mood.Laugh)]
    public void MoodFromWords(string text, Mood mood) => Assert.Equal(mood, CompanionMotion.Classify(text));

    [Fact]
    public void ItAsksWithHandsTogetherAndAQuestionMark()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.AwaitingYes, 0);
        var p = Run(m, 0, 1.5);
        Assert.Equal("question", p.Fx);
        Assert.True(p.HeadTilt < -3);
        var hand = CompanionMotion.HandAt(CompanionMotion.ShoulderRight, p.ShoulderR, p.ElbowR);
        Assert.InRange(hand.X, 120, 140);
    }

    [Fact]
    public void ItRestsWithoutFloatingSymbolsWhenOffForAMinute()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Listening, 0);
        m.OnState(CompanionState.Off, 1);
        var p = Run(m, 60, 62);
        Assert.Null(p.Fx);                                      // no Zzz (removed 2026-12-03): eyes closed, relaxed posture only
        Assert.Equal(0, p.Lid);
        Assert.False(m.IsAnimating(62.1), "sleeping must not need smooth (CPU-heavy) drawing");
        m.OnState(CompanionState.Listening, 63);                // wakes up and waves
        p = Run(m, 63, 63.8);
        Assert.Null(p.Fx);
        Assert.Equal(Gesture.Wave, p.Gesture);
    }

    [Fact]
    public void TalkingMovesTheHandsAndRestingDoesNot()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Speaking, 0);
        var angles = new HashSet<double>();
        for (var t = 0.0; t < 3; t += 0.04) angles.Add(m.Update(t, 0.5, 0).ShoulderR);
        Assert.True(angles.Count > 20);
        m.OnState(CompanionState.Listening, 3);
        Run(m, 3, 8);
        Assert.False(m.IsAnimating(8.5) && m.CurrentGesture(8.5) == Gesture.None, "at rest nothing should need redrawing");
    }

    [Fact]
    public void AGreetingInTheReplyWavesOnceAndDoneGivesAThumbsUp()
    {
        var m = new CompanionMotion();
        m.OnAssistantText("Hey there! ", true, 0);
        Assert.Equal(Gesture.Wave, Run(m, 0, 0.5).Gesture);
        m.OnAssistantText("Hello again", false, 0.6);          // not the start of the reply: no second wave
        Run(m, 0.6, 3);
        m.OnAssistantText("Done, I've created the sheet.", false, 3.1);
        var p = Run(m, 3.1, 3.9);
        Assert.Equal(Gesture.ThumbsUp, p.Gesture);
        Assert.True(p.ThumbR);
    }

    [Fact]
    public void APokeMakesItGiggle()
    {
        var m = new CompanionMotion();
        m.OnPoke(0);
        var p = Run(m, 0, 0.5);
        Assert.Equal(Gesture.Giggle, p.Gesture);
        Assert.True(p.HappyEyes);
    }
}

public sealed class LipSyncTests
{
    private static byte[] Tone(double hz, double amp, int ms = 40, int rate = 24000)
    {
        var n = rate * ms / 1000; var b = new byte[n * 2];
        for (var i = 0; i < n; i++) { var v = (short)(amp * 32767 * Math.Sin(2 * Math.PI * hz * i / rate)); b[2 * i] = (byte)v; b[2 * i + 1] = (byte)(v >> 8); }
        return b;
    }

    [Fact]
    public void LowVoicedSoundsAreDarkAndHissIsBright()
    {
        var (lv, dark) = LipSync.Analyse(Tone(180, 0.4));
        var (_, bright) = LipSync.Analyse(Tone(3800, 0.4));
        Assert.True(lv[0] > 0.3);
        Assert.True(dark[0] < 0.1, $"dark {dark[0]}");
        Assert.True(bright[0] > 0.55, $"bright {bright[0]}");
        Assert.Equal(0, LipSync.Analyse(new byte[1920]).Level[0]);
    }

    [Theory]
    [InlineData(0.0, 0.3, 0.0, 0.3, Viseme.Rest)]
    [InlineData(0.0, 0.3, 0.4, 0.3, Viseme.M)]      // a quick close between syllables
    [InlineData(0.5, 0.3, 0.4, 0.3, Viseme.A)]
    [InlineData(0.5, 0.8, 0.4, 0.3, Viseme.E)]
    [InlineData(0.15, 0.8, 0.4, 0.3, Viseme.F)]
    [InlineData(0.5, 0.05, 0.4, 0.3, Viseme.O)]
    [InlineData(0.5, 0.3, 0.4, 1.4, Viseme.Big)]   // smiling while talking
    public void MouthShapeFollowsTheVoice(double level, double brightness, double prev, double smile, Viseme v) =>
        Assert.Equal(v, LipSync.Choose(level, brightness, prev, smile));

    [Fact]
    public void TalkingCyclesThroughShapesAndStopsAtOnceWhenTheVoiceStops()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Speaking, 0);
        var shapes = new HashSet<Viseme>();
        var levels = new[] { 0.5, 0.6, 0.1, 0.0, 0.45, 0.5 };
        var bright = new[] { 0.3, 0.8, 0.8, 0.3, 0.05, 0.3 };
        for (var i = 0; i < levels.Length; i++) shapes.Add(m.Update(i * 0.04, levels[i], 0, bright[i]).Mouth);
        Assert.True(shapes.Count >= 4, string.Join(",", shapes));
        m.OnState(CompanionState.Listening, 1);            // interrupted: playback cleared, level is 0
        var p = m.Update(1.04, 0, 0, 0);
        Assert.Equal(0, p.MouthOpen);
        Assert.True(p.Mouth is Viseme.Rest or Viseme.Smile or Viseme.M or Viseme.Big, p.Mouth.ToString());
    }

    [Fact]
    public void GesturesUseTheRightFingers()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Connecting, 0); m.OnState(CompanionState.Listening, 0.01);
        CompanionPose p = default;
        for (var t = 0.0; t < 0.6; t += 0.04) p = m.Update(t, 0, 0);
        Assert.Equal(HandShape.Open, p.HandR);              // waving with an open hand
        m.OnState(CompanionState.Thinking, 5);
        for (var t = 5.0; t < 6; t += 0.04) p = m.Update(t, 0, 0);
        Assert.Equal(HandShape.Point, p.HandR);
    }

    [Fact]
    public void HandsOvershootALittleThenSettle()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Listening, 0); m.OnToolStarted(0);
        m.OnToolFinished(true, true, 0.01);                // celebrate: hands go up (to y 166), then back down
        var ys = new List<double>();
        for (var t = 0.02; t < 4; t += 0.02)
        {
            var p = m.Update(t, 0, 0);
            ys.Add(CompanionMotion.HandAt(CompanionMotion.ShoulderRight, p.ShoulderR, p.ElbowR).Y);
        }
        Assert.True(ys.Min() < 185, $"highest {ys.Min()}");  // it got up there
        Assert.InRange(ys[^1], 280, 290);                  // back at rest
        Assert.True(ys.Max() > ys[^1] + 0.3, "a little overshoot on the way down");
    }

    [Fact]
    public void HairSwaysWhenTheHeadMovesAndComesToRest()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Listening, 0);
        m.OnPoke(0.1);                                    // giggle: body wiggles
        var max = 0.0;
        for (var t = 0.1; t < 1.0; t += 0.04) max = Math.Max(max, Math.Abs(m.Update(t, 0, 0).HairSway));
        Assert.True(max > 0.5, $"sway {max}");
        CompanionPose p = default;
        for (var t = 1.0; t < 6; t += 0.04) p = m.Update(t, 0, 0);
        Assert.Equal(0, p.HairSway);
    }
}

public sealed class MotionStyleTests
{
    [Fact]
    public void CelebrationsVaryAndFollowTheCharacter()
    {
        var m = new CompanionMotion { Style = new MotionStyle(Celebrates: Celebration.Hop) };
        var seen = new List<Gesture>();
        for (var i = 0; i < 3; i++)
        {
            var t = i * 5.0;
            m.OnToolFinished(true, true, t);
            seen.Add(m.Update(t + 0.1, 0, 0).Gesture);
        }
        Assert.Equal(Gesture.Hop, seen[0]);
        Assert.Equal(Gesture.Nod, seen[1]);
        Assert.Equal(Gesture.ThumbsUp, seen[2]);
    }

    [Fact]
    public void AnUnverifiedChangeIsNotCelebrated()
    {
        var m = new CompanionMotion();
        m.OnToolFinished(false, true, 0);                      // LiveCompanion reports unverified changes as not ok
        Assert.Equal(Gesture.Shrug, m.Update(0.1, 0, 0).Gesture);
    }

    [Fact]
    public void EnergyMakesGesturesBigger()
    {
        double Peak(double energy)
        {
            var m = new CompanionMotion { Style = new MotionStyle(Energy: energy) };
            m.OnPoke(0);
            var max = 0.0;
            for (var t = 0.0; t < 1; t += 0.02) max = Math.Max(max, Math.Abs(m.Update(t, 0, 0).BodyLean));
            return max;
        }
        Assert.True(Peak(1.3) > Peak(0.7));
    }
    [Fact] // owner 2026-12-03: idle behaviour must be natural and never visibly repeat
    public void IdleBehaviourNeverRepeatsOneOfTheLastTwoAndIsVaried()
    {
        var m = new CompanionMotion(seed: 3);
        m.OnState(CompanionState.Listening, 0);
        for (var t = 0.0; t <= 40 * 60; t += 0.04) m.Update(t, 0, 0);   // 40 minutes of a quiet, open conversation
        var h = m.IdleHistory;
        Assert.True(h.Count >= 12, $"only {h.Count} idle behaviours");
        for (var i = 1; i < h.Count; i++)
        {
            Assert.NotEqual(h[i - 1], h[i]);
            if (i >= 2) Assert.NotEqual(h[i - 2], h[i]);
        }
        Assert.True(h.Distinct().Count() >= 5, "idle behaviours: " + string.Join(",", h));
    }

    [Fact]
    public void FaceOnlyIdleBehavioursChangeTheExpressionWithoutAGesture()
    {
        var seen = new HashSet<Mood>();
        for (var seed = 1; seed <= 12; seed++)
        {
            var m = new CompanionMotion(seed);
            m.OnState(CompanionState.Listening, 0);
            for (var t = 0.0; t <= 600; t += 0.04)
            {
                m.Update(t, 0, 0);
                if (m.CurrentGesture(t) == Gesture.None && m.IdleHistory.Count > 0 && m.IdleHistory[^1] is "smile" or "curious") seen.Add(m.CurrentMood(t));
            }
        }
        Assert.Contains(Mood.Happy, seen);
        Assert.Contains(Mood.Curious, seen);
    }
}
