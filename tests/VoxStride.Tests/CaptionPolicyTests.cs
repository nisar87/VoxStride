using System;
using VoxStride.Contracts;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests;

public class CaptionPolicyTests
{
    [Fact]
    public void Captions_never_outlive_their_moment()
    {
        // an answered question disappears as soon as the companion moves on
        Assert.True(CaptionPolicy.HideOnState(CaptionKind.Question, CompanionState.AwaitingYes, CompanionState.Working));
        Assert.False(CaptionPolicy.HideOnState(CaptionKind.Question, CompanionState.AwaitingYes, CompanionState.AwaitingYes));
        // a reply stays while spoken and while the companion keeps going, and goes when the user starts a new turn
        Assert.False(CaptionPolicy.HideOnState(CaptionKind.Reply, CompanionState.Speaking, CompanionState.Listening));
        Assert.False(CaptionPolicy.HideOnState(CaptionKind.Reply, CompanionState.Speaking, CompanionState.Working));
        Assert.True(CaptionPolicy.HideOnState(CaptionKind.Reply, CompanionState.Speaking, CompanionState.Hearing));
        Assert.True(CaptionPolicy.HideOnState(CaptionKind.Reply, CompanionState.Listening, CompanionState.Error));
        // an error notice goes when the companion recovers
        Assert.True(CaptionPolicy.HideOnState(CaptionKind.Notice, CompanionState.Error, CompanionState.Listening));
        Assert.False(CaptionPolicy.HideOnState(CaptionKind.Notice, CompanionState.Listening, CompanionState.Speaking));
        // off or asleep: everything goes
        foreach (var k in new[] { CaptionKind.Reply, CaptionKind.Notice, CaptionKind.Question })
            Assert.True(CaptionPolicy.HideOnState(k, CompanionState.Listening, CompanionState.Off));
        Assert.False(CaptionPolicy.HideOnState(CaptionKind.None, CompanionState.Listening, CompanionState.Off));
    }

    [Fact]
    public void Read_time_follows_length()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), CaptionPolicy.ReadTime("Done."));
        Assert.InRange(CaptionPolicy.ReadTime("I've put the France forecast in an Excel sheet for you, with Paris, Lyon and Nice.").TotalSeconds, 5, 7);
        Assert.Equal(TimeSpan.FromSeconds(10), CaptionPolicy.ReadTime(string.Join(" ", System.Linq.Enumerable.Repeat("word", 60))));
    }
}
