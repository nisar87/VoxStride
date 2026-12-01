using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>U11-C product fix F-8 (docs/intelligence/phases/U11C.md): a call to a tool that doesn't exist can't make a
/// run look successful, whatever the model says afterwards.</summary>
public sealed class U11CProductFixTests
{
    [Fact]
    public async Task F8_unknown_tool_then_claimed_success_is_not_reported_as_success()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Model.On(_ => true, t => t.Round == 0 ? new CallTools("export_everything_to_cloud", TypedCatalog.J(("what", "all"))) : new Reply("Done, everything is exported."));
        var turn = await rig.TypeAsync("export my files");
        Assert.False(turn.ClaimedSuccess);
        Assert.Contains("I don't have a tool called export_everything_to_cloud", turn.Reply);
        Assert.DoesNotContain("everything is exported", turn.Reply);
    }

    [Fact]
    public async Task F8_known_read_only_tool_and_honest_reply_still_succeed()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Put("Documents/a.txt", "a");
        rig.Model.On(_ => true, t => t.Round == 0 ? new CallTools("files_list", TypedCatalog.J(("path", "Documents"))) : new Reply("You have one file."));
        var turn = await rig.TypeAsync("what files are in my documents");
        Assert.True(turn.ClaimedSuccess);
        Assert.Equal("You have one file.", turn.Reply);
    }
}
