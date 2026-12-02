using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Owner correction phase 2026-12-02, P2/P5: task-level requirements and acceptance.</summary>
public sealed class TaskRequirementsTests
{
    [Fact]
    public void TheOwnersRequestNeedsSeveralSeparatePdfs()
    {
        var r = TaskRequirements.Extract("Create separate PDF files containing weather information for different cities in Pakistan");
        Assert.True(r.Formats.SequenceEqual(["pdf"]));
        Assert.True(r.Separate);
        Assert.True(r.Needed >= 2);
    }

    [Theory]
    [InlineData("make a pdf for Lahore, Karachi and Islamabad weather, one for each city", "pdf", 3)]
    [InlineData("Lahore, Karachi aur Quetta ke liye alag alag PDF banao", "pdf", 3)]
    [InlineData("create 3 separate Word documents about Paris, Rome and Madrid", "docx", 3)]
    [InlineData("put each of Monday, Tuesday and Friday in separate excel sheets", "xlsx", 3)]
    [InlineData("make two PowerPoint presentations: one on solar and one on wind", "pptx", 2)]
    public void FormatsCountsAndItemsAreReadGenerally(string words, string format, int needed)
    {
        var r = TaskRequirements.Extract(words);
        Assert.Contains(format, r.Formats);
        Assert.Equal(needed, r.Needed);
    }

    [Fact]
    public void NamedItemsAreKept()
    {
        var r = TaskRequirements.Extract("create separate PDFs for Lahore, Karachi and Islamabad");
        Assert.True(r.Items.SequenceEqual(["Lahore", "Karachi", "Islamabad"]), string.Join("|", r.Items));
    }

    [Theory]
    [InlineData("open youtube in google chrome", "chrome")]
    [InlineData("search this in Chrome please", "chrome")]
    [InlineData("use firefox to open the site", "firefox")]
    [InlineData("Edge mein kholo", "msedge")]
    public void TheRequestedBrowserIsRead(string words, string browser) => Assert.Equal(browser, TaskRequirements.Extract(words).Browser);

    [Fact]
    public void PlainChatHasNoRequirements()
    {
        Assert.False(TaskRequirements.Extract("how are you today?").Any);
        Assert.False(TaskRequirements.Extract("what's the weather in Lahore and Karachi").Any);
    }

    [Fact]
    public void FolderIsRead() => Assert.Equal("Desktop", TaskRequirements.Extract("save a pdf on my desktop").Folder);

    private static ToolResult Created(string path, bool verified = true) =>
        new(ToolOutcome.Success, new JsonObject { ["path"] = path }, null, "created", verified, false, [path], null, TimeSpan.Zero);

    private static JsonObject Doc(string format, string name, string text) => new() { ["format"] = format, ["name"] = name, ["text"] = text };

    [Fact]
    public void TheReportedFailureIsNotAFinishedTask()
    {
        // what happened: one DOCX instead of separate PDFs, then a second DOCX with the same information
        var ledger = new TaskLedger(TaskRequirements.Extract("Create separate PDF files containing weather information for different cities in Pakistan"));
        const string weather = "# Weather\nToday: sunny, 31 °C, humidity 40 %, wind 12 km/h from the north-west.";
        ledger.Record("files_create_document", Doc("docx", "Lahore weather", weather.Replace("Weather", "Lahore weather")), Created(@"C:\Users\u\Documents\Lahore weather.docx"), true);
        ledger.Record("files_create_document", Doc("docx", "Islamabad weather", weather.Replace("Weather", "Islamabad weather")), Created(@"C:\Users\u\Documents\Islamabad weather.docx"), true);
        var p = ledger.Progress();
        Assert.False(p.Finished);
        Assert.NotEqual(TaskVerdict.Verified, p.Verdict);
        Assert.Contains(p.Problems, x => x.Contains("Word document") && x.Contains("PDF"));      // wrong format is named
        Assert.Contains(p.Missing, x => x.Contains("PDF"));                                      // the PDFs are still missing
        Assert.NotNull(ledger.UserSummary());
        Assert.Contains("NOT finished", ledger.ToJson()["instruction"]!.GetValue<string>());
    }

