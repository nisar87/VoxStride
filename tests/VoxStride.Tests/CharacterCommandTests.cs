using System.Collections.Generic;
using System.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Voice/typed movement commands for the Interactive 3D character, recognised locally (no AI), and how the shared
/// desktop behaviour carries them out (finishing a step first, holding a seat or dance during the conversation).</summary>
public sealed class CharacterCommandTests
{
    [Theory]
    [InlineData("come here", CharacterCommand.ComeHere)]
    [InlineData("Nova, come here please!", CharacterCommand.ComeHere)]
    [InlineData("idhar aao", CharacterCommand.ComeHere)]
    [InlineData("zara idhar aao na", CharacterCommand.ComeHere)]
    [InlineData("ادھر آؤ", CharacterCommand.ComeHere)]
    [InlineData("sit down", CharacterCommand.SitDown)]
    [InlineData("Can you sit down?", CharacterCommand.SitDown)]
    [InlineData("baith jao", CharacterCommand.SitDown)]
    [InlineData("Baith jao yaar.", CharacterCommand.SitDown)]
    [InlineData("بیٹھ جاؤ", CharacterCommand.SitDown)]
    [InlineData("stand up", CharacterCommand.StandUp)]
    [InlineData("khade ho jao", CharacterCommand.StandUp)]
    [InlineData("utho", CharacterCommand.StandUp)]
    [InlineData("dance", CharacterCommand.Dance)]
    [InlineData("Dance for me!", CharacterCommand.Dance)]
    [InlineData("naacho", CharacterCommand.Dance)]
    [InlineData("stay there", CharacterCommand.StayThere)]
    [InlineData("Don't move.", CharacterCommand.StayThere)]
    [InlineData("wahin raho", CharacterCommand.StayThere)]
    [InlineData("you can move around now", CharacterCommand.MoveFreely)]
    [InlineData("wave at me", CharacterCommand.Wave)]
    public void Recognises_short_commands_in_english_roman_urdu_and_urdu(string said, CharacterCommand expected) =>
        Assert.Equal(expected, CharacterCommands.Parse(said, "Nova"));

    [Theory]
    [InlineData("sit down and write a letter to my landlord")]
    [InlineData("can you come here and open chrome")]
    [InlineData("stop")]                                                   // said to interrupt the reply: never pauses the character
    [InlineData("ruk jao")]
    [InlineData("what is a dance")]
    [InlineData("open the dance playlist")]
    [InlineData("where should I sit down for the meeting tomorrow")]
    [InlineData("")]
    public void Leaves_everything_else_to_the_assistant(string? said) =>
        Assert.Equal(CharacterCommand.None, CharacterCommands.Parse(said, "Nova"));

    private static readonly Dictionary<string, (double, double)> Clips = new()
    {
        [DesktopBehaviour.Idle] = (2.5, 0), [DesktopBehaviour.Talk] = (2.5, 0), [DesktopBehaviour.Walk] = (1.33, 1.08),
        [DesktopBehaviour.SitDown] = (1.3, 0.2), [DesktopBehaviour.Sit] = (1.67, 0), [DesktopBehaviour.SitTalk] = (2, 0),
        [DesktopBehaviour.StandUp] = (1.3, 0), [DesktopBehaviour.Dance] = (4, 0),
    };

    private static DesktopBehaviour Make()
    {
        var b = new DesktopBehaviour(new DesktopBehaviourSettings { MoveFrequency = 0, HomeX = 1500, SizeDip = 300 }, Clips);
        b.SetMonitors([new DesktopMonitor(0, 0, 1920, 1040, 1)]);
        b.Update(0, 0);
        return b;
    }

    private static List<DesktopFrame> Run(DesktopBehaviour b, double from, double seconds)
    {
        var r = new List<DesktopFrame>();
        for (var t = from; t < from + seconds; t += 1 / 30.0) r.Add(b.Update(t, 1 / 30.0));
        return r;
    }

    [Fact]
    public void Sit_down_while_walking_finishes_the_step_then_sits()
    {
        var b = Make();
        b.WalkTo(400, 0); Run(b, 0, 2);
        Assert.Equal(DesktopActivity.Walking, b.Activity);
        b.SitNow(2);
        var run = Run(b, 2, 4);
        Assert.Contains(run, f => f.Activity == DesktopActivity.SittingDown);
        Assert.Equal(DesktopActivity.Sitting, run[^1].Activity);
    }

    [Fact]
    public void A_seat_or_a_dance_asked_for_in_a_conversation_is_not_cut_short_by_the_walk_home()
    {
        var b = Make();
        b.Dragged(500, 0, makeHome: false);
        b.SetState(CompanionState.Listening, 0.5);
        b.SitNow(0.6);                                                     // "baith jao", far from home, mid-conversation
        var seated = Run(b, 0.6, 6);
        Assert.Equal(DesktopActivity.Sitting, seated[^1].Activity);
        Assert.Equal(500, seated[^1].FeetX, 0);
        b.StandNow(7); Run(b, 7, 2);
        b.DanceNow(9);
        var dance = Run(b, 9, 5);
        Assert.All(dance.Skip(2), f => Assert.Equal(DesktopActivity.Dancing, f.Activity));
        b.ComeHome(14);                                                    // "idhar aao": back home
        Assert.Equal(1500, Run(b, 14, 12)[^1].FeetX, 0);
    }

    [Fact]
    public void Dance_from_a_seat_stands_up_first()
    {
        var b = Make();
        b.SitNow(0); Run(b, 0, 3);
        b.DanceNow(3);
        var run = Run(b, 3, 4);
        Assert.Contains(run, f => f.Activity == DesktopActivity.StandingUp);
        Assert.Contains(run, f => f.Activity == DesktopActivity.Dancing);
    }

    [Fact]
    public void Come_here_while_seated_at_home_stands_up()
    {
        var b = Make();
        b.SitNow(0); Run(b, 0, 3);
        b.ComeHome(3);
        Assert.Equal(DesktopActivity.Standing, Run(b, 3, 3)[^1].Activity);
    }
}
