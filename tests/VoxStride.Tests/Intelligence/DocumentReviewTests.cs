using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;
using static VoxStride.Tests.Intelligence.DocumentFixtures;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Regression tests for the independent review of U5 (findings 1–12). Each builds the reviewer's hostile shape in code
/// (smaller where possible, same structure) and runs the real parsing path, not a budget shortcut.
/// </summary>
public sealed class DocumentReviewTests
{
    private static DocumentExtract Read(byte[] b, string ext, DocumentLimits? l = null, CancellationToken ct = default) =>
        DocumentReader.Read(b, ext, l ?? DocumentLimits.Default, ct);

    private static string Code(Action a)
    {
        try { a(); return "none"; }
        catch (DocumentRejectedException ex) { return ex.Code; }
    }

    /// <summary>A one-page PDF with font F1 (given dictionary) and content; extra objects are appended as given.</summary>
    private static byte[] OnePage(string content, string fontDict, params (string Dict, byte[] Data)[] streams)
    {
        var b = new PdfBuilder();
        var cat = b.Reserve(); var pages = b.Reserve();
        var refs = streams.Select(s => b.Stream(s.Dict, s.Data)).ToArray();
        var font = b.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, fontDict, refs.Cast<object>().ToArray()));
        var c = b.Stream("", Encoding.Latin1.GetBytes(content));
        var page = b.Add($"<< /Type /Page /Parent {pages} 0 R /Resources << /Font << /F1 {font} 0 R >> >> /Contents {c} 0 R >>");
        b.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        b.Set(cat, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        return b.Build(cat);
    }

    // ---------------------------------------------------------------- finding 1 (critical): CMap explosion
    [Fact]
    public void F1_cmap_with_thousands_of_wide_ranges_stays_bounded()
    {
        var cmap = new StringBuilder("begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange\n3000 beginbfrange\n");
        for (var i = 0; i < 3000; i++) cmap.Append($"<{i * 65536:X8}> <{i * 65536 + 65535:X8}> <0041>\n");
        cmap.Append("endbfrange endcmap");
        var pdf = OnePage("BT /F1 12 Tf <0000> Tj ET", "<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding /Identity-H /ToUnicode {0} 0 R >>", ("", Encoding.Latin1.GetBytes(cmap.ToString())));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var x = Read(pdf, ".pdf");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 200L * 1024 * 1024, $"allocated {allocated / 1_048_576} MB");   // 196M map entries before the fix
        Assert.Equal("A", x.Blocks.Single().Text);                                            // code 0x0000 maps through the first range
    }

    [Fact]
    public void F1_codes_beyond_a_capped_map_make_the_page_partial()
    {
        // 3-byte codes; each range adds 65,536 entries, so the map is full during the second range and code 0x020041 is
        // past the cap: it must be reported as undecoded, not guessed
        var cmap = new StringBuilder("begincmap 1 begincodespacerange <000000> <FFFFFF> endcodespacerange\n3 beginbfrange\n");
        for (var i = 0; i < 3; i++) cmap.Append($"<{i * 65536:X6}> <{i * 65536 + 65535:X6}> <0041>\n");
        cmap.Append("endbfrange endcmap");
        var pdf = OnePage("BT /F1 12 Tf <000001> Tj <020041> Tj ET", "<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding /Identity-H /ToUnicode {0} 0 R >>", ("", Encoding.Latin1.GetBytes(cmap.ToString())));
        var x = Read(pdf, ".pdf");
        Assert.Equal("partial", x.Pages[0].Status);
        Assert.Contains("too large", x.Pages[0].Reason!, StringComparison.Ordinal);
        Assert.Equal("B", x.Blocks.Single().Text);
    }

    // ---------------------------------------------------------------- finding 2 (critical): budget, cancellation, endstream search
    private static byte[] NoEndstream(int objects)
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        for (var i = 0; i < objects; i++) sb.Append(i + 10).Append(" 0 obj<<>>stream\n").Append('x', 200).Append('\n');
        return Encoding.Latin1.GetBytes(sb.Append("trailer\n<< /Root 1 0 R >>\n").ToString());
    }

    [Fact]
    public void F2_streams_without_endstream_are_handled_in_linear_time()
    {
        // 60,000 stream objects with no "endstream": the old search scanned to the end of the file for each (~380 GB of
        // comparisons) and ignored the time budget; now it is one index lookup each and the file is reported damaged
        var x = Code(() => Read(NoEndstream(60_000), ".pdf", new DocumentLimits { TimeBudget = TimeSpan.FromSeconds(5) })); // ~0.2 s now; the old per-object scan took ~16 s here
        Assert.Equal("corrupt", x);
    }

    /// <summary>One page whose compressed content is small in the file but long to interpret, so the time is spent in
    /// the content interpreter (not in indexing the file).</summary>
    private static byte[] LongPage(int lines)
    {
        var content = new StringBuilder();
        for (var i = 0; i < lines; i++) content.Append("BT /F1 12 Tf 72 700 Td (Line of text number ").Append(i).Append(") Tj ET\n");
        var b = new PdfBuilder();
        var cat = b.Reserve(); var pages = b.Reserve();
        var font = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var c = b.Stream("/Filter /FlateDecode", Flate(Encoding.Latin1.GetBytes(content.ToString())));
        var page = b.Add($"<< /Type /Page /Parent {pages} 0 R /Resources << /Font << /F1 {font} 0 R >> >> /Contents {c} 0 R >>");
        b.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        b.Set(cat, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        return b.Build(cat);
    }

    [Fact]
    public void F2_cancellation_stops_a_long_parse_midway()
    {
        var pdf = LongPage(400_000);                       // about 1 s of interpretation on a desktop
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();
        Assert.Throws<OperationCanceledException>(() => Read(pdf, ".pdf", ct: cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task F2_the_broker_timeout_interrupts_a_read_in_progress()
    {
        // Deterministic (CI 46565756074 attempt 1, Windows): with a real 20 ms timer the callback could be delayed on a
        // busy runner until the whole parse had finished, so the read returned normally. Now the broker's timeout runs on
        // a test clock, and it is fired only once the parse is demonstrably mid-way (budget check 10) and held there, so
        // the timeout always lands while the read is in progress, and the worker never gets past its next check.
        using var h = new Harness();
        var scope = new FileScope(new FixedFolders(h.Desktop.Path));
        var clock = new ControlledTimeouts(TimeSpan.FromSeconds(30));
        using var midway = new ManualResetEventSlim();
        using var fired = new ManualResetEventSlim();
        var checks = 0; var checksAfterFire = 0;
        var limits = new DocumentLimits
        {
            OnBudgetCheck = () =>
            {
                if (fired.IsSet) { Interlocked.Increment(ref checksAfterFire); return; }
                if (Interlocked.Increment(ref checks) == 10) { midway.Set(); fired.Wait(TimeSpan.FromSeconds(60)); }
            },
        };
        h.Registry.Add(new ReadDocumentTool(scope, limits));
        File.WriteAllBytes(Path.Combine(h.Desktop.Path, "long.pdf"), LongPage(250_000));
        var broker = new ToolBroker(h.Registry, h.Authority, h.Journal, h.Approvals, h.Rules, h.Events, clock) { DefaultToolTimeout = TimeSpan.FromSeconds(30) };
        var auth = h.Mint();
        var pending = broker.DispatchAsync(new ToolRequest(Guid.Empty, "s1", "k1", 1, "files_read_document", new JsonObject { ["path"] = "Desktop/long.pdf" }), auth, CancellationToken.None);
        Assert.True(midway.Wait(TimeSpan.FromSeconds(60)), "the read never reached its 10th budget check");
        Assert.False(pending.IsCompleted);                                    // the read is in progress, held at check 10
        clock.FireTimeouts();                                                 // the broker's timeout expires now
        fired.Set();                                                          // the worker resumes and meets the cancelled token
        var r = await pending.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal("timeout", r.ErrorCode);
        Assert.Equal(1, clock.Fired);
        Assert.True(checksAfterFire <= 1, $"the parse kept going after the timeout ({checksAfterFire} checks)");
    }

    /// <summary>System time, except that timers with the broker's tool-timeout due time are fired by the test.</summary>
    private sealed class ControlledTimeouts(TimeSpan due) : TimeProvider
    {
        private readonly List<(TimerCallback Cb, object? State)> _timers = [];
        public int Fired { get; private set; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != due) return base.CreateTimer(callback, state, dueTime, period);
            lock (_timers) _timers.Add((callback, state));
            return new HeldTimer();
        }
        public void FireTimeouts()
        {
            List<(TimerCallback Cb, object? State)> all;
            lock (_timers) { all = [.. _timers]; _timers.Clear(); }
            foreach (var (cb, st) in all) { cb(st); Fired++; }
        }
        private sealed class HeldTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    // ---------------------------------------------------------------- finding 3: form fan-out
    [Fact]
    public void F3_self_drawing_forms_are_capped_per_page()
    {
        var b = new PdfBuilder();
        var cat = b.Reserve(); var pages = b.Reserve(); var form = b.Reserve();
        var fanout = Encoding.Latin1.GetBytes(string.Concat(Enumerable.Repeat("/X Do\n", 510)));
        b.Set(form, PdfBuilder.StreamBody($"/Type /XObject /Subtype /Form /Resources << /XObject << /X {form} 0 R >> >>", fanout));
        var c = b.Stream("", Encoding.Latin1.GetBytes("/X Do\n"));
        var page = b.Add($"<< /Type /Page /Parent {pages} 0 R /Resources << /XObject << /X {form} 0 R >> >> /Contents {c} 0 R >>");
        b.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        b.Set(cat, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        var before = GC.GetAllocatedBytesForCurrentThread();
        var x = Read(b.Build(cat), ".pdf");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.NotEqual("complete", x.Pages[0].Status);
        Assert.Contains("too many nested parts", x.Pages[0].Reason!, StringComparison.Ordinal);
        Assert.True(x.Pages[0].Reason!.Length < 500);                                       // problems are a small set, not 133M entries
        Assert.True(allocated < 300L * 1024 * 1024, $"allocated {allocated / 1_048_576} MB");
    }

    // ---------------------------------------------------------------- finding 4: unbounded comparison
    [Fact]
    public void F4_comparing_two_large_all_different_documents_is_capped_and_says_so()
    {
        var rnd = new Random(7);
        string Line() => string.Join(' ', Enumerable.Range(0, 400).Select(_ => "x" + rnd.Next(1_000_000)));
        var a = new DocumentExtract { Format = "text" }; var b = new DocumentExtract { Format = "text" };
        var budget = new ReadBudget(DocumentLimits.Default, default);
        for (var i = 0; i < 2_000; i++) { a.Add(new DocBlock($"line {i + 1}", "line", Line()), budget); b.Add(new DocBlock($"line {i + 1}", "line", Line()), budget); }
        var r = DocumentDiff.Compare(a, b);
        Assert.False(r.Complete);
        Assert.Contains(r.Notes, n => n.Contains("too many places", StringComparison.Ordinal));
        Assert.Equal(4_000, r.Changes.Count);                                                // every block still accounted for
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DocumentDiff.Compare(a, b, cts.Token));
    }

    // ---------------------------------------------------------------- finding 5: cells without an address
    private static string NoRSheet => Sheet("""<row r="1"><c r="A1"><v>1</v></c><c><v>2</v></c><c><v>3</v></c></row>""");

    [Fact]
    public void F5_edits_to_sheets_with_unaddressed_cells_are_refused()
    {
        var book = Xlsx(NoRSheet);
        Assert.Equal("unusual_layout", Code(() => WorkbookEditor.Preview(book, [new("Sales", "B1", "X")], DocumentLimits.Default, default)));
        Assert.Equal("unusual_layout", Code(() => WorkbookEditor.Apply(book, [new("Sales", "B1", "X")], DocumentLimits.Default, default, out _)));
    }

    [Fact]
    public void F5_verification_compares_cells_by_their_computed_address()
    {
        // what the old editor produced: B1 inserted before the unaddressed cells, which silently moved 2 and 3 right
        var original = Xlsx(NoRSheet);
        var shifted = Xlsx(Sheet("""<row r="1"><c r="A1"><v>1</v></c><c r="B1" t="inlineStr"><is><t>X</t></is></c><c><v>2</v></c><c><v>3</v></c></row>"""));
        var problems = WorkbookEditor.Verify(original, shifted, [new("Sales", "B1", "X")], DocumentLimits.Default, default);
        Assert.Contains(problems, p => p.Contains("read back differently", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- finding 6: shared content decoded once
    [Fact]
    public void F6_pages_sharing_one_content_stream_are_not_mistaken_for_a_bomb()
    {
        var b = new PdfBuilder();
        var cat = b.Reserve(); var pages = b.Reserve();
        var font = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var big = Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 700 Td (Shared header text) Tj ET\n" + string.Concat(Enumerable.Repeat("q 1 0 0 1 0 0 cm Q\n", 5_500))); // ~100 KB of drawing
        var content = b.Stream("/Filter /FlateDecode", Flate(big));
        var kids = new List<int>();
        for (var i = 0; i < 400; i++)   // each page has its own (equivalent) resources dictionary, as real files do
            kids.Add(b.Add($"<< /Type /Page /Parent {pages} 0 R /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>"));
        b.Set(pages, $"<< /Type /Pages /Kids [{string.Join(" ", kids.Select(k => k + " 0 R"))}] /Count 400 >>");
        b.Set(cat, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        // 400 x 100 KB = 40 MB if decoded per page; the budget allows 10 MB
        var x = Read(b.Build(cat), ".pdf", new DocumentLimits { MaxTotalUncompressed = 10L * 1024 * 1024 });
        Assert.Equal(400, x.Pages.Count);
        Assert.All(x.Pages, p => Assert.Equal("complete", p.Status));
        Assert.StartsWith("Shared header text", x.Blocks[399].Text, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- finding 7: stable error codes
    [Fact]
    public void F7_malformed_inputs_never_escape_as_raw_exceptions()
    {
        Assert.Equal("corrupt", Code(() => Read(Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids ["), ".pdf")));
        Assert.Equal("corrupt", Code(() => Read(Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /A <<"), ".pdf")));
        var unnamed = Zip(
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("_rels/.rels", $"""<Relationships xmlns="{PR}"><Relationship Id="rId1" Type="{R}/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", $"""<workbook xmlns="{S}" xmlns:r="{R}"><sheets><sheet name="" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="{PR}"><Relationship Id="rId1" Type="{R}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>"""),
            ("xl/worksheets/sheet1.xml", Sheet("""<row r="1"><c r="A1"><v>1</v></c></row>""")));
        var x = Read(unnamed, ".xlsx");
        Assert.Equal("''!A1:A1", x.Blocks.Single().Ref);
    }

    // ---------------------------------------------------------------- finding 8: memory bounds
    [Fact]
    public void F8_csv_stops_at_the_row_cap_without_building_every_row()
    {
        var csv = new byte[5_000_000 * 4];
        for (var i = 0; i < csv.Length; i += 4) { csv[i] = (byte)'a'; csv[i + 1] = (byte)','; csv[i + 2] = (byte)'b'; csv[i + 3] = (byte)'\n'; }
        var before = GC.GetAllocatedBytesForCurrentThread();
        var x = Read(csv, ".csv");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(x.Truncated);
        Assert.Equal(DocumentLimits.Default.MaxBlocks, x.Blocks.Count);
        Assert.True(allocated < 400L * 1024 * 1024, $"allocated {allocated / 1_048_576} MB");  // ~1 GB before (every row built first)
    }

    [Fact]
    public void F8_worksheets_are_streamed_not_loaded_as_a_tree()
    {
        var rows = new StringBuilder();
        for (var r = 1; r <= 3_000; r++)
        {
            rows.Append("<row r=\"").Append(r).Append("\">");
            for (var c = 0; c < 20; c++) rows.Append("<c r=\"").Append((char)('A' + c)).Append(r).Append("\"><v>").Append(r * c).Append("</v></c>");
            rows.Append("</row>");
        }
        var book = Xlsx(Sheet(rows.ToString()));
        // the sheet part (~2 MB) is larger than the tree limit, so it can only be read if it is streamed
        var x = Read(book, ".xlsx", new DocumentLimits { MaxTreePartBytes = 512 * 1024 });
        Assert.Equal(60_000 + 1, x.Cells.Count);                                               // + the hidden sheet's cell
        Assert.Equal("57", x.Cells.Single(c => c.Sheet == "Sales" && c.Ref == "D19").Value);
        // parts that are read as a tree are refused above the limit instead of exhausting memory
        // (the repeated filler compresses ~200x; the ratio guard is raised here so this checks the tree limit on every zlib build)
        Assert.Equal("too_large", Code(() => Read(Docx(DocxBody(string.Concat(Enumerable.Repeat(P("filler paragraph"), 20_000)))), ".docx", new DocumentLimits { MaxTreePartBytes = 512 * 1024, MaxCompressionRatio = 10_000 })));
    }

    // ---------------------------------------------------------------- finding 9: prefixed functions
    [Theory]
    [InlineData("_xlfn.IMAGE(A1)")]
    [InlineData("_xlfn.WEBSERVICE(B1)")]
    [InlineData("_xlfn._xlws.FILTERXML(A1,\"//x\")")]
    [InlineData("_xlfn.STOCKHISTORY(A1,A2)")]
    [InlineData("_xll.MyAddin(A1)")]
    public void F9_prefixed_newer_functions_and_addin_calls_are_flagged(string formula)
    {
        Assert.True(FormulaPolicy.IsRisky(formula));
        Assert.False(FormulaPolicy.CanWrite(formula, out _));
    }

    [Fact]
    public void F9_prefixed_risky_formula_in_a_workbook_is_flagged_on_read()
    {
        var x = Read(Xlsx(Sheet("""<row r="1"><c r="A1"><f>_xlfn.IMAGE(B1)</f></c></row>""")), ".xlsx");
        Assert.Contains("risky-formulas", x.Flags);
    }

    // ---------------------------------------------------------------- finding 10: honest PDF completeness
    [Fact]
    public void F10_form_fields_and_fonts_without_an_encoding_make_a_page_partial()
    {
        var b = new PdfBuilder();
        var cat = b.Reserve(); var pages = b.Reserve();
        var helv = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");                    // standard font: known encoding
        var emb = b.Add("<< /Type /Font /Subtype /TrueType /BaseFont /ABCDEF+CustomEmbedded >>");       // no encoding, no map
        var field = b.Add("<< /Type /Annot /Subtype /Widget /FT /Tx /V (typed into the form) >>");
        var c1 = b.Stream("", Encoding.Latin1.GetBytes("BT /F1 12 Tf (Plain page) Tj ET"));
        var c2 = b.Stream("", Encoding.Latin1.GetBytes("BT /F2 12 Tf (Glyph ids) Tj ET")); // printable bytes, but they are glyph numbers in an unknown font
        var c3 = b.Stream("", Encoding.Latin1.GetBytes("BT /F1 12 Tf (Form page) Tj ET"));
        string Page(int content, string extra = "") => $"<< /Type /Page /Parent {pages} 0 R /Resources << /Font << /F1 {helv} 0 R /F2 {emb} 0 R >> >> /Contents {content} 0 R {extra}>>";
        var p1 = b.Add(Page(c1)); var p2 = b.Add(Page(c2)); var p3 = b.Add(Page(c3, $"/Annots [{field} 0 R] "));
        b.Set(pages, $"<< /Type /Pages /Kids [{p1} 0 R {p2} 0 R {p3} 0 R] /Count 3 >>");
        b.Set(cat, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        var x = Read(b.Build(cat), ".pdf");
        Assert.Equal("complete", x.Pages[0].Status);
        Assert.NotEqual("complete", x.Pages[1].Status);
        Assert.Contains("no character map", x.Pages[1].Reason!, StringComparison.Ordinal);
        Assert.Equal("partial", x.Pages[2].Status);
        Assert.Contains("form fields", x.Pages[2].Reason!, StringComparison.Ordinal);
        Assert.False(x.Complete);
    }

    // ---------------------------------------------------------------- finding 11: Partial for incomplete reads; CSV content check
    [Fact]
    public async Task F11_an_incomplete_read_is_reported_as_partial_and_csv_output_is_checked_cell_by_cell()
    {
        using var d = new DocHarness();
        d.Put("scan.pdf", Pdf([new PdfPage(Text("Typed")), new PdfPage("q 1 0 0 1 0 0 cm /Im1 Do Q", Image: true)]));
        var r = await d.Call("files_read_document", new JsonObject { ["path"] = "Desktop/scan.pdf" });
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.True(r.Verified);                              // a read changes nothing; "partial" is about the content
        var c = await d.Call("files_create_document", new JsonObject
        {
            ["folder"] = "Desktop", ["name"] = "out", ["format"] = "csv", ["open"] = false,
            ["rows"] = new JsonArray(new JsonArray("name", "note"), new JsonArray("Smith, J", "=1+1"), new JsonArray("x", "line\nbreak")),
        });
        Assert.True(c.Verified);
        var back = Csv.Parse(DocumentReader.DecodeText(File.ReadAllBytes(Path.Combine(d.H.Desktop.Path, "out.csv"))));
        Assert.Equal("'=1+1", back[1][1]);                    // formula guard applied and checked
    }

    // ---------------------------------------------------------------- finding 12: orphan backups and retention
    [Fact]
    public void F12_a_throwing_verifier_leaves_the_original_and_no_temp_file()
    {
        using var dir = new TempDir();
        var target = dir.File("book.xlsx", "original");
        var sha = DocumentBackups.Sha256(File.ReadAllBytes(target));
        var (ok, code, _) = SafeReplace.Replace(target, Encoding.UTF8.GetBytes("new"), sha, _ => throw new DocumentRejectedException("corrupt", "bad"), default);
        Assert.False(ok);
        Assert.Equal("verify_failed", code);
        Assert.Equal("original", File.ReadAllText(target));
        Assert.Single(Directory.EnumerateFiles(dir.Path));
    }

    [Fact]
    public void F12_backups_expire_by_age_and_total_size_but_the_newest_stays()
    {
        using var dir = new TempDir();
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var backups = new DocumentBackups(dir.Path, time) { MaxTotalBytes = 2_500 };
        var old = backups.Save("/x/a.xlsx", new byte[1_000], "s1");
        time.Advance(TimeSpan.FromDays(40));
        var mid = backups.Save("/x/b.xlsx", new byte[1_000], "s2");
        Assert.Null(backups.Get(old));                         // older than 30 days
        time.Advance(TimeSpan.FromMinutes(1));
        var b2 = backups.Save("/x/c.xlsx", new byte[1_000], "s3");
        time.Advance(TimeSpan.FromMinutes(1));
        var b3 = backups.Save("/x/d.xlsx", new byte[1_000], "s4");
        Assert.Null(backups.Get(mid));                         // over 2,500 bytes in total: the oldest goes
        Assert.NotNull(backups.Get(b2));
        Assert.NotNull(backups.Get(b3));
        var huge = new DocumentBackups(dir.Path, time) { MaxTotalBytes = 10 };
        var last = huge.Save("/x/e.xlsx", new byte[1_000], "s5");
        Assert.NotNull(huge.Get(last));                        // the newest is kept even alone over the limit
    }
}