    [Fact]
    public void SamePdfContentForTwoCitiesIsCaught()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("create separate PDFs for Lahore and Islamabad weather"));
        ledger.Record("files_create_document", Doc("pdf", "Lahore weather", "# Lahore\nSunny, 31 °C, humidity 40 %, light wind."), Created(@"C:\d\Lahore weather.pdf"), true);
        ledger.Record("files_create_document", Doc("pdf", "Islamabad weather", "# Islamabad\nSunny, 31 °C, humidity 40 %, light wind."), Created(@"C:\d\Islamabad weather.pdf"), true);
        var p = ledger.Progress();
        Assert.Contains(p.Problems, x => x.Contains("same content"));
        Assert.Equal(TaskVerdict.Partial, p.Verdict);
    }

    [Fact]
    public void EveryCityWithItsOwnPdfIsVerified()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("create separate PDFs for Lahore, Karachi and Islamabad weather"));
        ledger.Record("files_create_document", Doc("pdf", "Lahore weather", "# Lahore\nSunny, 31 °C, humidity 40 %."), Created(@"C:\d\Lahore weather.pdf"), true);
        Assert.Equal(TaskVerdict.Partial, ledger.Progress().Verdict);
        Assert.Contains(ledger.Progress().Missing, m => m.Contains("Karachi"));
        ledger.Record("files_create_document", Doc("pdf", "Karachi weather", "# Karachi\nHumid, 29 °C, sea breeze, humidity 70 %."), Created(@"C:\d\Karachi weather.pdf"), true);
        ledger.Record("files_create_document", Doc("pdf", "Islamabad weather", "# Islamabad\nCool, 22 °C, clear sky, humidity 35 %."), Created(@"C:\d\Islamabad weather.pdf"), true);
        var p = ledger.Progress();
        Assert.True(p.Finished);
        Assert.Equal(TaskVerdict.Verified, p.Verdict);
        Assert.Null(ledger.UserSummary());
    }

    [Fact]
    public void AnUnverifiedFileIsNeverReportedDone()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("make a pdf of my notes"));
        ledger.Record("files_create_document", Doc("pdf", "notes", "# Notes\nSome text here that is long enough."), Created(@"C:\d\notes.pdf", verified: false), true);
        Assert.NotEqual(TaskVerdict.Verified, ledger.Progress().Verdict);
    }

    [Fact]
    public void ALimitationIsBlockedNotFailedOrSilentlySwitched()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("make a pdf of this urdu poem"));
        ledger.Record("files_create_document", Doc("pdf", "poem", "x"), ToolResult.Fail("pdf_script_unsupported", "can't"), true);
        var p = ledger.Progress();
        Assert.Equal(TaskVerdict.Blocked, p.Verdict);
        Assert.Contains("don't switch format", ledger.ToJson()["instruction"]!.GetValue<string>());
    }

    [Fact]
    public void AStepInTheWrongBrowserIsAProblem()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("open the BBC website in Chrome"));
        ledger.Record("browser_open", new JsonObject(), new ToolResult(ToolOutcome.Success, new JsonObject { ["browser"] = "msedge" }, null, "opened", true, false, [], null, TimeSpan.Zero), true);
        Assert.Contains(ledger.Progress().Problems, x => x.Contains("Microsoft Edge") && x.Contains("Google Chrome"));
    }

    [Fact]
    public void AFileOutsideTheRequestedFolderIsAProblem()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("save a pdf report on my desktop"));
        ledger.Record("files_create_document", Doc("pdf", "report", "# Report\nEnough text to count as content here."), Created(@"C:\Users\u\Documents\report.pdf"), true);
        Assert.Contains(ledger.Progress().Problems, x => x.Contains("outside Desktop"));
    }
}

public sealed class TaskRequirementsScopeTests
{
    [Theory]
    [InlineData("organize the files on my desktop")]
    [InlineData("delete 3 files from downloads")]
    [InlineData("read the pdf in my documents")]
    [InlineData("compare these two documents")]
    public void ActionsOnExistingFilesAreNotDeliverableCounts(string words)
    {
        var r = TaskRequirements.Extract(words);
        Assert.Null(r.Count);
        Assert.True(r.MinCount < 2);
        Assert.False(r.Separate);
    }

    [Fact]
    public void AFormatNamedAsTheOutputCountsWithoutAVerb() => Assert.Contains("pdf", TaskRequirements.Extract("the Lahore weather as a PDF please").Formats);
}

public sealed class TaskRequirementsFolderScopeTests
{
    [Fact]
    public void ReadingFromAFolderIsNotADestination() => Assert.False(TaskRequirements.Extract("read the pdf in my documents").Any);
}

public sealed class TaskRequirementsFileNameTests
{
    [Fact]
    public void AnInputFileNameIsNotTheOutputFormat() =>
        Assert.DoesNotContain("csv", TaskRequirements.Extract("make this week's sales report from sales-w47.csv on my desktop").Formats);
}

public sealed class RepeatedActionTests
{
    private static readonly ToolDefinition Create = new("files_create_document", "c", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }, RiskTier.LowReversible, true);
    private static readonly ToolDefinition Scroll = new("ui_scroll", "s", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }, RiskTier.LowReversible, true);
    private static readonly ToolDefinition Read = new("files_read_document", "r", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }, RiskTier.Read, false);

    [Fact]
    public void TheSameFileIsNotCreatedTwice()
    {
        var ledger = new TaskLedger(TaskRequirements.None);
        var args = new JsonObject { ["format"] = "pdf", ["name"] = "Lahore", ["text"] = "x" };
        ledger.Enforce(Create, args, out var first);
        Assert.Null(first);
        ledger.Record(Create.Name, args, ToolResult.Ok(new JsonObject { ["path"] = "/d/Lahore.pdf" }, "ok", true), true);
        ledger.Enforce(Create, (JsonObject)args.DeepClone(), out var again);
        Assert.Equal("already_done", again!.ErrorCode);
        ledger.Enforce(Create, new JsonObject { ["format"] = "pdf", ["name"] = "Karachi", ["text"] = "y" }, out var other);
        Assert.Null(other);                                                  // a different file is fine
    }

    [Fact]
    public void ScrollingTwiceIsAllowed()
    {
        var ledger = new TaskLedger(TaskRequirements.None);
        var args = new JsonObject { ["direction"] = "down" };
        ledger.Record(Scroll.Name, args, ToolResult.Ok(null, "ok", true), true);
        ledger.Enforce(Scroll, args, out var r);
        Assert.Null(r);
    }

    [Fact]
    public void AThirdIdenticalFailureIsNotAttempted()
    {
        var ledger = new TaskLedger(TaskRequirements.None);
        var args = new JsonObject { ["path"] = "Desktop/missing.pdf" };
        for (var i = 0; i < 2; i++)
        {
            ledger.Enforce(Read, args, out var ok);
            Assert.Null(ok);
            ledger.Record(Read.Name, args, ToolResult.Fail("not_found", "no"), false);
        }
        ledger.Enforce(Read, args, out var third);
        Assert.Equal("repeated_failure", third!.ErrorCode);
    }
}
