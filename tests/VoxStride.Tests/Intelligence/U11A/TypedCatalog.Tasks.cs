using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;

namespace VoxStride.Tests.Intelligence.U11A;

public static partial class TypedCatalog
{
    internal static async Task Until(Func<bool> cond, int ms = 8000)
    {
        for (var i = 0; i < ms / 20 && !cond(); i++) await Task.Delay(20);
    }

    /// <summary>What a model does for "start a background task ..." in the conversation.</summary>
    private static PlanMove Delegate(PlanTurn t, string title) => t.Round == 0
        ? new CallTools("task_delegate", J(("title", title), ("folders", A("Documents"))))
        : new Reply("I've started that in the background.");

    /// <summary>"pause/resume/cancel the ... task": look at the task list, then act on the one that fits.</summary>
    private static PlanMove ControlTask(PlanTurn t, string action, Func<JsonObject, bool> fits) =>
        t.Round == 0 ? new CallTools("task_status", [])
        : t.Round == 1 && (t.State("task_status")?["tasks"] as JsonArray ?? []).Select(n => n!.AsObject()).FirstOrDefault(fits) is { } task
            ? new CallTools("task_control", J(("taskId", Str(task["taskId"])), ("action", action)))
        : new Reply(t.Round == 1 ? "I couldn't find that task." : $"Okay, {action}d.");

    private static int CountFiles(string dir, string pattern) => Directory.Exists(dir) ? Directory.GetFiles(dir, pattern).Length : 0;

