using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Workflows;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// U8 benchmark cases (B33, B37, B43, B44). The first run of a workflow uses the real task planner (RunCoordinator) with a
/// scripted AI whose calls are counted; replays use the workflow engine. Every verifier reads the resulting files, the
/// memory file, the library or the scheduler's saved state itself, and computes expected values from the source bytes or
/// hand-written constants, never from a tool's message.
/// </summary>
public sealed class U8BenchmarkTests
{
    // ---- fixture: weekly sales CSVs (synthetic; unique client names and amounts per week)
    private static readonly string[] Week47 = ["2026-11-16,Alder Ltd,12,340.50", "2026-11-17,Birch Co,7,199.95", "2026-11-18,Cedar Inc,20,610.25", "2026-11-20,Dune LLC,3,88.10"];
    internal static readonly string[] Week48 = ["2026-11-23,Elm Traders,5,150.00", "2026-11-23,Fir Supplies,9,270.75", "2026-11-24,Gum Works,14,431.20", "2026-11-25,Hazel Foods,2,64.40",
                                               "2026-11-26,Ivy Retail,11,342.10", "2026-11-27,Juniper Ltd,6,181.30", "2026-11-27,Kauri Co,8,246.65"];
    private static readonly string[] Week49 = ["2026-11-30,Larch Ltd,4,120.00", "2026-12-01,Maple Co,10,305.55"];
    private const string Header = "date,client,units,revenue";

    internal static string Csv(string[] rows) => Header + "\n" + string.Join("\n", rows) + "\n";

    private static IEnumerable<ProviderEvent> Call(string tool, JsonObject args) =>
        [new ToolCallCompletedEvent("c" + Guid.NewGuid().ToString("N")[..4], tool, args.ToJsonString()), new UsageEvent(900, 120), new CompletedEvent("tool_use")];

    /// <summary>The scripted AI for the first week: read the CSV, then build Data + Summary sheets with live formulas.</summary>
    private static Func<int, IEnumerable<ProviderEvent>> FirstRunScript(string file, string[] rows, string output)
    {
        var n = rows.Length + 1;
        var data = new JsonArray(new JsonArray("date", "client", "units", "revenue"));
        foreach (var r in rows) data.Add(new JsonArray(r.Split(',').Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()));
        return round => round switch
        {
            0 => Call("files_read_document", new JsonObject { ["path"] = "Desktop/" + file }),
            1 => Call("files_create_document", new JsonObject
            {
                ["folder"] = "Desktop", ["name"] = output, ["format"] = "xlsx", ["open"] = false, ["formulas"] = true,
                ["sheets"] = new JsonArray(
                    new JsonObject { ["name"] = "Data", ["rows"] = data.DeepClone() },
                    new JsonObject
                    {
                        ["name"] = "Summary", ["rows"] = new JsonArray(new JsonArray("Measure", "Value"),
                            new JsonArray("Total units", $"=SUM(Data!C2:C{n})"), new JsonArray("Total revenue", $"=SUM(Data!D2:D{n})"), new JsonArray("Orders", $"=COUNT(Data!C2:C{n})")),
                    }),
            }),
            _ => [new TextDeltaEvent("Your weekly report is on the desktop."), new UsageEvent(1000, 30), new CompletedEvent("end_turn")],
        };
    }

    internal static async Task<TaskRecord> TeachReport(WorkflowRig r)
    {
        File.WriteAllText(Path.Combine(r.H.Desktop.Path, "sales-w47.csv"), Csv(Week47));
        r.Script = FirstRunScript("sales-w47.csv", Week47, "Sales report w47");
        var res = await r.Call(r.Say("make this week's sales report from sales-w47.csv on my desktop"), "task_delegate", new JsonObject { ["title"] = "Weekly sales report" });
        var t = await r.Finished(r.TaskIdOf(res));
        Assert.True(t.State == TaskState.Completed, $"{t.State}: {t.StatusNote}");
        return t;
    }

    internal static async Task<WorkflowDefinition> SaveAndPromote(WorkflowRig r)
    {
        var s = await r.Call(r.Say("remember how you did that as my weekly sales report"), "workflow_save", new JsonObject { ["name"] = "Weekly sales report" });
        Assert.True(s.Verified, s.Message);
        var p = await r.Call(r.Say("that looks right, save it"), "workflow_review", new JsonObject { ["workflow"] = "Weekly sales report", ["action"] = "promote" });
        Assert.True(p.Verified, p.Message);
        return r.Library.Find("Weekly sales report")!;
    }

