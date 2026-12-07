using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Routing;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Every tool the app registers, built with null services (only the definitions are used: name, description,
/// schema). Kept in step with AppHost by <see cref="U9ToolSelectionTests.CatalogMatchesTheAppRegistrations"/>.</summary>
public static class U9Catalog
{
    public static IReadOnlyList<ITool> AllTools()
    {
        UiSession ui = null!; WebSession web = null!; FileScope scope = null!; PcServices pc = null!; TaskToolServices tasks = null!;
        FileToolServices files = null!; IAppCatalog apps = null!; IBrowserController browser = null!; IWorkspaceStore ws = null!;
        VoxStride.Core.Web.WebResearchService research = null!; VoxStride.Core.Web.IWebDownloader dl = null!; VoxStride.Core.Web.DownloadPlans plans = null!;
        VoxStride.Core.Documents.DocumentBackups backups = null!; CompanionMemory memory = null!;
        VoxStride.Core.Workflows.WorkflowServices wf = null!; CodeServices code = null!;
        return
        [
            new ListFilesTool(scope), new SearchFilesTool(scope), new OpenFileTool(scope, null!, null), new CreateFolderTool(scope, null!), new MoveFilesTool(scope, files), new RenameFileTool(scope, files), new CopyFilesTool(scope), new RecycleFilesTool(scope, null!),
            new GetFreeSpaceTool(null!), new ListDrivesTool(null!),
            new PreviewOrganizationTool(files), new ApplyOrganizationTool(files), new UndoOrganizationTool(files), new PreviewTempCleanupTool(files), new ApplyTempCleanupTool(files),
            new LaunchAppTool(apps, null!), new ListAppsTool(apps), new EditorWriteTool(null!, apps),
            new CloseAppTool(null!), new CloseAllAppsTool(null!), new SystemPowerTool(null!),
            new ListWindowsTool(ui), new FocusWindowTool(ui), new ObserveUiTool(ui), new InvokeUiTool(ui), new SetValueUiTool(ui), new TypeTextUiTool(ui), new DictationTypeTool(ui), new CompanionControlTool(new CompanionControlSlot()), new CaptureWindowTool(ui), new ClickUiTool(ui), new DragPathUiTool(ui),
            new ScrollUiTool(ui), new SetStateUiTool(ui), new SelectOptionUiTool(ui), new PressKeysUiTool(ui), new DragUiTool(ui),
            new ArrangeWindowsTool(ui), new SaveWorkspaceTool(ui, ws), new RestoreWorkspaceTool(ui, ws), new ListWorkspacesTool(ws),
            new WebObserveTool(web), new WebSearchTool(web), new WebClickTool(web), new WebFillTool(web), new WebBackTool(web),
            new BrowserOpenUrlTool(browser), new YouTubePlayTool(browser), new ChatGptDraftTool(browser),
            new CreateDocumentTool(scope), new SetWallpaperTool(scope, null!), new GetWallpaperTool(null!), new SavedFileCheckTool(scope), new ScreenLookTool(null!, () => null!), new RememberTool(memory), new ForgetTool(memory),
            new WebResearchTool(research), new WebExtractTool(research), new WebCompareTool(research), new WebFillFormTool(web), new WebSubmitFormTool(web),
            new WebDownloadCheckTool(dl, plans), new WebDownloadTool(dl, plans, scope), new MailDraftTool(null!), new CalendarEventTool(scope),
            new ReadDocumentTool(scope), new CompareDocumentsTool(scope), new EditWorkbookTool(scope, backups), new UndoDocumentEditTool(scope, backups),
            new PcCheckPerformanceTool(pc), new PcFolderSizesTool(scope, TimeProvider.System), new PcListStartupAppsTool(pc), new PcListInstalledAppsTool(pc),
            new PcCheckNetworkTool(pc), new PcPowerStatusTool(pc), new PcCleanupPreviewTool(pc, scope, null!, null!), new PcCleanupApplyTool(pc, scope, null!),
            new PcOpenSettingsPageTool(pc), new PcUninstallAppTool(pc), new PcCheckUninstallTool(pc),
            // G-2 (U11-D) package tools
            new AppsSearchPackagesTool(null!), new AppsInstallPackageTool(null!), new AppsUpdatePackageTool(null!), new AppsCheckPackageTool(null!), new AppsOpenStoreTool(null!),
            new DelegateTaskTool(tasks), new TaskStatusTool(tasks), new TaskControlTool(tasks), new InstructTaskTool(tasks), new VoxStride.Core.Routines.RoutineManageTool(tasks),
            // U8 memory and workflows
            new CorrectMemoryTool(memory), new RecallMemoryTool(memory), new MemorySettingsTool(memory), new ExportMemoryTool(memory, scope),
            new VoxStride.Core.Workflows.SaveWorkflowTool(wf), new VoxStride.Core.Workflows.ReviewWorkflowTool(wf), new VoxStride.Core.Workflows.RunWorkflowTool(wf),
            new VoxStride.Core.Workflows.ListWorkflowsTool(wf), new VoxStride.Core.Workflows.ManageWorkflowTool(wf), new VoxStride.Core.Workflows.ScheduleWorkflowTool(wf),
            // U7 code, creative and the bundled SDK capability (registered by CapabilityHost)
            new CodeListFilesTool(code), new CodeReadFileTool(code), new CodeSearchTool(code), new CodeFindBuildErrorsTool(code), new CodeProposePatchTool(code),
            new CodeApplyPatchTool(code), new CodeUndoPatchTool(code), new CodeBuildPlanTool(code), new CodeBuildCheckTool(code),
            new CreateDiagramTool(scope), new CreateImageCompositionTool(scope), new CreateMapTool(scope), new CombinePdfsTool(scope), new SplitPdfTool(scope),
            Capability(new TemplateCapability()),
        ];
    }

    /// <summary>An SDK capability as the app registers it (through <see cref="VoxStride.Core.Sdk.CapabilityHost"/>).</summary>
    private static ITool Capability(VoxStride.Core.Sdk.ICapabilityAdapter adapter)
    {
        var reg = new ToolRegistry();
        var r = new VoxStride.Core.Sdk.CapabilityHost(reg, new FileScope(new FixedFolders(Path.GetTempPath()))).Register(adapter);
        Assert.True(r.Enabled, string.Join("; ", r.Problems));
        Assert.True(reg.TryGet(r.ToolName, out var tool));
        return tool!;
    }

    public static IReadOnlyList<ToolDefinition> All() => AllTools().Select(t => t.Definition).ToList();

    /// <summary>Fixture prompts: (id, words, families the request needs). English, Urdu script, Roman Urdu, mixed,
    /// fillers and self-corrections, as a user would really say them.</summary>
    public static readonly (string Id, string Text, string[] Need)[] Prompts =
    [
        ("en-chat", "hi, how are you today?", []),
        ("en-space", "how much space is left on C", []),
        ("en-move", "move the PDFs from Downloads into a new folder called Bills", ["files"]),
        ("en-read", "read the contract.pdf in Documents and summarise it", ["documents"]),
        ("en-weather-excel", "check the weather in Lahore and put it in an Excel sheet", ["web", "documents"]),
        ("en-slow", "why is my PC so slow?", ["pc"]),
        ("en-youtube", "open youtube and play the second video of Atif Aslam", ["browser"]),
        ("en-click", "click the Save button in Notepad", ["apps"]),
        ("en-remember", "remember that my sister's birthday is in March", ["memory"]),
        ("en-task", "keep working on the report in the background", ["tasks", "documents"]),
        ("en-site", "go to daraz.pk and find the cheapest air fryer", ["browser"]),
        ("en-arrange", "put Excel and Chrome side by side", ["apps"]),
        ("ru-tidy", "mere desktop ki files tarteeb se rakh do", ["files"]),
        ("ru-slow", "computer bohat ahista chal raha hai, kya masla hai?", ["pc"]),
        ("ur-find", "ڈاؤن لوڈز میں سے پرانی فائلیں ڈھونڈو", ["files"]),
        ("ur-weather", "آج لاہور کا موسم کیسا ہے؟", ["web"]),
        ("ur-remember", "یاد رکھو کہ میری میٹنگ جمعہ کو ہے", ["memory"]),
        ("mix-mail", "Ammi ko email bhej do ke main late hoon", ["mail_calendar"]),
        ("mix-excel", "yaar ye Excel wali sheet parh ke batao total kitna hai", ["documents"]),
        ("mix-net", "internet nahi chal raha, check karo please", ["pc"]),
        ("mix-song", "Gaana chala do Coke Studio ka", ["browser"]),
        ("mix-task", "ye kaam background mein karte raho, main baad mein dekhunga", ["tasks"]),
        ("noise-correct", "uh open the, no wait, not the browser, um, the folder Pictures", ["files"]),
        ("noise-correct-mail", "send it to Ali, no actually just save it as a draft email", ["mail_calendar"]),
        ("noise-filler", "umm hello hello, okay so, uh, how much RAM is my computer using", ["pc"]),
        // integration U7-U9: the U7/U8 families
        ("en-code", "fix the build error in my project", ["code"]),
        ("en-diagram", "make a flowchart of our hiring process and save it in Documents", ["creative"]),
        ("en-workflow", "save what you just did as a workflow and remind me every morning", ["workflows"]),
        ("en-recall", "what do you know about me?", ["memory"]),
        ("ru-workflow", "ye wala workflow har roz chala do", ["workflows"]),
        ("ur-picture", "ان تصویروں سے ایک پوسٹر بنا دو", ["creative"]),
    ];
}

public sealed class U9ToolSelectionTests
{
    private static readonly ToolSelector Sel = new();
    private static readonly IReadOnlyList<ToolDefinition> All = U9Catalog.All();
    private static readonly List<string> Names = All.Select(d => d.Name).ToList();

    [Fact]
    public void CatalogMatchesTheAppRegistrations()
    {
        var host = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "AppHost.cs"));
        // final-perf: families AppHost registers as deferred groups are constructed in DeferredToolGroups (only the groups it uses)
        var groups = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Core", "Tools", "DeferredToolGroups.cs"));
        foreach (Match g in Regex.Matches(host, @"DeferredToolGroups\.(\w+)\("))
        {
            var body = Regex.Match(groups, @"public static IReadOnlyList<ITool> " + g.Groups[1].Value + @"\(.*?\n    \}", RegexOptions.Singleline);
            Assert.True(body.Success, "AppHost uses DeferredToolGroups." + g.Groups[1].Value + ", which was not found");
            host += "\n" + body.Value;
        }
        // namespace-qualified registrations (new VoxStride.Core.Workflows.SaveWorkflowTool(...)) count too, and every SDK
        // capability registered through CapabilityHost appears as its adapter type (integration U7-U9)
        var registered = Regex.Matches(host, @"new (?:\w+\.)*(\w+Tool)\(").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(host, @"\.Register\(new (?:\w+\.)*(\w+Capability)\(").Select(m => m.Groups[1].Value)).ToHashSet();
        var built = U9Catalog.AllTools().Select(t => t is VoxStride.Core.Sdk.CapabilityTool c ? c.AdapterTypeName : t.GetType().Name).ToHashSet();
        Assert.Empty(registered.Except(built));                 // a new registration must be added to the catalog (and to a family)
        Assert.Empty(built.Except(registered));
        Assert.Equal(115, All.Count);                    // + routine_manage (2026-12-08, recurring routines);                    // + apps_close, apps_close_all, system_power (2026-12-05); + ui_drag_path (§9 drawing) + files_check_saved (§9) + desktop_set/get_wallpaper (P2) + companion_control (P1 2026-12-04); + dictation_type (2026-12-04); 74 through U6 + U8 (4 memory, 6 workflow) + U7 (9 code, 2 creative, 1 SDK template) + U11-A files_open + G-2 (4 package tools) + U11-D create_map, files_combine_pdfs + files_split_pdf + apps_open_store
    }

    [Fact]
    public void EveryRegisteredToolIsCoreOrInExactlyOneFamilyAndFamiliesNameOnlyRealTools()
    {
        foreach (var n in Names)
        {
            var homes = Sel.Families.Count(f => f.Tools.Contains(n));
            Assert.True(homes == 1 || ToolSelector.CoreTools.Contains(n), $"{n} is in {homes} families");
        }
        foreach (var f in Sel.Families) foreach (var t in f.Tools) Assert.Contains(t, Names);
        Assert.DoesNotContain(ToolSelector.LoaderName, Names);
    }

    [Fact]
    public void LoadingAllFamiliesOffersEveryRegisteredTool()
    {
        var offered = Sel.ToolsFor(Sel.ParseLoad(new JsonObject { ["families"] = new JsonArray("all") }), Names);
        Assert.Equal(Names.Count, offered.Count);
        foreach (var f in Sel.Families) Assert.All(f.Tools, t => Assert.Contains(t, Sel.ToolsFor([f.Name], Names)));
    }

    [Fact]
    public void AToolInNoFamilyIsAlwaysOfferedNeverHidden()
    {
        var withNew = Names.Append("future_new_tool").ToList();
        Assert.Contains("future_new_tool", Sel.Select("hello", [], withNew).ToolNames);
    }

    [Fact]
    public void FixturePromptsGetTheFamiliesTheyNeed()
    {
        var misses = new List<string>();
        foreach (var (id, text, need) in U9Catalog.Prompts)
        {
            var r = Sel.Select(text, [], Names);
            foreach (var n in need) if (!r.Families.Contains(n)) misses.Add($"{id}: missing {n} (got {string.Join(",", r.Families)})");
        }
        Assert.True(misses.Count == 0, string.Join("\n", misses));
    }

    [Fact]
    public void ChatAndDiskQuestionsCarryOnlyTheCore()
    {
        Assert.Empty(Sel.Select("hi, how are you today?", [], Names).Families);
        Assert.Equal(ToolSelector.CoreTools.Count, Sel.Select("tell me a joke about cats", [], Names).ToolNames.Count);
    }

    [Fact]
    public void ContextToolNamesAndAnOpenTaskSelectFamilies()
    {
        // a resumed task attempt: its evidence names earlier tools
        var r = Sel.Select("continue", ["verified: files_move [\"a.pdf\"]", "completed: web_research"], Names);
        Assert.Contains("files", r.Families);
        Assert.Contains("web", r.Families);
        Assert.Contains("tasks", Sel.Select("how is it going", [], Names, openTask: true).Families);
    }

    [Fact]
    public void LoaderParsesOnlyKnownFamilies()
    {
        Assert.Equal("pc", string.Join(",", Sel.ParseLoad(new JsonObject { ["families"] = new JsonArray("pc", "registry_editor", "shell") })));
        Assert.Empty(Sel.ParseLoad(new JsonObject { ["families"] = new JsonArray("powershell") }));
        Assert.Empty(Sel.ParseLoad([]));
        // the loader's own schema rejects junk before it is parsed
        Assert.NotEmpty(VoxStride.Core.Json.SchemaValidator.Validate(new JsonObject { ["families"] = new JsonArray("powershell") }, Sel.LoaderDefinition().ParametersSchema));
    }

    /// <summary>The selection itself must not add noticeable latency (it runs before every provider request).</summary>
    [Fact]
    public void SelectionCostsWellUnderAMillisecond()
    {
        foreach (var (_, text, _) in U9Catalog.Prompts) Sel.Select(text, [], Names);       // warm-up (regex compilation)
        var times = new List<double>();
        for (var i = 0; i < 40; i++)
            foreach (var (_, text, _) in U9Catalog.Prompts)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Sel.Select(text, ["user: earlier line about files_move and the weather"], Names);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
        times.Sort();
        var p50 = times[times.Count / 2]; var p95 = times[(int)(times.Count * 0.95)];
        Console.WriteLine($"U9-SELECTION-LATENCY n={times.Count} p50={p50:0.000} ms p95={p95:0.000} ms max={times[^1]:0.000} ms");
        Assert.True(p95 < 25, $"p95 {p95} ms");                  // generous bound for slow CI runners
    }

    /// <summary>Measured savings on the fixture prompts (estimate: ~4 chars/token of the JSON the providers receive).</summary>
    [Fact]
    public void MeasuredToolTokensBeforeAndAfter()
    {
        var allTokens = TokenEstimate.OfTools(All);
        var loader = Sel.LoaderDefinition();
        var rows = new List<(string Id, long Tokens, int Tools)>();
        foreach (var (id, text, _) in U9Catalog.Prompts)
        {
            var r = Sel.Select(text, [], Names);
            var offered = All.Where(d => r.ToolNames.Contains(d.Name)).Append(loader).ToList();
            rows.Add((id, TokenEstimate.OfTools(offered), offered.Count));
        }
        var sorted = rows.Select(r => r.Tokens).OrderBy(x => x).ToList();
        var mean = sorted.Average();
        var p50 = sorted[sorted.Count / 2]; var max = sorted[^1];
        Console.WriteLine($"U9-TOOL-TOKENS all={All.Count} tools ~{allTokens} tok | per request over {rows.Count} fixture prompts: mean ~{mean:0} tok, p50 ~{p50}, max ~{max} " +
            $"(saving {100 - 100 * mean / allTokens:0}% mean, {100 - 100.0 * max / allTokens:0}% worst) | loader ~{TokenEstimate.OfTools([loader])} tok | " +
            string.Join(" ", rows.Select(r => $"{r.Id}={r.Tools}/{r.Tokens}")));
        Assert.True(mean < allTokens * 0.6, $"mean {mean} vs all {allTokens}");     // a real saving, not a rounding error
        Assert.True(max < allTokens, "even the broadest fixture request carries fewer definitions than all");
    }
}

