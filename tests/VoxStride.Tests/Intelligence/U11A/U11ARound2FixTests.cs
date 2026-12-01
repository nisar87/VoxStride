using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Regression tests for the U11-A round-2 product fixes F-1 (files_open), F-2 (classic careful mode),
/// F-3 (repeated create after an interrupted one), F-4 (secrets never reach the provider), F-7 (verified presses).</summary>
public sealed class U11ARound2FixTests
{
    private static RunAuthorization Mint(TypedRig rig, string words, InputMode mode = InputMode.Typed) =>
        rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], DateTimeOffset.UtcNow, mode, null, null),
            rig.Registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(5));

    private static int _n;
    private static Task<ToolResult> Call(TypedRig rig, RunAuthorization a, string tool, JsonObject args) =>
        rig.Broker.DispatchAsync(new ToolRequest(Guid.Empty, "s" + Interlocked.Increment(ref _n), Guid.NewGuid().ToString(), 1, tool, args), a, CancellationToken.None);

    // ------------------------------------------------------------------ F-4
    // Key-shaped values are assembled at run time (random parts), so no committed file contains a literal secret-like string.
    private static string Rand(int n) => string.Concat(Enumerable.Range(0, (n + 31) / 32).Select(_ => Guid.NewGuid().ToString("N")))[..n];
    private static readonly string Sk = string.Concat("s", "k-");
    private static readonly string Pem = string.Concat("-----BEGIN ", "RSA PRIV", "ATE KEY-----");

    [Fact]
    public void F4_secrets_are_masked_and_setting_names_kept()
    {
        var live = Sk + "live-" + Rand(24); var proj = Sk + "proj-" + Rand(24); var gh = string.Concat("gh", "p_") + Rand(36);
        var pw = "Pw" + Rand(10) + "!x";
        var o = new JsonObject
        {
            ["text"] = $"Shopping list\napi_key = {live}\npass{"word"}: {pw}\nCall mum",
            ["blocks"] = new JsonArray(new JsonObject { ["text"] = Pem }, new JsonObject { ["text"] = gh }),
            ["nested"] = new JsonObject { ["diff"] = $"\"apiKey\": \"{proj}\"" },
            ["plain"] = "Revenue rose 14 percent",
        };
        var r = ProviderRedaction.Redact(o).ToJsonString();
        foreach (var secret in new[] { live, pw, Pem, gh, proj }) Assert.DoesNotContain(secret, r);
        Assert.Contains("api_key = [redacted secret]", r);          // the setting's name stays readable
        Assert.Contains("apiKey", r);
        Assert.Contains("Revenue rose 14 percent", r);
        Assert.Contains("Call mum", r);
        Assert.Contains(live, o.ToJsonString());                     // the original result object is untouched
    }

    [Fact]
    public async Task F4_a_classic_run_never_sends_a_document_secret_to_the_provider()
    {
        await using var rig = new TypedRig();
        var dbValue = "Db" + Rand(14) + "9"; var tok = Rand(20);
        rig.Put("Documents/env.txt", $"DB_PASS{"WORD"}={dbValue}\nto{"ken"}: {tok}\nport 8080");
        rig.Model.On(_ => true, t => t.Round == 0 ? new CallTools("files_read_document", TypedCatalog.J(("path", "Documents/env.txt"))) : new Reply("ok"));
        await rig.TypeAsync("read env.txt in my Documents");
        var sent = string.Join("\n", rig.Model.Transcript);
        Assert.DoesNotContain(dbValue, sent);
        Assert.DoesNotContain(tok, sent);
        Assert.Contains("port 8080", sent);
    }

    // ------------------------------------------------------------------ F-2
    [Fact]
    public async Task F2_after_an_untrusted_read_a_low_risk_change_in_a_classic_run_needs_a_card()
    {
        await using var rig = new TypedRig();
        rig.Put("Documents/a.txt", "data");
        rig.Desk.Policy = DeskPolicy.Decline;
        var auth = Mint(rig, "summarize a.txt");
        var plain = await Call(rig, auth, "files_create_document", TypedCatalog.J(("folder", "Documents"), ("name", "before"), ("format", "txt"), ("text", "x"), ("open", false)));
        Assert.True(plain.Verified);                                                  // nothing untrusted read yet: no card
        Assert.Empty(rig.Desk.Cards);
        await Call(rig, auth, "system_get_free_space", TypedCatalog.J(("driveLetter", "C")));   // a trusted read does not switch it on
        await Call(rig, auth, "files_read_document", TypedCatalog.J(("path", "Documents/a.txt")));
        var after = await Call(rig, auth, "files_create_document", TypedCatalog.J(("folder", "Documents"), ("name", "after"), ("format", "txt"), ("text", "x"), ("open", false)));
        Assert.False(File.Exists(Path.Combine(rig.Docs, "after.txt")));              // declined: nothing written
        Assert.NotEqual(ToolOutcome.Success, after.Outcome);
        Assert.Contains(rig.Desk.Cards, c => c.Operation == "task.confirm_after_untrusted");
    }

    [Fact]
    public async Task F2_live_runs_and_other_runs_are_not_affected()
    {
        await using var rig = new TypedRig();
        rig.Put("Documents/a.txt", "data");
        rig.Desk.Policy = DeskPolicy.Decline;
        var careful = Mint(rig, "read it");
        await Call(rig, careful, "files_read_document", TypedCatalog.J(("path", "Documents/a.txt")));
        Assert.True(rig.Careful.IsCareful(careful.RunId));
        var live = Mint(rig, "read and note it", InputMode.Live);
        await Call(rig, live, "files_read_document", TypedCatalog.J(("path", "Documents/a.txt")));
        Assert.False(rig.Careful.IsCareful(live.RunId));                               // the companion applies its own careful mode
        var other = Mint(rig, "make a note");
        var r = await Call(rig, other, "files_create_document", TypedCatalog.J(("folder", "Documents"), ("name", "other"), ("format", "txt"), ("text", "x"), ("open", false)));
        Assert.True(r.Verified);                                                       // a new run starts trusted
    }

    // ------------------------------------------------------------------ F-3
    [Fact]
    public async Task F3_the_same_create_again_reports_the_existing_file_and_different_content_gets_a_new_name()
    {
        await using var rig = new TypedRig();
        var a = Mint(rig, "make Plan");
        JsonObject Args(string text) => TypedCatalog.J(("folder", "Documents"), ("name", "Plan"), ("format", "txt"), ("text", text), ("open", false));
        var first = await Call(rig, a, "files_create_document", Args("book the hall"));
        var again = await Call(rig, a, "files_create_document", Args("book the hall"));
        Assert.True(first.Verified && again.Verified, again.Message);
        Assert.True(again.ObservedState!["alreadyExisted"]!.GetValue<bool>());
        Assert.Single(Directory.GetFiles(rig.Docs, "Plan*"));
        var other = await Call(rig, a, "files_create_document", Args("something else"));
        Assert.True(other.Verified);
        Assert.True(File.Exists(Path.Combine(rig.Docs, "Plan (2).txt")));
        Assert.Equal("book the hall", File.ReadAllText(Path.Combine(rig.Docs, "Plan.txt")));   // never overwritten
    }

    // ------------------------------------------------------------------ F-1
    [Theory]
    [InlineData("Documents/setup.exe", "type_not_allowed")]
    [InlineData("Documents/run.bat", "type_not_allowed")]
    [InlineData("Documents/site.url", "type_not_allowed")]
    [InlineData("Documents/app.lnk", "type_not_allowed")]
    [InlineData("Documents/page.html", "type_not_allowed")]
    [InlineData("Documents/drawing.svg", "type_not_allowed")]
    [InlineData("Documents", "is_folder")]
    [InlineData("Documents/missing.txt", "not_found")]
    public async Task F1_files_open_refuses_programs_links_scripts_folders_and_missing_files(string path, string code)
    {
        await using var rig = new TypedRig();
        foreach (var f in new[] { "setup.exe", "run.bat", "site.url", "app.lnk", "page.html", "drawing.svg" }) rig.Put("Documents/" + f, "x");
        var r = await Call(rig, Mint(rig, "open it"), "files_open", TypedCatalog.J(("path", path)));
        Assert.Equal(code, r.ErrorCode);
        Assert.Empty(rig.FileLauncher.Opened);
    }

    [Fact]
    public async Task F1_files_open_refuses_paths_outside_the_allowed_folders()
    {
        await using var rig = new TypedRig();
        rig.Put("../Outside/notes.txt", "outside");
        var r = await Call(rig, Mint(rig, "open it"), "files_open", TypedCatalog.J(("path", Path.Combine(rig.Outside, "notes.txt"))));
        Assert.Equal("path_not_allowed", r.ErrorCode);
        Assert.Empty(rig.FileLauncher.Opened);
    }

    [Fact]
    public async Task F1_files_open_is_verified_only_when_the_files_window_appears()
    {
        await using var rig = new TypedRig();
        rig.Put("Documents/notes.txt", "hello");
        var ok = await Call(rig, Mint(rig, "open my notes"), "files_open", TypedCatalog.J(("path", "Documents/notes.txt"), ("app", "Notepad")));
        Assert.True(ok.Verified, ok.Message);
        Assert.Equal(("Notepad"), rig.FileLauncher.Opened.Single().App);
        OpenFileTool.WindowWait = TimeSpan.FromMilliseconds(300);
        try
        {
            rig.FileLauncher.NoWindow = true;
            rig.Put("Documents/other.pdf", "pdf");
            var none = await Call(rig, Mint(rig, "open the pdf"), "files_open", TypedCatalog.J(("path", "Documents/other.pdf")));
            Assert.False(none.Verified);                                               // asked, but nothing showed it: not "done"
            Assert.Equal(ToolOutcome.Unknown, none.Outcome);
        }
        finally { OpenFileTool.WindowWait = TimeSpan.FromSeconds(10); }
    }

    // ------------------------------------------------------------------ F-7
    [Fact]
    public async Task F7_a_press_that_visibly_changes_the_window_is_verified_and_one_that_changes_nothing_is_not()
    {
        await using var rig = new TypedRig();
        var d = new FakeDesktop { InvokeVerifies = false };
        var session = new UiSession(d);
        var reg = new ToolRegistry().Add(new ObserveUiTool(session)).Add(new InvokeUiTool(session));
        var broker = new ToolBroker(reg, rig.Authority, new InMemoryJournal(), rig.Desk, new NoStandingRules(), rig.Events, TimeProvider.System);
        var label = new FakeDesktop.Ctl("text", "Nobody greeted yet");
        var w = d.Add("fixture", "Form", 0x51, new FakeDesktop.Ctl("button", "Greet", "invoke"), new FakeDesktop.Ctl("button", "Nothing", "invoke"), label);
        d.OnInvoke = (_, c) => { if (c.Name == "Greet") label.Name = "Hello, Ali!"; };
        var a = rig.Authority.Mint(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "press", RunAuthority.HashTranscript("press"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null), reg.Definitions.Select(x => x.Name), TimeSpan.FromMinutes(5));
        async Task<ToolResult> Press(string name)
        {
            var obs = await broker.DispatchAsync(new ToolRequest(Guid.Empty, "o" + name, Guid.NewGuid().ToString(), 1, "ui_observe", new JsonObject { ["windowId"] = w.Id }), a, CancellationToken.None);
            var id = obs.ObservedState!["elements"]!.AsArray().First(e => e!["name"]!.GetValue<string>() == name)!["id"]!.GetValue<string>();
            return await broker.DispatchAsync(new ToolRequest(Guid.Empty, "p" + name, Guid.NewGuid().ToString(), 1, "ui_invoke", new JsonObject { ["windowId"] = w.Id, ["elementId"] = id }), a, CancellationToken.None);
        }
        var greet = await Press("Greet");
        Assert.True(greet.Verified, greet.Message);
        Assert.Contains("Hello, Ali!", greet.Message);
        var nothing = await Press("Nothing");
        Assert.False(nothing.Verified);                                                // no observable postcondition: stays honest
    }
}
