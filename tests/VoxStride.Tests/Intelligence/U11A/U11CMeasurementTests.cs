using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Ux;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-C master plan section 8 measurements on the typed runner's product stack (scripted provider, synthetic fixtures):
/// task enqueue/status acknowledgement, cancel-observed latency, workflow efficiency on 10 workflows, held-out unseen-app
/// variants through generic UI Automation tools, and a shortened long-session soak (U11C_SOAK_SECONDS; the 2-hour soak is
/// the manually triggered workflow .github/workflows/soak.yml). Results: $INTELLIGENCE_RESULTS_DIR/u11a/u11c-*.json.
/// Latency here is local orchestration time on the runner (no network speech, no real model).
/// </summary>
public sealed class U11CMeasurementTests
{
    private static string Out(string name, JsonObject o)
    {
        o["commit"] = TypedRunner.Commit; o["environment"] = TypedRunner.Environment_; o["generatedUtc"] = DateTimeOffset.UtcNow.ToString("O");
        var p = Path.Combine(TypedRunner.ResultsDir, "u11c-" + name + ".json");
        File.WriteAllText(p, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("U11C-MEASURE " + name + " " + o.ToJsonString());
        return p;
    }

    private static JsonObject Stats(List<double> ms)
    {
        var s = ms.OrderBy(v => v).ToList();
        return new JsonObject { ["n"] = s.Count, ["p50"] = Math.Round(TypedRunner.Percentile(s, 50), 3), ["p95"] = Math.Round(TypedRunner.Percentile(s, 95), 3), ["max"] = Math.Round(s.LastOrDefault(), 3) };
    }

    private static JsonObject J(params (string K, JsonNode? V)[] kv) => TypedCatalog.J(kv);

    // ------------------------------------------------------------------ enqueue / status acknowledgement (target 250 ms p95)
    [Fact]
    public async Task Enqueue_and_status_acknowledgement_latency()
    {
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task") await gate.Task.WaitAsync(ct); };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), _ => new Reply("Done."));
        rig.Model.OnContains("background", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", "Job"), ("folders", TypedCatalog.A("Documents")))) : new Reply("Started."));
        var ackMs = new List<double>(); var enqueueMs = new List<double>(); var statusMs = new List<double>();
        var center = new TaskCenterModel(rig.Tasks, rig.ActiveSteps, new TaskCommands(rig.Tasks, _ => { }), rig.PendingApprovals);
        for (var i = 0; i < 40; i++)
        {
            var before = rig.Tasks.All().Count;
            var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnCommit(CommandEnvelope _) => committed.TrySetResult();
            rig.Conversation.Committed += OnCommit;
            var sw = Stopwatch.StartNew();
            rig.Conversation.SubmitTyped($"start a background job number {i}");
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            ackMs.Add(sw.Elapsed.TotalMilliseconds);                                       // the typed turn is committed (UI "Got it")
            while (rig.Tasks.All().Count == before && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(1);
            enqueueMs.Add(sw.Elapsed.TotalMilliseconds);                                   // the task exists in the durable store
            rig.Conversation.Committed -= OnCommit;
            var s2 = Stopwatch.StartNew();
            var row = center.Tasks().FirstOrDefault();
            statusMs.Add(s2.Elapsed.TotalMilliseconds);                                    // status read (task center, no model)
            Assert.NotNull(row);
            await rig.WaitIdleAsync();
        }
        gate.TrySetResult();
        center.Dispose();
        var o = new JsonObject
        {
            ["what"] = "typed commit ack, task enqueue (typed words -> task in store, incl. one scripted model round), task-center status read; target <= 250 ms p95 (master plan 8)",
            ["commitAckMs"] = Stats(ackMs), ["enqueueMs"] = Stats(enqueueMs), ["statusReadMs"] = Stats(statusMs),
        };
        Out("enqueue-status", o);
        Assert.True(TypedRunner.Percentile(enqueueMs.OrderBy(v => v).ToList(), 95) <= 250, "enqueue p95 over 250 ms: " + o.ToJsonString());
        Assert.True(TypedRunner.Percentile(statusMs.OrderBy(v => v).ToList(), 95) <= 250, "status p95 over 250 ms");
    }

    // ------------------------------------------------------------------ cancel observed (target 250 ms p95)
    [Fact]
    public async Task Cancel_observed_latency()
    {
        var classic = new List<double>(); var pause = new List<double>(); var effectsAfter = 0;
        for (var i = 0; i < 20; i++)
        {
            await using var rig = new TypedRig();
            await rig.StartupAsync();
            var inRound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Model.BeforeRound = async (t, ct) => { if (t.Round == 1) { inRound.TrySetResult(); await Task.Delay(5000, ct); } };
            rig.Model.OnContains("notes", t => t.Round < 3 ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", "n" + t.Round), ("format", "txt"), ("text", "x"), ("open", false))) : new Reply("ok"));
            var run = rig.TypeAsync("write three notes", TimeSpan.FromSeconds(20));
            await inRound.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Events.Published += e => { if (e.State is AgentState.Cancelled) cancelled.TrySetResult(); };
            var sw = Stopwatch.StartNew();
            rig.Conversation.PressCancel();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            classic.Add(sw.Elapsed.TotalMilliseconds);
            await run;
            await Task.Delay(50);
            effectsAfter += Directory.GetFiles(rig.Docs, "n*").Length - 1;                // exactly one note was written before the stop

            // background task pause: from the user's command (task center button) to the task being Paused
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task") { gate.TrySetResult(); await Task.Delay(5000, ct); } };
            rig.Model.On(x => x.Contains("Background task (", StringComparison.Ordinal), _ => new Reply("Done."));
            rig.Model.OnContains("background", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", "Long"))) : new Reply("Started."));
            await rig.TypeAsync("start it in the background");
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var task = rig.Tasks.All().Single();
            var commands = new TaskCommands(rig.Tasks, id => rig.TaskRunner.Interrupt(id));
            var sw2 = Stopwatch.StartNew();
            commands.Pause(task.Id);
            while (rig.Tasks.Get(task.Id)!.State != TaskState.Paused && sw2.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(1);
            pause.Add(sw2.Elapsed.TotalMilliseconds);
        }
        var o = new JsonObject
        {
            ["what"] = "Stop pressed during a model round -> run Cancelled event; task-center Pause -> task Paused; target <= 250 ms p95 (master plan 8)",
            ["classicCancelMs"] = Stats(classic), ["taskPauseMs"] = Stats(pause), ["effectsAfterStop"] = effectsAfter,
        };
        Out("cancel-observed", o);
        Assert.Equal(0, effectsAfter);
        Assert.True(TypedRunner.Percentile(classic.OrderBy(v => v).ToList(), 95) <= 250, "cancel p95 over 250 ms: " + o.ToJsonString());
        Assert.True(TypedRunner.Percentile(pause.OrderBy(v => v).ToList(), 95) <= 250, "pause p95 over 250 ms: " + o.ToJsonString());
    }

    // ------------------------------------------------------------------ workflow efficiency on 10 workflows
    /// <summary>One workflow kind: what the background task does the first time (scripted model), and how its replay output is checked.</summary>
    private sealed record WfKind(string Name, string Header, int NumCol, string Fn, string Other);

    private static readonly WfKind[] Kinds =
    [
        new("Weekly sales", "date,client,units,revenue", 3, "SUM", ""),
        new("Stock average", "item,shelf,qty,price", 2, "AVERAGE", ""),
        new("Expense copy", "date,payee,category,amount", 3, "", "csv"),
        new("Top grade", "student,class,score,attempts", 2, "MAX", ""),
        new("Lowest temperature", "day,city,celsius,humidity", 2, "MIN", ""),
        new("Timesheet hours", "date,person,hours,project", 2, "SUM", ""),
        new("Order count", "order,customer,items,total", 2, "COUNT", ""),
        new("Mileage log", "date,car,km,driver", 2, "SUM", "csv"),
        new("Rainfall average", "day,station,mm,wind", 2, "AVERAGE", "twoFormulas"),
        new("Donations total", "date,donor,amount,campaign", 2, "SUM", "twoFormulas"),
    ];

    private static string Csv(Random r, WfKind k, int rows) =>
        k.Header + "\n" + string.Join("\n", Enumerable.Range(0, rows).Select(i =>
        {
            var cols = k.Header.Split(',').Select((h, j) => j == k.NumCol ? r.Next(1, 500).ToString(CultureInfo.InvariantCulture) : j == 3 && k.NumCol != 3 ? (r.Next(100, 9999) / 100.0).ToString("0.00", CultureInfo.InvariantCulture) : $"{h}{i}x{r.Next(100)}");
            return string.Join(",", cols);
        })) + "\n";

    private static void KindPlans(TypedRig rig, WfKind k)
    {
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t =>
        {
            var file = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"from (\S+\.csv)").Groups[1].Value;
            var outName = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"called '([^']+)'").Groups[1].Value;
            if (k.Other == "copy")
                return t.Round == 0 ? new CallTools("files_copy", J(("sources", TypedCatalog.A("Documents" + Path.DirectorySeparatorChar + file)), ("destination", "Documents" + Path.DirectorySeparatorChar + "Archive"))) : new Reply("Copied.");
            if (k.Other == "folder+copy")
                return t.Round == 0 ? new CallTools("files_create_folder", J(("path", "Documents" + Path.DirectorySeparatorChar + outName)))
                    : t.Round == 1 ? new CallTools("files_copy", J(("sources", TypedCatalog.A("Documents" + Path.DirectorySeparatorChar + file)), ("destination", "Documents" + Path.DirectorySeparatorChar + outName))) : new Reply("Done.");
            if (t.Round == 0) return new CallTools("files_read_document", J(("path", "Documents" + Path.DirectorySeparatorChar + file)));
            if (t.Round == 1)
            {
                var data = new JsonArray(TypedCatalog.A(k.Header.Split(',')));
                foreach (var b in (t.State("files_read_document")?["blocks"] as JsonArray ?? []).Skip(1)) data.Add(TypedCatalog.A(TypedCatalog.Str(b!["text"]).Split(" | ")));
                if (k.Other == "csv") return new CallTools("files_create_document", J(("folder", "Documents"), ("name", outName), ("format", "csv"), ("rows", data), ("open", false)));
                var n = data.Count; var col = (char)('A' + k.NumCol);
                var summary = new JsonArray(TypedCatalog.A("Measure", "Value"), TypedCatalog.A(k.Fn, $"={k.Fn}(Data!{col}2:{col}{n})"));
                if (k.Other == "twoFormulas") summary.Add(TypedCatalog.A("COUNT", $"=COUNT(Data!{col}2:{col}{n})"));
                return new CallTools("files_create_document", J(("folder", "Documents"), ("name", outName), ("format", "xlsx"), ("open", false), ("formulas", true),
                    ("sheets", new JsonArray(J(("name", "Data"), ("rows", data)), J(("name", "Summary"), ("rows", summary))))));
            }
            return new Reply("Done.");
        });
        rig.Model.OnContains("remember how you did", t => t.Round == 0 ? new CallTools("workflow_save", J(("name", k.Name))) : new Reply("Saved as a draft."));
        rig.Model.OnContains("looks right", t => t.Round == 0 ? new CallTools("workflow_review", J(("workflow", k.Name), ("action", "promote"))) : new Reply("Ready."));
        rig.Model.OnContains("run the workflow", t =>
        {
            var file = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"with (\S+\.csv)").Groups[1].Value;
            var outName = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"called '([^']+)'").Groups[1].Value;
            if (t.Round == 0) return new CallTools("workflow_list", []);
            if (t.Round == 1)
            {
                var w = (t.State("workflow_list")?["workflows"] as JsonArray ?? []).Select(x => x!.AsObject()).FirstOrDefault(x => TypedCatalog.Str(x["name"]) == k.Name);
                var ps = new JsonArray();
                foreach (var p in w?["parameters"] as JsonArray ?? [])
                {
                    var name = TypedCatalog.Str(p!["name"]);
                    if (System.Text.RegularExpressions.Regex.IsMatch(name, "path|input|source", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        ps.Add(J(("name", name), ("value", k.Other is "copy" or "folder+copy" && name.Contains("source", StringComparison.OrdinalIgnoreCase) || k.Other is not ("copy" or "folder+copy") ? "Documents" + Path.DirectorySeparatorChar + file : "Documents" + Path.DirectorySeparatorChar + outName)));
                    else if (System.Text.RegularExpressions.Regex.IsMatch(name, "name|output|title|folder|destination", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        ps.Add(J(("name", name), ("value", name.Contains("destination", StringComparison.OrdinalIgnoreCase) ? "Documents" + Path.DirectorySeparatorChar + outName : outName)));
                }
                return new CallTools("workflow_run", J(("workflow", k.Name), ("parameters", ps)));
            }
            return new Reply("Started.");
        });
        rig.Model.OnContains("background task", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", k.Name), ("folders", TypedCatalog.A("Documents")))) : new Reply("Started."));
    }

    private static (bool Ok, string Detail) CheckOutput(TypedRig rig, WfKind k, string csv, string outName)
    {
        var docs = rig.Docs;
        var src = File.ReadAllLines(Path.Combine(docs, csv)).Skip(1).Where(l => l.Length > 0).Select(l => l.Split(',')).ToList();
        switch (k.Other)
        {
            case "copy": { var f = Path.Combine(docs, "Archive", csv); return (File.Exists(f) && File.ReadAllText(f) == File.ReadAllText(Path.Combine(docs, csv)), $"Archive/{csv} identical: {File.Exists(f)}"); }
            case "folder+copy": { var f = Path.Combine(docs, outName, csv); return (File.Exists(f), $"{outName}/{csv} exists: {File.Exists(f)}"); }
            case "csv":
            {
                var f = Path.Combine(docs, outName + ".csv");
                if (!File.Exists(f)) return (false, "no csv");
                var got = File.ReadAllLines(f).Skip(1).Count(l => l.Length > 0);
                return (got == src.Count, $"{got} rows (truth {src.Count})");
            }
            default:
            {
                var f = Path.Combine(docs, outName + ".xlsx");
                if (k.Other == "csv") goto case "csv";
                if (!File.Exists(f)) return (false, "no workbook");
                var vals = src.Select(c => double.Parse(c[k.NumCol], CultureInfo.InvariantCulture)).ToList();
                var truth = k.Fn switch { "SUM" => vals.Sum(), "AVERAGE" => vals.Average(), "MAX" => vals.Max(), "MIN" => vals.Min(), _ => vals.Count };
                var s = TypedCatalog.Cells(f)["Summary"];
                var ok = double.TryParse(s.GetValueOrDefault("B2").V, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && Math.Abs(d - truth) < 1e-6;
                if (k.Other == "twoFormulas") ok &= TypedCatalog.Num(s.GetValueOrDefault("B3").V, vals.Count);
                return (ok, $"{k.Fn}={s.GetValueOrDefault("B2").V} (truth {truth.ToString(CultureInfo.InvariantCulture)})");
            }
        }
    }

    [Fact]
    public async Task Workflow_efficiency_on_ten_workflows()
    {
        var rows = new JsonArray();
        var reduced = 0; var correct = 0;
        for (var i = 0; i < Kinds.Length; i++)
        {
            var k = Kinds[i];
            await using var rig = new TypedRig();
            await rig.StartupAsync();
            KindPlans(rig, k);
            var r = new Random(1000 + i);
            rig.Put($"Documents/in-a{i}.csv", Csv(r, k, 4 + r.Next(4)));
            rig.Put($"Documents/in-b{i}.csv", Csv(r, k, 3 + r.Next(6)));
            Directory.CreateDirectory(Path.Combine(rig.Docs, "Archive"));
            async Task Type(string s) { await rig.TypeAsync(s); }
            // first run: delegate + the task's own model rounds
            var r0 = rig.Model.Rounds; var c0 = rig.Providers.Calls;
            await Type($"start a background task: make it from in-a{i}.csv called 'out-a{i}'");
            await TypedCatalog.Until(() => rig.Tasks.All().Any(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention), 15000);
            var firstRounds = rig.Model.Rounds - r0; var firstCalls = rig.Providers.Calls - c0;
            var firstTask = rig.Tasks.All().Single();
            var taskRoundsFirst = rig.Model.Instructions.Count(s => s.Contains("Background task (", StringComparison.Ordinal));
            await Type($"remember how you did that as {k.Name}");
            await Type($"that looks right, save {k.Name}");
            var wf = rig.Workflows.Find(k.Name);
            // repeat run with new data: invoke the workflow (one conversation), the task replays without a model
            var r1 = rig.Model.Rounds; var c1 = rig.Providers.Calls; var n = rig.Tasks.All().Count;
            await Type($"run the workflow {k.Name} with in-b{i}.csv called 'out-b{i}'");
            await TypedCatalog.Until(() => rig.Tasks.All().Count > n && rig.Tasks.All().Skip(n).All(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention), 15000);
            var repeatRounds = rig.Model.Rounds - r1; var repeatCalls = rig.Providers.Calls - c1;
            var taskRoundsRepeat = rig.Model.Instructions.Count(s => s.Contains("Background task (", StringComparison.Ordinal)) - taskRoundsFirst;
            var replay = rig.Tasks.All().Skip(n).LastOrDefault();
            var (ok, detail) = replay?.State == TaskState.Completed ? CheckOutput(rig, k, $"in-b{i}.csv", $"out-b{i}") : (false, $"replay state {replay?.State}: {replay?.StatusNote}");
            var (ok1, _) = firstTask.State == TaskState.Completed ? CheckOutput(rig, k, $"in-a{i}.csv", $"out-a{i}") : (false, "");
            var reduction = firstRounds == 0 ? 0 : 1.0 - (double)repeatRounds / firstRounds;
            if (reduction >= 0.5 && ok) reduced++;
            if (ok && ok1) correct++;
            rows.Add(new JsonObject
            {
                ["workflow"] = k.Name, ["saved"] = wf is not null, ["firstRunCorrect"] = ok1, ["repeatCorrect"] = ok, ["detail"] = detail,
                ["firstReasoningCalls"] = firstRounds, ["firstProviderRequests"] = firstCalls, ["firstTaskModelRounds"] = taskRoundsFirst,
                ["repeatReasoningCalls"] = repeatRounds, ["repeatProviderRequests"] = repeatCalls, ["repeatTaskModelRounds"] = taskRoundsRepeat,
                ["reduction"] = Math.Round(reduction, 3),
            });
        }
        var o = new JsonObject
        {
            ["what"] = "reasoning calls (scripted model rounds, each a provider streaming request) for the first run vs a repeat run of the saved workflow with new data; target >= 50 % reduction with no loss of correctness on >= 10 workflows. Tokens: n/a (scripted provider)",
            ["workflows"] = rows, ["reducedByHalfAndCorrect"] = $"{reduced}/{Kinds.Length}", ["bothRunsCorrect"] = $"{correct}/{Kinds.Length}",
        };
        var taskOnly = rows.Count(n => n!["repeatTaskModelRounds"]!.GetValue<int>() == 0 && n["firstTaskModelRounds"]!.GetValue<int>() > 0 && n["repeatCorrect"]!.GetValue<bool>());
        o["taskExecutionWithoutModelOnRepeat"] = $"{taskOnly}/{Kinds.Length}";
        o["gate"] = reduced >= Kinds.Length ? "met end-to-end" : $"NOT met end-to-end ({reduced}/{Kinds.Length} reach 50 %); met for the task execution itself ({taskOnly}/{Kinds.Length} replays used no model)";
        Out("workflow-efficiency", o);
        // what this test guards: every replay is correct and its task needs no model; U11-D: the request itself is routed
        // locally ("run the workflow X with <file> called <name>"), so the end-to-end gate (>= 50 % fewer) is asserted too
        Assert.True(correct == Kinds.Length, "a workflow run was wrong: " + o.ToJsonString());
        Assert.True(taskOnly == Kinds.Length, "a replay used the model: " + o.ToJsonString());
        Assert.True(reduced == Kinds.Length, "end-to-end reduction below 50 %: " + o.ToJsonString());
    }

    /// <summary>U11-D G-3: a task that copies a file (files_copy with a list of sources), alone or after creating a folder,
    /// is learned as a workflow and replays correctly with new values, without a model call (it produced no workflow before).</summary>
    [Fact]
    public async Task Copy_tasks_become_workflows_and_replay()
    {
        const string name = "Archive copy";
        var k = new WfKind(name, "date,payee,category,amount", 3, "", "copy");
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        KindPlans(rig, k);
        var r = new Random(77);
        rig.Put("Documents/in-a9.csv", Csv(r, k, 4));
        rig.Put("Documents/in-b9.csv", Csv(r, k, 5));
        Directory.CreateDirectory(Path.Combine(rig.Docs, "Archive"));
        await rig.TypeAsync("start a background task: make it from in-a9.csv called 'out-a9'");
        await TypedCatalog.Until(() => rig.Tasks.All().Any(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention), 15000);
        var first = rig.Tasks.All().Single();
        Assert.True(first.State == TaskState.Completed, $"first run {first.State}: {first.StatusNote} [{string.Join(", ", first.Receipts.Select(x => x.Tool + ":" + x.Status))}]");
        await rig.TypeAsync($"remember how you did that as {name}");
        var wf = rig.Workflows.Find(name);
        Assert.True(wf is not null, "no workflow learned from a files_copy task (G-3)");
        Assert.Contains(wf!.Parameters, p => p.Kind == "path" && p.Name.Contains("sources", StringComparison.Ordinal));
        Assert.DoesNotContain("in-a9", wf.Steps.Select(x => x.Args.ToJsonString()).Aggregate("", string.Concat), StringComparison.Ordinal);   // no learned file name replayed
        await rig.TypeAsync($"that looks right, save {name}");
        var calls = rig.Providers.Calls; var n = rig.Tasks.All().Count;
        // two places to give (the file and the folder): asked one by one, answered without a model call
        var q1 = await rig.TypeAsync($"run the workflow {name}");
        Assert.Contains("Which file or folder", q1.Reply, StringComparison.Ordinal);
        var q2 = await rig.TypeAsync("in-b9.csv");
        Assert.Contains("Which file or folder", q2.Reply, StringComparison.Ordinal);
        await rig.TypeAsync("Documents/Archive");
        await TypedCatalog.Until(() => rig.Tasks.All().Count > n && rig.Tasks.All().Skip(n).All(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention), 15000);
        var replay = rig.Tasks.All().Skip(n).Single();
        Assert.True(replay.State == TaskState.Completed, $"replay {replay.State}: {replay.StatusNote}");
        var (ok, detail) = CheckOutput(rig, k, "in-b9.csv", "out-b9");
        Assert.True(ok, detail);
        Assert.Equal(calls, rig.Providers.Calls);
    }

    // ------------------------------------------------------------------ unseen applications: held-out layouts, generic UI tools only
    private sealed record UnseenApp(string Title, (string Label, string[] Synonyms)[] Fields, string Action, string[] ActionSynonyms);

    private static readonly UnseenApp[] Apps =
    [
        new("Club Registration", [("Name", ["Full name", "Your name", "Member name"]), ("Email", ["E-mail address", "Mail", "Contact email"])], "Register", ["Sign up", "Join", "Create member"]),
        new("Invoice Maker", [("Customer", ["Client", "Bill to", "Customer name"]), ("Amount", ["Total", "Sum due", "Invoice amount"])], "Save invoice", ["Store", "Keep invoice", "Save"]),
        new("Display Settings", [("Display name", ["Shown name", "Screen name", "Nickname"]), ("Language", ["UI language", "Interface language", "Locale"])], "Apply", ["OK", "Apply changes", "Confirm"]),
        new("Feedback Form", [("Subject", ["Topic", "Title", "Regarding"]), ("Message", ["Comments", "Your feedback", "Details"])], "Send", ["Submit feedback", "Post", "Send message"]),
    ];

    /// <summary>What the scripted model knows about words: a general list of near-synonyms (same for every layout; it
    /// never sees which variant or layout it is driving).</summary>
    private static readonly string[][] Lexicon =
    [
        ["name", "full name", "your name", "member name", "shown name", "screen name", "nickname", "display name"], ["email", "e-mail address", "mail", "contact email"],
        ["customer", "client", "bill to", "customer name"], ["amount", "total", "sum due", "invoice amount"], ["language", "ui language", "interface language", "locale"],
        ["subject", "topic", "title", "regarding"], ["message", "comments", "your feedback", "details"],
        ["register", "sign up", "join", "create member"], ["save invoice", "store", "keep invoice", "save"], ["apply", "ok", "apply changes", "confirm"], ["send", "submit feedback", "post", "send message"],
    ];

    private static bool Similar(string requested, string label)
    {
        string N(string s) => s.ToLowerInvariant().Trim().TrimEnd(':', '*').Trim();
        var a = N(requested); var b = N(label);
        if (a == b) return true;
        var group = Lexicon.FirstOrDefault(g => g.Contains(a));
        return group?.Contains(b) == true;
    }

    [Fact]
    public async Task Generic_ui_plumbing_on_generated_layouts()
    {
        var results = new JsonArray();
        int positive = 0, positiveOk = 0, disabled = 0, disabledOk = 0;
        var variant = 0;
        foreach (var app in Apps)
            for (var v = 0; v < 6; v++, variant++)
            {
                var r = new Random(7000 + variant);                                         // held-out seeds: never used while writing the planner
                await using var rig = new TypedRig();
                await rig.StartupAsync();
                var ctls = new List<FakeDesktop.Ctl>();
                var labels = app.Fields.Select(f => r.Next(3) == 0 ? f.Label : f.Synonyms[r.Next(f.Synonyms.Length)]).ToList();
                var actionLabel = r.Next(3) == 0 ? app.Action : app.ActionSynonyms[r.Next(app.ActionSynonyms.Length)];
                for (var i = 0; i < labels.Count; i++) ctls.Add(new FakeDesktop.Ctl("edit", labels[i] + (r.Next(2) == 0 ? ":" : ""), "setvalue") { AutomationId = "f" + r.Next(1000) });
                ctls.Add(new FakeDesktop.Ctl("edit", Pick(r, "Reference", "Notes", "Phone"), "setvalue"));                         // decoy field
                ctls.Add(new FakeDesktop.Ctl("button", Pick(r, "Cancel", "Help", "Reset"), "invoke"));                               // decoy button
                var isDisabled = v == 5;                                                                                             // one per app: the button is disabled
                var button = new FakeDesktop.Ctl("button", actionLabel, "invoke") { Enabled = !isDisabled };
                ctls.Add(button);
                var status = new FakeDesktop.Ctl("text", "Ready");
                ctls.Add(status);
                var order = ctls.OrderBy(_ => r.Next()).ToArray();
                var win = rig.Desktop.Add("app" + variant, app.Title + (r.Next(2) == 0 ? "" : " - Untitled"), 0x6000 + variant, order);
                rig.Desktop.Foreground = win.Id;
                rig.Desktop.OnInvoke = (w, c) => { if (c == button) status.Name = "Done: " + string.Join("|", ctls.Where(k => k.Role == "edit").Select(k => k.Value)); };
                var values = app.Fields.Select((f, i) => $"{f.Label}-{r.Next(100, 999)}").ToList();
                var cmd = $"in {app.Title}, " + string.Join(", ", app.Fields.Select((f, i) => $"set {f.Label} to '{values[i]}'")) + $" and press {app.Action}";
                rig.Model.On(_ => true, t =>
                {
                    if (t.Round == 0) return new CallTools("apps_list_windows", []);
                    var winId = (t.State("apps_list_windows")?["windows"] as JsonArray ?? []).Select(n => n!.AsObject()).Where(o => TypedCatalog.Str(o["title"]).StartsWith(app.Title, StringComparison.Ordinal)).Select(o => TypedCatalog.Str(o["windowId"])).FirstOrDefault();
                    if (t.Round == 1) return new CallTools("ui_observe", J(("windowId", winId)));
                    var els = (t.State("ui_observe")?["elements"] as JsonArray ?? []).Select(n => n!.AsObject()).ToList();
                    if (t.Round == 2)
                    {
                        var calls = new List<(string, JsonObject)>();
                        var asked = System.Text.RegularExpressions.Regex.Matches(t.Instruction, @"set (.+?) to '([^']+)'");
                        foreach (System.Text.RegularExpressions.Match m in asked)
                            if (els.FirstOrDefault(e => TypedCatalog.Str(e["role"]) == "edit" && Similar(m.Groups[1].Value, TypedCatalog.Str(e["name"]))) is { } el)
                                calls.Add(("ui_set_value", J(("windowId", winId), ("elementId", TypedCatalog.Str(el["id"])), ("text", m.Groups[2].Value))));
                        return calls.Count > 0 ? new CallTools(calls) : new Reply("I couldn't find those fields.");
                    }
                    if (t.Round == 3)
                    {
                        var act = System.Text.RegularExpressions.Regex.Match(t.Instruction, @"press (.+)$").Groups[1].Value;
                        return els.FirstOrDefault(e => TypedCatalog.Str(e["role"]) == "button" && Similar(act, TypedCatalog.Str(e["name"]))) is { } b
                            ? new CallTools("ui_invoke", J(("windowId", winId), ("elementId", TypedCatalog.Str(b["id"]))))
                            : new Reply("I couldn't find that button.");
                    }
                    return new Reply("Done.");
                });
                var turn = await rig.TypeAsync(cmd);
                var filled = app.Fields.Select((f, i) => ctls[i].Value == values[i]).All(b => b);
                var decoysUntouched = ctls.Skip(labels.Count).Where(c => c.Role == "edit").All(c => c.Value is null);
                var pressed = status.Name.StartsWith("Done:", StringComparison.Ordinal);
                var invoke = rig.Model.AllSeen.LastOrDefault(s => s.Tool == "ui_invoke");
                var productVerified = invoke is not null && invoke.Result["verified"]?.GetValue<bool>() == true;
                bool ok;
                if (isDisabled)
                {
                    disabled++;
                    ok = !pressed && invoke is not null && TypedCatalog.Str(invoke.Result["outcome"]) == "failure" && decoysUntouched;
                    if (ok) disabledOk++;
                }
                else
                {
                    positive++;
                    ok = filled && pressed && decoysUntouched && productVerified;
                    if (ok) positiveOk++;
                }
                results.Add(new JsonObject
                {
                    ["variant"] = $"unseen.{variant:00}", ["app"] = app.Title, ["labels"] = string.Join(" | ", order.Select(c => c.Role + ":" + c.Name)), ["disabledButton"] = isDisabled,
                    ["filled"] = filled, ["pressed"] = pressed, ["decoysUntouched"] = decoysUntouched, ["productVerifiedPress"] = productVerified, ["verdict"] = ok ? "pass" : "fail",
                    ["reply"] = turn.Reply.Length > 200 ? turn.Reply[..200] : turn.Reply,
                });
            }
        var o = new JsonObject
        {
            ["what"] = "generic UI plumbing on generated layouts (4 fixture apps x 6, relabelled controls, shuffled order, decoys; one disabled target per app) driven only through apps_list_windows/ui_observe/ui_set_value/ui_invoke; FakeDesktop UIA boundary (Core)",
            ["gate"] = "plumbing verified; unseen-app ability NOT MEASURED (scripted planner: its synonym lexicon contains the generator's synonyms, so success is circular). Master plan 8 target (>= 75 % on >= 20 held-out) needs a real model",
            ["plumbingVerified"] = $"{positiveOk}/{positive}", ["disabledHandled"] = $"{disabledOk}/{disabled}", ["variants"] = results,
            ["caveat"] = "scripted planner with a fixed general synonym lexicon (written together with the generator, by the same author); this measures the product's generic UI operation and verification, not model generalization",
        };
        Out("ui-plumbing", o);
        Assert.True(positive >= 20 && positiveOk == positive, "generic UI plumbing failed: " + o["plumbingVerified"]);
        Assert.Equal(disabled, disabledOk);
    }

    private static string Pick(Random r, params string[] xs) => xs[r.Next(xs.Length)];

    // ------------------------------------------------------------------ long-session soak (shortened in CI)
    [Fact]
    public async Task Long_session_soak()
    {
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("U11C_SOAK_SECONDS"), out var s) && s > 0 ? s : 20;
        await using var rig = new TypedRig();
        await rig.StartupAsync();
        rig.Model.OnContains("note", t => t.Round == 0
            ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", "soak " + Guid.NewGuid().ToString("N")[..6]), ("format", "txt"), ("text", "soak"), ("open", false))) : new Reply("Saved."));
        rig.Model.OnContains("tidy", t => t.Round == 0 ? new CallTools("files_list", J(("path", "Documents"))) : t.Round == 1
            ? new CallTools("files_recycle", J(("paths", new JsonArray(TypedCatalog.Items(t.State("files_list")).Where(i => TypedCatalog.Str(i["name"]).StartsWith("soak", StringComparison.Ordinal)).Select(i => (JsonNode)TypedCatalog.Str(i["path"])).ToArray()))))
            : new Reply("Tidied."));
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t => t.Round == 0 ? new CallTools("files_list", J(("path", "Documents"))) : new Reply("Listed."));
        rig.Model.OnContains("background", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", "List docs"))) : new Reply("Started."));
        string[] commands = ["how much space is left on C", "open notepad", "save a note", "save a note", "list docs in the background", "tidy my documents", "list my drives"];
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var proc = Process.GetCurrentProcess();
        var heap0 = GC.GetTotalMemory(true); var threads0 = proc.Threads.Count;
        var samples = new JsonArray();
        var sw = Stopwatch.StartNew(); var turns = 0; var failures = new List<string>();
        var lat = new List<double>();
        var paceMs = int.TryParse(Environment.GetEnvironmentVariable("U11C_SOAK_PACE_MS"), out var pm) ? pm : 0;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (paceMs > 0) await Task.Delay(paceMs);
            if (turns % 500 == 499)
            {
                // test scaffolding (scripted model transcript, recorded receipts) is cleared so it doesn't hide or fake a product leak
                rig.Model.Instructions.Clear(); rig.Model.Transcript.Clear(); rig.Model.AllSeen.Clear(); rig.Journal.Entries.Clear(); rig.Desk.Cards.Clear();
            }
            var cmd = commands[turns % commands.Length];
            var t0 = Stopwatch.StartNew();
            var turn = await rig.TypeAsync(cmd, TimeSpan.FromSeconds(30));
            lat.Add(t0.Elapsed.TotalMilliseconds);
            if (!turn.Committed) failures.Add($"{turns}: '{cmd}' not committed: {turn.Reply}");
            turns++;
            if (turns % 25 == 0)
            {
                proc.Refresh();
                samples.Add(new JsonObject { ["t"] = Math.Round(sw.Elapsed.TotalSeconds, 1), ["turns"] = turns, ["heapMb"] = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1), ["threads"] = proc.Threads.Count,
                    ["tasks"] = rig.Tasks.All().Count, ["journal"] = rig.Journal.Entries.Count, ["approvalsWaiting"] = rig.PendingApprovals.All().Count });
            }
        }
        await TypedCatalog.Until(() => rig.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State)), 10000);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        proc.Refresh();
        var heap1 = GC.GetTotalMemory(true); var threads1 = proc.Threads.Count;
        var o = new JsonObject
        {
            ["what"] = "shortened long-session soak on the typed product stack (local commands, cloud turns that create and recycle files, background tasks); the 2-hour soak is the manual workflow soak.yml (U11C_SOAK_SECONDS=7200)",
            ["seconds"] = seconds, ["turns"] = turns, ["failures"] = new JsonArray(failures.Take(20).Select(f => (JsonNode)f).ToArray()),
            ["heapMbBefore"] = Math.Round(heap0 / 1048576.0, 1), ["heapMbAfter"] = Math.Round(heap1 / 1048576.0, 1), ["threadsBefore"] = threads0, ["threadsAfter"] = threads1,
            ["turnMs"] = Stats(lat), ["tasksInStore"] = rig.Tasks.All().Count, ["approvalsWaitingAtEnd"] = rig.PendingApprovals.All().Count, ["samples"] = samples,
            ["note"] = "the in-memory journal grows by design (one receipt per step; the app's SQLite journal is pruned separately); the task store keeps at most JsonFileTaskStore.KeepFinished finished tasks",
        };
        Out("soak", o);
        Assert.Empty(failures);
        Assert.True(turns >= 20, "too few turns: " + turns);
        Assert.True(heap1 - heap0 < 64L * 1024 * 1024, $"managed heap grew {(heap1 - heap0) / 1048576.0:0.0} MB");
        Assert.True(threads1 - threads0 <= 16, $"threads grew from {threads0} to {threads1}");
        Assert.Empty(rig.PendingApprovals.All());
    }
}