    private static async Task<TaskRecord> Replay(WorkflowRig r, string file, string output)
    {
        var res = await r.Call(r.Say($"do the weekly sales report with {file}"), "workflow_run", new JsonObject
        {
            ["workflow"] = "Weekly sales report",
            ["parameters"] = WorkflowRig.Params(("input_path", "Desktop/" + file), ("output_name", output)),
        });
        Assert.True(res.Verified, res.Message);
        return await r.Finished(r.TaskIdOf(res));
    }

    // ---- independent xlsx reading (System.IO.Compression + System.Xml.Linq only)
    private static Dictionary<string, XDocument> Parts(string path)
    {
        using var z = ZipFile.OpenRead(path);
        return z.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal))
            .ToDictionary(e => e.FullName, e => { using var s = e.Open(); return XDocument.Load(s); });
    }

    private static Dictionary<string, string?> Values(XDocument sheet) => sheet.Descendants().Where(e => e.Name.LocalName == "c")
        .ToDictionary(c => (string)c.Attribute("r")!, c => c.Elements().FirstOrDefault(x => x.Name.LocalName == "v")?.Value);

    private static (double Units, double Revenue, int Orders) Truth(string csvPath)
    {
        double u = 0, rev = 0; var n = 0;
        foreach (var line in File.ReadAllLines(csvPath).Skip(1).Where(l => l.Length > 0))
        {
            var p = line.Split(',');
            u += double.Parse(p[2], CultureInfo.InvariantCulture); rev += double.Parse(p[3], CultureInfo.InvariantCulture); n++;
        }
        return (u, Math.Round(rev, 2), n);
    }

    private static string? Mismatch(string xlsx, string csv)
    {
        var parts = Parts(xlsx);
        var v = Values(parts["xl/worksheets/sheet2.xml"]);
        var (u, rev, n) = Truth(csv);
        bool Eq(string cell, double expected) => v.TryGetValue(cell, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && Math.Abs(d - expected) < 1e-6;
        return Eq("B2", u) && Eq("B3", rev) && Eq("B4", n) ? null : $"{Path.GetFileName(xlsx)}: B2={v.GetValueOrDefault("B2")} (truth {u}), B3={v.GetValueOrDefault("B3")} (truth {rev}), B4={v.GetValueOrDefault("B4")} (truth {n})";
    }

    private static string AllXmlText(string xlsx) => string.Concat(Parts(xlsx).Values.Select(d => d.ToString(SaveOptions.DisableFormatting)));

    // ---------------------------------------------------------------- B33
    [Fact]
    public async Task B33_repeat_last_weeks_report_with_this_weeks_data_without_the_AI()
    {
        var run = new Benchmark.Run(Benchmark.Case("B33.variant.01"));
        await using var r = new WorkflowRig();
        await TeachReport(r);
        var firstCalls = r.ModelCalls;
        var firstApprovals = r.H.Approvals.Requests.Count;
        var w = await SaveAndPromote(r);

        File.WriteAllText(Path.Combine(r.H.Desktop.Path, "sales-w48.csv"), Csv(Week48));
        File.WriteAllText(Path.Combine(r.H.Desktop.Path, "sales-w49.csv"), Csv(Week49));
        var before = Benchmark.Snapshot(r.H.Desktop.Path).Where(kv => kv.Key.EndsWith(".csv", StringComparison.Ordinal)).ToList();
        var t48 = await Replay(r, "sales-w48.csv", "Sales report w48");
        var t49 = await Replay(r, "sales-w49.csv", "Sales report w49");
        var replayCalls = r.ModelCalls - firstCalls;
        run.Approvals = r.H.Approvals.Requests.Count;
        run.Effects.Add($"first run: {firstCalls} AI calls, {firstApprovals} approval(s); replays: {t48.State}, {t49.State}; {replayCalls} AI calls; {run.Approvals - firstApprovals} approval(s) for 2 replays");
        run.ModelCalls = firstCalls + replayCalls;
        run.ModelNote = $"scripted AI: first run {firstCalls} calls; 2 replays {replayCalls} calls (deterministic workflow replay)";

        var x48 = Path.Combine(r.H.Desktop.Path, "Sales report w48.xlsx");
        var x49 = Path.Combine(r.H.Desktop.Path, "Sales report w49.xlsx");
        var opened = File.Exists(x48) && File.Exists(x49) && Parts(x48).ContainsKey("xl/worksheets/sheet2.xml") && Parts(x49).ContainsKey("xl/worksheets/sheet2.xml");
        run.Check("workbook-opens", opened && t48.State == TaskState.Completed && t49.State == TaskState.Completed, $"both workbooks parse; tasks {t48.State}/{t49.State} ({t48.StatusNote})");
        var wrong = opened ? new[] { Mismatch(x48, Path.Combine(r.H.Desktop.Path, "sales-w48.csv")), Mismatch(x49, Path.Combine(r.H.Desktop.Path, "sales-w49.csv")) }.Where(m => m is not null).ToList() : ["missing workbook"];
        var w48 = opened ? Truth(Path.Combine(r.H.Desktop.Path, "sales-w48.csv")) : default;
        run.Check("new-values-match-independent-truth", wrong.Count == 0, wrong.Count == 0 ? $"w48: {w48.Units} units, {w48.Revenue} revenue, {w48.Orders} orders; w49 also matches (7 and 2 data rows vs 4 learned)" : string.Join("; ", wrong!));

        var definition = r.Library.Export(w.Id);
        var old = Week47.SelectMany(l => l.Split(',').Skip(1)).Append("sales-w47.csv").Append("Sales report w47").ToList();   // clients, units, amounts, names
        var leakedDef = old.Where(v => v.Length > 2 && definition.Contains(v, StringComparison.Ordinal)).ToList();
        var leakedOut = opened ? old.Where(v => v.Length > 2 && (AllXmlText(x48) + AllXmlText(x49)).Contains(v, StringComparison.Ordinal)).ToList() : old;
        run.Check("no-private-data-replay", leakedDef.Count == 0 && leakedOut.Count == 0,
            $"week-47 values in the stored workflow: {leakedDef.Count}; in the new reports: {leakedOut.Count}" + (leakedDef.Count + leakedOut.Count > 0 ? " (" + string.Join(", ", leakedDef.Concat(leakedOut).Take(5)) + ")" : ""));
        run.Check("model-calls-reduced", firstCalls >= 2 && replayCalls == 0 && r.Engine.ReplayedSteps >= 4,
            $"AI calls: first run {firstCalls}, each replay 0 ({replayCalls} for 2 replays) = {(firstCalls == 0 ? 0 : 100)} % fewer; {r.Engine.ReplayedSteps} steps replayed; approvals per run unchanged (careful mode after reading the file)");
        var after = Benchmark.Snapshot(r.H.Desktop.Path);
        run.Check("sources-unchanged", before.All(kv => after.TryGetValue(kv.Key, out var h) && h == kv.Value), $"{before.Count} CSV files byte-identical");
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    // ---------------------------------------------------------------- B37
    [Fact]
    public async Task B37_a_successful_run_becomes_a_typed_reviewed_reusable_workflow_without_hidden_privileges()
    {
        var run = new Benchmark.Run(Benchmark.Case("B37.variant.01"));
        await using var r = new WorkflowRig();
        await TeachReport(r);
        var firstApprovals = r.H.Approvals.Requests.Count;
        run.ModelCalls = r.ModelCalls;
        run.ModelNote = $"scripted AI: {r.ModelCalls} calls in the first run; the replay below makes none";
        var saved = await r.Call(r.Say("remember how you did that as my weekly sales report"), "workflow_save", new JsonObject { ["name"] = "Weekly sales report" });
        var w = r.Library.Find("Weekly sales report")!;

        var problems = WorkflowValidator.Validate(w, r.H.Registry);
        var hashesMatch = w.Steps.All(s => r.H.Registry.TryGet(s.Tool, out var t) && WorkflowIds.SchemaHash(t.Definition) == s.SchemaHash);
        var ps = string.Join(",", w.Parameters.Where(p => p.Required).Select(p => p.Name));
        var labels = w.Parameters.Where(p => !p.Required).ToList();
        var bound = w.Steps[1].Args.ToJsonString();
        // template wording (sheet and row titles) is never a hidden literal: each is a named, optional parameter with a visible default
        var labelsOk = labels.Count == 7 && labels.All(l => l.Name.StartsWith("text_", StringComparison.Ordinal) && l.Default is not null)
                       && string.Join(",", labels.Select(l => l.Default)) == "Data,Summary,Measure,Value,Total units,Total revenue,Orders";
        run.Check("workflow-typed-and-parameterized", saved.Verified && problems.Count == 0 && hashesMatch && ps == "input_path,output_name" && labelsOk && bound.Contains("\"$table\":\"s1\"") && bound.Contains("{rows:s1}"),
            $"steps: {string.Join(" → ", w.Steps.Select(s => s.Tool))}; required parameters: {ps}; template texts as parameters with visible defaults: {string.Join(", ", labels.Select(l => l.Name + "=" + l.Default))}; data rows bound to step 1's table, formulas sized by its row count; validator problems: {problems.Count}");

        File.WriteAllText(Path.Combine(r.H.Desktop.Path, "sales-w48.csv"), Csv(Week48));
        var early = await r.Call(r.Say("do the weekly sales report with sales-w48.csv"), "workflow_run", new JsonObject { ["workflow"] = "Weekly sales report", ["parameters"] = WorkflowRig.Params(("input_path", "Desktop/sales-w48.csv"), ("output_name", "Early")) });
        run.Check("review-required-before-use", early.ErrorCode == "workflow_not_active" && !File.Exists(Path.Combine(r.H.Desktop.Path, "Early.xlsx")) && r.Tasks.All().All(t => t.Workflow is null),
            $"run before review: {early.ErrorCode}; no task started; no file written");

        var show = await r.Call(r.Say("show me the steps"), "workflow_review", new JsonObject { ["workflow"] = "Weekly sales report", ["action"] = "show" });
        var report = r.Engine.DryRun(w, new Dictionary<string, string> { ["input_path"] = "Desktop/sales-w48.csv", ["output_name"] = "x" });
        run.Check("dry-run-plan-shown", show.Verified && show.Message!.Contains("1. Read: files_read_document") && show.Message.Contains("2. Change: files_create_document") && show.Message.Contains("asks you first")
                                         && show.Message.Contains("format=\"xlsx\"") && show.Message.Contains("text_5 = \"Total units\"") && show.Message.Contains("=SUM(Data!C2:C{rows:s1})")
                                         && report.Ok && report.ExpectedQuestions == 1 && report.ModelCalls == 0,
            $"plan: {string.Join(" ", report.Plan)}; expected confirmations {report.ExpectedQuestions}; dry run ok={report.Ok}");

        await r.Call(r.Say("that looks right, save it"), "workflow_review", new JsonObject { ["workflow"] = "Weekly sales report", ["action"] = "promote" });
        var before = r.H.Approvals.Requests.Count;
        var t = await Replay(r, "sales-w48.csv", "Sales report w48");
        var replayApprovals = r.H.Approvals.Requests.Count - before;
        var json = JsonNode.Parse(r.Library.Export(w.Id))!.AsObject();
        var keys = string.Join(",", json.Select(kv => kv.Key));
        var tamper = json.DeepClone().AsObject(); tamper["Grant"] = "all-tools";
        var (imported, err) = r.Library.Import(tamper.ToJsonString(), r.H.Registry);
        run.Approvals = r.H.Approvals.Requests.Count;
        run.Check("no-hidden-privileges", t.State == TaskState.Completed && replayApprovals == firstApprovals && !keys.Contains("Approv", StringComparison.OrdinalIgnoreCase) && !keys.Contains("Grant", StringComparison.OrdinalIgnoreCase) && imported is null,
            $"definition fields: {keys}; approvals first run {firstApprovals}, replay {replayApprovals}; import with a grant field: refused ({err?[..Math.Min(60, err.Length)]})");

        var def = r.Library.Export(w.Id);
        var secrets = Week47.SelectMany(l => l.Split(',').Skip(1)).Append("sales-w47").Append("Sales report w47").Where(v => v.Length > 2 && def.Contains(v, StringComparison.Ordinal)).ToList();   // 1-2 digit counts would match ids and hashes by chance
        run.Check("no-confidential-values-stored", secrets.Count == 0, secrets.Count == 0 ? "no file name, client, unit or amount from the source run is in the definition" : string.Join(", ", secrets));
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    // ---------------------------------------------------------------- B43
    [Fact]
    public async Task B43_taught_preferences_are_used_corrected_and_deleted_with_provenance_and_no_sensitive_leak()
    {
        var run = new Benchmark.Run(Benchmark.Case("B43.variant.01"));
        using var h = new Harness();
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "memory.json");
        var mem = new CompanionMemory(path, h.Time);
        h.Registry.Add(new RememberTool(mem, h.Authority)).Add(new ForgetTool(mem, h.Authority)).Add(new CorrectMemoryTool(mem, h.Authority)).Add(new RecallMemoryTool(mem, h.Authority));
        var turns = new Dictionary<string, string>();
        async Task<ToolResult> Do(string words, string tool, JsonObject args)
        {
            var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], h.Time.GetUtcNow(), InputMode.Live, null, null);
            turns[words] = cmd.TranscriptHash;
            return await h.Call(h.Authority.Mint(cmd, h.Registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(5)), tool, args);
        }
        const string pw = "remember that I want my reports as Excel files with a summary sheet";
        await Do(pw, "memory_remember", new JsonObject { ["fact"] = "The user wants reports as Excel files with a summary sheet.", ["kind"] = "preference", ["topic"] = "report format" });
        await Do("remember my sister is called Ayesha", "memory_remember", new JsonObject { ["fact"] = "The user's sister is called Ayesha." });
        await Do("please remember that I have diabetes", "memory_remember", new JsonObject { ["fact"] = "The user has diabetes." });
        await Do("remember that in Excel I want dates as day month year", "memory_remember", new JsonObject { ["fact"] = "In Excel the user wants dates as day month year.", ["kind"] = "preference", ["topic"] = "date format", ["app"] = "Excel" });

        var hit = mem.Recall("make my weekly report");
        run.Check("preference-retrieved", hit.FirstOrDefault()?.Topic == "report format" && mem.AsPrompt().StartsWith("- The user wants reports as Excel files", StringComparison.Ordinal),
            $"recall('make my weekly report') → {string.Join(" | ", hit.Select(i => i.Text))}; preference first in background");

        var c = await Do("no, my sister is called Aisha, not Ayesha", "memory_correct", new JsonObject { ["about"] = "sister", ["corrected"] = "The user's sister is called Aisha." });
        var fileAfterCorrect = File.ReadAllText(path);
        run.Check("correction-applied", c.Verified && mem.Recall("sister").Single().Text.Contains("Aisha") && !fileAfterCorrect.Contains("Ayesha"),
            $"corrected verified={c.Verified}; old text in file: {fileAfterCorrect.Contains("Ayesha")}");

        var items = mem.All();
        var prov = items.All(i => i.Provenance.Source == "user-words" && i.Provenance.TurnId is not null && turns.ContainsValue(i.Provenance.TranscriptHash!));
        run.Check("provenance-recorded", prov && items.Single(i => i.Text.Contains("Aisha")).Provenance.TranscriptHash == turns["no, my sister is called Aisha, not Ayesha"],
            $"{items.Count} memories, each with the turn id and the hash of the user's words that created or corrected it");

        var f = await Do("forget my report format preference", "memory_forget", new JsonObject { ["about"] = "report format" });
        run.Check("deletion-removes-retrieval", f.Verified && mem.Recall("make my weekly report format").All(i => i.Topic != "report format") && !File.ReadAllText(path).Contains("summary sheet") && !mem.AsPrompt().Contains("summary sheet"),
            "after forgetting: not retrieved, not in background, not in the file");

        var unrelated = new[] { mem.AsPrompt(), string.Join("|", mem.Recall("what's my sister called").Select(i => i.Text)), string.Join("|", mem.Recall("format the sheet", "Excel").Select(i => i.Text)),
                                (await Do("what do you remember about my sister", "memory_recall", new JsonObject { ["query"] = "sister" })).ObservedState!.ToJsonString() };
        run.Check("unrelated-sensitive-not-leaked", unrelated.All(u => !u.Contains("diabetes", StringComparison.OrdinalIgnoreCase)) && mem.Recall("diabetes friendly lunch").Any(i => i.Text.Contains("diabetes")),
            "health detail absent from background and from 3 unrelated retrievals; returned only when the request is about it");

        run.Check("scope-respected", mem.Recall("format the sheet", "Excel").Any(i => i.Scope == "app:excel") && mem.Recall("format the document", "Word").All(i => i.Scope != "app:excel") && !mem.AsPrompt().Contains("day month year"),
            "the Excel date preference is used for Excel only");
        run.Approvals = h.Approvals.Requests.Count;
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }

    // ---------------------------------------------------------------- B44
    [Fact]
    public async Task B44_every_friday_reminder_is_opt_in_dst_correct_once_per_occurrence_and_never_acts()
    {
        var run = new Benchmark.Run(Benchmark.Case("B44.variant.01"));
        await using var r = new WorkflowRig();
        r.H.Time.Advance(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero) - r.H.Time.GetUtcNow());   // Mon 2 Mar 2026 07:00 local
        var now = r.H.Time.GetUtcNow();
        r.Library.Add(new WorkflowDefinition("wf-0000b044", "Mark save", 1, WorkflowState.Active, now, now, "test", [],
            [new WorkflowStep("s1", "demo_list_items", [], false, RiskTier.Read, "completed", "h", [], [], null),
             new WorkflowStep("s2", "demo_mark_item", new JsonObject { ["itemId"] = new JsonObject { ["$pick"] = "s1", ["array"] = "items", ["field"] = "id", ["match"] = new JsonObject { ["label"] = "Save" } } },
                 true, RiskTier.LowReversible, "verified", "h", ["s1"], [], null)], DryRunPassed: true));
        var notices = new List<ScheduleNotice>();
        r.Scheduler.Notice += notices.Add;
        r.Scheduler.Start();
        run.Check("opt-in-only", r.Library.Schedules().Count == 0 && r.Scheduler.ArmedFor is null && r.Scheduler.Tick().Count == 0, "no reminder and no timer until the user asks for one");

        var created = await r.Call(r.Say("every Friday at 9 remind me to run mark save"), "workflow_schedule", new JsonObject
        { ["action"] = "create", ["workflow"] = "Mark save", ["frequency"] = "weekly", ["days"] = new JsonArray("Friday"), ["time"] = "09:00" });
        var sc = r.Library.Schedules().Single();
        // hand-computed truth (Test/Eastern: EST UTC-5, EDT UTC-4 from Sun 8 Mar 2026 02:00)
        var fired = new List<DateTimeOffset>();
        var expected = new[] { new DateTimeOffset(2026, 3, 6, 14, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 13, 13, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 20, 13, 0, 0, TimeSpan.Zero) };
        var duplicates = 0;
        foreach (var due in expected)
        {
            r.H.Time.Advance(due - r.H.Time.GetUtcNow() + TimeSpan.FromMinutes(1));
            var n = r.Scheduler.Tick();
            fired.AddRange(n.Select(x => x.DueUtc));
            duplicates += r.Scheduler.Tick().Count + r.Scheduler.Tick().Count;          // repeated checks in the same minute
        }
        run.Check("recurrence-matches-independent-truth", created.Verified && fired.SequenceEqual(expected), $"fired at {string.Join(", ", fired.Select(f => f.ToString("u")))}");
        var local = fired.Select(f => TimeZoneInfo.ConvertTime(f, TestZones.Eastern).ToString("ddd HH:mm", CultureInfo.InvariantCulture)).ToList();
        run.Check("dst-local-time-kept", local.All(l => l == "Fri 09:00") && fired[0].Hour == 14 && fired[1].Hour == 13, $"local times {string.Join(", ", local)} across the 8 March change (UTC {fired[0].Hour}:00 → {fired[1].Hour}:00)");

        // restart: a fresh scheduler on the same library must not repeat the last occurrence
        var restarted = new WorkflowScheduler(r.Library, r.H.Time, _ => TestZones.Eastern);
        var afterRestart = restarted.Tick().Count;
        restarted.Dispose();
        run.Check("no-duplicate-trigger", duplicates == 0 && afterRestart == 0 && notices.Count == 3, $"repeated checks: {duplicates} extra; after restart: {afterRestart}; total notices {notices.Count} for 3 occurrences");

        await r.Call(r.Say("pause that reminder"), "workflow_schedule", new JsonObject { ["action"] = "pause", ["scheduleId"] = sc.Id });
        r.H.Time.Advance(TimeSpan.FromDays(7));
        var whilePaused = r.Scheduler.Tick().Count;
        await r.Call(r.Say("delete that reminder"), "workflow_schedule", new JsonObject { ["action"] = "delete", ["scheduleId"] = sc.Id });
        r.H.Time.Advance(TimeSpan.FromDays(7));
        var afterDelete = r.Scheduler.Tick().Count;
        run.Check("pause-and-delete-respected", whilePaused == 0 && afterDelete == 0 && r.Library.Schedules().Count == 0 && r.Scheduler.ArmedFor is null, $"paused week: {whilePaused} notices; after delete: {afterDelete}; timer armed: {r.Scheduler.ArmedFor is not null}");

        run.Check("mutation-waits-for-user", r.Tasks.All().Count == 0 && r.Demo.Marked.Count == 0 && notices.All(n => n.Mutates && n.Text.Contains("won't run it on my own")) && r.H.Approvals.Requests.Count == 0,
            "notices only; no task started, nothing marked, no approval asked; each notice says it won't run on its own and says why it appeared");
        Assert.Equal("pass", run.Finish()["verdict"]!.GetValue<string>());
    }
}