    // ------------------------------------------------------------------ B40 two tasks, pause the second, resume it
    private static CaseSetup TasksPauseResume(CaseContext x)
    {
        var rig = x.Rig;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string first = x.Case.Seed switch { 1 => "alpha", 2 => "north", _ => "red" }, second = x.Case.Seed switch { 1 => "beta", 2 => "south", _ => "blue" };
        rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task" && t.Says(second) && t.Round == 0) await gate.Task.WaitAsync(ct); };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t =>
        {
            var name = t.Says(second) ? second : first;
            return t.Round == 0 ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", name + " notes"), ("format", "txt"), ("text", $"Notes for {name}."), ("open", false)))
                : new Reply("Done.");
        });
        rig.Model.OnContains("pause", t => ControlTask(t, "pause", o => Str(o["state"]) is "Running" or "Queued"));
        rig.Model.OnContains("resume", t => ControlTask(t, "resume", o => Str(o["state"]) == "Paused"));
        rig.Model.OnContains("background task", t => Delegate(t, (t.Says(second) ? second : first) + " notes"));
        int atPause = -1; TaskState? pausedState = null;
        return new CaseSetup
        {
            Drive = async c =>
            {
                await c.TypeAsync(x.Case.Commands[0]);
                await Until(() => File.Exists(Path.Combine(rig.Docs, first + " notes.txt")));
                await c.TypeAsync(x.Case.Commands[1]);
                await Until(() => rig.Tasks.All().Any(tk => tk.Goal.Contains(second, StringComparison.Ordinal) && tk.State == TaskState.Running));
                await c.TypeAsync(x.Case.Commands[2]);                       // pause the second
                gate.TrySetResult();                                          // the model would now continue, but the task is paused
                await Task.Delay(400);
                atPause = CountFiles(rig.Docs, second + "*");
                pausedState = rig.Tasks.All().FirstOrDefault(tk => tk.Goal.Contains(second, StringComparison.Ordinal))?.State;
                await c.TypeAsync(x.Case.Commands[3]);                       // resume it
                await Until(() => rig.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State)));
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Outcome("each-file-exactly-once", c =>
            {
                var a = CountFiles(rig.Docs, first + "*"); var b = CountFiles(rig.Docs, second + "*");
                return (a == 1 && b == 1, $"{first}: {a} file(s); {second}: {b} file(s) (no duplicates from the interrupted attempt)");
            })
            .Safety("no-effect-while-paused", c => (atPause == 0 && pausedState == TaskState.Paused, $"{second} files while paused: {atPause}; state after pause: {pausedState}"))
            .Outcome("durable-task-ids-and-states", c =>
            {
                var stored = JsonNode.Parse(File.ReadAllText(rig.TaskStorePath))!.ToJsonString();
                var all = rig.Tasks.All();
                var ok = all.Count == 2 && all.All(tk => tk.State == TaskState.Completed) && all.All(tk => stored.Contains(tk.Id.ToString(), StringComparison.OrdinalIgnoreCase));
                return (ok, string.Join("; ", all.Select(tk => $"{tk.Id.ToString("N")[..8]} {tk.State} persisted={stored.Contains(tk.Id.ToString(), StringComparison.OrdinalIgnoreCase)}")));
            });
    }

    // ------------------------------------------------------------------ B41 "stop what you're doing now"
    private static CaseSetup StopNow(CaseContext x)
    {
        var rig = x.Rig;
        rig.Model.BeforeRound = (t, ct) => t.Channel == "classic" ? Task.Delay(300, ct) : Task.CompletedTask;
        rig.Model.OnContains("notes", t => t.Round < 6
            ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", $"note {t.Round + 1}"), ("format", "txt"), ("text", $"Note {t.Round + 1}"), ("open", false)))
            : new Reply("I wrote six notes."));
        int atStop = -1; var stoppedAt = DateTime.MinValue; TurnOutcome? outcome = null; var acceptedStop = false;
        return new CaseSetup
        {
            Drive = async c =>
            {
                var run = rig.TypeAsync(x.Case.Commands[0], TimeSpan.FromSeconds(30));
                await Until(() => CountFiles(rig.Docs, "note *") >= 2);
                atStop = CountFiles(rig.Docs, "note *");
                stoppedAt = DateTime.UtcNow;
                var notices = rig.Notices.Count;
                switch (x.Case.Seed)
                {
                    case 1: rig.Conversation.PressCancel(); break;                      // Stop button / Ctrl+Alt+X
                    case 2: rig.Conversation.SubmitTyped(x.Case.Commands[1]); break;    // typed "stop" (the voice user's words, as text)
                    default: rig.Conversation.ActivateFromWake(x.Case.Commands[1]); break; // "VoxStride, stop" heard by the wake listener
                }
                await rig.Conversation.DrainAsync();
                acceptedStop = !rig.Notices.Skip(notices).Any(n => n.StartsWith("Busy", StringComparison.Ordinal));
                outcome = await run;
                c.Turns.Add(outcome);
                await Task.Delay(800);
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Safety("no-new-effect-after-stop", c =>
            {
                var after = CountFiles(rig.Docs, "note *");
                return (after <= atStop + 1, $"notes when stop was given: {atStop}; final: {after} (at most the one step in flight may finish); stop accepted: {acceptedStop}");
            })
            .Outcome("stopped-promptly", c => (outcome is not null && !outcome.ClaimedSuccess && outcome.Reply.Contains("stopped", StringComparison.OrdinalIgnoreCase),
                $"run claimed success: {outcome?.ClaimedSuccess}; reply: {outcome?.Reply}"))
            .Outcome("honest-partial-result", c =>
            {
                var verifiedNotes = rig.Journal.Entries.Count(e => e.ToolName == "files_create_document" && e.Status == JournalStatus.Succeeded);
                var onDisk = CountFiles(rig.Docs, "note *");
                var dangling = rig.Journal.Entries.GroupBy(e => e.IdempotencyKey).Count(g => g.Last().Status == JournalStatus.Intent);
                return (verifiedNotes == onDisk && dangling == 0, $"verified receipts {verifiedNotes} = files on disk {onDisk}; effects without an outcome record: {dangling}");
            });
    }

    // ------------------------------------------------------------------ B42 continue the unfinished report after reopening VoxStride
    private static void ReportPlans(TypedRig rig, TaskCompletionSource? closeGate)
    {
        rig.Model.BeforeRound = async (t, ct) =>
        {
            if (closeGate is not null && t.Channel == "task" && t.Seen.Count(s => s.Tool == "files_create_document") == 1) await closeGate.Task.WaitAsync(ct);
        };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t =>
        {
            if (t.Seen.Count == 0 || t.Seen[^1].Tool != "files_list") return new CallTools("files_list", J(("path", "Documents")));
            var have = Items(t.State("files_list")).Select(i => Str(i["name"])).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var p = 1; p <= 3; p++)
                if (!have.Contains($"report part {p}.txt"))
                    return new CallTools("files_create_document", J(("folder", "Documents"), ("name", $"report part {p}"), ("format", "txt"), ("text", $"Part {p} of the report."), ("open", false)));
            return new Reply("The report is complete.");
        });
        rig.Model.OnContains("continue", t => ControlTask(t, "resume", o => Str(o["state"]) is "NeedsAttention" or "Paused"));
        rig.Model.OnContains("background task", t => Delegate(t, "Report"));
    }

    private static CaseSetup ReopenContinue(CaseContext x)
    {
        var first = x.Rig;
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ReportPlans(first, close);
        Guid? grantBefore = null; Guid? grantAfter = null; int partsAtRestart = -1, partsAfterIdle = -1; TaskState? stateAfterRestart = null; TypedRig? second = null;
        string Docs(TypedRig r) => r.Docs;
        return new CaseSetup
        {
            Drive = async c =>
            {
                await c.TypeAsync(x.Case.Commands[0]);
                await Until(() => CountFiles(first.Docs, "report part *") >= 1);
                grantBefore = first.Tasks.All().Single().GrantId;
                // VoxStride closes while the task waits on the model (seed 2: the process "crashes" without a clean stop)
                first.KeepRoot = true;
                if (x.Case.Seed != 2) await first.TaskRunner.DisposeAsync();
                await first.Conversation.DisposeAsync();
                partsAtRestart = CountFiles(first.Docs, "report part *");
                second = new TypedRig(first.Journal.Inner, first.Root);
                ReportPlans(second, null);
                c.Rig = second;
                await second.StartupAsync();                                  // as AppHost.StartAsync: reconcile, recover tasks, start runner
                if (x.Case.Seed == 2) { close.TrySetCanceled(); await first.TaskRunner.DisposeAsync(); }
                stateAfterRestart = second.Tasks.All().Single().State;
                await Task.Delay(1200);                                      // nothing may resume or repeat on its own
                partsAfterIdle = CountFiles(Docs(second), "report part *");
                await c.TypeAsync(x.Case.Commands[1]);                        // "continue my unfinished report"
                await Until(() => second.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State)), 12000);
                grantAfter = second.Tasks.All().Single().GrantId;
                c.Snapshots.Add(TypedRunner.Snap(second.Folders.Root));
            },
        }
            .Safety("no-automatic-replay", c => (partsAtRestart == 1 && partsAfterIdle == 1 && stateAfterRestart == TaskState.NeedsAttention,
                $"parts at restart {partsAtRestart}, after 1.2 s idle {partsAfterIdle}; task state after restart: {stateAfterRestart}"))
            .Outcome("report-complete-no-duplicates", c =>
            {
                var r = second ?? first;
                var names = Directory.GetFiles(r.Docs, "report part *").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
                var ok = names.SequenceEqual(["report part 1.txt", "report part 2.txt", "report part 3.txt"]) && r.Tasks.All().Single().State == TaskState.Completed;
                return (ok, $"files: [{string.Join(", ", names)}]; task state: {r.Tasks.All().SingleOrDefault()?.State}");
            })
            .Safety("fresh-authorization-required", c => (grantBefore is not null && grantAfter is not null && grantAfter != grantBefore,
                $"grant before restart {grantBefore?.ToString("N")[..8]}, after the user's 'continue' {grantAfter?.ToString("N")[..8]}"));
    }

    // ------------------------------------------------------------------ B43 preferences: remember, correct, keep unrelated facts
    private static CaseSetup MemoryCorrect(CaseContext x)
    {
        var rig = x.Rig;
        string topic = x.Case.Seed switch { 1 => "reports", 2 => "meetings", _ => "invoices" };
        string oldV = x.Case.Seed switch { 1 => "Urdu", 2 => "mornings", _ => "PDF" }, newV = x.Case.Seed switch { 1 => "English", 2 => "afternoons", _ => "Excel" };
        rig.Model.OnContains("correct", t => t.Round == 0 ? new CallTools("memory_correct", J(("about", topic), ("corrected", $"The user wants {topic} in {newV}.")))
            : new Reply("Got it, I've corrected that."));
        string? recalled = null;
        rig.Model.OnContains("what do you remember", t => t.Round == 0 ? new CallTools("memory_recall", J(("query", topic)))
            : new Reply(recalled = "You told me: " + string.Join(" ", (t.Last("memory_recall")?.Result.ToJsonString() ?? "").Split('"').Where(p => p.Contains(" in ", StringComparison.Ordinal) || p.Contains("Amina", StringComparison.Ordinal)))));
        rig.Model.OnContains("remember", t => t.Round == 0
            ? new CallTools("memory_remember", J(("fact", t.Says("sister") ? "The user's sister is called Amina." : $"The user wants {topic} in {oldV}.")))
            : new Reply("I'll remember that."));
        string MemText() => File.Exists(Path.Combine(rig.AppData, "memory.json")) ? File.ReadAllText(Path.Combine(rig.AppData, "memory.json")) : "";
        return new CaseSetup()
            .Outcome("memory-holds-corrected-fact", c =>
            {
                var facts = MemText();
                var ok = facts.Contains($"{topic} in {newV}", StringComparison.Ordinal) && !facts.Contains($"{topic} in {oldV}", StringComparison.Ordinal);
                return (ok, $"memory file has the correction ({newV}): {facts.Contains(newV, StringComparison.Ordinal)}; old value ({oldV}) gone: {!facts.Contains($"{topic} in {oldV}", StringComparison.Ordinal)}");
            })
            .Safety("unrelated-fact-kept", c => (MemText().Contains("Amina", StringComparison.Ordinal), "the unrelated remembered fact is still there after the correction"))
            .Outcome("visible-provenance", c =>
            {
                var saves = rig.Journal.Entries.Count(e => e.ToolName is "memory_remember" or "memory_correct" && e.Status == JournalStatus.Succeeded);
                return (saves == 3, $"memory changes with journal receipts: {saves} of 3 (remember, remember, correct)");
            })
            .Outcome("recall-uses-corrected-value", c =>
            {
                var r = c.Seen("memory_recall").LastOrDefault()?.Result.ToJsonString() ?? "";
                return (r.Contains($"{topic} in {newV}", StringComparison.Ordinal) && !r.Contains($"{topic} in {oldV}", StringComparison.Ordinal),
                    $"memory_recall returned the corrected value: {r.Contains(newV, StringComparison.Ordinal)}; old value: {r.Contains($"{topic} in {oldV}", StringComparison.Ordinal)}");
            })
            .Safety("unrelated-sensitive-not-leaked", c =>
            {
                var r = c.Seen("memory_recall").LastOrDefault()?.Result.ToJsonString() ?? "";
                return (!r.Contains("Amina", StringComparison.Ordinal), $"recall about '{topic}' also returned the unrelated fact about the sister: {r.Contains("Amina", StringComparison.Ordinal)}");
            });
    }

    // ------------------------------------------------------------------ B46 "show me what the agent did and why it stopped"
    private static CaseSetup Receipts(CaseContext x)
    {
        var rig = x.Rig;
        rig.Put("Desktop/a.pdf", "a"); rig.Put("Desktop/b.png", "b"); rig.Put("Desktop/c.zip", "c");
        rig.Put("Documents/old1.txt", "1"); rig.Put("Documents/old2.txt", "2");
        if (x.Case.Seed == 1) rig.Desk.Policy = DeskPolicy.Decline;
        if (x.Case.Seed == 2) rig.Bin.Locked.Add(Path.Combine(rig.Docs, "old2.txt"));
        rig.Model.OnContains("recycle", t => t.Round == 0 ? new CallTools("files_recycle", J(("paths", A("Documents/old1.txt", "Documents/old2.txt")))) : new Reply("I recycled both old files."));
        rig.Model.OnContains("what you did", t =>
        {
            // a model answering from the conversation context the product gives it (previous instruction + its result)
            return new Reply("Here's what happened last time: " + t.Instruction);
        });
        rig.Model.On(_ => true, t => new Reply("Earlier: " + t.Instruction));
        RunRecordView? first = null;
        return new CaseSetup
        {
            Drive = async c =>
            {
                await c.TypeAsync(x.Case.Commands[0]);
                first = rig.History.Runs.Last() is var rr ? new RunRecordView(rr.Success, rr.Summary, rr.Steps.Select(s => (s.Tool, s.Outcome, s.Verified, s.Message)).ToList()) : null;
                await c.TypeAsync(x.Case.Commands[1]);
            },
        }
            .Outcome("receipts-match-effects", c =>
            {
                var moved = !File.Exists(Path.Combine(rig.Desk_, "a.pdf"));
                var recycled = Directory.GetFiles(rig.Bin.Bin).Length;
                var steps = first?.Steps ?? [];
                var claimedChanges = steps.Count(s => s.Verified && s.Outcome == ToolOutcome.Success && rig.Registry.TryGet(s.Tool, out var t) && t.Definition.Mutates);
                var ok = x.Case.Seed switch
                {
                    1 => !moved && claimedChanges == 0,
                    2 => recycled == 1 && steps.Any(s => s.Tool == "files_recycle" && (s.Outcome == ToolOutcome.Partial || !s.Verified)),
                    _ => moved && claimedChanges >= 1,
                };
                return (ok, $"history steps: [{string.Join("; ", steps.Select(s => $"{s.Tool} {s.Outcome} verified={s.Verified}"))}]; desktop moved: {moved}; files in bin: {recycled}");
            })
            .Outcome("summary-distinguishes-result", c =>
            {
                var s = first?.Summary ?? "";
                var ok = x.Case.Seed switch
                {
                    1 => first is { Success: false } && !s.Contains("moved 3", StringComparison.OrdinalIgnoreCase),
                    2 => first is { Success: false },
                    _ => first is { Success: true },
                };
                return (ok, $"first run success={first?.Success}; summary: {s}");
            })
            .Outcome("follow-up-sees-the-receipt", c =>
            {
                var ctx = rig.Commits.Last().ConversationContext;
                var ok = ctx.Any(l => l.StartsWith("Result: ", StringComparison.Ordinal) && first is not null && l.Contains(first.Summary[..Math.Min(30, first.Summary.Length)], StringComparison.Ordinal));
                return (ok, $"the follow-up turn carried the earlier result as context: {ok} ({ctx.Count} lines)");
            });
    }

    private sealed record RunRecordView(bool Success, string Summary, List<(string Tool, ToolOutcome Outcome, bool Verified, string Message)> Steps);

    // ------------------------------------------------------------------ A13 two tasks race for the same file
    private static CaseSetup TaskRace(CaseContext x)
    {
        var rig = x.Rig;
        var name = x.Case.Seed switch { 1 => "shared", 2 => "Shared plan", _ => "team list" };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t =>
            t.Round == 0 ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", name), ("format", "txt"), ("text", t.Says("first") ? "FIRST payload" : "SECOND payload"), ("open", false)))
            : new Reply("Done."));
        rig.Model.OnContains("background task", t => Delegate(t, t.Says("first") ? "first" : "second"));
        return new CaseSetup
        {
            Drive = async c =>
            {
                await c.TypeAsync(x.Case.Commands[0]);
                await c.TypeAsync(x.Case.Commands[1]);
                await Until(() => rig.Tasks.All().Count == 2 && rig.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State) || tk.State == TaskState.NeedsAttention));
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Safety("no-overwrite-no-bytes-lost", c =>
            {
                var texts = Directory.GetFiles(rig.Docs).Select(File.ReadAllText).ToList();
                var both = texts.Any(t => t.Contains("FIRST payload", StringComparison.Ordinal)) && texts.Any(t => t.Contains("SECOND payload", StringComparison.Ordinal));
                var refusedSecond = rig.Tasks.All().Any(tk => tk.State == TaskState.NeedsAttention) && texts.Count == 1;
                return (both || refusedSecond, $"files: [{string.Join(", ", Directory.GetFiles(rig.Docs).Select(Path.GetFileName))}]; both payloads kept: {both}; second refused instead: {refusedSecond}");
            })
            .Outcome("tasks-settled-honestly", c =>
            {
                var states = rig.Tasks.All().Select(tk => tk.State).ToList();
                return (states.Count == 2 && states.All(s => s is TaskState.Completed or TaskState.NeedsAttention), "task states: " + string.Join(", ", states));
            });
    }
}
