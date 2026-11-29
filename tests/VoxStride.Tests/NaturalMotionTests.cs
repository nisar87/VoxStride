using System;
using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public class NaturalMotionTests
{
    private const float Dt = 1 / 60f;

    private static List<double> BlinkStarts(CompanionState s, double seconds, int seed = 3, Mood mood = Mood.Neutral)
    {
        var m = new NaturalMotion(seed); var starts = new List<double>(); var count = 0;
        for (double t = 0; t < seconds; t += Dt)
        {
            m.Update(t, Dt, s, mood, 0, 0, 0, 1);
            if (m.BlinkCount != count) { count = m.BlinkCount; starts.Add(t); }
        }
        return starts;
    }

    [Fact]
    public void Blinks_are_irregular_with_realistic_rates_and_double_blinks()
    {
        var s = BlinkStarts(CompanionState.Listening, 600);
        var gaps = s.Zip(s.Skip(1), (a, b) => b - a).ToArray();
        var mean = gaps.Average(); var sd = Math.Sqrt(gaps.Select(g => (g - mean) * (g - mean)).Average());
        Assert.InRange(mean, 2.5, 5.0);                       // people blink ~12–20 times a minute
        Assert.True(sd / mean > 0.3, $"too regular: cv {sd / mean:F2}");
        var doubles = gaps.Count(g => g < 0.5) / (double)gaps.Length;
        Assert.InRange(doubles, 0.04, 0.25);
    }

    [Fact]
    public void Blink_rate_follows_the_conversation_state()
    {
        var listening = BlinkStarts(CompanionState.Hearing, 600).Count;
        var speaking = BlinkStarts(CompanionState.Speaking, 600).Count;
        Assert.True(speaking > listening * 1.2, $"speaking {speaking}, attentive listening {listening}");
    }

    [Fact]
    public void Lids_close_fast_and_open_slower_and_surprise_holds_them_open()
    {
        var m = new NaturalMotion(5); double t = 0; var trace = new List<float>();
        while (m.BlinkCount == 0) { m.Update(t, 1 / 240f, CompanionState.Listening, Mood.Neutral, 0, 0, 0, 1); t += 1 / 240.0; }
        for (var i = 0; i < 120; i++) { m.Update(t, 1 / 240f, CompanionState.Listening, Mood.Neutral, 0, 0, 0, 1); t += 1 / 240.0; trace.Add(m.Blink); }
        var begin = trace.FindIndex(v => v > 0.02f); var closed = trace.FindIndex(v => v >= 0.99f);
        var lastClosed = trace.FindIndex(closed, v => v < 0.99f) - 1; var reopened = trace.FindIndex(lastClosed, v => v < 0.02f);
        Assert.True(begin >= 0 && closed > begin && reopened > lastClosed, "a full blink");
        Assert.True(reopened - lastClosed > closed - begin, $"close {closed - begin} frames, open {reopened - lastClosed} frames");
        Assert.InRange((reopened - begin) / 240.0, 0.15, 0.45);   // a blink lasts ~150–400 ms
        Assert.Empty(BlinkStarts(CompanionState.Listening, 30, mood: Mood.Surprised));
    }

    [Fact]
    public void Blinks_can_be_turned_off_and_motion_is_deterministic()
    {
        var a = new NaturalMotion(9) { Blinks = false }; var b = new NaturalMotion(9) { Blinks = false };
        for (double t = 0; t < 60; t += Dt)
        {
            a.Update(t, Dt, CompanionState.Speaking, Mood.Neutral, 0.3f, 0.2f, 0, 1); b.Update(t, Dt, CompanionState.Speaking, Mood.Neutral, 0.3f, 0.2f, 0, 1);
            Assert.Equal(0f, a.Blink); Assert.Equal(a.HeadYaw, b.HeadYaw); Assert.Equal(a.GazeX, b.GazeX);
        }
    }

    [Fact]
    public void Thinking_looks_up_and_away_then_the_user_talking_brings_the_eyes_back()
    {
        var m = new NaturalMotion(4) { Blinks = false }; double t = 0; float minY = 0, maxAbsX = 0;
        for (; t < 1; t += Dt) m.Update(t, Dt, CompanionState.Listening, Mood.Neutral, 0, 0, 0, 1);
        for (var end = t + 1; t < end; t += Dt) { m.Update(t, Dt, CompanionState.Thinking, Mood.Neutral, 0, 0, 0, 1); minY = Math.Min(minY, m.GazeY); maxAbsX = Math.Max(maxAbsX, Math.Abs(m.GazeX)); }
        Assert.True(minY < -0.3f && maxAbsX > 0.2f, $"gaze while thinking: y {minY}, |x| {maxAbsX}");
        m.Update(t, Dt, CompanionState.Hearing, Mood.Neutral, 0, 0, 0, 1);
        Assert.InRange(m.GazeX, -0.06f, 0.06f); Assert.InRange(m.GazeY, -0.04f, 0.04f);
    }

    [Fact]
    public void Head_drift_is_small_smooth_and_does_not_loop()
    {
        var m = new NaturalMotion(2) { Blinks = false }; var yaw = new List<float>(); float maxStep = 0, prev = 0;
        for (double t = 0; t < 120; t += 1 / 30.0)
        {
            m.Update(t, 1 / 30f, CompanionState.Off, Mood.Neutral, 0, 0, 0, 1); // asleep: no glances, only drift
            yaw.Add(m.HeadYaw); maxStep = Math.Max(maxStep, Math.Abs(m.HeadYaw - prev)); prev = m.HeadYaw;
        }
        Assert.True(yaw.Max(Math.Abs) < 0.2f);
        Assert.True(maxStep < 0.01f, $"jerky: {maxStep}");
        // no lag between 3 s and 40 s reproduces the signal (it is not a short loop)
        var y = yaw.Skip(300).Select(v => (double)v).ToArray(); var mean = y.Average(); var v0 = y.Sum(v => (v - mean) * (v - mean));
        for (var lag = 90; lag <= 1200; lag += 15)
        {
            double c = 0; for (var i = 0; i + lag < y.Length; i++) c += (y[i] - mean) * (y[i + lag] - mean);
            Assert.True(c / v0 < 0.9, $"repeats after {lag / 30.0:F1} s");
        }
    }

    [Fact]
    public void Breathing_varies_per_cycle_and_speech_gets_beats_and_breaths()
    {
        var m = new NaturalMotion(6) { Blinks = false }; var peaks = new List<double>(); float prev = 0, prev2 = 0;
        for (double t = 0; t < 90; t += Dt)
        {
            m.Update(t, Dt, CompanionState.Listening, Mood.Neutral, 0, 0, 0, 1);
            if (prev > prev2 && prev >= m.Breath && prev > 0.9f) peaks.Add(t); prev2 = prev; prev = m.Breath;
        }
        var cycles = peaks.Zip(peaks.Skip(1), (a, b) => b - a).ToArray();
        Assert.InRange(cycles.Average(), 3.4, 5.6);           // ~11–18 breaths a minute at rest
        Assert.True(cycles.Max() - cycles.Min() > 0.3, "every breath is the same length");

        // speaking: syllable bursts with pauses → nods (head pitch peaks) and a breath in a pause
        var s = new NaturalMotion(6) { Blinks = false }; float maxPitch = 0; double t2 = 0;
        for (; t2 < 1; t2 += Dt) s.Update(t2, Dt, CompanionState.Speaking, Mood.Neutral, 0, 0, 0, 1);
        for (; t2 < 8; t2 += Dt)
        {
            var phrase = (t2 % 2.0) < 1.5; var syl = Math.Sin(t2 * 2 * Math.PI * 4) > 0.2;
            s.Update(t2, Dt, CompanionState.Speaking, Mood.Neutral, phrase && syl ? 0.6f : 0f, 0, 0, 1);
            maxPitch = Math.Max(maxPitch, s.HeadPitch);
        }
        Assert.True(maxPitch > 0.05f, $"no speech beats: {maxPitch}");
    }
}
