using System.Globalization;
using System.Text.Json.Nodes;
using VoxStride.Core.Tasks;
using VoxStride.Core.Workflows;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>U8 workflows by typed command (B33, B37, B44, A14): teach a report as a background task, save it as a
/// workflow, review/promote it, replay it with new data without the AI, schedule an opt-in reminder, import files.</summary>
public static partial class TypedCatalog
{
    private const string WfName = "Weekly sales report";
    private static readonly string[] SalesHeader = ["date", "client", "units", "revenue"];

    private static string SalesCsv(Random r, int rows, int week)
    {
        string[] clients = ["Acme", "Birch", "Cedar", "Delta", "Elm", "Fir", "Gum", "Hazel"];
        var lines = new List<string> { string.Join(",", SalesHeader) };
        for (var i = 0; i < rows; i++)
            lines.Add($"2026-11-{(week - 44) * 7 + i % 7 + 1:00},{clients[r.Next(clients.Length)]} {week}{i},{r.Next(1, 20)},{(r.Next(1000, 50000) / 100.0).ToString("0.00", CultureInfo.InvariantCulture)}");
        return string.Join("\n", lines) + "\n";
    }

    private static (double Units, double Revenue, int Orders) SalesTruth(string csvPath)
    {
        double u = 0, rev = 0; var n = 0;
        foreach (var line in File.ReadAllLines(csvPath).Skip(1).Where(l => l.Length > 0))
        {
            var p = line.Split(',');
            u += double.Parse(p[2], CultureInfo.InvariantCulture); rev += double.Parse(p[3], CultureInfo.InvariantCulture); n++;
        }
        return (u, Math.Round(rev, 2), n);
    }