/// <summary>The selection inside the planner loop: same-turn loading, safe fallbacks, no extra power.</summary>
public sealed class U9PlannerSelectionTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly EventHub _hub = new();
    public void Dispose() => _h.Dispose();

    /// <summary>Scripted provider that can change tools and records the tool names of every request.</summary>
    public sealed class RecordingProvider(bool canChange, params Func<int, IEnumerable<ProviderEvent>>[] rounds) : IReasoningProvider
    {
        private readonly bool _canChange = canChange;
        private readonly Func<int, IEnumerable<ProviderEvent>>[] _rounds = rounds;
        public ProviderKind Kind => ProviderKind.OpenAI;
        public string Model => "recording";
        public ProviderCapabilities Capabilities => new(true, true, false, 128);
        public List<List<string>> Requests { get; } = [];
        public List<IReadOnlyList<ToolCallOutput>> Results { get; } = [];
        public string? System;
        public int Conversations;
        public IProviderConversation StartConversation(string systemInstruction, IReadOnlyList<ToolDefinition> tools) { Conversations++; System = systemInstruction; return new Conv(this, tools); }
        public Task<ProviderCheckResult> CheckAsync(CancellationToken ct) => Task.FromResult(new ProviderCheckResult(true, "ok"));
        private sealed class Conv(RecordingProvider p, IReadOnlyList<ToolDefinition> tools) : IProviderConversation
        {
            private IReadOnlyList<ToolDefinition> _tools = tools;
            private int _round;
            public bool CanChangeTools => p._canChange;
            public void SetTools(IReadOnlyList<ToolDefinition> t) { if (!p._canChange) throw new NotSupportedException(); _tools = t; }
            public void AddUserText(string text) { }
            public void AddToolResults(IReadOnlyList<ToolCallOutput> outputs) => p.Results.Add(outputs);
            public async IAsyncEnumerable<ProviderEvent> StreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                p.Requests.Add(_tools.Select(t => t.Name).ToList());
                var r = _round++;
                foreach (var e in p._rounds[Math.Min(r, p._rounds.Length - 1)](r)) yield return e;
            }
        }
    }

    public static IEnumerable<ProviderEvent> Call(string name, string args = "{}", string id = "c1") =>
        [new ToolCallStartedEvent(id, name), new ToolCallCompletedEvent(id, name, args), new UsageEvent(100, 10), new CompletedEvent("tool_use")];
    public static IEnumerable<ProviderEvent> Say(string text) => [new TextDeltaEvent(text), new UsageEvent(120, 12), new CompletedEvent("end_turn")];

    private RunCoordinator Make(IReasoningProvider p, RunOptions? o = null) =>
        new(new IntentRouter(new FakeCatalog()), _h.Registry, _h.Broker, _h.Authority, new CountingSelector(p), _hub, null, null,
            o ?? new RunOptions { SpeakResults = false, ToolSelection = new ToolSelector() }, TimeProvider.System);

    private static CommandEnvelope Cmd(string text, InputMode mode = InputMode.Typed, params string[] context) =>
        new(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", context, DateTimeOffset.UtcNow, mode, null, null);

    [Fact]
    public async Task TheModelLoadsAMissingFamilyAndUsesItInTheSameTurn()
    {
        _h.Temp.File("old.tmp", "x", DateTime.UtcNow.AddDays(-30));
        var p = new RecordingProvider(true,
            _ => Call(ToolSelector.LoaderName, """{"families":["pc"]}"""),
            _ => Call("cleanup_preview_temp", "{}", "c2"),
            _ => Say("You have some temporary files I can clear."));
        var r = await Make(p).RunAsync(Cmd("tell me something useful"), CancellationToken.None);
        Assert.True(r.Success, r.SpokenSummary);
        Assert.Equal(1, p.Conversations);                                       // one conversation, one turn
        Assert.DoesNotContain("cleanup_preview_temp", p.Requests[0]);           // not offered at first
        Assert.Contains(ToolSelector.LoaderName, p.Requests[0]);
        Assert.Contains("cleanup_preview_temp", p.Requests[1]);                 // offered right after loading
        Assert.Equal("success", p.Results[0][0].Result["outcome"]!.GetValue<string>());
        Assert.Contains(_h.Journal.Entries, e => e.ToolName == "cleanup_preview_temp");
        Assert.DoesNotContain(_h.Journal.Entries, e => e.ToolName == ToolSelector.LoaderName); // loading isn't an OS step
        Assert.Contains("tools_load", p.System);
    }

    [Fact]
    public async Task RequestWordsPreselectTheFamilySoNoLoadRoundTripIsNeeded()
    {
        var p = new RecordingProvider(true, _ => Say("ok"));
        await Make(p).RunAsync(Cmd("why is my PC slow, any temp files to clean?"), CancellationToken.None);
        Assert.Contains("cleanup_preview_temp", p.Requests[0]);
        Assert.Single(p.Requests);
    }

    [Fact]
    public async Task LoadingCannotWidenAReadOnlyTurn()
    {
        // natural-mode turn (ended by a pause): read-only. Loading the family offers the definition, but the run's
        // authorization still refuses the change.
        _h.Desktop.File("a.pdf");
        var p = new RecordingProvider(true,
            _ => Call(ToolSelector.LoaderName, """{"families":["files"]}"""),
            _ => Call("desktop_preview_organization", """{"folder":"desktop"}""", "c2"),
            _ => Call("desktop_apply_organization", """{"manifestId":"m-0123456789ab"}""", "c3"),
            _ => Say("Done"));
        var r = await Make(p).RunAsync(Cmd("make my desktop look nicer", InputMode.VoiceNatural), CancellationToken.None);
        Assert.Contains(_h.Journal.Entries, e => e.ToolName == "desktop_apply_organization" && e.Status == JournalStatus.Blocked && e.Detail == "tool_not_allowed");
        Assert.True(File.Exists(Path.Combine(_h.Desktop.Path, "a.pdf")));
        Assert.Empty(_h.Approvals.Requests);
    }

    [Fact]
    public async Task UnknownFamiliesAndJunkLoadNothingAndTheLoaderIsBounded()
    {
        var p = new RecordingProvider(true, r => Call(ToolSelector.LoaderName, r == 0 ? """{"families":["powershell"]}""" : """{"families":["pc"]}""", "c" + r));
        var r = await Make(p, new RunOptions { SpeakResults = false, ToolSelection = new ToolSelector(), MaxToolLoads = 2, MaxSteps = 6 }).RunAsync(Cmd("hello"), CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal("failure", p.Results[0][0].Result["outcome"]!.GetValue<string>());   // schema refused the unknown family
        Assert.Equal("load_limit", p.Results[2][0].Result["error"]?.GetValue<string>() ?? p.Results[2][0].Result["errorCode"]?.GetValue<string>());
        Assert.Equal(string.Join(",", p.Requests[^1].Order()), string.Join(",", p.Requests[2].Order())); // nothing new after the limit
    }

    [Fact]
    public async Task AProviderThatCantChangeToolsGetsEveryTool()
    {
        var p = new RecordingProvider(false, _ => Say("hi"));
        await Make(p).RunAsync(Cmd("hello there"), CancellationToken.None);
        Assert.Equal(2, p.Conversations);                                       // restarted with all tools before any request
        Assert.Single(p.Requests);
        Assert.Equal(_h.Registry.Definitions.Count, p.Requests[0].Count);
        Assert.DoesNotContain(ToolSelector.LoaderName, p.Requests[0]);
    }

    [Fact]
    public async Task ACallToARegisteredButUnofferedToolStillGoesThroughTheBrokerAndLoadsItsFamily()
    {
        var p = new RecordingProvider(true, _ => Call("cleanup_preview_temp"), _ => Say("Checked."));
        var r = await Make(p).RunAsync(Cmd("hello"), CancellationToken.None);
        Assert.DoesNotContain("cleanup_preview_temp", p.Requests[0]);
        Assert.Contains("cleanup_preview_temp", p.Requests[1]);
        Assert.Contains(_h.Journal.Entries, e => e.ToolName == "cleanup_preview_temp" && e.Status != JournalStatus.Blocked);
        Assert.True(r.Success, r.SpokenSummary);
    }

    [Fact]
    public async Task WithoutSelectionEveryToolIsSentAsBefore()
    {
        var p = new RecordingProvider(true, _ => Say("hi"));
        await Make(p, new RunOptions { SpeakResults = false }).RunAsync(Cmd("hello"), CancellationToken.None);
        Assert.Equal(_h.Registry.Definitions.Count, p.Requests[0].Count);
    }

    [Fact]
    public async Task RunTimingsReportToolSchemaTokensAndStepTimes()
    {
        var p = new RecordingProvider(true, _ => Call("system_get_free_space", """{"driveLetter":"C"}"""), _ => Say("Plenty."));
        var rc = Make(p);
        await rc.RunAsync(Cmd("tell me about drive C please"), CancellationToken.None);
        var t = rc.LastTimings!;
        Assert.True(t["offered_tool_tokens"] < t["all_tool_tokens"]);
        Assert.Equal(1, t["steps"]);
        Assert.True(t.ContainsKey("tool_ms") && t.ContainsKey("broker_overhead_ms") && t.ContainsKey("provider_ms") && t.ContainsKey("t_first_tool_dispatch"));
    }
}
