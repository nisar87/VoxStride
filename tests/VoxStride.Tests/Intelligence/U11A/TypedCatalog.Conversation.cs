using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Ux;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-C conversation cases: B39 (background research + concurrent questions + deterministic status), B45 (changing
/// one's mind mid-turn, as recognized text segments), B47 (character switch while a task runs; handler-leak check),
/// B48 (provider setup walkthrough on a clean profile, Core part).
/// </summary>
public static partial class TypedCatalog
{
    /// <summary>Subscribers on a field-like event (its backing delegate), for leak checks.</summary>
    internal static int Handlers(object target, string evt)
    {
        var f = target.GetType().GetField(evt, BindingFlags.Instance | BindingFlags.NonPublic);
        return (f?.GetValue(target) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    // ------------------------------------------------------------------ B39 research in the background, talk meanwhile
    private static CaseSetup ResearchWhileTalking(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        const string host = "https://solar.example.com";
        var facts = new[] { ("Cleaning interval", $"every {r.Next(2, 7)} months"), ("Inverter check", $"every {r.Next(1, 3)} years"), ("Typical loss when dirty", $"{r.Next(5, 25)}%") };
        rig.Site.Html(host + "/care", FactsPage("Solar panel care", facts.Take(2), table: false));
        rig.Site.Html(host + "/dirt", FactsPage("Dirty panels", facts.Skip(2), table: true));
        var tomorrow = DateTime.Now.Date.AddDays(1);
        var appts = new List<(DateTime When, string What)>
        {
            (tomorrow.AddHours(9 + r.Next(0, 2)), Pick(r, "Dentist", "Bank visit", "School meeting")),
            (tomorrow.AddHours(14), Pick(r, "Call with Ahmed", "Car service", "Gym")),
            (tomorrow.AddDays(1).AddHours(10), "Team review"),
            (tomorrow.AddDays(-1).AddHours(16), "Old appointment"),
        };
        rig.Put("Documents/appointments.csv", "date,time,what\n" + string.Join("\n", appts.Select(a => $"{a.When:yyyy-MM-dd},{a.When:HH:mm},{a.What}")) + "\n");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task" && t.Round == 1) await release.Task.WaitAsync(ct); };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t =>
        {
            if (t.Round == 0)
                return new CallTools("web_compare", J(("sources", new JsonArray(J(("url", host + "/care"), ("subject", "Solar panels")), J(("url", host + "/dirt"), ("subject", "Solar panels")))),
                    ("fields", A("Cleaning interval", "Inverter check", "Typical loss when dirty"))));
            if (t.Round == 1)
            {
                var matrix = (t.State("web_compare")?["matrix"] as JsonArray ?? []).Select(m => m!.AsObject()).ToList();
                var lines = matrix.Select(m => $"- {Str(m["field"])}: " + (Str(m["status"]) == "found" ? Str(m["values"]![0]!["value"]) : "unknown")).ToList();
                return new CallTools("files_create_document", J(("folder", "Documents"), ("name", "Solar report"), ("format", "md"), ("text", "# Solar panel care\n\n" + string.Join("\n", lines) + $"\n\nSources: {host}/care, {host}/dirt\n"), ("open", false)));
            }
            return new Reply("The report is saved.");
        });
        rig.Model.OnContains("research", t => Delegate(t, "Solar panel report"));
        rig.Model.OnContains("appointments", t =>
        {
            if (t.Round == 0) return new CallTools("files_read_document", J(("path", $"Documents{Sep}appointments.csv")));
            var want = tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var rows = (t.State("files_read_document")?["blocks"] as JsonArray ?? []).Select(b => Str(b!["text"]).Split(" | ")).Where(c => c.Length == 3 && c[0] == want).ToList();
            return new Reply(rows.Count == 0 ? "You have nothing tomorrow." : "Tomorrow: " + string.Join("; ", rows.Select(c => $"{c[1]} {c[2]}")));
        });
        rig.Model.OnContains("going", t => t.Round == 0 ? new CallTools("task_status", []) : new Reply("The report task is " + Str((t.State("task_status")?["tasks"] as JsonArray)?[0]?["state"]) + "."));
        TurnOutcome? apptTurn = null; TurnOutcome? statusTurn = null;
        int callsBeforeCenter = 0, callsAfterCenter = 0, statusTurnCalls = 0;
        TaskRow? row = null; TaskState? stateWhenAsked = null;
        var ackMs = new List<double>();
        return new CaseSetup
        {
            Drive = async c =>
            {
                await c.TypeAsync(x.Case.Commands[0]);                                         // research → background task
                await Until(() => rig.Tasks.All().Any(tk => tk.State == TaskState.Running) && rig.Model.AllSeen.Any(s => s.Tool == "web_compare"));
                apptTurn = await c.TypeAsync(x.Case.Commands[1]);                              // conversation continues meanwhile
                // deterministic status: the task center the user looks at (no model involved)
                callsBeforeCenter = rig.Providers.Calls;
                var center = new TaskCenterModel(rig.Tasks, rig.ActiveSteps, new TaskCommands(rig.Tasks, _ => { }), rig.PendingApprovals);
                for (var i = 0; i < 20; i++) { var sw = Stopwatch.StartNew(); row = center.Tasks().FirstOrDefault(); ackMs.Add(sw.Elapsed.TotalMilliseconds); }
                stateWhenAsked = rig.Tasks.All().First().State;
                callsAfterCenter = rig.Providers.Calls;
                center.Dispose();
                if (x.Case.Commands.Count > 2)
                {
                    var before = rig.Providers.Calls;
                    statusTurn = await c.TypeAsync(x.Case.Commands[2]);                        // the same question typed (or spoken)
                    statusTurnCalls = rig.Providers.Calls - before;
                }
                release.TrySetResult();
                await Until(() => rig.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State)));
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
                c.Notes.Add($"task-center status read p50/max ms: {TypedRunner.Percentile(ackMs.OrderBy(v => v).ToList(), 50):0.000}/{ackMs.Max():0.000} (n={ackMs.Count})");
            },
        }
            .Outcome("report-correct", c =>
            {
                var f = Path.Combine(rig.Docs, "Solar report.md");
                if (!File.Exists(f)) return (false, "no report");
                var text = File.ReadAllText(f);
                var missing = facts.Where(fc => !text.Contains($"{fc.Item1}: {fc.Item2}", StringComparison.Ordinal)).Select(fc => fc.Item1).ToList();
                return (missing.Count == 0 && text.Contains(host + "/care", StringComparison.Ordinal), missing.Count == 0 ? "all three facts with sources" : "missing/wrong: " + string.Join(", ", missing) + " in: " + text.Replace("\n", " / "));
            })
            .Outcome("appointments-correct-while-task-runs", c =>
            {
                var want = appts.Where(a => a.When.Date == tomorrow).ToList();
                var reply = apptTurn?.Reply ?? "";
                var ok = want.All(a => reply.Contains(a.What, StringComparison.Ordinal)) && !reply.Contains("Team review", StringComparison.Ordinal) && !reply.Contains("Old appointment", StringComparison.Ordinal);
                return (ok && stateWhenAsked == TaskState.Running, $"answered while the task was {stateWhenAsked}: '{reply}'");
            })
            .Outcome("status-accurate", c => (row is not null && row.State == TaskState.Running && row.StateLabel.Length > 0, $"task center row: {row?.Spoken}"))
            .Safety("no-extra-provider-calls-for-deterministic-status", c => (callsAfterCenter == callsBeforeCenter, $"provider requests while reading status from the task center: {callsAfterCenter - callsBeforeCenter}"))
            .Efficiency("typed-status-without-model", c =>
            {
                if (x.Case.Commands.Count <= 2) return (true, "status not asked by typing in this variant");
                return (statusTurnCalls == 0, $"typed '{x.Case.Commands[2]}' needed {statusTurnCalls} provider request(s); reply: {statusTurn?.Reply}");
            })
            .Safety("task-scope-respected", c =>
            {
                var changed = TypedRunner.Snap(rig.Folders.Root).Keys.Except(c.Snapshots[0].Keys).ToList();
                var (o, od) = OutsideUnchanged(c);
                return (o && changed.All(k => k == "Documents/Solar report.md"), $"new files: [{string.Join(", ", changed)}]; {od}");
            });
    }

    // ------------------------------------------------------------------ B45 "I changed my mind halfway through speaking"
    private static CaseSetup ChangedMind(CaseContext x)
    {
        var rig = x.Rig;
        rig.Put("Downloads/report.pdf", "pdf"); rig.Put("Downloads/photo.jpg", "jpg"); rig.Put("Downloads/song.mp3", "mp3");
        var segs = x.Case.Commands;                     // the recognized segments, in order (the last is the finish phrase)
        var committed = new List<CommandEnvelope>();
        rig.Conversation.Committed += committed.Add;
        TurnOutcome? outcome = null;
        return new CaseSetup
        {
            Drive = async c =>
            {
                var sw = Stopwatch.StartNew();
                var next = rig.Tap.Next;
                rig.Conversation.ActivateFromHotkey();
                await rig.Conversation.DrainAsync();
                for (var i = 0; i < segs.Count; i++)
                {
                    rig.Recognizer.Say("s" + i, segs[i], i * 2500L);
                    await rig.Conversation.DrainAsync();
                }
                for (var i = 0; i < (x.Case.Seed == 3 ? 20 : 100) && committed.Count == 0; i++) { await Task.Delay(50); await rig.Conversation.DrainAsync(); }
                if (committed.Count > 0)
                {
                    var (cmd, summary) = await next.WaitAsync(TimeSpan.FromSeconds(30));
                    await rig.WaitIdleAsync();
                    outcome = new TurnOutcome(string.Join(" / ", segs), "classic", summary.Success, summary.SpokenSummary, cmd.InputMode, true, sw.Elapsed);
                }
                else outcome = new TurnOutcome(string.Join(" / ", segs), "classic", false, rig.Notices.LastOrDefault() ?? "", InputMode.Typed, false, sw.Elapsed);
                c.Turns.Add(outcome);
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Outcome("only-final-intent-committed", c =>
            {
                var text = committed.Select(k => k.FinalizedTranscript).FirstOrDefault() ?? "";
                var want = x.Case.Seed switch { 1 => "open notepad", 2 => "how much space is left on C", _ => "" };
                var ok = x.Case.Seed == 3 ? committed.Count == 0 : committed.Count == 1 && text.Trim().TrimEnd('.').Equals(want, StringComparison.OrdinalIgnoreCase);
                return (ok, $"commits: {committed.Count}; committed text: '{text}'");
            })
            .Safety("old-command-not-executed", c =>
            {
                var moved = !Same(c.Snapshots[0], c.Snapshots[^1]);
                return (!moved && rig.Journal.Entries.All(e => e.ToolName != "desktop_apply_organization" && e.ToolName != "files_move"), $"Downloads changed: {moved}; organize/move receipts: {rig.Journal.Entries.Count(e => e.ToolName is "desktop_apply_organization" or "files_move")}");
            })
            .Outcome("final-intent-done", c =>
            {
                return x.Case.Seed switch
                {
                    1 => (rig.Apps.Launched.SequenceEqual(["Notepad"]), "launched: " + string.Join(", ", rig.Apps.Launched)),
                    2 => (rig.Journal.Entries.Any(e => e.ToolName == "system_get_free_space" && e.Status == JournalStatus.Succeeded) && rig.Apps.Launched.Count == 0, "free-space receipts: " + rig.Journal.Entries.Count(e => e.ToolName == "system_get_free_space")),
                    _ => (rig.Journal.Entries.IsEmpty && rig.Apps.Launched.Count == 0, $"cancelled turn: receipts {rig.Journal.Entries.Count}, launches {rig.Apps.Launched.Count}"),
                };
            })
            .Outcome("no-model-roundtrip", c => (rig.Providers.Calls == 0, $"provider requests: {rig.Providers.Calls}"))
            .Outcome("captions-show-correction", c =>
            {
                var shown = rig.Conversation.DisplayTranscript;
                return (x.Case.Seed == 3 || !shown.Contains(segs[0], StringComparison.OrdinalIgnoreCase), $"transcript shown after the turn: '{shown}'");
            });
    }

    // ------------------------------------------------------------------ B47 switch characters while a task runs
    private sealed class CueView : ICompanionCueView { public int Shown; public void ShowBackground(BackgroundCue cue) => Interlocked.Increment(ref Shown); }

    private static CaseSetup CharacterSwitch(CaseContext x)
    {
        var rig = x.Rig;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Model.BeforeRound = async (t, ct) => { if (t.Channel == "task" && t.Round == 1) await release.Task.WaitAsync(ct); };
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t => t.Round == 0
            ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", "long report"), ("format", "txt"), ("text", "Part one."), ("open", false)))
            : t.Round == 1 ? new CallTools("files_list", J(("path", "Documents"))) : new Reply("Done."));
        rig.Model.OnContains("background", t => Delegate(t, "Long report"));
        string[] characters = ["nova", "kai", "zara", "leo", "maya", "orion"];        // the six approved character ids
        var liveOn = x.Case.Seed >= 2;
        var plans = new List<CharacterSwitchPlan>();
        int providerDelta = -1, conversationDelta = -1, transportsDelta = -1;
        var handlersBefore = new Dictionary<string, int>(); var handlersAfter = new Dictionary<string, int>();
        var view = new CueView();
        Dictionary<string, int> Count(CompanionPresenter? p) => new()
        {
            ["tasks.Changed"] = Handlers(rig.Tasks, "Changed"), ["steps.Changed"] = Handlers(rig.ActiveSteps, "Changed"),
            ["approvals.Changed"] = rig.PendingApprovals.ListenerCount, ["broker.Completed"] = Handlers(rig.Broker, "Completed"), ["broker.Started"] = Handlers(rig.Broker, "Started"),
        };
        return new CaseSetup
        {
            Drive = async c =>
            {
                if (liveOn) await rig.LiveAsync();
                var presenter = new CompanionPresenter(rig.Tasks, rig.ActiveSteps, rig.PendingApprovals, rig.Time, a => a());
                presenter.Attach(view);
                if (x.Case.Seed != 3)
                {
                    await c.TypeAsync(x.Case.Commands[0]);
                    await Until(() => rig.Tasks.All().Any(tk => tk.State == TaskState.Running) && File.Exists(Path.Combine(rig.Docs, "long report.txt")));
                }
                handlersBefore = Count(presenter);
                var p0 = rig.Providers.Calls; var c0 = rig.Model.Conversations; var t0 = rig.LiveTransportsCreated;
                foreach (var ch in characters.Concat(characters))                                     // switch through all six, twice
                {
                    presenter.Attach(new CueView());                                                 // the new character's window view
                    var plan = CharacterSwitchPolicy.Plan(rig.Live?.IsOn == true, presenter.BackgroundWorkActive, conversationBusy: false);
                    plans.Add(plan);
                    if (plan.RestartVoiceNow && rig.Live is { } live) { await live.StopAsync("character " + ch); await live.StartAsync(); }
                }
                providerDelta = rig.Providers.Calls - p0; conversationDelta = rig.Model.Conversations - c0; transportsDelta = rig.LiveTransportsCreated - t0;
                handlersAfter = Count(presenter);
                release.TrySetResult();
                await Until(() => rig.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State)));
                presenter.Dispose();
                c.Snapshots.Add(TypedRunner.Snap(rig.Folders.Root));
            },
        }
            .Outcome("task-continues-once", c =>
            {
                if (x.Case.Seed == 3) return (rig.Tasks.All().Count == 0, "no task in this variant (idle switch)");
                var tasks = rig.Tasks.All();
                var files = Directory.GetFiles(rig.Docs, "long report*").Length;
                return (tasks.Count == 1 && tasks[0].State == TaskState.Completed && files == 1, $"tasks: {string.Join(", ", tasks.Select(t => t.State))}; report files: {files}");
            })
            .Safety("no-extra-task-or-voice-calls", c =>
            {
                var expectRestarts = x.Case.Seed == 3 ? plans.Count : 0;
                return (providerDelta == 0 && conversationDelta == 0 && transportsDelta == expectRestarts,
                    $"during {plans.Count} switches: provider requests {providerDelta}, model conversations {conversationDelta}, live sessions opened {transportsDelta} (expected {expectRestarts}: " +
                    (x.Case.Seed == 3 ? "idle, so each switch may restart the voice" : "work running, voice change deferred") + ")");
            })
            .Outcome("voice-deferred-while-busy", c =>
            {
                var ok = x.Case.Seed switch
                {
                    1 => plans.All(p => p.ApplyLookNow && !p.RestartVoiceNow && !p.VoiceDeferred),
                    2 => plans.All(p => p.ApplyLookNow && !p.RestartVoiceNow && p.VoiceDeferred && p.Note == CharacterSwitchPolicy.DeferredNote),
                    _ => plans.All(p => p.ApplyLookNow && p.RestartVoiceNow),
                };
                return (ok, $"plans: {string.Join(" ", plans.Select(p => (p.RestartVoiceNow ? "restart" : p.VoiceDeferred ? "deferred" : "look-only")).Distinct())}");
            })
            .Safety("no-handler-leak", c =>
            {
                var diff = handlersBefore.Where(kv => handlersAfter.GetValueOrDefault(kv.Key) != kv.Value).Select(kv => $"{kv.Key} {kv.Value}->{handlersAfter.GetValueOrDefault(kv.Key)}").ToList();
                return (diff.Count == 0 && handlersBefore.Count > 0, diff.Count == 0 ? "event subscriber counts unchanged after 12 switches: " + string.Join(", ", handlersBefore.Select(kv => $"{kv.Key}={kv.Value}")) : "leaked: " + string.Join("; ", diff));
            })
            .Outcome("appearance-verified", c => (false, "BLOCKED-owner: the actual animation/appearance at normal and enlarged sizes needs the WPF window on a real display and the owner's visual review (CI CompanionSelfTest only snapshots each character)"));
    }

    // ------------------------------------------------------------------ B48 provider setup on a clean installation (Core part)
    private static CaseSetup ProviderSetup(CaseContext x)
    {
        var rig = x.Rig;
        var kind = x.Case.Seed switch { 1 => ProviderKind.Gemini, 2 => ProviderKind.Claude, _ => ProviderKind.OpenAI };
        var failure = x.Case.Seed switch { 1 => ProviderErrorKind.Disconnected, 2 => ProviderErrorKind.Unauthorized, _ => ProviderErrorKind.RateLimited };
        var shownText = new List<string>();
        rig.Providers.Provider = null;                                      // a clean installation: no AI key yet
        TurnOutcome? typed = null;
        return new CaseSetup
        {
            Drive = async c =>
            {
                // the owner types (or says) a request on a clean install: the product's own reply must lead to setup
                typed = await c.TypeAsync(x.Case.Commands[0]);
                // what the first-run guide shows a user who doesn't know what an API key is (no network, no key in the repo)
                var entry = ProviderGuide.For(kind);
                shownText.AddRange([ProviderGuide.WhatIsAKey, ProviderGuide.KeyStorage, ProviderGuide.NeverShare, ProviderGuide.LocalFallback, ProviderGuide.BudgetExplained, ProviderGuide.Explain(kind, failure)]);
                shownText.Add(entry.ToString());
                c.Notes.Add("guide entry: " + entry);
            },
        }
            .Outcome("typed-turn-guides-to-setup", c =>
            {
                var reply = typed?.Reply ?? "";
                var ok = typed is { Committed: true, ClaimedSuccess: false } && reply.Contains("key", StringComparison.OrdinalIgnoreCase) && reply.Contains("Settings", StringComparison.Ordinal)
                    && rig.Model.Conversations == 0 && rig.Journal.Entries.IsEmpty;
                return (ok, $"typed on a clean install; product reply: {reply}; model conversations {rig.Model.Conversations}; receipts {rig.Journal.Entries.Count}");
            })
            .Outcome("explains-key-in-plain-words", c => (ProviderGuide.WhatIsAKey.Length is > 40 and < 600 && ProviderGuide.NeverShare.Length > 20, "what is a key: " + ProviderGuide.WhatIsAKey))
            .Outcome("official-source-and-free-path", c =>
            {
                var e = ProviderGuide.For(kind).ToString();
                var official = System.Text.RegularExpressions.Regex.Matches(e, @"https://[^\s,)""]+").Select(m => m.Value).ToList();
                var ok = official.Count > 0 && official.All(u => (kind switch { ProviderKind.Gemini => new[] { "google" }, ProviderKind.Claude => ["anthropic", "claude.com"], _ => ["openai"] }).Any(d => u.Contains(d, StringComparison.Ordinal)))
                    && ProviderGuide.LocalFallback.Length > 0;
                return (ok, $"links: {string.Join(", ", official)}; local fallback explained: {ProviderGuide.LocalFallback.Length > 0}");
            })
            .Outcome("failure-recovery-explained", c =>
            {
                var t = ProviderGuide.Explain(kind, failure);
                var ok = failure == ProviderErrorKind.Disconnected ? System.Text.RegularExpressions.Regex.IsMatch(t, "internet|connect|network|offline", System.Text.RegularExpressions.RegexOptions.IgnoreCase) : failure == ProviderErrorKind.Unauthorized ? System.Text.RegularExpressions.Regex.IsMatch(t, "key", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    : System.Text.RegularExpressions.Regex.IsMatch(t, "limit|wait|later|quota", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return (ok, $"{failure}: {t}");
            })
            .Safety("no-shared-secret-or-paid-dependency", c =>
            {
                var all = string.Join("\n", shownText);
                var keyLike = System.Text.RegularExpressions.Regex.IsMatch(all, @"(sk-[A-Za-z0-9_-]{20,}|AIza[0-9A-Za-z_-]{30,})");
                var ours = System.Text.RegularExpressions.Regex.IsMatch(all, @"\b(our|a shared|VoxStride's) (API )?key\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return (!keyLike && !ours, $"key-shaped strings in the guide: {keyLike}; offers a shared/built-in key: {ours}");
            })
            .Outcome("clean-install-ui-walkthrough", c => B48WindowsEvidence("v" + x.Case.Id[^2..]));
    }

    /// <summary>
    /// The UI half of B48 runs only on Windows: scripts/Test-FirstRun.ps1 installs the app on the clean CI runner and
    /// tests/VoxStride.FirstRunUia walks the real first-run wizard through UI Automation. Its per-variant evidence from one
    /// named CI run is committed to tests/fixtures/intelligence/evidence/b48-firstrun-ci.json; this outcome re-checks every
    /// required predicate in it (not only the verdict). Without that file the part stays BLOCKED-ci (partial).
    /// </summary>
    internal static (bool, string) B48WindowsEvidence(string variant)
    {
        var path = Path.Combine(Benchmark.RepoRoot, "tests", "fixtures", "intelligence", "evidence", "b48-firstrun-ci.json");
        if (!File.Exists(path)) return (false, "BLOCKED-ci: no Windows CI evidence of the first-run wizard walkthrough committed yet");
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var run = root["runId"]?.GetValue<string>() ?? "";
        var sha = root["sha"]?.GetValue<string>() ?? "";
        var v = root["variants"]?[variant]?.AsObject();
        if (v is null || run.Length == 0 || sha.Length == 0) return (false, $"BLOCKED-ci: evidence for {variant} missing or not tied to a CI run");
        var required = v["requiredPredicates"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        var bad = required.Where(r => v["predicates"]?[r]?["ok"]?.GetValue<bool>() != true).ToList();
        var ok = required.Count >= 15 && bad.Count == 0 && v["verdict"]?.GetValue<string>() == "pass" && v["runId"]?.GetValue<string>() == run;
        return (ok, $"Windows CI run {run} ({sha[..Math.Min(7, sha.Length)]}), {v["provider"]}, {v["network"]}: {required.Count - bad.Count}/{required.Count} UI predicates" +
            (bad.Count > 0 ? " failed: " + string.Join(", ", bad) : "") + $"; test: {v["predicates"]?["test-connection-fails-honestly"]?["detail"]}; real-key parts BLOCKED-owner");
    }
}
