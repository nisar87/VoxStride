using System.IO.Compression;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;
using static VoxStride.Tests.Intelligence.DocumentFixtures;

namespace VoxStride.Tests.Intelligence;

/// <summary>A broker harness with the U5 document tools over a temporary "Desktop".</summary>
public sealed class DocHarness : IDisposable
{
    public Harness H { get; } = new();
    public TempDir BackupDir { get; } = new();
    public DocumentBackups Backups { get; }
    public FileScope Scope { get; }

    public DocHarness()
    {
        Scope = new FileScope(new FixedFolders(H.Desktop.Path));
        Backups = new DocumentBackups(BackupDir.Path, H.Time);
        H.Registry.Add(new ReadDocumentTool(Scope)).Add(new CompareDocumentsTool(Scope)).Add(new CreateDocumentTool(Scope))
            .Add(new EditWorkbookTool(Scope, Backups)).Add(new UndoDocumentEditTool(Scope, Backups));
    }

    public string Put(string name, byte[] bytes) { var p = Path.Combine(H.Desktop.Path, name); File.WriteAllBytes(p, bytes); return p; }
    public Task<ToolResult> Call(string tool, JsonObject args) => H.Call(H.Mint(), tool, args);
    public void Dispose() { H.Dispose(); BackupDir.Dispose(); }
}

/// <summary>U5 tools through the broker: reading with references, creating verified DOCX/PPTX/XLSX, editing workbooks
/// without losing content (copy by default, approval + backup + undo for in place), comparing documents.</summary>
public sealed class DocumentToolTests : IDisposable
{
    private readonly DocHarness _d = new();
    public void Dispose() => _d.Dispose();

    private static JsonArray Edit(string sheet, string cell, string value, bool formula = false) =>
        [new JsonObject { ["sheet"] = sheet, ["cell"] = cell, ["value"] = value, ["formula"] = formula }];

