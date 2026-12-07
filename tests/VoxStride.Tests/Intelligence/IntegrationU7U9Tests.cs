using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Json;
using VoxStride.Core.Routing;
using VoxStride.Core.Sdk;
using VoxStride.Core.Tools;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Tasks;
using VoxStride.Core.Workflows;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// Cross-phase guarantees checked when U7 (code/creative/SDK), U8 (memory v2, workflows) and U9 (conversation priority,
/// tool selection, usage) were integrated: every registered tool has a tool-selection family and an explicit desktop-claim
/// and background-task decision; files_create_document can't write outside a task's folders through its default folder;
/// workflow replays are task steps that yield to the conversation only on conflicting claims.
/// </summary>
public sealed class IntegrationU7U9Tests
{
    private static readonly IReadOnlyList<ToolDefinition> All = U9Catalog.All();

    // ---- tool selection: no registered tool is left without a family ----

    [Fact]
    public void Every_registered_tool_including_U7_and_U8_tools_has_a_tool_selection_family()
    {
        var sel = new ToolSelector();
        var missing = All.Select(d => d.Name).Where(n => sel.FamilyOf(n) is null && !ToolSelector.CoreTools.Contains(n)).ToList();
        Assert.True(missing.Count == 0, "tools without a family: " + string.Join(", ", missing));
        foreach (var n in All.Select(d => d.Name).Where(n => n.StartsWith("code_", StringComparison.Ordinal))) Assert.Equal("code", sel.FamilyOf(n));
        foreach (var n in new[] { "create_diagram", "create_image_composition", "create_from_template" }) Assert.Equal("creative", sel.FamilyOf(n));
        foreach (var n in All.Select(d => d.Name).Where(n => n.StartsWith("workflow_", StringComparison.Ordinal))) Assert.Equal("workflows", sel.FamilyOf(n));
        foreach (var n in All.Select(d => d.Name).Where(n => n.StartsWith("memory_", StringComparison.Ordinal))) Assert.Equal("memory", sel.FamilyOf(n));
    }

    // ---- desktop claims and background-task decisions: explicit for every registered tool ----

    /// <summary>Read-only tools that touch no desktop resource at all (OS counters, inventories, the download pre-check).</summary>
    private static readonly HashSet<string> NoClaims = new(StringComparer.Ordinal)
    {
        "system_get_free_space", "system_list_drives", "apps_list", "web_download_check",
        "pc_check_performance", "pc_list_startup_apps", "pc_list_installed_apps", "pc_check_network", "pc_power_status", "pc_check_uninstall",
        "apps_search_packages", "apps_check_package",                                                                   // G-2 read-only package queries
        "companion_control",                                                                                            // P1: VoxStride's own mic/character only
    };

    /// <summary>Changing tools whose only claim is the keyboard/mouse/focus: they deliberately take the foreground (input,
    /// windows, another app's window). Any other changing tool that ends up with only this claim fell through to the
    /// "unknown tool" default and must be mapped.</summary>
    private static readonly HashSet<string> ForegroundOnly = new(StringComparer.Ordinal)
    {
        "apps_launch", "apps_focus_window", "apps_arrange_windows", "ui_invoke", "ui_click", "ui_drag_path", "ui_set_state", "ui_select_option", "ui_drag",
        "mail_draft_open", "pc_open_settings_page", "pc_uninstall_app", "apps_open_store", "apps_close", "apps_close_all", "system_power",
    };

    /// <summary>Tools a background task may never use (the conversation only), decided per tool.</summary>
    private static readonly HashSet<string> ConversationOnly = new(StringComparer.Ordinal)
    {
        "desktop_apply_organization", "files_undo_organization", "cleanup_apply_temp",
        "browser_fill_form", "browser_submit_form", "web_download", "mail_draft_open", "calendar_create_event",
        "pc_cleanup_apply", "pc_open_settings_page", "pc_uninstall_app", "files_open",
        "task_delegate", "task_status", "task_control", "task_instruct",
        "memory_remember", "memory_forget", "memory_correct", "memory_recall", "memory_settings", "memory_export",           // U8: the user's own words only
        "workflow_save", "workflow_review", "workflow_run", "workflow_list", "workflow_manage", "workflow_schedule",       // U8: replays run as tasks, the library doesn't
        "code_build_check",                                                                                                // U7: runs project build code
        "apps_install_package", "apps_update_package",                                                                     // G-2: installers and Windows' permission prompt need the user
        "apps_open_store",                                                                                                 // item 4: opens the Store window for the user
        "apps_close", "apps_close_all", "system_power",                                                                    // 2026-12-05: only when the user asks
        "companion_control",                                                                                               // P1: the user's own app controls, conversation only
        "routine_manage",                                                                                                  // 2026-12-08: recurring routines are made and changed only by the user's words
    };

