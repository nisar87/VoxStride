using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §14 recovery (handoff item 4): when the action itself failed, the same call is never repeated; one materially
/// different method may follow; once that has failed too, the tools that failed are not tried again in that assignment
/// and the assistant is told to stop and report. Other failure kinds keep their own rules.
/// </summary>
public sealed class ActionFailedRecoveryTests
{
    private static ToolDefinition Def(string name) => new(name, "test", Schema.Object(("x", Schema.Str("x", null, 40), false)), RiskTier.Moderate, true);
    private static JsonObject A(string x) => new() { ["x"] = x };
    private static ToolResult Failed(string code = "save_failed") => ToolResult.Fail(code, "It didn't work.");
    private readonly TaskLedger _ledger = new(TaskRequirements.Extract("save the picture"));

    private ToolResult? Try(string tool, JsonObject args, ToolResult outcome)
    {
        _ledger.Enforce(Def(tool), args, out var refusal);
        if (refusal is not null) { _ledger.Record(tool, args, refusal, true); return refusal; }
        _ledger.Record(tool, args, outcome, true);
        return null;
    }

    [Fact]
    public void TheSameCallIsNotRepeatedAfterTheActionItselfFailed()
    {
        Assert.Null(Try("ui_press_keys", A("ctrl+s"), Failed()));
        var again = Try("ui_press_keys", A("ctrl+s"), Failed());
        Assert.Equal("repeated_failure", again?.ErrorCode);
        Assert.Contains("materially different", again!.Message);
    }

    [Fact]
    public void OneDifferentMethodIsAllowedAndThenItStops()
    {
        Assert.Null(Try("ui_press_keys", A("ctrl+s"), Failed()));
        Assert.Contains("Don't repeat the same call", _ledger.NextStepAfter(Failed()));
        Assert.Null(Try("ui_invoke", A("File > Save"), Failed()));          // the different method runs, and fails too
        Assert.Contains("Don't try more variations", _ledger.NextStepAfter(Failed()));
        var third = Try("ui_press_keys", A("ctrl+shift+s"), Failed());       // a variation of a tool that already failed
        Assert.Equal("repeated_failure", third?.ErrorCode);
        Assert.Contains("Tell the user", third!.Message);
        Assert.Null(Try("files_check_saved", A("house.png"), ToolResult.Ok(new JsonObject(), "ok", true)));   // other tools still run
    }

    [Fact]
    public void ADifferentMethodThatWorksEndsTheMatter()
    {
        Assert.Null(Try("ui_press_keys", A("ctrl+s"), Failed()));
        Assert.Null(Try("ui_invoke", A("File > Save"), ToolResult.Ok(new JsonObject(), "Saved.", true)));
        Assert.Null(Try("ui_press_keys", A("ctrl+z"), ToolResult.Ok(new JsonObject(), "ok", true)));        // the tool itself isn't banned
    }

    [Fact]
    public void OtherFailureKindsKeepTheirOwnRules()
    {
        // a stale screen may be retried once after looking again: the identical call is refused only after two failures
        Assert.Null(Try("ui_invoke", A("e5"), Failed("element_stale")));
        Assert.Null(Try("ui_invoke", A("e5"), Failed("element_stale")));
        Assert.Equal("repeated_failure", Try("ui_invoke", A("e5"), Failed("element_stale"))?.ErrorCode);
        Assert.Equal(FailureKinds.NextStep(FailureKind.StaleState), _ledger.NextStepAfter(Failed("element_stale")));
        Assert.Equal(FailureKinds.NextStep(FailureKind.Permission), _ledger.NextStepAfter(Failed("path_not_allowed")));
    }
}

/// <summary>Windows CI finding (2026-12-04): words inside a folder path were read as the request ("…\Documents\…" made
/// "save it as PNG" a request for 2 pictures).</summary>
public sealed class RequirementsIgnorePathWordsTests
{
    [Theory]
    [InlineData(@"Draw a house in 'Paint' and save it as PNG to 'C:\Users\me\Documents\vx\house-1a2b3c.png'.", "png")]
    [InlineData(@"make a pdf report and save it in D:\Reports\Documents\2026", "pdf")]
    [InlineData("save a word document to ~/Documents/letters/", "docx")]
    public void OnePathOneDeliverable(string words, string format)
    {
        var r = TaskRequirements.Extract(words);
        Assert.True(r.Needed <= 1, $"needed {r.Needed}");
        Assert.Contains(format, r.Formats);
    }

    [Fact]
    public void PluralsOutsideThePathStillCount() =>
        Assert.Equal(2, TaskRequirements.Extract(@"create pdf files for the sales and save them to C:\Out").Needed);

    [Fact]
    public void UrlsAreNotPaths() =>
        Assert.Equal("chrome", TaskRequirements.Extract("open https://example.com/docs/files in chrome").Browser);
}
