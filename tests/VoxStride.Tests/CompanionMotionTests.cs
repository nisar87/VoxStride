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
    public void ItFallsAsleepWhenOffForAMinute()
    {
        var m = new CompanionMotion();
        m.OnState(CompanionState.Listening, 0);
        m.OnState(CompanionState.Off, 1);
        var p = Run(m, 60, 62);
        Assert.Equal("zzz", p.Fx);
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