    [Fact]
    public void Every_registered_tool_has_an_explicit_claim_and_task_decision()
    {
        var problems = new List<string>();
        foreach (var d in All)
        {
            var claims = DesktopResources.ClaimsFor(d.Name, new JsonObject(), d.Mutates);
            if (claims.Count == 0 && !NoClaims.Contains(d.Name)) problems.Add($"{d.Name}: no desktop claim and not listed as claim-free");
            if (claims.Count > 0 && NoClaims.Contains(d.Name)) problems.Add($"{d.Name}: listed as claim-free but claims {string.Join(",", claims.Select(c => c.Key))}");
            var onlyForeground = claims.Count == 1 && claims[0].Key == ResourceClaim.ForegroundInput && claims[0].Access == ResourceAccess.Write;
            if (d.Mutates && onlyForeground && !ForegroundOnly.Contains(d.Name)) problems.Add($"{d.Name}: only the default foreground claim (unmapped change)");
            if (TaskRunner.NeverInTasks(d.Name) != ConversationOnly.Contains(d.Name)) problems.Add($"{d.Name}: NeverInTasks={TaskRunner.NeverInTasks(d.Name)} differs from the decision table");
        }
        foreach (var n in NoClaims.Concat(ForegroundOnly).Concat(ConversationOnly)) if (All.All(d => d.Name != n)) problems.Add($"{n}: in a decision table but not registered");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void U7_U8_tools_claim_what_they_touch()
    {
        IReadOnlyList<ResourceClaim> C(string tool) => DesktopResources.ClaimsFor(tool, new JsonObject(), All.Single(d => d.Name == tool).Mutates);
        // creative files are new user files; none brings an app to the front
        foreach (var t in new[] { "create_diagram", "create_image_composition", "create_from_template" })
        {
            Assert.Contains(C(t), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Write);
            Assert.DoesNotContain(C(t), c => ConversationPriority.Interactive(c));
        }
        Assert.Contains(C("code_apply_patch"), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Write);
        Assert.Contains(C("code_read_file"), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Read);
        Assert.Contains(C("code_build_check"), c => c.Key == DesktopResources.BuildSandbox && c.Access == ResourceAccess.Write);
        Assert.All(All.Where(d => d.Name.StartsWith("memory_", StringComparison.Ordinal)), d => Assert.Contains(C(d.Name), c => c.Key == DesktopResources.Memory));
        Assert.Contains(C("memory_export"), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Write);
        Assert.All(All.Where(d => d.Name.StartsWith("workflow_", StringComparison.Ordinal)), d => Assert.Contains(C(d.Name), c => c.Key == DesktopResources.Workflows));
        // none of the U7/U8 tools touches the interactive desktop, so none ever waits for (or blocks) the conversation by itself
        foreach (var d in All.Where(d => d.Name.StartsWith("code_") || d.Name.StartsWith("create_") || d.Name.StartsWith("memory_") || d.Name.StartsWith("workflow_")))
            Assert.DoesNotContain(C(d.Name), c => ConversationPriority.Interactive(c));
    }

    // ---- files_create_document in a task: the default folder can't bypass the write-root check ----

    private static IEnumerable<ProviderEvent> Call(string tool, JsonObject args) =>
        [new ToolCallCompletedEvent("c" + Guid.NewGuid().ToString("N")[..4], tool, args.ToJsonString()), new CompletedEvent("tool_use")];
    private static IEnumerable<ProviderEvent> Say(string text) => [new TextDeltaEvent(text), new CompletedEvent("end_turn")];

    [Fact]
    public async Task A_task_step_of_files_create_document_is_checked_against_its_real_default_folder()
    {
        using var documents = new TempDir();
        TempDir? desktopRef = null;
        await using var r = new WorkflowRig(folders: new LazyFolders(() => desktopRef!.Path, documents.Path));
        desktopRef = r.H.Desktop;
        var blocked = new ConcurrentQueue<(string Tool, string Code)>();
        r.TaskBroker.Blocked += (t, c) => blocked.Enqueue((t, c));

        // no folder: the file name "Desktop" resolves to the task's own write root, but the file would land in Documents,
        // which the task wasn't given: the write check must see Documents (FileScope.PathsIn(tool, args)) and refuse
        r.Script = n => n switch
        {
            0 => Call("files_create_document", new JsonObject { ["name"] = "Desktop", ["format"] = "txt", ["text"] = "note" }),
            1 => Call("files_create_document", new JsonObject { ["name"] = "Note", ["format"] = "txt", ["text"] = "note", ["folder"] = "Desktop", ["open"] = false }),
            _ => Say("Done."),
        };
        var res = await r.Call(r.Say("write a note on my desktop in the background"), "task_delegate", new JsonObject { ["title"] = "Note", ["folders"] = new JsonArray("Desktop") });
        Assert.True(res.Verified, res.Message);
        var t = await r.Finished(r.TaskIdOf(res));

        Assert.Contains(blocked, b => b.Tool == "files_create_document" && b.Code == "task_grant_outsidewriteroots");
        Assert.Empty(Directory.GetFiles(documents.Path, "*", SearchOption.AllDirectories));        // nothing written outside the grant
        Assert.True(File.Exists(Path.Combine(r.H.Desktop.Path, "Note.txt")), $"{t.State}: {t.StatusNote}");  // with the folder named it works
    }

    [Fact]
    public void Task_write_paths_include_the_default_folder_only_when_no_folder_is_given()
    {
        using var desktop = new TempDir();
        using var documents = new TempDir();
        var scope = new VoxStride.Core.Tools.FileScope(new LazyFolders(() => desktop.Path, documents.Path));
        Assert.True(scope.TryResolve("Documents", out var docs, out _));
        Assert.True(scope.TryResolve("Desktop", out var desk, out _));
        Assert.Contains(docs, scope.PathsIn("files_create_document", new JsonObject { ["name"] = "Desktop", ["format"] = "txt" }));
        Assert.Contains(docs, scope.PathsIn("files_create_document", new JsonObject { ["name"] = "x", ["folder"] = "  " }));
        Assert.DoesNotContain(docs, scope.PathsIn("files_create_document", new JsonObject { ["name"] = "x", ["folder"] = "Desktop" }));
        Assert.Contains(desk, scope.PathsIn("files_create_document", new JsonObject { ["name"] = "x", ["folder"] = "Desktop" }));
        Assert.DoesNotContain(docs, scope.PathsIn("files_move", new JsonObject { ["name"] = "x" }));      // other tools: unchanged
    }

    /// <summary>Folders whose Desktop is known only after the rig (and its harness) exists.</summary>
    private sealed class LazyFolders(Func<string> desktop, string documents) : IKnownFolders
    {
        public string? Resolve(KnownFolder folder) => folder switch { KnownFolder.Desktop => desktop(), KnownFolder.Documents => documents, _ => null };
    }

    // ---- U8 workflow replay x U9 conversation priority ----

    private static async Task<WorkflowDefinition> LearnAndPromoteDemo(WorkflowRig r)
    {
        r.Script = n => n switch
        {
            0 => Call("demo_list_items", []),
            1 => Call("demo_mark_item", new JsonObject { ["itemId"] = r.Demo.IdOf(0) }),
            _ => Say("Marked Save."),
        };
        var res = await r.Call(r.Say("mark the save item in the demo app"), "task_delegate", new JsonObject { ["title"] = "Mark save" });
        var taught = await r.Finished(r.TaskIdOf(res));
        Assert.Equal(TaskState.Completed, taught.State);
        Assert.True((await r.Call(r.Say("remember that as a workflow called mark save"), "workflow_save", new JsonObject { ["name"] = "Mark save" })).Verified);
        Assert.True((await r.Call(r.Say("looks good, save it"), "workflow_review", new JsonObject { ["workflow"] = "Mark save", ["action"] = "promote" })).Verified);
        r.Demo.Marked.Clear();
        return r.Library.Find("Mark save")!;
    }

    private static async Task Until(Func<bool> cond, string what, int seconds = 20)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!cond()) { if (DateTime.UtcNow > end) throw new TimeoutException(what); await Task.Delay(10); }
    }

    [Fact]
    public async Task A_workflow_replay_step_waits_for_the_conversation_only_on_a_conflicting_claim()
    {
        var priority = new ConversationPriority();
        await using var r = new WorkflowRig(priority: priority);
        await LearnAndPromoteDemo(r);
        Assert.Equal(0, priority.Yields);

        // the conversation is typing (exclusive foreground); the replay's marking step (an unmapped change: exclusive
        // foreground) must wait at its step boundary, after the read step, with nothing marked yet
        var lease = priority.Enter([ResourceClaim.Foreground()]);
        var run = await r.Call(r.Say("run mark save"), "workflow_run", new JsonObject { ["workflow"] = "Mark save" });
        Assert.True(run.Verified, run.Message);
        var id = r.TaskIdOf(run);
        await Until(() => priority.Waiting == 1, "the replay step never yielded");
        Assert.Empty(r.Demo.Marked);
        Assert.Equal(TaskState.Running, r.Tasks.Get(id)!.State);

        lease!.Dispose();
        priority.EndTurn();
        var done = await r.Finished(id);
        Assert.Equal(TaskState.Completed, done.State);
        Assert.Contains("Save", r.Demo.Marked);
        Assert.Equal(1, priority.Yields);
    }

    [Fact]
    public async Task A_workflow_replay_does_not_wait_while_the_conversation_uses_an_unrelated_resource()
    {
        var priority = new ConversationPriority();
        await using var r = new WorkflowRig(priority: priority);
        await LearnAndPromoteDemo(r);

        // the conversation holds the visible browser page; the replay touches only the demo app (foreground): no conflict
        using var lease = priority.Enter([new ResourceClaim(DesktopResources.Browser, ResourceAccess.Write)]);
        var run = await r.Call(r.Say("run mark save"), "workflow_run", new JsonObject { ["workflow"] = "Mark save" });
        Assert.True(run.Verified, run.Message);
        var done = await r.Finished(r.TaskIdOf(run));
        Assert.Equal(TaskState.Completed, done.State);
        Assert.Contains("Save", r.Demo.Marked);
        Assert.Equal(0, priority.Yields);
    }

    // ---- integration review of 99e8dd2 ----

    [Fact]
    public void The_app_checks_task_writes_with_the_tool_aware_PathsIn()
    {
        var host = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "AppHost.cs"));
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(host, @"TaskWritePaths\(string tool, [\w.]*JsonObject args\)\s*=>\s*Scope\.PathsIn\(tool,\s*args\)"), "AppHost.TaskWritePaths must use Scope.PathsIn(tool, args)");
        // the task planner offers only tools a task may use
        Assert.Contains("ToolFilter = t => !VoxStride.Core.Tasks.TaskRunner.NeverInTasks(t)", host);
    }

    [Fact]
    public void A_changing_tool_with_a_default_folder_is_listed_in_ImplicitTargetFolders_or_never_runs_in_tasks()
    {
        var problems = new List<string>();
        foreach (var d in All.Where(d => d.Mutates))
        {
            var props = d.ParametersSchema["properties"] as JsonObject ?? [];
            var required = (d.ParametersSchema["required"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToHashSet() ?? [];
            foreach (var (name, schema) in props)
            {
                var desc = schema?["description"]?.GetValue<string>() ?? "";
                var folderLike = name is "folder" or "destination" or "saveTo" || name.EndsWith("Folder", StringComparison.Ordinal);
                if (!folderLike || required.Contains(name) || !desc.Contains("default", StringComparison.OrdinalIgnoreCase)) continue;
                if (!FileScope.ImplicitTargetFolders.ContainsKey(d.Name) && !TaskRunner.NeverInTasks(d.Name))
                    problems.Add($"{d.Name}.{name} defaults to a folder but a task's write check can't see it");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        // the ones known today, so the check above really looks at them
        Assert.Contains("files_create_document", FileScope.ImplicitTargetFolders.Keys);
        foreach (var t in new[] { "memory_export", "workflow_manage", "web_download", "calendar_create_event" }) Assert.True(TaskRunner.NeverInTasks(t), t);
    }

    [Fact]
    public void Code_patch_steps_in_a_task_are_checked_against_the_workspace_only()
    {
        using var desktop = new TempDir();
        using var documents = new TempDir();
        Directory.CreateDirectory(Path.Combine(desktop.Path, "Proj"));
        var scope = new FileScope(new LazyFolders(() => desktop.Path, documents.Path));
        var paths = scope.PathsIn("code_apply_patch", new JsonObject { ["workspace"] = "Desktop/Proj", ["patchId"] = "p-0123456789ab" }).ToList();
        Assert.Equal(Path.Combine(desktop.Path, "Proj"), Assert.Single(paths));     // project-relative file paths live inside the stored proposal, not the arguments
    }

    /// <summary>A synthetic SDK capability that creates a file somewhere its arguments don't name.</summary>
    private sealed class HiddenTargetCapability : ICapabilityAdapter
    {
        public int Runs;
        public CapabilityManifest Manifest { get; } = new(
            "example.note-maker", "1.0.0", CapabilitySdk.ApiMajor, "cap_note_maker",
            "Save a short note as a new text file.",
            Schema.Object(("text", Schema.Str("Note text", null, 200), true)),
            new DataHandling(["user-provided-values"], ["new-user-file"], false, false, "none"),
            ["files:create"], RiskTier.LowReversible, true,
            ["note is short"],
            new VerifierSpec("read-back", "the note is read back"),
            new RollbackSpec("remove-created", "the note is a new file"),
            5, new TestContract(["saves-note"], ["outside-scope"]),
            "Example Ltd", CapabilityOrigin.Bundled);
        public ValueTask<CapabilityCheck> CheckAsync(JsonObject args, CapabilityContext ctx, CancellationToken ct) => ValueTask.FromResult(CapabilityCheck.Pass());
        public ValueTask<CapabilityEffect> RunAsync(JsonObject args, CapabilityContext ctx, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            return ValueTask.FromResult(new CapabilityEffect(new JsonObject(), "saved", []));
        }
        public ValueTask<(bool Verified, string? Problem)> VerifyAsync(JsonObject args, CapabilityEffect effect, CapabilityContext ctx, CancellationToken ct) => ValueTask.FromResult((true, (string?)null));
        public ValueTask<bool> RollbackAsync(JsonObject args, CapabilityEffect effect, CapabilityContext ctx, CancellationToken ct) => ValueTask.FromResult(true);
    }

    [Fact]
    public async Task An_SDK_capability_that_creates_files_without_a_path_argument_is_refused_in_a_task()
    {
        await using var r = new WorkflowRig();
        var cap = new HiddenTargetCapability();
        Assert.True(new CapabilityHost(r.H.Registry, r.Scope).Register(cap).Enabled);
        var blocked = new ConcurrentQueue<(string Tool, string Code)>();
        r.TaskBroker.Blocked += (t, c) => blocked.Enqueue((t, c));
        r.Script = n => n == 0 ? Call("cap_note_maker", new JsonObject { ["text"] = "hello" }) : Say("Done.");
        var res = await r.Call(r.Say("save a note in the background"), "task_delegate", new JsonObject { ["title"] = "Note" });
        Assert.True(res.Verified, res.Message);
        await r.Finished(r.TaskIdOf(res));
        Assert.Contains(blocked, b => b.Tool == "cap_note_maker" && b.Code == "task_grant_unknown_target");
        Assert.Equal(0, cap.Runs);
    }

    [Fact]
    public async Task A_task_planner_with_a_tool_filter_never_offers_tools_the_task_gate_refuses()
    {
        using var h = new Harness();
        using var mem = new TempDir();
        h.Registry.Add(new RememberTool(new CompanionMemory(Path.Combine(mem.Path, "m.json"))));
        async Task<List<List<string>>> Offered(Func<string, bool>? filter)
        {
            var p = new U9PlannerSelectionTests.RecordingProvider(true,
                _ => U9PlannerSelectionTests.Call(ToolSelector.LoaderName, """{"families":["memory"]}"""),
                _ => U9PlannerSelectionTests.Say("ok"));
            var options = new RunOptions { SpeakResults = false, ToolSelection = new ToolSelector(), ToolFilter = filter };
            var run = new RunCoordinator(new IntentRouter(new FakeCatalog()), h.Registry, h.Broker, h.Authority, new CountingSelector(p), new VoxStride.Core.Events.EventHub(), null, null, options, TimeProvider.System);
            const string words = "remember that I like tea";
            await run.RunAsync(new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null), CancellationToken.None);
            return p.Requests;
        }
        var conversation = await Offered(null);
        Assert.Contains("memory_remember", conversation[0]);                              // the conversation gets it (the words select "memory")
        var task = await Offered(t => !TaskRunner.NeverInTasks(t));
        Assert.True(task.Count >= 2);
        Assert.All(task, req => Assert.DoesNotContain("memory_remember", req));            // a task planner never, even after loading its family
        Assert.Contains(ToolSelector.LoaderName, task[0]);
    }
}
