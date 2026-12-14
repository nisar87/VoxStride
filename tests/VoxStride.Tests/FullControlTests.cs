using VoxStride.Contracts;
using VoxStride.Core.Live;
using VoxStride.Core.Policy;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// Owner decision 2026-12-04 (ADR-0015): Full control answers approvals automatically for a chosen time, logs every
/// action, and still never acts without the user's own words, after untrusted content, for money or for permanent deletion.
/// </summary>
public sealed class FullControlTests : IDisposable
{
    private readonly ManualTime _time = new();
    private readonly TempDir _dir = new();
    private readonly FullControl _fc;

    public FullControlTests() => _fc = new FullControl(_time, Path.Combine(_dir.Path, "full-control-log.jsonl"));

    public void Dispose() { _fc.Dispose(); _dir.Dispose(); }

    private static ApprovalRequest Req(string op, string title, params string[] lines) =>
        new(Guid.NewGuid(), "tool", op, "digest", title, lines, RiskTier.Moderate);

    [Fact]
    public void It_is_off_until_turned_on_and_turns_itself_off_at_the_chosen_time()
    {
        Assert.False(_fc.IsOn);
        _fc.TurnOn(TimeSpan.FromMinutes(30), "Settings");
        Assert.True(_fc.IsOn);
        _time.Advance(TimeSpan.FromMinutes(29));
        Assert.True(_fc.IsOn);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(_fc.IsOn);
    }

    [Fact]
    public void Durations_are_kept_between_5_minutes_and_8_hours()
    {
        _fc.TurnOn(TimeSpan.FromSeconds(10), "test");
        Assert.Equal(_time.GetUtcNow() + FullControl.MinDuration, _fc.Until);
        _fc.TurnOn(TimeSpan.FromDays(3), "test");
        Assert.Equal(_time.GetUtcNow() + FullControl.MaxDuration, _fc.Until);
    }

    [Fact]
    public void Approvals_are_automatic_only_for_the_users_own_words_and_never_for_money_untrusted_or_permanent_deletion()
    {
        _fc.TurnOn(TimeSpan.FromHours(1), "test");
        var words = "move my photos into a new folder";
        Assert.True(_fc.MayAutoApprove(Req("files.move_batch", "Move 12 photos?"), words, false, out _));
        Assert.True(_fc.MayAutoApprove(Req("files.recycle", "Move 3 files to the Recycle Bin?"), "delete the old screenshots", false, out _));
        Assert.False(_fc.MayAutoApprove(Req("files.move_batch", "Move?"), null, false, out var w1)); Assert.Equal("no user words", w1);
        Assert.False(_fc.MayAutoApprove(Req("files.move_batch", "Move?"), "(no user words heard)", false, out _));
        Assert.False(_fc.MayAutoApprove(Req("files.move_batch", "Move?"), words, careful: true, out var w2)); Assert.Equal("after untrusted content", w2);
        Assert.False(_fc.MayAutoApprove(Req("task.confirm_after_untrusted", "Allow?"), words, false, out _));
        Assert.False(_fc.MayAutoApprove(Req("files.move_batch", "Move?") with { AfterUntrusted = true }, words, false, out _));
        Assert.False(_fc.MayAutoApprove(Req("web.submit_form", "Submit the form?", "Button: Pay now"), "pay the bill", false, out var w3)); Assert.Equal("money", w3);
        Assert.False(_fc.MayAutoApprove(Req("web.irreversible_click", "Click 'Place your order'?"), "order it", false, out _));
        Assert.False(_fc.MayAutoApprove(Req("files.cleanup_temp_permanent", "Delete 40 temp files permanently?"), "clean temp", false, out var w4)); Assert.Equal("permanent deletion", w4);
        _fc.TurnOff("test");
        Assert.False(_fc.MayAutoApprove(Req("files.move_batch", "Move?"), words, false, out var w5)); Assert.Equal("off", w5);
    }

