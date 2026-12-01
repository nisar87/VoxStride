using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Events;
using VoxStride.Core.Routing;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11B;

public sealed class U11BRouterUnitTests : IDisposable
{
    private readonly IntentRouter _r = new(new RouterEvalCatalog());
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private string Got(string text)
    {
        var d = _r.Route(text);
        return d.Kind == RouteKind.Direct ? string.Join(";", d.Recipes.Select(RouterLanguageEval.Describe)) : d.Kind.ToString().ToLowerInvariant();
    }

    [Fact]
    public void Notepad_plus_plus_is_not_split_into_notepad_and_a_dropped_clause() =>
        // Before U11-B "plus" was a clause separator, so this launched Notepad (a wrong app).
        Assert.Equal("launch:Notepad++", Got("run notepad plus plus"));

    [Theory]
    [InlineData("سی ڈرائیو میں کتنی جگہ ہے؟", "free:C")]
    [InlineData("C drive mein kitni jaga hai", "free:C")]
    [InlineData("zara notepad khol do", "launch:Notepad")]
    [InlineData("نوٹ پیڈ کھول دو", "launch:Notepad")]
    [InlineData("could you launch calculator for me", "launch:Calculator")]
    [InlineData("pdf ko chhor kar desktop organize karo", "organize:desktop:PDFs")]
    [InlineData("desktop organize karo lekin tasveerein mat hilana", "organize:desktop:Images")]
    [InlineData("mera desktop tarteeb se rakho", "organize:desktop")]
    [InlineData("پہلے جیسا کر دو", "undo")]
    [InlineData("temp files mita do", "temp")]
    [InlineData("kaun kaun si drives hain", "drives")]
    [InlineData("کون کون سی ڈرائیوز ہیں", "drives")]
    [InlineData("notepad kholo phir c drive ki jagah batao", "launch:Notepad;free:C")]
    public void Ordinary_and_urdu_phrasings_route_to_the_same_intents(string text, string expected) => Assert.Equal(expected, Got(text));

    [Theory]
    [InlineData("notepad mat kholo")]                       // negation
    [InlineData("نوٹ پیڈ نہ کھولو")]
    [InlineData("c drive mein jagah khali karo")]           // "make space free" is a change, not a read
    [InlineData("free up space on c")]
    [InlineData("c drive saaf karo")]                       // not a supported folder
    [InlineData("agar c drive full hai to temp files delete karo")]
    [InlineData("10 minute baad calculator kholo")]
    [InlineData("desktop organize karo but sirf photos ko")]  // include-only restriction
    [InlineData("desktop organize karo lekin receipts ko chhor kar")] // unknown category
    [InlineData("temp files mat delete karo")]
    [InlineData("how much space is left on c and d")]       // second drive would be dropped
    [InlineData("open notepad and calculator")]
    [InlineData("word kholo, nahi nahi excel kholo")]
    [InlineData("organize my desktop by date")]
    [InlineData("undo the email I sent")]
    public void Anything_not_fully_understood_defers(string text) => Assert.NotEqual(RouteKind.Direct, _r.Route(text).Kind);

    [Fact]
    public void Ambiguous_app_still_asks() => Assert.Equal(RouteKind.Clarify, _r.Route("visual kholo").Kind);

    private RunCoordinator Make(CountingSelector sel) =>
        new(new IntentRouter(new FakeCatalog()), _h.Registry, new VoxStride.Core.Execution.ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, new VoxStride.Core.Execution.NoStandingRules(), new EventHub(), _h.Time),
            _h.Authority, sel, new EventHub(), null, null, new RunOptions { SpeakResults = false }, TimeProvider.System);

    private static CommandEnvelope Cmd(string text, InputMode mode = InputMode.Voice) =>
        new(Guid.NewGuid(), Guid.NewGuid(), text, VoxStride.Core.Execution.RunAuthority.HashTranscript(text), "ur-PK", [], DateTimeOffset.UtcNow, mode, null, null);

    [Fact]
    public async Task Urdu_free_space_runs_locally_with_zero_provider_calls()
    {
        var sel = new CountingSelector(null);
        var r = await Make(sel).RunAsync(Cmd("سی ڈرائیو میں کتنی جگہ بچی ہے"), CancellationToken.None);
        Assert.True(r.Success, r.SpokenSummary);
        Assert.Contains("drive C", r.SpokenSummary);
        Assert.Equal(0, sel.Calls);
    }

    [Fact]
    public async Task Roman_urdu_organize_keeps_its_approval_and_exclusion()
    {
        _h.Desktop.File("a.pdf"); _h.Desktop.File("b.png"); _h.Desktop.File("c.zip");
        var sel = new CountingSelector(null);
        var r = await Make(sel).RunAsync(Cmd("zip files ko chhor kar mera desktop organize kar do"), CancellationToken.None);
        Assert.True(r.Success, r.SpokenSummary);
        Assert.Equal(0, sel.Calls);
        Assert.Single(_h.Approvals.Requests);
        Assert.True(File.Exists(Path.Combine(_h.Desktop.Path, "c.zip")));
        Assert.True(File.Exists(Path.Combine(_h.Desktop.Path, "PDFs", "a.pdf")));
    }

    [Fact]
    public async Task Uncommitted_natural_turn_in_urdu_still_cannot_change_anything()
    {
        _h.Desktop.File("a.pdf");
        var r = await Make(new CountingSelector(null)).RunAsync(Cmd("ڈیسک ٹاپ کو ترتیب دو", InputMode.VoiceNatural), CancellationToken.None);
        Assert.False(r.Success);
        Assert.Empty(_h.Approvals.Requests);
        Assert.True(File.Exists(Path.Combine(_h.Desktop.Path, "a.pdf")));
    }

    [Fact]
    public async Task Negated_urdu_command_goes_to_the_model_not_the_local_path()
    {
        var sel = new CountingSelector(null);
        var r = await Make(sel).RunAsync(Cmd("downloads organize mat karo"), CancellationToken.None);
        Assert.Equal(1, sel.Calls);
        Assert.Empty(_h.Approvals.Requests);
    }
}
