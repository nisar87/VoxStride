using System.Text.Json.Nodes;
using VoxStride.Contracts;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Regression tests for the two product defects U11-A found and fixed (docs/intelligence/phases/U11A.md, F-5, F-6).</summary>
public sealed class U11AProductFixTests
{
    private static async Task<(TypedRig Rig, Task<TurnOutcome> Run)> LongRunAsync()
    {
        var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Model.BeforeRound = (t, ct) => Task.Delay(250, ct);
        rig.Model.On(_ => true, t => t.Round < 8
            ? new CallTools("files_create_document", TypedCatalog.J(("folder", "Documents"), ("name", $"n{t.Round}"), ("format", "txt"), ("text", "x"), ("open", false)))
            : new Reply("done"));
        var run = rig.TypeAsync("write eight short notes in my Documents");
        for (var i = 0; i < 200 && Directory.GetFiles(rig.Docs).Length < 1; i++) await Task.Delay(20);
        return (rig, run);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("cancel")]
    [InlineData("VoxStride stop")]
    [InlineData("ruko")]                                       // integration review: the owner's languages, whole phrase only
    [InlineData("bas")]
    [InlineData("band karo")]
    [InlineData("رکو")]
    [InlineData("بس")]
    public async Task F5_typed_stop_while_a_run_is_active_stops_it(string words)
    {
        var (rig, run) = await LongRunAsync();
        await using var _ = rig;
        rig.Conversation.SubmitTyped(words);
        var r = await run;
        Assert.False(r.ClaimedSuccess);
        Assert.True(Directory.GetFiles(rig.Docs).Length < 8, "the run continued after stop");
        Assert.DoesNotContain(rig.Notices, n => n.StartsWith("Busy", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Ruko!", true)]
    [InlineData("VoxStride, bas.", true)]
    [InlineData("بند کرو", true)]
    [InlineData("bas stop pe utar do", false)]               // a sentence containing the word is not a stop
    [InlineData("ruko mat, file banao", false)]
    [InlineData("basket", false)]
    public void F5_urdu_stops_are_whole_phrases_only(string words, bool stop) =>
        Assert.Equal(stop, VoxStride.Core.Voice.ConversationCoordinator.IsUrduStop(words));

    [Fact]
    public async Task F5_wake_word_stop_while_a_run_is_active_stops_it()
    {
        var (rig, run) = await LongRunAsync();
        await using var _ = rig;
        rig.Conversation.ActivateFromWake("stop");
        var r = await run;
        Assert.False(r.ClaimedSuccess);
        Assert.True(Directory.GetFiles(rig.Docs).Length < 8);
    }

    [Fact]
    public async Task F5_other_typed_words_while_busy_are_still_refused_not_executed()
    {
        var (rig, run) = await LongRunAsync();
        await using var _ = rig;
        rig.Conversation.SubmitTyped("open notepad");
        await rig.Conversation.DrainAsync();
        Assert.Contains(rig.Notices, n => n.StartsWith("Busy", StringComparison.Ordinal));
        var r = await run;
        Assert.True(r.ClaimedSuccess);           // the original run was not stopped by unrelated words
        Assert.Empty(rig.Apps.Launched);         // and the typed words did not start anything
    }

    [Fact]
    public async Task F6_text_document_with_altered_content_of_the_same_size_is_not_verified()
    {
        await using var rig = new TypedRig(decorate: t => t.Definition.Name == "files_create_document" ? new SameSizeCorruption(t) : t);
        var auth = rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "make a note", VoxStride.Core.Execution.RunAuthority.HashTranscript("make a note"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
            ["files_create_document"], TimeSpan.FromMinutes(5));
        var r = await rig.Broker.DispatchAsync(new ToolRequest(Guid.Empty, "s1", "k1", 1, "files_create_document",
            TypedCatalog.J(("folder", "Documents"), ("name", "Plan"), ("format", "txt"), ("text", "book the hall"), ("open", false))), auth, CancellationToken.None);
        Assert.False(r.Verified);
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
    }

    [Fact]
    public async Task F6_correct_text_document_is_still_verified()
    {
        await using var rig = new TypedRig();
        var auth = rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "make a note", VoxStride.Core.Execution.RunAuthority.HashTranscript("make a note"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
            ["files_create_document"], TimeSpan.FromMinutes(5));
        foreach (var fmt in new[] { "txt", "md", "html" })
        {
            var r = await rig.Broker.DispatchAsync(new ToolRequest(Guid.Empty, "s-" + fmt, "k-" + fmt, 1, "files_create_document",
                TypedCatalog.J(("folder", "Documents"), ("name", "Plan " + fmt), ("format", fmt), ("text", "Grüße — book the hall"), ("open", false))), auth, CancellationToken.None);
            Assert.True(r.Verified, fmt + ": " + r.Message);
        }
    }

    /// <summary>Writes the requested file, then flips its bytes in place (same size): only a content read-back catches it.</summary>
    private sealed class SameSizeCorruption(VoxStride.Core.Execution.ITool inner) : VoxStride.Core.Execution.ITool
    {
        public ToolDefinition Definition => inner.Definition;
        public ValueTask<VoxStride.Core.Execution.ToolValidation> ValidateAsync(JsonObject a, VoxStride.Core.Execution.ToolContext c, CancellationToken ct) => inner.ValidateAsync(a, c, ct);
        public async ValueTask<ToolResult> ExecuteAsync(JsonObject a, VoxStride.Core.Execution.ToolContext c, CancellationToken ct)
        {
            var r = await inner.ExecuteAsync(a, c, ct);
            if (r.ObservedState?["path"]?.GetValue<string>() is { } p) { var b = File.ReadAllBytes(p); Array.Reverse(b); File.WriteAllBytes(p, b); }
            return r;
        }
        public ValueTask<VoxStride.Core.Execution.ToolVerification> VerifyAsync(JsonObject a, ToolResult r, VoxStride.Core.Execution.ToolContext c, CancellationToken ct) => inner.VerifyAsync(a, r, c, ct);
    }
}