    [Fact] // audit F-06, F-10
    public void Shutdown_uninstall_routines_and_anything_called_permanent_are_still_asked()
    {
        _fc.TurnOn(TimeSpan.FromHours(1), "test");
        Assert.False(_fc.MayAutoApprove(Req("system.power", "Shut down the PC?"), "band kar do", false, out var w1)); Assert.Equal("always asked", w1);
        Assert.False(_fc.MayAutoApprove(Req("pc.uninstall_app", "Uninstall Zoom?"), "remove zoom", false, out _));
        Assert.False(_fc.MayAutoApprove(Req("routines.create", "Do this every day at 19:00: Repeat my report"), "do my report every day at 7 PM", false, out var w2)); Assert.Equal("always asked", w2);
        // the routine card says "permanently" only in its detail lines: the lines are read too
        Assert.False(_fc.MayAutoApprove(Req("routines.create", "Do this every day at 19:00: Clean temporary files",
            "What: permanently deletes temporary files older than 24 hours from your Temp folder."), "clean temporary files every day at 7 PM", false, out var w3));
        Assert.Equal("permanent deletion", w3);
        Assert.False(_fc.MayAutoApprove(Req("files.something", "Remove 3 files", "These files are deleted permanently."), "remove them", false, out _));
    }

    [Theory] // audit F-10: money is not only an English word
    [InlineData("Button: ادائیگی کریں")]
    [InlineData("Button: Abhi khareedein")]
    [InlineData("Total: Rs 2,500")]
    [InlineData("Total: 49 PKR")]
    [InlineData("Confirm €19.99")]
    public void Money_is_recognised_in_urdu_roman_urdu_and_by_currency_amounts(string line)
    {
        _fc.TurnOn(TimeSpan.FromHours(1), "test");
        Assert.False(_fc.MayAutoApprove(Req("web.submit_form", "Submit the form?", line), "submit it", false, out var why));
        Assert.Equal("money", why);
    }

    private sealed class NeverClick : IUserApproval
    {
        public int Asked;
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) { Asked++; return Task.FromResult<Approval?>(null); }
    }

    [Fact]
    public async Task The_approval_path_answers_by_itself_logs_it_and_still_asks_for_money()
    {
        var click = new NeverClick();
        var approvals = new LiveApproval(click, _time) { FullControl = _fc, WordsOf = _ => "move the invoices to Documents" };
        _fc.TurnOn(TimeSpan.FromMinutes(30), "voice");
        var ok = await approvals.RequestAsync(Req("files.move_batch", "Move 4 invoices to Documents?"), CancellationToken.None);
        Assert.NotNull(ok);
        Assert.Equal("full-control", ok!.Evidence);
        Assert.Equal(0, click.Asked);
        Assert.Contains(_fc.Entries, e => e.Action == "Move 4 invoices to Documents?" && e.Words == "move the invoices to Documents" && e.Result.Contains("automatically"));
        Assert.Null(await approvals.RequestAsync(Req("web.submit_form", "Submit payment?", "Pay 2,500 PKR"), CancellationToken.None));
        Assert.Equal(1, click.Asked);                                              // money went to the user
        var file = File.ReadAllLines(Path.Combine(_dir.Path, "full-control-log.jsonl"));
        Assert.Contains(file, l => l.Contains("Move 4 invoices"));
    }

    [Theory]
    [InlineData("Turn on full control", FullControl.VoiceKind.On, null)]
    [InlineData("please turn on full control for 2 hours", FullControl.VoiceKind.On, 120)]
    [InlineData("switch on admin mode for 45 minutes", FullControl.VoiceKind.On, 45)]
    [InlineData("turn on full control for half an hour", FullControl.VoiceKind.On, 30)]
    [InlineData("full control on karo", FullControl.VoiceKind.On, null)]
    [InlineData("Turn off full control.", FullControl.VoiceKind.Off, null)]
    [InlineData("full control band karo", FullControl.VoiceKind.Off, null)]
    [InlineData("what is full control", FullControl.VoiceKind.None, null)]
    public void Voice_phrases(string said, FullControl.VoiceKind kind, int? minutes)
    {
        var (k, d) = FullControl.ParseVoice(said);
        Assert.Equal(kind, k);
        Assert.Equal(minutes, d is { } x ? (int)x.TotalMinutes : null);
    }
}
