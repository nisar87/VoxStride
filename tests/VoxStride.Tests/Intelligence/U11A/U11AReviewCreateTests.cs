using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Independent review of U11-A F-3 (integration U10+U11): the idempotent "already exists" path only trusts an
/// allowed, non-link file, and "create and open" still opens the existing file.</summary>
public sealed class U11AReviewCreateTests
{
    private sealed class RecordingOpener : IFileOpener
    {
        public List<string> Opened { get; } = [];
        public Task<bool> OpenAsync(string path, CancellationToken ct) { Opened.Add(path); return Task.FromResult(true); }
    }

    private static (ToolBroker Broker, RunAuthorization Auth) Bench(TypedRig rig, IFileOpener opener)
    {
        var reg = new ToolRegistry().Add(new CreateDocumentTool(rig.Scope, opener));
        var broker = new ToolBroker(reg, rig.Authority, new InMemoryJournal(), rig.Desk, new NoStandingRules(), rig.Events, TimeProvider.System);
        var a = rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "make Plan", RunAuthority.HashTranscript("make Plan"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
            ["files_create_document"], TimeSpan.FromMinutes(5));
        return (broker, a);
    }

    private static Task<ToolResult> Create(ToolBroker b, RunAuthorization a, bool open, string text = "book the hall") =>
        b.DispatchAsync(new ToolRequest(Guid.Empty, "s" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString(), 1, "files_create_document",
            new JsonObject { ["folder"] = "Documents", ["name"] = "Plan", ["format"] = "txt", ["text"] = text, ["open"] = open }), a, CancellationToken.None);

    [Fact]
    public async Task Create_and_open_on_the_already_existing_path_still_opens_the_file()
    {
        await using var rig = new TypedRig();
        var opener = new RecordingOpener();
        var (b, a) = Bench(rig, opener);
        var first = await Create(b, a, open: false);
        var again = await Create(b, a, open: true);
        Assert.True(first.Verified && again.Verified, again.Message);
        Assert.True(again.ObservedState!["alreadyExisted"]!.GetValue<bool>());
        Assert.True(again.ObservedState!["opened"]!.GetValue<bool>());
        Assert.Equal(Path.Combine(rig.Docs, "Plan.txt"), Assert.Single(opener.Opened));
    }

    [Fact]
    public async Task A_link_with_the_same_name_and_content_is_never_reported_as_the_created_file()
    {
        await using var rig = new TypedRig();
        var outside = Path.Combine(rig.Outside, "secret-plan.txt");
        // same bytes, outside the allowed folders; the text is the target's own path, so even a size check that reads the
        // link itself (Linux lstat: the size of a link is the length of its target path) sees the same length
        File.WriteAllText(outside, outside);
        try { File.CreateSymbolicLink(Path.Combine(rig.Docs, "Plan.txt"), outside); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; }   // Windows without symlink rights: nothing to test
        var opener = new RecordingOpener();
        var (b, a) = Bench(rig, opener);
        var r = await Create(b, a, open: true, text: outside);
        Assert.NotEqual(true, r.ObservedState?["alreadyExisted"]?.GetValue<bool>());
        Assert.DoesNotContain(opener.Opened, p => p == Path.Combine(rig.Docs, "Plan.txt"));   // the link is never opened
        Assert.True(File.Exists(Path.Combine(rig.Docs, "Plan (2).txt")), r.Message);        // a real new file instead
    }
}
