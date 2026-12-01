using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Per-session bookkeeping found growing without bound in the soak investigation stays bounded and stays safe.</summary>
public sealed class SessionBoundsTests
{
    private static CommandEnvelope Cmd(string text, DateTimeOffset at) =>
        new(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], at, InputMode.Typed, null, null);

    [Fact]
    public void Revoked_grant_ids_are_bounded_and_every_revoked_grant_stays_refused()
    {
        var time = new ManualTime();
        var issuer = new TaskGrantIssuer(time);
        var grants = new List<TaskGrant>();
        for (var i = 0; i < 3000; i++)
        {
            var g = issuer.Issue(Cmd("task " + i, time.GetUtcNow()), Guid.NewGuid(), ["files_list"], [Path.GetTempPath()], TimeSpan.FromHours(1));
            issuer.Revoke(g.GrantId);
            grants.Add(g);
        }
        Assert.True(issuer.RevokedCount <= TaskGrantIssuer.RevokedMemory, "revoked ids: " + issuer.RevokedCount);
        // the oldest (evicted from the revoked set) and the newest are both refused
        Assert.NotEqual(GrantDecision.Allowed, issuer.Check(grants[0], grants[0].TaskId, "files_list", []));
        Assert.NotEqual(GrantDecision.Allowed, issuer.Check(grants[^1], grants[^1].TaskId, "files_list", []));
    }

    [Fact]
    public void Conversation_careful_mode_forgets_runs_that_can_no_longer_act_but_keeps_the_active_one()
    {
        var time = new ManualTime();                                  // the clock never moves: only the run check can evict
        var authority = new RunAuthority(time);
        var careful = new ConversationCarefulMode(authority, time);
        RunAuthorization last = null!;
        for (var i = 0; i < 1000; i++)
        {
            last = authority.Mint(Cmd("read a web page " + i, time.GetUtcNow()), ["web_research", "files_move"], TimeSpan.FromMinutes(10));
            careful.OnStepCompleted(last, new ToolRequest(Guid.Empty, "s", "k" + i, 1, "web_research", []), ToolResult.Ok(null, "read", true), false);
            Assert.True(careful.IsCareful(last.RunId), "the active run lost careful mode at run " + i);   // never evicted, on any step
        }
        Assert.True(careful.Count <= 257, "careful entries: " + careful.Count);
        Assert.True(careful.IsCareful(last.RunId));                    // the run that is still active keeps careful mode
        Assert.True(careful.RequiresConfirmation(last, "files_move", true));
    }
}
