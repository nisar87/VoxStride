using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>P2 (owner report 2026-12-04): changing the wallpaper did not work (no capability existed). FIXTURE level:
/// a fake Windows wallpaper service; the real IDesktopWallpaper adapter is exercised only on Windows.</summary>
public sealed class WallpaperTests : IDisposable
{
    private readonly TempDir _pictures = new();
    private readonly TempDir _outside = new();
    private sealed class Folders(string pictures) : IKnownFolders { public string? Resolve(KnownFolder f) => f == KnownFolder.Pictures ? pictures : null; }

    private sealed class FakeWallpaper(int monitors, string? start) : IWallpaperService
    {
        public readonly string?[] Current = Enumerable.Repeat(start, monitors).ToArray();
        public bool Refuse, Ignore;
        public int MonitorCount => Current.Length;
        public string? Get(int? m) => m is { } i ? Current[i] : Current.Distinct().Count() == 1 ? Current[0] : null;
        public void Set(string path, int? m)
        {
            if (Refuse) throw new System.Runtime.InteropServices.COMException("policy");
            if (Ignore) return;                                   // Windows said OK but nothing changed
            if (m is { } i) Current[i] = path; else Array.Fill(Current, path);
        }
    }

    public void Dispose() { _pictures.Dispose(); _outside.Dispose(); }

    private static VoxStride.Core.Execution.ToolContext Ctx() =>
        new(new VoxStride.Core.Execution.RunAuthority(TimeProvider.System).Mint(
                new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "set wallpaper", VoxStride.Core.Execution.RunAuthority.HashTranscript("set wallpaper"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
                ["desktop_set_wallpaper"], TimeSpan.FromMinutes(1)),
            new VoxStride.Core.Execution.InMemoryJournal(), new VoxStride.Tests.RecordingSink(), "s1", () => true);

    private async Task<(ToolValidation V, ToolResult? R, ToolVerification? Check)> Run(SetWallpaperTool tool, JsonObject args)
    {
        var ctx = Ctx();
        var v = await tool.ValidateAsync(args, ctx, default);
        if (!v.Ok) return (v, null, null);
        var r = await tool.ExecuteAsync(args, ctx, default);
        return (v, r, await tool.VerifyAsync(args, r, ctx, default));
    }

    [Fact]
    public async Task Sets_verifies_by_read_back_and_restores_the_previous_one()
    {
        var old = _pictures.File("old.jpg", "old-bytes"); var beach = _pictures.File("beach.jpg", "jpg-bytes");
        var wp = new FakeWallpaper(2, old); var tool = new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), wp);
        var (_, r, check) = await Run(tool, new JsonObject { ["path"] = "Pictures/beach.jpg" });
        Assert.Equal(ToolOutcome.Success, r!.Outcome);
        Assert.True(check!.Verified);
        Assert.All(wp.Current, p => Assert.Equal(beach, p));
        var (_, back, backCheck) = await Run(tool, new JsonObject { ["restore"] = true });
        Assert.True(backCheck!.Verified);
        Assert.All(wp.Current, p => Assert.Equal(old, p));
    }

    [Fact]
    public async Task One_monitor_only()
    {
        var a = _pictures.File("a.png", "png"); var wp = new FakeWallpaper(2, null);
        var (_, r, check) = await Run(new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), wp), new JsonObject { ["path"] = a, ["monitor"] = 2 });
        Assert.True(check!.Verified);
        Assert.Null(wp.Current[0]);
        Assert.Equal(a, wp.Current[1]);
        Assert.False((await Run(new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), wp), new JsonObject { ["path"] = a, ["monitor"] = 3 })).V.Ok);
    }

    [Fact]
    public async Task Windows_saying_ok_without_a_change_is_not_reported_as_done()
    {
        var a = _pictures.File("a.png", "png"); var wp = new FakeWallpaper(1, null) { Ignore = true };
        var (_, _, check) = await Run(new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), wp), new JsonObject { ["path"] = a });
        Assert.False(check!.Verified);
    }

    [Fact]
    public async Task A_refusal_is_a_clear_failure()
    {
        var a = _pictures.File("a.png", "png"); var wp = new FakeWallpaper(1, null) { Refuse = true };
        var (_, r, _) = await Run(new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), wp), new JsonObject { ["path"] = a });
        Assert.Equal(ToolOutcome.Failure, r!.Outcome);
        Assert.Equal("windows_refused", r.ErrorCode);
    }

    [Theory]
    [InlineData("", "picture_required")]                      // no picture named: ask, never pick one
    [InlineData("Pictures/notes.txt", "not_a_picture")]
    [InlineData("Pictures/missing.jpg", "file_not_found")]
    [InlineData("OUTSIDE", "path_not_allowed")]
    public async Task Bad_requests_are_refused_before_anything_changes(string path, string code)
    {
        _pictures.File("notes.txt", "text");
        var outside = Path.Combine(_outside.Path, "x.jpg"); File.WriteAllText(outside, "jpg");
        var wp = new FakeWallpaper(1, null);
        var (v, _, _) = await Run(new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), wp), new JsonObject { ["path"] = path == "OUTSIDE" ? outside : path });
        Assert.False(v.Ok);
        Assert.Equal(code, v.ErrorCode);
        Assert.Null(wp.Current[0]);
    }

    [Fact]
    public async Task Nothing_to_restore_before_a_change()
    {
        var (v, _, _) = await Run(new SetWallpaperTool(new FileScope(new Folders(_pictures.Path)), new FakeWallpaper(1, null)), new JsonObject { ["restore"] = true });
        Assert.Equal("nothing_to_restore", v.ErrorCode);
    }
}
