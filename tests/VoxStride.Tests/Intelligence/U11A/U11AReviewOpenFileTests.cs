using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Independent review of U11-A F-1 (integration U10+U11): files_open never hands a file to an interpreter or
/// script host, refuses alternate data streams, and is verified only by a NEW window that shows the file (full name, or a
/// whole-word stem of at least 4 characters) and, when an app was named, belongs to that app.</summary>
public sealed class U11AReviewOpenFileTests
{
    /// <summary>Opens nothing itself: adds the window the test asks for (or none).</summary>
    private sealed class ScriptedLauncher(FakeDesktop desk) : IFileLauncher
    {
        public List<string> Opened { get; } = [];
        public Func<string, AppEntry?, (string Proc, string Title)?> Window { get; set; } = (_, _) => null;
        private long _h = 0x900;
        public Task<bool> OpenAsync(string fullPath, AppEntry? app, CancellationToken ct)
        {
            Opened.Add(fullPath);
            if (Window(fullPath, app) is { } w) desk.Add(w.Proc, w.Title, Interlocked.Increment(ref _h));
            return Task.FromResult(true);
        }
    }

    private sealed class Bench : IAsyncDisposable
    {
        public TypedRig Rig { get; } = new();
        public ScriptedLauncher Launcher { get; }
        public ToolBroker Broker { get; }
        public Bench()
        {
            Launcher = new ScriptedLauncher(Rig.Desktop);
            foreach (var (id, exe) in new[] { ("python", "C:\\Py\\python.exe"), ("powershell", "powershell.exe"), ("wscript", "wscript.exe"), ("cscript", "cscript.exe"),
                         ("mshta", "mshta.exe"), ("cmd", "cmd.exe"), ("node", "node.exe"), ("java", "java.exe"), ("rundll32", "rundll32.exe"), ("regsvr32", "regsvr32.exe"),
                         ("msiexec", "msiexec.exe"), ("installutil", "InstallUtil.exe"), ("perl", "perl.exe"), ("ruby", "ruby.exe"), ("bash", "bash.exe") })
                Rig.Apps.Apps.Add(new AppEntry(id, id, exe, [id], "review"));
            var reg = new ToolRegistry().Add(new OpenFileTool(Rig.Scope, Launcher, Rig.Desktop, Rig.Apps) { Wait = TimeSpan.FromMilliseconds(300) });
            Broker = new ToolBroker(reg, Rig.Authority, new InMemoryJournal(), Rig.Desk, new NoStandingRules(), Rig.Events, TimeProvider.System);
        }
        public Task<ToolResult> Open(string path, string? app = null)
        {
            var args = new JsonObject { ["path"] = path };
            if (app is not null) args["app"] = app;
            var a = Rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "open it", RunAuthority.HashTranscript("open it"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
                ["files_open"], TimeSpan.FromMinutes(5));
            return Broker.DispatchAsync(new ToolRequest(Guid.Empty, "s" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString(), 1, "files_open", args), a, CancellationToken.None);
        }
        public ValueTask DisposeAsync() => Rig.DisposeAsync();
    }

    [Theory]
    [InlineData("python")] [InlineData("powershell")] [InlineData("wscript")] [InlineData("cscript")] [InlineData("mshta")] [InlineData("cmd")]
    [InlineData("node")] [InlineData("java")] [InlineData("rundll32")] [InlineData("regsvr32")] [InlineData("msiexec")] [InlineData("installutil")]
    [InlineData("perl")] [InlineData("ruby")] [InlineData("bash")]
    public async Task A_file_is_never_opened_with_an_interpreter_or_script_host(string app)
    {
        await using var b = new Bench();
        b.Rig.Put("Documents/notes.txt", "print('hi')");
        var r = await b.Open("Documents/notes.txt", app);
        Assert.Equal("app_not_allowed", r.ErrorCode);
        Assert.Empty(b.Launcher.Opened);
    }

    [Theory]
    [InlineData("Documents/notes.txt:hidden")]
    [InlineData("Documents/notes.txt:hidden:$DATA")]
    public async Task Alternate_data_streams_are_refused(string path)
    {
        await using var b = new Bench();
        b.Rig.Put("Documents/notes.txt", "x");
        var r = await b.Open(path);
        Assert.Equal("path_not_allowed", r.ErrorCode);
        Assert.Empty(b.Launcher.Opened);
    }

    [Fact]
    public async Task A_window_that_was_already_open_does_not_verify_the_open()
    {
        await using var b = new Bench();
        b.Rig.Put("Documents/notes.txt", "x");
        b.Rig.Desktop.Add("notepad", "notes.txt - Notepad", 0x880);          // open (and in front) before the call
        var r = await b.Open("Documents/notes.txt");
        Assert.False(r.Verified, r.Message);
        Assert.Equal(ToolOutcome.Unknown, r.Outcome);
    }

    [Fact]
    public async Task With_a_named_app_only_a_window_of_that_app_verifies()
    {
        await using var b = new Bench();
        b.Rig.Put("Documents/notes.txt", "x");
        b.Launcher.Window = (_, _) => ("otherapp", "notes.txt - Other");
        var wrong = await b.Open("Documents/notes.txt", "Notepad");
        Assert.False(wrong.Verified, wrong.Message);
        b.Launcher.Window = (_, app) => (WorkspaceRules.ExeName(app!.LaunchTarget), "notes.txt - Notepad");
        var right = await b.Open("Documents/notes.txt", "Notepad");
        Assert.True(right.Verified, right.Message);
    }

    [Theory]
    [InlineData("notes.txt - Notepad", "C:/d/notes.txt", true)]
    [InlineData("Quarterly report - Word", "C:/d/report.docx", true)]           // whole-word stem, 6 characters
    [InlineData("planner - Calendar", "C:/d/plan.txt", false)]                   // stem only as part of a longer word
    [InlineData("a - Viewer", "C:/d/a.txt", false)]                              // stem shorter than 4: full name only
    [InlineData("Data analysis", "C:/d/a.txt", false)]
    [InlineData("a.txt - Notepad", "C:/d/a.txt", true)]
    public void Title_matching_needs_the_full_name_or_a_whole_word_stem_of_at_least_4(string title, string path, bool shows) =>
        Assert.Equal(shows, OpenFileTool.ShowsFile(title, path));
}
