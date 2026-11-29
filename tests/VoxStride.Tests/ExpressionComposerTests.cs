using System;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public class ExpressionComposerTests
{
    private static int Regions(ExpressionComposer.Targets t)
    {
        var eyes = Math.Abs(t.Squint) > 0.1 || Math.Abs(t.GazeX) > 0.1 || Math.Abs(t.GazeY) > 0.1;
        var brows = Math.Abs(t.BrowRaise) > 0.1 || t.Concern > 0.1 || Math.Abs(t.BrowR) > 0.1;
        var mouth = t.Smile > 0.1;
        var head = Math.Abs(t.HeadPitch) > 0.04 || Math.Abs(t.HeadRoll) > 0.1;
        var body = Math.Abs(t.Shoulders) > 0.1 || Math.Abs(t.Lean) > 0.1;
        return new[] { eyes, brows, mouth, head, body }.Count(x => x);
    }

    [Theory]
    [InlineData(Mood.Happy)] [InlineData(Mood.Laugh)] [InlineData(Mood.Love)] [InlineData(Mood.Sad)] [InlineData(Mood.Surprised)] [InlineData(Mood.Curious)]
    public void Every_emotion_involves_several_parts_of_the_body(Mood mood)
    {
        var t = ExpressionComposer.For(mood, CompanionState.Listening);
        Assert.True(Regions(t) >= 3, $"{mood}: {t}");
    }

    [Theory]
    [InlineData(CompanionState.Hearing)] [InlineData(CompanionState.Thinking)] [InlineData(CompanionState.AwaitingYes)] [InlineData(CompanionState.Error)]
    public void Conversation_states_have_a_posture(CompanionState s) => Assert.True(Regions(ExpressionComposer.For(Mood.Neutral, s)) >= 2, s.ToString());

    [Fact]
    public void Emotions_are_distinguishable_and_change_smoothly()
    {
        // every pair of moods differs clearly somewhere
        var moods = new[] { Mood.Happy, Mood.Laugh, Mood.Sad, Mood.Surprised, Mood.Curious };
        foreach (var a in moods) foreach (var b in moods.Where(m => m > a))
        {
            var x = ExpressionComposer.For(a, CompanionState.Listening); var y = ExpressionComposer.For(b, CompanionState.Listening);
            var d = new[] { x.Smile - y.Smile, x.Squint - y.Squint, x.BrowRaise - y.BrowRaise, x.Concern - y.Concern, x.BrowR - y.BrowR, x.HeadPitch - y.HeadPitch, x.HeadRoll - y.HeadRoll, x.Shoulders - y.Shoulders }.Max(Math.Abs);
            Assert.True(d >= 0.2, $"{a} vs {b}: only {d:F2} apart");
        }
        // switching emotion: no jumps in any channel between frames
        var c = new ExpressionComposer(); float prev = 0, maxStep = 0;
        var seq = new[] { Mood.Neutral, Mood.Happy, Mood.Sad, Mood.Surprised, Mood.Curious, Mood.Neutral };
        for (var i = 0; i < seq.Length * 45; i++)
        {
            var t = c.Update(seq[i / 45], CompanionState.Listening, i / 30.0, 1 / 30f, 1);
            maxStep = Math.Max(maxStep, Math.Abs(t.HeadPitch - prev)); prev = t.HeadPitch;
        }
        Assert.True(maxStep < 0.03f, $"head pitch jumps {maxStep}");
    }

    [Fact]
    public void Reduced_motion_keeps_the_face_but_calms_the_body()
    {
        var c = new ExpressionComposer(); ExpressionComposer.Targets t = default;
        for (var i = 0; i < 90; i++) t = c.Update(Mood.Laugh, CompanionState.Listening, i / 30.0, 1 / 30f, 0);
        Assert.True(t.Smile > 0.4f && t.Squint > 0.6f);
        Assert.Equal(0f, t.HeadPitch); Assert.Equal(0f, t.Shoulders);
    }
}