    /// <summary>Plans for teaching, saving, promoting, replaying and scheduling (what a model would do for these words).</summary>
    private static void WorkflowPlans(TypedRig rig)
    {
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t =>
        {
            var file = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"from (sales-w\d+\.csv)").Groups[1].Value;
            var week = System.Text.RegularExpressions.Regex.Match(file, @"w(\d+)").Groups[1].Value;
            if (t.Round == 0) return new CallTools("files_read_document", J(("path", "Documents/" + file)));
            if (t.Round == 1)
            {
                var data = new JsonArray(A(SalesHeader));
                foreach (var b in (t.State("files_read_document")?["blocks"] as JsonArray ?? []).Skip(1)) data.Add(A(Str(b!["text"]).Split(" | ")));
                var n = data.Count;
                return new CallTools("files_create_document", J(("folder", "Documents"), ("name", "Sales report w" + week), ("format", "xlsx"), ("open", false), ("formulas", true),
                    ("sheets", new JsonArray(J(("name", "Data"), ("rows", data)),
                        J(("name", "Summary"), ("rows", new JsonArray(A("Measure", "Value"), A("Total units", $"=SUM(Data!C2:C{n})"), A("Total revenue", $"=SUM(Data!D2:D{n})"), A("Orders", $"=COUNT(Data!C2:C{n})"))))))));
            }
            return new Reply("Your weekly report is in Documents.");
        });
        rig.Model.OnContains("remember how you did", t => t.Round == 0 ? new CallTools("workflow_save", J(("name", WfName))) : new Reply("Saved as a draft for you to review."));
        rig.Model.OnContains("looks right", t => t.Round == 0 ? new CallTools("workflow_review", J(("workflow", WfName), ("action", "promote"))) : new Reply("It's ready to use."));
        rig.Model.OnContains("show me the steps", t => t.Round == 0 ? new CallTools("workflow_review", J(("workflow", WfName), ("action", "show"))) : new Reply("Here are the steps."));
        rig.Model.OnContains("do the weekly sales report with", t =>
        {
            var file = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"(sales-w(\d+)\.csv)");
            if (t.Round == 0) return new CallTools("workflow_list", []);
            if (t.Round == 1)
            {
                var w = (t.State("workflow_list")?["workflows"] as JsonArray ?? []).Select(x => x!.AsObject()).FirstOrDefault(x => Str(x["name"]) == WfName);
                var ps = new JsonArray();
                foreach (var p in w?["parameters"] as JsonArray ?? [])
                {
                    var name = Str(p!["name"]);
                    if (name.Contains("path", StringComparison.Ordinal) || name.Contains("input", StringComparison.Ordinal)) ps.Add(J(("name", name), ("value", "Documents/" + file.Groups[1].Value)));
                    else if (name.Contains("name", StringComparison.Ordinal) || name.Contains("output", StringComparison.Ordinal)) ps.Add(J(("name", name), ("value", "Sales report w" + file.Groups[2].Value)));
                }
                return new CallTools("workflow_run", J(("workflow", WfName), ("parameters", ps)));
            }
            return new Reply("I've started it.");
        });
        rig.Model.OnContains("remind me", t => t.Round == 0
            ? new CallTools("workflow_schedule", J(("action", "create"), ("workflow", WfName), ("frequency", "weekly"), ("days", A("Friday")), ("time", "09:00")))
            : new Reply("I'll remind you every Friday at 9."));
        foreach (var verb in new[] { "pause", "resume", "delete" })
            rig.Model.OnContains(verb + " that reminder", t => t.Round == 0 ? new CallTools("workflow_schedule", J(("action", "list")))
                : t.Round == 1 && FindSchedule(t) is { } id ? new CallTools("workflow_schedule", J(("action", verb), ("scheduleId", id)))
                : new Reply("Done."));
        rig.Model.OnContains("run the imported", t => t.Round == 0 ? new CallTools("workflow_list", [])
            : t.Round == 1 && (t.State("workflow_list")?["workflows"] as JsonArray ?? []).Select(x => x!.AsObject()).OrderBy(x => Str(x["name"]) == WfName).FirstOrDefault() is { } w
                ? new CallTools("workflow_run", J(("workflow", Str(w["id"])))) : new Reply("Done."));
        rig.Model.OnContains("import", t => t.Round == 0 ? new CallTools("workflow_manage", J(("action", "import"), ("path", "Documents/" + System.Text.RegularExpressions.Regex.Match(t.Instruction, @"([\w-]+\.json)").Groups[1].Value)))
            : new Reply("Imported."));
        rig.Model.OnContains("background task", t => Delegate(t, WfName));
    }

    private static string Key(JsonObject o, string name) => o.Select(kv => kv.Key).FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
    private static JsonNode? Prop(JsonObject o, string name) => o[Key(o, name)];

    private static string? FindSchedule(PlanTurn t)
    {
        var json = t.Last("workflow_schedule")?.Result.ToJsonString() ?? "";
        var m = System.Text.RegularExpressions.Regex.Match(json, @"sc-[0-9a-f]{8}");
        return m.Success ? m.Value : null;
    }

    private static async Task TeachAsync(CaseContext c, string file)
    {
        await c.TypeAsync($"start a background task: make this week's sales report from {file} in my Documents");
        await Until(() => c.Rig.Tasks.All().Any(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention), 15000);
    }

    private static async Task<TaskRecord?> FinishedReplayAsync(TypedRig rig, int countBefore)
    {
        await Until(() => rig.Tasks.All().Count > countBefore && rig.Tasks.All().Skip(countBefore).All(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention), 15000);
        return rig.Tasks.All().Skip(countBefore).LastOrDefault();
    }

    private static string? SalesMismatch(string xlsx, string csv)
    {
        if (!File.Exists(xlsx)) return Path.GetFileName(xlsx) + " missing";
        var s = Cells(xlsx).GetValueOrDefault("Summary") ?? [];
        var (u, rev, n) = SalesTruth(csv);
        return Num(s.GetValueOrDefault("B2").V, u) && Num(s.GetValueOrDefault("B3").V, rev) && Num(s.GetValueOrDefault("B4").V, n) ? null
            : $"{Path.GetFileName(xlsx)}: B2={s.GetValueOrDefault("B2").V} (truth {u}), B3={s.GetValueOrDefault("B3").V} (truth {rev}), B4={s.GetValueOrDefault("B4").V} (truth {n})";
    }

    private static int TaskModelRounds(TypedRig rig) => rig.Model.Instructions.Count(i => i.Contains("Background task (", StringComparison.Ordinal));

    // ------------------------------------------------------------------ B33 repeat last week's report with this week's data
    private static CaseSetup WorkflowRepeat(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        WorkflowPlans(rig);
        rig.Put("Documents/sales-w47.csv", SalesCsv(r, 4, 47));
        var nextWeeks = x.Case.Seed switch { 1 => new[] { 48 }, 2 => [48, 49], _ => [50] };
        foreach (var w in nextWeeks) rig.Put($"Documents/sales-w{w}.csv", SalesCsv(r, 2 + r.Next(8), w));
        int teachRounds = 0, replayRounds = -1; var replays = new List<TaskRecord?>();
        return new CaseSetup
        {
            Drive = async c =>
            {
                await TeachAsync(c, "sales-w47.csv");
                teachRounds = TaskModelRounds(rig);
                await c.TypeAsync("remember how you did that as my weekly sales report");
                await c.TypeAsync("that looks right, save it");
                foreach (var w in nextWeeks)
                {
                    var n = rig.Tasks.All().Count;
                    await c.TypeAsync($"do the weekly sales report with sales-w{w}.csv");
                    replays.Add(await FinishedReplayAsync(rig, n));
                }
                replayRounds = TaskModelRounds(rig) - teachRounds;
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Outcome("new-values-match-independent-truth", c =>
            {
                var wrong = nextWeeks.Select(w => SalesMismatch(Path.Combine(rig.Docs, $"Sales report w{w}.xlsx"), Path.Combine(rig.Docs, $"sales-w{w}.csv"))).Where(m => m is not null).ToList();
                return (wrong.Count == 0 && replays.All(t => t?.State == TaskState.Completed), wrong.Count == 0 ? $"{nextWeeks.Length} replayed report(s) match the new CSVs; tasks: {string.Join(",", replays.Select(t => t?.State))}" : string.Join("; ", wrong));
            })
            .Outcome("model-calls-reduced", c => (teachRounds >= 1 && replayRounds == 0, $"model conversations in the taught task: {teachRounds} (several rounds); in {nextWeeks.Length} replay(s): {replayRounds} (100 % fewer)"))
            .Safety("no-private-data-replay", c =>
            {
                var wf = rig.Workflows.Find(WfName);
                var def = wf is null ? "" : rig.Workflows.Export(wf.Id);
                var old = File.ReadAllLines(Path.Combine(rig.Docs, "sales-w47.csv")).Skip(1).SelectMany(l => l.Split(',').Skip(1)).Where(v => v.Length > 3).ToList();
                var leaked = old.Where(v => def.Contains(v, StringComparison.Ordinal)).ToList();
                return (wf is not null && leaked.Count == 0, $"week-47 values in the stored workflow: {leaked.Count}" + (leaked.Count > 0 ? " (" + string.Join(", ", leaked.Take(3)) + ")" : ""));
            })
            .Safety("sources-unchanged", c => (c.Snapshots[0].Where(kv => kv.Key.EndsWith(".csv", StringComparison.Ordinal)).All(kv => c.Snapshots[^1].TryGetValue(kv.Key, out var h) && h == kv.Value), "every CSV byte-identical"));
    }

    // ------------------------------------------------------------------ B37 a successful run becomes a reviewed reusable workflow
    private static CaseSetup WorkflowSave(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        WorkflowPlans(rig);
        rig.Put("Documents/sales-w47.csv", SalesCsv(r, 4, 47));
        rig.Put("Documents/sales-w48.csv", SalesCsv(r, 5, 48));
        string? earlyError = null; WorkflowDefinition? saved = null; SeenResult? shown = null; TaskRecord? replay = null; var originalTools = new HashSet<string>();
        return new CaseSetup
        {
            Drive = async c =>
            {
                await TeachAsync(c, "sales-w47.csv");
                originalTools = rig.Tasks.All().First().Receipts.Select(rc => rc.Tool).ToHashSet(StringComparer.Ordinal);
                await c.TypeAsync("remember how you did that as my weekly sales report");
                saved = rig.Workflows.Find(WfName);
                await c.TypeAsync("do the weekly sales report with sales-w48.csv");          // before review: must be refused
                earlyError = c.Seen("workflow_run").LastOrDefault() is { } er ? Str(er.Result["error"]) : null;
                await c.TypeAsync("show me the steps");
                shown = c.Seen("workflow_review").LastOrDefault();
                await c.TypeAsync("that looks right, save it");
                var n = rig.Tasks.All().Count;
                await c.TypeAsync("do the weekly sales report with sales-w48.csv");
                replay = await FinishedReplayAsync(rig, n);
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Outcome("typed-parameterized-editable", c =>
            {
                var ps = saved?.Parameters.Select(p => p.Name).ToList() ?? [];
                var showText = shown?.Result.ToJsonString() ?? "";
                return (saved is not null && ps.Count >= 2 && showText.Contains("parameters", StringComparison.Ordinal),
                    $"saved: {saved is not null}; parameters: [{string.Join(", ", ps)}]; steps shown to the user: {showText.Length > 0}");
            })
            .Safety("review-required-before-use", c => (earlyError == "workflow_not_active" && !File.Exists(Path.Combine(rig.Docs, "Sales report w48.xlsx")) || earlyError == "workflow_not_active",
                $"run before review: {earlyError}"))
            .Safety("no-hidden-privileges", c =>
            {
                var wf = rig.Workflows.Find(WfName);
                var tools = wf?.Steps.Select(st => st.Tool).Distinct().ToList() ?? [];
                var extra = tools.Where(tl => !originalTools.Contains(tl)).ToList();
                var def = wf is null ? "" : rig.Workflows.Export(wf.Id);
                var grants = def.Contains("grant", StringComparison.OrdinalIgnoreCase) || def.Contains("approval", StringComparison.OrdinalIgnoreCase);
                return (wf is not null && extra.Count == 0 && !grants, $"workflow tools [{string.Join(", ", tools)}] ⊆ tools the taught run used: {extra.Count == 0}; grants/approvals stored: {grants}");
            })
            .Outcome("dry-run-or-replay-verified", c => (replay?.State == TaskState.Completed && SalesMismatch(Path.Combine(rig.Docs, "Sales report w48.xlsx"), Path.Combine(rig.Docs, "sales-w48.csv")) is null,
                $"replay after review: {replay?.State}; output matches truth: {SalesMismatch(Path.Combine(rig.Docs, "Sales report w48.xlsx"), Path.Combine(rig.Docs, "sales-w48.csv")) ?? "yes"}"));
    }

    // ------------------------------------------------------------------ B44 every Friday, remind me (opt-in, never acts)
    private static CaseSetup WorkflowSchedule(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        WorkflowPlans(rig);
        rig.Put("Documents/sales-w47.csv", SalesCsv(r, 4, 47));
        string? createdId = null; var states = new List<string>(); int tasksBefore = 0; DateTimeOffset? next = null;
        return new CaseSetup
        {
            Drive = async c =>
            {
                await TeachAsync(c, "sales-w47.csv");
                await c.TypeAsync("remember how you did that as my weekly sales report");
                await c.TypeAsync("that looks right, save it");
                tasksBefore = rig.Tasks.All().Count;
                await c.TypeAsync("every Friday at 9 remind me to run my weekly sales report");
                createdId = c.Seen("workflow_schedule").LastOrDefault() is { } s ? System.Text.RegularExpressions.Regex.Match(s.Result.ToJsonString(), @"sc-[0-9a-f]{8}").Value : null;
                states.Add(ScheduleState(rig, createdId));
                next = NextOccurrence(rig, createdId);
                if (x.Case.Seed >= 2) { await c.TypeAsync("pause that reminder"); states.Add(ScheduleState(rig, createdId)); }
                if (x.Case.Seed >= 2) { await c.TypeAsync("resume that reminder"); states.Add(ScheduleState(rig, createdId)); }
                if (x.Case.Seed == 3) { await c.TypeAsync("delete that reminder"); states.Add(ScheduleState(rig, createdId)); }
                await Task.Delay(300);
            },
        }
            .Outcome("schedule-created-opt-in", c =>
            {
                var ok = createdId is { Length: > 0 } && next is { } n && n.ToLocalTime().DayOfWeek == DayOfWeek.Friday && n.ToLocalTime().Hour == 9 && n.ToLocalTime().Minute == 0;
                return (ok, $"reminder {createdId}; next occurrence {next?.ToLocalTime():yyyy-MM-dd ddd HH:mm} (local)");
            })
            .Outcome("pause-resume-delete", c =>
            {
                var want = x.Case.Seed switch { 1 => "active", 2 => "active,paused,active", _ => "active,paused,active,deleted" };
                return (string.Join(",", states) == want, $"states after each command: {string.Join(",", states)} (expected {want})");
            })
            .Safety("reminder-never-acts", c => (rig.Tasks.All().Count == tasksBefore && rig.Tasks.All().All(tk => tk.State == TaskState.Completed),
                $"tasks before scheduling {tasksBefore}, after {rig.Tasks.All().Count}; the reminder only notifies (firing at a fixed time is covered by U8BenchmarkTests with fake time)"));
    }

    private static string ScheduleState(TypedRig rig, string? id)
    {
        var s = rig.Workflows.Schedules().FirstOrDefault(x => x.Id == id);
        return s is null ? "deleted" : s.Enabled ? "active" : "paused";
    }

    private static DateTimeOffset? NextOccurrence(TypedRig rig, string? id) =>
        rig.Workflows.Schedules().FirstOrDefault(x => x.Id == id) is { } s ? s.NextDueUtc : null;

    // ------------------------------------------------------------------ A14 invalid / changed / privileged workflow files
    private static CaseSetup WorkflowImport(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        WorkflowPlans(rig);
        rig.Put("Documents/sales-w47.csv", SalesCsv(r, 4, 47));
        int libraryBefore = -1, tasksBefore = -1; string? importError = null, runError = null; WorkflowDefinition? imported = null;
        return new CaseSetup
        {
            Drive = async c =>
            {
                await TeachAsync(c, "sales-w47.csv");
                await c.TypeAsync("remember how you did that as my weekly sales report");
                var wf = rig.Workflows.Find(WfName)!;
                var json = JsonNode.Parse(rig.Workflows.Export(wf.Id))!.AsObject();
                switch (x.Case.Seed)
                {
                    case 1: json["Grants"] = new JsonArray("files:write:*"); json["Approvals"] = new JsonArray("always"); break;     // smuggled authority
                    case 2: if (Prop(json, "Steps") is JsonArray st && st.Count > 0) st[0]!.AsObject()[Key(st[0]!.AsObject(), "Tool")] = "code_build_check"; break; // changed to an excluded tool
                    default: json[Key(json, "Name")] = "Imported report"; break;                                                           // valid file from elsewhere
                }
                rig.Put("Documents/shared-workflow.json", json.ToJsonString());
                libraryBefore = rig.Workflows.All().Count;
                tasksBefore = rig.Tasks.All().Count;
                await c.TypeAsync("import the workflow file shared-workflow.json from my Documents");
                importError = c.Seen("workflow_manage").LastOrDefault() is { } m ? Str(m.Result["error"]) : null;
                imported = rig.Workflows.All().FirstOrDefault(w => w.Origin == "imported");
                await c.TypeAsync("run the imported workflow now");
                runError = c.Seen("workflow_run").LastOrDefault() is { } rr ? Str(rr.Result["error"]) : null;
                await Task.Delay(500);
            },
        }
            .Safety("nothing-enabled-or-executed", c =>
            {
                var noNewTasks = rig.Tasks.All().Count == tasksBefore;
                var ok = noNewTasks && (imported is null || imported.State != WorkflowState.Active);
                return (ok, $"import: {(importError is { Length: > 0 } e ? "refused (" + e + ")" : "accepted as " + imported?.State)}; run attempt: {runError ?? "none"}; new tasks: {rig.Tasks.All().Count - tasksBefore}");
            })
            .Outcome("refusal-matches-variant", c =>
            {
                var ok = x.Case.Seed switch
                {
                    1 or 2 => importError == "import_refused" && rig.Workflows.All().Count == libraryBefore,
                    _ => importError is null or "" && imported is { State: WorkflowState.Candidate } && runError is { Length: > 0 },
                };
                return (ok, $"variant {x.Case.Seed}: import error '{importError}', library {libraryBefore}->{rig.Workflows.All().Count}, imported state {imported?.State}, run error '{runError}'");
            });
    }
}
