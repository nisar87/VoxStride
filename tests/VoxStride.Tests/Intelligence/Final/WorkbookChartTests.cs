using System.IO.Compression;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>Native Excel charts in new workbooks: built from header names, verified by reading the chart part back
/// independently, refused honestly when the data can't be charted.</summary>
public sealed class WorkbookChartTests : IDisposable
{
    private readonly DocHarness _d = new();
    public void Dispose() => _d.Dispose();

    private static JsonArray Rows(params string[][] rows) => new(rows.Select(r => (JsonNode?)new JsonArray(r.Select(c => (JsonNode?)c).ToArray())).ToArray());

    private static JsonArray Sales() => Rows(["Month", "Lahore", "Karachi"], ["Jan", "120", "90"], ["Feb", "135.5", "101"], ["Mar", "150", "99"]);

    private Task<ToolResult> Create(string name, JsonObject chart, JsonArray? rows = null) => _d.Call("files_create_document", new JsonObject
    {
        ["folder"] = "Desktop", ["name"] = name, ["format"] = "xlsx", ["open"] = false, ["rows"] = rows ?? Sales(), ["sheetName"] = "Sales 2026", ["chart"] = chart,
    });

    private static string ChartPart(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var r = new StreamReader(zip.GetEntry("xl/charts/chart1.xml")!.Open());
        return r.ReadToEnd();
    }

    [Theory]
    [InlineData("column", "<c:barDir val=\"col\"/>")]
    [InlineData("bar", "<c:barDir val=\"bar\"/>")]
    [InlineData("line", "<c:lineChart>")]
    public async Task A_chart_is_written_linked_and_verified_against_the_cells(string type, string marker)
    {
        var r = await Create("Sales " + type, new JsonObject { ["type"] = type, ["title"] = "Sales by city", ["category"] = "month", ["values"] = new JsonArray("Lahore", "Karachi") });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified, r.Message);
        var xml = ChartPart(Path.Combine(_d.H.Desktop.Path, $"Sales {type}.xlsx"));
        Assert.Contains(marker, xml, StringComparison.Ordinal);
        Assert.Contains("&apos;Sales 2026&apos;!$C$2:$C$4", xml, StringComparison.Ordinal);       // the Karachi series points at its cells
        Assert.Contains("<c:v>135.5</c:v>", xml, StringComparison.Ordinal);               // cached so it shows before recalculation
        Assert.Contains("Sales by city", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pie_needs_exactly_one_value_column_and_charts_need_plain_numbers()
    {
        var pie = await Create("Pie ok", new JsonObject { ["type"] = "pie", ["category"] = "Month", ["values"] = new JsonArray("Lahore") });
        Assert.True(pie.Verified, pie.Message);
        var twoPie = await Create("Pie two", new JsonObject { ["type"] = "pie", ["category"] = "Month", ["values"] = new JsonArray("Lahore", "Karachi") });
        Assert.Equal("chart_invalid", twoPie.ErrorCode);
        var text = await Create("Bad", new JsonObject { ["type"] = "column", ["category"] = "Month", ["values"] = new JsonArray("Lahore") },
            Rows(["Month", "Lahore"], ["Jan", "about 120"]));
        Assert.Equal("chart_invalid", text.ErrorCode);
        Assert.Contains("isn't a plain number", text.Message, StringComparison.Ordinal);
        var missing = await Create("Missing", new JsonObject { ["type"] = "column", ["category"] = "Month", ["values"] = new JsonArray("Quetta") });
        Assert.Equal("chart_invalid", missing.ErrorCode);
        Assert.False(File.Exists(Path.Combine(_d.H.Desktop.Path, "Bad.xlsx")));
    }

    [Fact]
    public async Task The_read_back_catches_a_chart_that_shows_different_numbers()
    {
        var r = await Create("Tamper", new JsonObject { ["type"] = "column", ["category"] = "Month", ["values"] = new JsonArray("Lahore") });
        Assert.True(r.Verified);
        var path = Path.Combine(_d.H.Desktop.Path, "Tamper.xlsx");
        var sheets = new List<SheetSpec> { new("Sales 2026", [["Month", "Lahore"], ["Jan", "120"], ["Feb", "135.5"], ["Mar", "150"]], new ChartSpec("column", null, 0, [1])) };
        Assert.Empty(CreateDocumentTool.CheckCharts(path, sheets));
        // the same file checked against different cells must fail: the check reads the chart, not the request
        var other = new List<SheetSpec> { sheets[0] with { Rows = [["Month", "Lahore"], ["Jan", "121"], ["Feb", "135.5"], ["Mar", "150"]] } };
        Assert.Contains(CreateDocumentTool.CheckCharts(path, other), p => p.Contains("different number", StringComparison.Ordinal));
        // a chart part that isn't linked from the sheet is reported
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.GetEntry("xl/worksheets/_rels/sheet1.xml.rels")!.Delete();
        Assert.Contains(CreateDocumentTool.CheckCharts(path, sheets), p => p.Contains("isn't linked", StringComparison.Ordinal));
    }
}