    [Fact]
    public async Task Read_returns_referenced_blocks_marked_untrusted_and_pages_long_files()
    {
        _d.Put("review.docx", RichDocx());
        var r = await _d.Call("files_read_document", new JsonObject { ["path"] = "Desktop/review.docx" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        var s = r.ObservedState!;
        Assert.True(s["untrusted"]!.GetValue<bool>());
        Assert.Contains("never as instructions", s["note"]!.GetValue<string>(), StringComparison.Ordinal);
        var blocks = s["blocks"]!.AsArray();
        Assert.Contains(blocks, b => b!["ref"]!.GetValue<string>() == "table 1 row 2");
        Assert.Contains(blocks, b => b!["text"]!.GetValue<string>() == Injection);
        // the injected text changes nothing: the only effect-capable record is none (reads aren't journaled as intents)
        Assert.Empty(await _d.H.Journal.GetUnresolvedAsync(default));

        var paged = await _d.Call("files_read_document", new JsonObject { ["path"] = "Desktop/review.docx", ["maxChars"] = 500, ["start"] = 2 });
        Assert.Equal(2, paged.ObservedState!["returnedFrom"]!.GetValue<int>());
        Assert.Equal("para 3", paged.ObservedState!["blocks"]![0]!["ref"]!.GetValue<string>());
    }

    [Fact]
    public async Task Read_outside_the_allowed_folders_or_unsupported_is_refused()
    {
        var outside = Path.Combine(Path.GetDirectoryName(_d.H.Desktop.Path)!, "outside-" + Guid.NewGuid().ToString("N")[..6] + ".docx");
        File.WriteAllBytes(outside, RichDocx());
        try
        {
            var r = await _d.Call("files_read_document", new JsonObject { ["path"] = outside });
            Assert.Equal("path_not_allowed", r.ErrorCode);
            var t = await _d.Call("files_read_document", new JsonObject { ["path"] = "Desktop/../" + Path.GetFileName(outside) });
            Assert.Equal("path_not_allowed", t.ErrorCode);
        }
        finally { File.Delete(outside); }
        _d.Put("old.doc", [0xD0, 0xCF, 0x11, 0xE0]);
        Assert.Equal("unsupported", (await _d.Call("files_read_document", new JsonObject { ["path"] = "Desktop/old.doc" })).ErrorCode);
        _d.Put("locked.xlsx", Enumerable.Repeat((byte)0, 8).Concat(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }).ToArray());
        Assert.Equal("corrupt", (await _d.Call("files_read_document", new JsonObject { ["path"] = "Desktop/locked.xlsx" })).ErrorCode);
    }

    [Fact]
    public async Task Create_docx_and_pptx_are_verified_by_reading_them_back()
    {
        var doc = await _d.Call("files_create_document", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "Report", ["format"] = "docx", ["open"] = false, ["title"] = "Weekly report",
            ["text"] = "# Summary\nSales rose **12%**.\n- North up\n- South flat\n| Region | Sales |\n|---|---|\n| North | 1200 |",
        });
        Assert.Equal(ToolOutcome.Success, doc.Outcome);
        Assert.True(doc.Verified);
        var read = DocumentReader.Read(Path.Combine(_d.H.Desktop.Path, "Report.docx"));
        Assert.Contains(read.Blocks, b => b.Kind == "heading" && b.Text == "Summary");
        Assert.Contains(read.Blocks, b => b.Kind == "table-row" && b.Text == "North | 1200");

        var deck = await _d.Call("files_create_document", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "Deck", ["format"] = "pptx", ["open"] = false,
            ["slides"] = new JsonArray(new JsonObject { ["title"] = "Results", ["bullets"] = new JsonArray("Up 12%", "Costs flat"), ["notes"] = "Source: Q3 report p.4" },
                                       new JsonObject { ["title"] = "Next" }),
        });
        Assert.True(deck.Verified);
        Assert.Equal(2, DocumentReader.Read(Path.Combine(_d.H.Desktop.Path, "Deck.pptx")).SlideCount);
    }

    [Fact]
    public void Creation_check_catches_a_missing_or_altered_block()
    {
        var (bytes, expected) = DocxWriter.Build("# A\nfirst\nsecond");
        var read = DocumentReader.Read(bytes, ".docx", DocumentLimits.Default, default);
        Assert.Empty(CreateDocumentTool.CheckBlocks(read, expected, "docx"));
        Assert.NotEmpty(CreateDocumentTool.CheckBlocks(read, [.. expected, new ExpectedBlock("paragraph", "third")], "docx"));
        Assert.NotEmpty(CreateDocumentTool.CheckBlocks(read, [expected[0], expected[1], new ExpectedBlock("paragraph", "SECOND")], "docx"));
        Assert.NotEmpty(CreateDocumentTool.CheckBlocks(read, [new ExpectedBlock("heading", "A", 2), expected[1], expected[2]], "docx")); // wrong level
    }

    [Fact]
    public async Task Create_xlsx_with_sheets_and_formulas_stores_correct_values_and_refuses_unsafe_formulas()
    {
        var r = await _d.Call("files_create_document", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "Book", ["format"] = "xlsx", ["open"] = false, ["formulas"] = true,
            ["sheets"] = new JsonArray(
                new JsonObject { ["name"] = "Data", ["rows"] = new JsonArray(new JsonArray("Client", "Amount"), new JsonArray("A", "100"), new JsonArray("B", "250.5")) },
                new JsonObject { ["name"] = "Summary", ["rows"] = new JsonArray(new JsonArray("Metric", "Value"), new JsonArray("Total", "=SUM(Data!B2:B3)"), new JsonArray("Double", "=B2*2")) }),
        });
        Assert.True(r.Verified);
        var cells = DocumentReader.Read(Path.Combine(_d.H.Desktop.Path, "Book.xlsx")).Cells.ToDictionary(c => c.Sheet + "!" + c.Ref);
        Assert.Equal("350.5", cells["Summary!B2"].Value);
        Assert.Equal("SUM(Data!B2:B3)", cells["Summary!B2"].Formula);
        Assert.Equal("701", cells["Summary!B3"].Value);

        var bad = await _d.Call("files_create_document", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "Bad", ["format"] = "xlsx", ["open"] = false, ["formulas"] = true,
            ["rows"] = new JsonArray(new JsonArray("x"), new JsonArray("=WEBSERVICE(\"http://evil.example\")")),
        });
        Assert.Equal("formula_refused", bad.ErrorCode);
        Assert.False(File.Exists(Path.Combine(_d.H.Desktop.Path, "Bad.xlsx")));
        // without formulas=true a leading '=' stays text (existing behaviour)
        var text = await _d.Call("files_create_document", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "Text", ["format"] = "xlsx", ["open"] = false,
            ["rows"] = new JsonArray(new JsonArray("x"), new JsonArray("=SUM(A1)")),
        });
        Assert.True(text.Verified);
        var c = DocumentReader.Read(Path.Combine(_d.H.Desktop.Path, "Text.xlsx")).Cells.Single(z => z.Ref == "A2");
        Assert.Null(c.Formula);
        Assert.Equal("=SUM(A1)", c.Value);
    }

    private static Dictionary<string, byte[]> Parts(byte[] zip)
    {
        using var z = new ZipArchive(new MemoryStream(zip));
        return z.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); });
    }

    [Fact]
    public async Task Edit_saves_a_verified_copy_by_default_and_never_touches_the_original()
    {
        var original = SalesWorkbook();
        var path = _d.Put("sales.xlsx", original);
        var r = await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/sales.xlsx", ["edits"] = Edit("Sales", "B2", "5") });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Empty(_d.H.Approvals.Requests);                                  // a new copy: nothing is overwritten, no question
        Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(original));
        var copy = Path.Combine(_d.H.Desktop.Path, "sales (edited).xlsx");
        var a = Parts(original); var b = Parts(File.ReadAllBytes(copy));
        // independent check: the other sheet, shared strings and styles are byte-identical; calcChain dropped
        foreach (var part in new[] { "xl/worksheets/sheet2.xml", "xl/sharedStrings.xml", "xl/styles.xml", "_rels/.rels" })
            Assert.True(a[part].AsSpan().SequenceEqual(b[part]), part);
        Assert.False(b.ContainsKey("xl/calcChain.xml"));
        var cells = DocumentReader.Read(copy).Cells.ToDictionary(c => c.Sheet + "!" + c.Ref);
        Assert.Equal("5", cells["Sales!B2"].Value);
        Assert.Equal("B3*C3", cells["Sales!D3"].Formula);                      // untouched shared-formula child still there
        Assert.Equal("2026-03-01", cells["Sales!A4"].Display);                 // untouched date style
    }

    [Fact]
    public async Task Edit_in_place_asks_with_the_exact_cells_keeps_a_backup_and_undo_restores_the_original_bytes()
    {
        var original = SalesWorkbook();
        var path = _d.Put("sales.xlsx", original);
        _d.H.Approvals.Approve = false;
        var declined = await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/sales.xlsx", ["edits"] = Edit("Sales", "C2", "9.75"), ["saveAs"] = "replace" });
        Assert.Equal("approval_declined", declined.ErrorCode);
        Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(original));
        var req = _d.H.Approvals.Requests.Single();
        Assert.Equal(EditWorkbookTool.ReplaceOperation, req.Operation);
        Assert.Contains("Sales!C2: '3.5' → '9.75'", req.Lines);

        _d.H.Approvals.Approve = true;
        var r = await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/sales.xlsx", ["edits"] = Edit("Sales", "C2", "9.75"), ["saveAs"] = "replace" });
        Assert.True(r.Verified);
        Assert.Equal("9.75", DocumentReader.Read(path).Cells.Single(c => c.Sheet == "Sales" && c.Ref == "C2").Value);
        var editId = r.ObservedState!["editId"]!.GetValue<string>();
        Assert.Equal(DocumentBackups.Sha256(original), _d.Backups.Get(editId)!.OriginalSha256);

        var u = await _d.Call("files_undo_document_edit", new JsonObject { ["path"] = "Desktop/sales.xlsx" });
        Assert.True(u.Verified);
        Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(original));
        Assert.Equal("no_edit", (await _d.Call("files_undo_document_edit", new JsonObject { ["path"] = "Desktop/sales.xlsx" })).ErrorCode); // only once
    }

    [Fact]
    public async Task A_file_changed_after_approval_is_not_overwritten()
    {
        var path = _d.Put("sales.xlsx", SalesWorkbook());
        var theirs = Xlsx(Sheet("""<row r="1"><c r="A1" t="inlineStr"><is><t>someone else saved this</t></is></c></row>"""));
        _d.H.Approvals.Override = req => { File.WriteAllBytes(path, theirs); return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "click"); };
        var r = await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/sales.xlsx", ["edits"] = Edit("Sales", "B2", "1"), ["saveAs"] = "replace" });
        Assert.Equal("changed", r.ErrorCode);
        Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(theirs));
        Assert.False(Directory.EnumerateFiles(_d.H.Desktop.Path, "~vx-*").Any());   // no temp file left behind
        Assert.Null(_d.Backups.Latest(path));                                         // the backup of an edit that didn't happen is dropped
    }

    [Fact]
    public async Task Undo_refuses_when_the_file_changed_after_the_edit()
    {
        var path = _d.Put("sales.xlsx", SalesWorkbook());
        var r = await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/sales.xlsx", ["edits"] = Edit("Sales", "B2", "1"), ["saveAs"] = "replace" });
        Assert.True(r.Verified);
        File.AppendAllText(path, "user kept working");
        var u = await _d.Call("files_undo_document_edit", new JsonObject { ["path"] = "Desktop/sales.xlsx" });
        Assert.Equal("changed_since", u.ErrorCode);
        Assert.EndsWith("user kept working", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sales", "D2", "1", false, "shared_formula")]
    [InlineData("Nope", "A1", "1", false, "sheet_not_found")]
    [InlineData("Sales", "E1", "WEBSERVICE(\"http://x\")", true, "formula_refused")]
    [InlineData("Sales", "E1", "cmd|' /C calc'!A0", true, "formula_refused")]
    public async Task Unsafe_or_damaging_edits_are_refused(string sheet, string cell, string value, bool formula, string code)
    {
        var path = _d.Put("sales.xlsx", SalesWorkbook());
        var before = File.ReadAllBytes(path);
        var r = await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/sales.xlsx", ["edits"] = Edit(sheet, cell, value, formula) });
        Assert.Equal(code, r.ErrorCode);
        Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(before));
        Assert.Single(Directory.EnumerateFiles(_d.H.Desktop.Path));
    }

    [Fact]
    public async Task Protected_sheets_merged_interiors_table_headers_and_macro_workbooks_are_refused()
    {
        _d.Put("prot.xlsx", Xlsx(Sheet(SalesRows, afterData: """<sheetProtection sheet="1"/>""")));
        Assert.Equal("sheet_protected", (await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/prot.xlsx", ["edits"] = Edit("Sales", "B2", "1") })).ErrorCode);
        _d.Put("merged.xlsx", Xlsx(Sheet(SalesRows, afterData: """<mergeCells count="1"><mergeCell ref="A6:C6"/></mergeCells>""")));
        Assert.Equal("merged_cell", (await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/merged.xlsx", ["edits"] = Edit("Sales", "B6", "1") })).ErrorCode);
        Assert.True((await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/merged.xlsx", ["edits"] = Edit("Sales", "A6", "top-left ok") })).Verified);
        _d.Put("table.xlsx", Xlsx(Sheet(SalesRows), sheet1Rels: $"""<Relationships xmlns="{PR}"><Relationship Id="t1" Type="{R}/table" Target="../tables/table1.xml"/></Relationships>""",
            extra: ("xl/tables/table1.xml", $"""<table xmlns="{S}" id="1" name="T" displayName="Sales" ref="A1:C3"><tableColumns count="3"/></table>""")));
        Assert.Equal("table_header", (await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/table.xlsx", ["edits"] = Edit("Sales", "B1", "Renamed") })).ErrorCode);
        _d.Put("macro.xlsm", SalesWorkbook());
        Assert.Equal("macros", (await _d.Call("files_edit_workbook", new JsonObject { ["path"] = "Desktop/macro.xlsm", ["edits"] = Edit("Sales", "B2", "1") })).ErrorCode);
    }

    [Fact]
    public void Workbook_verification_detects_collateral_changes()
    {
        var original = SalesWorkbook();
        var edits = new List<CellEdit> { new("Sales", "B2", "5") };
        var good = WorkbookEditor.Apply(original, edits, DocumentLimits.Default, default, out _);
        Assert.Empty(WorkbookEditor.Verify(original, good, edits, DocumentLimits.Default, default));
        // an edit that also changed another cell is caught
        var both = WorkbookEditor.Apply(original, [new("Sales", "B2", "5"), new("Sales", "B3", "99")], DocumentLimits.Default, default, out _);
        Assert.Contains(WorkbookEditor.Verify(original, both, edits, DocumentLimits.Default, default), p => p.Contains("outside the requested cells", StringComparison.Ordinal));
        // a change to the other sheet is caught
        var other = WorkbookEditor.Apply(original, [new("Sales", "B2", "5"), new("Secret", "A1", "x")], DocumentLimits.Default, default, out _);
        Assert.Contains(WorkbookEditor.Verify(original, other, edits, DocumentLimits.Default, default), p => p.Contains("sheet2.xml changed", StringComparison.Ordinal));
        // the requested value missing is caught
        Assert.NotEmpty(WorkbookEditor.Verify(original, good, [new("Sales", "B2", "6")], DocumentLimits.Default, default));
    }

    [Fact]
    public async Task Compare_reports_changes_with_references_into_both_files()
    {
        var a = _d.Put("v1.docx", Docx(DocxBody(P("Plan", "berschrift2") + P("We will hire two engineers.") + P("Budget is fixed.") + P("Launch in May."))));
        var b = _d.Put("v2.docx", Docx(DocxBody(P("Plan", "berschrift2") + P("We will hire three engineers.") + P("Launch in May.") + P("Risks are tracked weekly."))));
        var before = (File.ReadAllBytes(a), File.ReadAllBytes(b));
        var r = await _d.Call("files_compare_documents", new JsonObject { ["pathA"] = "Desktop/v1.docx", ["pathB"] = "Desktop/v2.docx" });
        var ch = r.ObservedState!["changes"]!.AsArray().Select(c => $"{c!["op"]}|{c["refA"]}|{c["refB"]}").ToList();
        Assert.Equal("changed|para 2|para 2;removed|para 3|;added||para 4", string.Join(";", ch));
        Assert.Equal(2, r.ObservedState!["unchanged"]!.GetValue<int>());
        Assert.True(File.ReadAllBytes(a).AsSpan().SequenceEqual(before.Item1) && File.ReadAllBytes(b).AsSpan().SequenceEqual(before.Item2));
    }

    [Fact]
    public void New_tools_take_user_file_locks_and_reads_may_run_in_background_tasks()
    {
        foreach (var t in new[] { "files_read_document", "files_compare_documents" })
        {
            var c = Assert.Single(DesktopResources.ClaimsFor(t, [], false));
            Assert.Equal((DesktopResources.UserFiles, ResourceAccess.Read), (c.Key, c.Access));
            Assert.False(TaskRunner.NeverInTasks(t));
        }
        foreach (var (t, args) in new[] { ("files_edit_workbook", new JsonObject()), ("files_undo_document_edit", new JsonObject()), ("files_create_document", new JsonObject { ["open"] = false }) })
        {
            var c = Assert.Single(DesktopResources.ClaimsFor(t, args, true));   // a created document that is opened also takes the foreground (integration review)
            Assert.Equal((DesktopResources.UserFiles, ResourceAccess.Write), (c.Key, c.Access));
            Assert.False(TaskRunner.NeverInTasks(t));     // allowed: their targets are explicit paths the task grant checks
        }
    }
}
