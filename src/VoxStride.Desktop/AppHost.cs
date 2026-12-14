using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using VoxStride.Browser;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Live;
using VoxStride.Core.Policy;
using VoxStride.Core.Routing;
using VoxStride.Core.Tools;
using VoxStride.Core.Tasks;
using VoxStride.Core.Web;
using VoxStride.Core.Voice;
using VoxStride.Persistence;
using VoxStride.Providers;
using VoxStride.Speech;
using VoxStride.Windows;

namespace VoxStride.Desktop;

/// <summary>Selects the configured provider at command boundary; enforces the daily token budget locally.</summary>
public sealed class ProviderSelector(AppSettings settings, CredentialSecretStore secrets, SqliteStore store) : IProviderSelector
{
    private readonly Dictionary<(ProviderKind, string), IReasoningProvider> _cache = new();
    private readonly Lock _gate = new();

    public static string SecretName(ProviderKind k) => "provider/" + k.ToString().ToLowerInvariant();
    /// <summary>Optional access token for an Ollama server on another PC (kept in Credential Manager like API keys).</summary>
    public const string OllamaTokenSecret = "provider/ollama-token";

    public IReasoningProvider? Current() => settings.ActiveProvider is { } kind ? Get(kind) : null;

    public IReasoningProvider? Fallback(ProviderKind failed)
    {
        if (settings.FallbackProvider is not { } kind || kind == failed) return null;
        var p = Get(kind);
        if (p is null) Log.Warn("ai", $"backup provider {kind} has no key; can't fail over");
        return p;
    }

    private IReasoningProvider? Get(ProviderKind kind)
    {
        var key = secrets.Load(SecretName(kind));
        if (string.IsNullOrWhiteSpace(key)) return null;
        var token = kind == ProviderKind.Ollama ? secrets.Load(OllamaTokenSecret) : null;
        var identity = key + "\n" + token;   // a changed token also makes a new provider
        var since = VoxStride.Core.Usage.UsageDay.StartOfToday(TimeProvider.System);   // local midnight (owner 2026-12-02)
        var (i, o) = store.GetUsageSinceAsync(since, kind.ToString(), CancellationToken.None).GetAwaiter().GetResult();
        if (kind != ProviderKind.Ollama && settings.DailyTokenBudget > 0 && i + o >= settings.DailyTokenBudget) return new BudgetExhaustedProvider(kind); // local AI costs nothing
        var model = settings.Models.TryGetValue(kind, out var m) && !string.IsNullOrWhiteSpace(m) ? m : ProviderFactory.DefaultModel(kind);
        lock (_gate)
        {
            if (!_cache.TryGetValue((kind, model), out var p) || KeyChanged(p, identity))
            {
                p = ProviderFactory.Create(new ProviderSettings(kind, model, key, AccessToken: string.IsNullOrWhiteSpace(token) ? null : token));
                _cache[(kind, model)] = p;
                _keys[(kind, model)] = identity.GetHashCode(StringComparison.Ordinal);
            }
            return p;
        }
    }

    private readonly Dictionary<(ProviderKind, string), int> _keys = new();
    private bool KeyChanged(IReasoningProvider p, string key) =>
        !_keys.TryGetValue((p.Kind, p.Model), out var h) || h != key.GetHashCode(StringComparison.Ordinal);

    public void Invalidate() { lock (_gate) { _cache.Clear(); _keys.Clear(); } }

    /// <summary>P8: every provider's setup as the app sees it (whether a key is saved, never the key), with the last real
    /// outcome of a request to it.</summary>
    public IReadOnlyList<VoxStride.Core.Ux.ProviderState> States(VoxStride.Core.Ux.ProviderHealth health)
    {
        var since = VoxStride.Core.Usage.UsageDay.StartOfToday(TimeProvider.System);
        var list = new List<VoxStride.Core.Ux.ProviderState>();
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var keySaved = !string.IsNullOrWhiteSpace(secrets.Load(SecretName(kind)));
            var role = settings.ActiveProvider == kind ? "active" : settings.FallbackProvider == kind ? "fallback" : "none";
            var model = settings.Models.TryGetValue(kind, out var m) && !string.IsNullOrWhiteSpace(m) ? m : ProviderFactory.DefaultModel(kind);
            var budget = false;
            if (keySaved && kind != ProviderKind.Ollama && settings.DailyTokenBudget > 0)
            {
                var (i, o) = store.GetUsageSinceAsync(since, kind.ToString(), CancellationToken.None).GetAwaiter().GetResult();
                budget = i + o >= settings.DailyTokenBudget;
            }
            var (ok, error, errorAt) = health.Last(kind);
            list.Add(new VoxStride.Core.Ux.ProviderState(kind, keySaved, role, model, budget, error, errorAt, ok));
        }
        return list;
    }

    private sealed class BudgetExhaustedProvider(ProviderKind kind) : IReasoningProvider
    {
        public ProviderKind Kind => kind;
        public string Model => "budget";
        public ProviderCapabilities Capabilities => new(false, false, false, 0);
        public IProviderConversation StartConversation(string systemInstruction, IReadOnlyList<ToolDefinition> tools) => new Conv();
        public Task<ProviderCheckResult> CheckAsync(CancellationToken ct) => Task.FromResult(new ProviderCheckResult(false, "Daily budget reached."));
        private sealed class Conv : IProviderConversation
        {
            public void AddUserText(string text) { }
            public void AddToolResults(IReadOnlyList<ToolCallOutput> outputs) { }
            public async IAsyncEnumerable<ProviderEvent> StreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await Task.CompletedTask;
                yield return new ProviderErrorEvent(ProviderErrorKind.BudgetExceeded, "Your daily usage limit for this provider has been reached. Raise it in Settings.");
            }
        }
    }
}

/// <summary>Composition root: wires policy, broker, journal, tools, providers, speech and coordinators.</summary>
public sealed class AppHost : IAsyncDisposable
{
    public AppSettings Settings { get; }
    public SqliteStore Store { get; }
    public StoredStandingRules Rules { get; }
    public CredentialSecretStore Secrets { get; } = new();
    public EventHub Events { get; } = new();
    public WindowsAppCatalog Apps { get; } = new();
    /// <summary>Closing apps and the PC's power (shutdown, restart, sleep, sign out, lock).</summary>
    public WindowsDesktopSession DesktopSession { get; } = new();
    public RunAuthority Authority { get; } = new(TimeProvider.System);
    public ToolRegistry Registry { get; } = new();
    /// <summary>VoxStride's own controls (mic, character) for companion_control; the app attaches itself once its window exists.</summary>
    public CompanionControlSlot SelfControl { get; } = new();
    /// <summary>One set of desktop locks for the whole app: live commands, classic runs and background tasks share it.</summary>
    public VoxStride.Core.Tasks.ResourceLocks DesktopLocks { get; } = new();
    /// <summary>U9: the conversation goes first on the desktop; task steps wait at their next step boundary.</summary>
    public VoxStride.Core.Tasks.ConversationPriority DesktopPriority { get; } = new();
    /// <summary>U9: app-side usage accounting and budget reservations for every provider request (classic, tasks, live).</summary>
    public VoxStride.Core.Usage.UsageLedger Usage { get; private set; } = null!;
    public TaskService Tasks => _taskSystem.Value.Tasks;
    public TaskGrantIssuer TaskGrants => _taskSystem.Value.Grants;
    public TaskRunner TaskRunner => _taskSystem.Value.Runner;
    /// <summary>Background task progress (separate from the conversation's events).</summary>
    public EventHub TaskEvents => _taskSystem.Value.Events;
    /// <summary>The task and workflow system, built on first use (startup).</summary>
    private readonly Lazy<TaskSystemParts> _taskSystem;
    private sealed record TaskSystemParts(TaskService Tasks, TaskGrantIssuer Grants, TaskRunner Runner, EventHub Events, VoxStride.Core.Ux.ActiveSteps ActiveSteps,
        VoxStride.Core.Workflows.WorkflowLibrary Workflows, VoxStride.Core.Workflows.WorkflowScheduler Reminders, TaskToolServices TaskTools,
        VoxStride.Core.Workflows.WorkflowServices WorkflowServices, VoxStride.Core.Routines.RoutineService Routines);

    /// <summary>Paths a task step would write, resolved inside the allowed folders, for the grant's write-root check.</summary>
    private IEnumerable<string> TaskWritePaths(string tool, System.Text.Json.Nodes.JsonObject args) => Scope.PathsIn(tool, args);
    public ToolBroker Broker { get; }
    public ProviderSelector Providers { get; }
    /// <summary>P8: the real outcome of each provider request (for the provider setup status).</summary>
    public VoxStride.Core.Ux.ProviderHealth ProviderHealth { get; } = new();
    /// <summary>P8: which AI providers can be used right now and why not, in plain words (no keys).</summary>
    public string ProviderSetupText()
    {
        try { return VoxStride.Core.Ux.ProviderSetup.Describe(Providers.States(ProviderHealth)); }
        catch (Exception ex) { Log.Warn("ai", "provider setup status unavailable", ex); return "Provider status couldn't be read."; }
    }
    public RunCoordinator Runs { get; }
    public ConversationCoordinator Conversation { get; }
    public SwitchableRecognizer Recognizer { get; }
    private readonly bool _speechEnabled;
    /// <summary>The one owner of the microphone; wake word, dictation and tests all take leases from it.</summary>
    public AudioHub Microphone { get; }
    public NaturalSpeechSynthesizer? Speech { get; }
    public string SpeechEngineLabel { get; private set; } = "off";
    public string MicrophoneLabel { get; private set; } = "none";
    public WindowsWakeWordDetector? Wake { get; private set; }
    public PlaywrightBrowserController Browser { get; }
    private readonly Lazy<PlaywrightWebReader> _reader;
    private readonly SafeHttp _safeHttp;
    public FileToolServices FileServices { get; }
    /// <summary>Folders the general file tools may use (Settings › Permissions).</summary>
    public FileScope Scope { get; }
    /// <summary>The user's blocked apps/sites and screen-capture choice (Settings › Permissions).</summary>
    public UserPermissions Permissions { get; }
    /// <summary>Set when the history database was damaged at startup: where the damaged file was moved (audit F-09).</summary>
    public string? DamagedStoreMovedTo { get; }
    public WindowsUiAutomation UiAutomation { get; }
    /// <summary>The VoxStride extension's fixed id (from the public key in extension/manifest.json).</summary>
    public const string ExtensionId = "ljfgkidknpjooifilobgenemahnnefop";
    public ExtensionBrowser Extension { get; }
    public BrowserBridgeServer Bridge { get; }
    /// <summary>Browser tools' target: the user's browser via the extension when connected, else VoxStride's own window.</summary>
    public WebSession Web { get; }
    /// <summary>UI Automation tools' shared state (recent observations/screenshots).</summary>
    public UiSession Ui { get; }
    public IUserApproval Approvals { get; }
    /// <summary>Approvals for live conversation runs: reversible requests go ahead, irreversible ones ask for a spoken yes.</summary>
    public LiveApproval LiveApprovals { get; }
    /// <summary>Full control (ADR-0015): off at every start; turned on only by the owner after the warning.</summary>
    public VoxStride.Core.Policy.FullControl FullControl { get; }
    /// <summary>U10: approvals waiting for the user (task center list); a pass-through decorator.</summary>
    public VoxStride.Core.Ux.PendingApprovals PendingApprovals { get; }
    /// <summary>U10: background-task steps that are executing right now.</summary>
    public VoxStride.Core.Ux.ActiveSteps ActiveSteps => _taskSystem.Value.ActiveSteps;
    /// <summary>U8: saved workflows and their opt-in reminders.</summary>
    public VoxStride.Core.Workflows.WorkflowLibrary Workflows => _taskSystem.Value.Workflows;
    public VoxStride.Core.Workflows.WorkflowScheduler WorkflowReminders => _taskSystem.Value.Reminders;
    /// <summary>Recurring routines ("clean temporary files every day at 7 PM"): approved once, then run by themselves in the user's own time zone.</summary>
    public VoxStride.Core.Routines.RoutineService Routines => _taskSystem.Value.Routines;
    public CompanionMemory Memory { get; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "memory.json"));

    /// <summary>Where the constructor's time goes (ms per phase, in order), for the smoke test's startup evidence. Measured
    /// from the first field initializer; a handful of Stopwatch reads, no allocation beyond this list.</summary>
    public IReadOnlyList<(string Phase, double Ms)> StartupPhases => _startupPhases;
    private readonly List<(string Phase, double Ms)> _startupPhases = new(16);
    private readonly System.Diagnostics.Stopwatch _startupWatch = System.Diagnostics.Stopwatch.StartNew();
    private double _startupLast;
    private void StartupMark(string phase)
    {
        var now = _startupWatch.Elapsed.TotalMilliseconds;
        _startupPhases.Add((phase, Math.Round(now - _startupLast, 2)));
        _startupLast = now;
    }

    public AppHost(AppSettings settings, IUserApproval approvals, bool enableSpeech)
    {
        StartupMark("fields");
        Settings = settings;
        Approvals = approvals;
        Store = SqliteStore.OpenOrRecover(SqliteStore.DefaultPath(), out var damagedStore);
        Store.RetainTranscripts = settings.RetainTranscripts;
        DamagedStoreMovedTo = damagedStore;
        Rules = new StoredStandingRules(Store);
        StartupMark("store");
        var time = TimeProvider.System;
        var drives = new SystemDriveInfoSource();
        FileServices = new FileToolServices(new WindowsKnownFolders(), new ManifestStore(time), new MoveExecutor(Store, time), new OrganizationPlanner(time), new TempCleaner(time), new WindowsFileRemover(), drives);
        Browser = new PlaywrightBrowserController(channel: Core.Tools.BrowserChoice.Normalize(Settings.PreferredBrowser) ?? Core.Tools.BrowserChoice.Edge);
        var controller = new WindowsAppController();

        Permissions = new UserPermissions(() => settings.BlockedApps, () => settings.BlockedSites, () => settings.ScreenCapture);
        Extension = new ExtensionBrowser([ExtensionId], () => settings.UseMyBrowser);
        Bridge = new BrowserBridgeServer(Extension);
        var elementScopes = new ElementScopes();   // U3: conversation and each task attempt observe screens and pages separately
        Web = new WebSession(Browser, () => Extension, Permissions) { Scopes = elementScopes };
        UiAutomation = new WindowsUiAutomation();
        Ui = new UiSession(UiAutomation, Permissions) { Scopes = elementScopes };
        var workspaces = new JsonFileWorkspaceStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "workspaces.json"));
        StartupMark("services");
        Scope = new FileScope(new WindowsKnownFolders(), () => settings.AllowedFolders,
            () => settings.DisabledKnownFolders.Select(n => Enum.TryParse<KnownFolder>(n, true, out var k) ? (KnownFolder?)k : null).OfType<KnownFolder>().ToList());
        Registry
            .Add(new ListFilesTool(Scope)).Add(new SearchFilesTool(Scope)).Add(new CreateFolderTool(Scope, Store))
            .Add(new MoveFilesTool(Scope, FileServices)).Add(new RenameFileTool(Scope, FileServices)).Add(new CopyFilesTool(Scope)).Add(new RecycleFilesTool(Scope, new WindowsFileRemover()))
            .Add(new GetFreeSpaceTool(drives)).Add(new ListDrivesTool(drives))
            .Add(new PreviewOrganizationTool(FileServices)).Add(new ApplyOrganizationTool(FileServices)).Add(new UndoOrganizationTool(FileServices))
            .Add(new PreviewTempCleanupTool(FileServices)).Add(new ApplyTempCleanupTool(FileServices))
            .Add(new LaunchAppTool(Apps, controller, Permissions)).Add(new ListAppsTool(Apps))
            .Add(new CloseAppTool(DesktopSession, Permissions)).Add(new CloseAllAppsTool(DesktopSession)).Add(new SystemPowerTool(DesktopSession))
            .Add(new EditorWriteTool(new WindowsEditorAdapter(Apps), Apps));
        StartupMark("tools-files-apps");
        Registry
            .Add(new ListWindowsTool(Ui)).Add(new FocusWindowTool(Ui)).Add(new ObserveUiTool(Ui)).Add(new InvokeUiTool(Ui))
            .Add(new SetValueUiTool(Ui)).Add(new TypeTextUiTool(Ui)).Add(new DictationTypeTool(Ui)).Add(new CompanionControlTool(SelfControl)).Add(new CaptureWindowTool(Ui)).Add(new ClickUiTool(Ui)).Add(new DragPathUiTool(Ui))
            // U3 generic operator: scroll, state, options, key chords, drag, window arrangement and workspaces
            .Add(new ScrollUiTool(Ui)).Add(new SetStateUiTool(Ui)).Add(new SelectOptionUiTool(Ui)).Add(new PressKeysUiTool(Ui)).Add(new DragUiTool(Ui))
            .Add(new ArrangeWindowsTool(Ui)).Add(new SaveWorkspaceTool(Ui, workspaces, Apps)).Add(new RestoreWorkspaceTool(Ui, workspaces, Apps, controller)).Add(new ListWorkspacesTool(workspaces));
        StartupMark("tools-ui");
        Registry
            .Add(new WebObserveTool(Web)).Add(new WebSearchTool(Web)).Add(new WebClickTool(Web)).Add(new WebFillTool(Web)).Add(new WebBackTool(Web))
            .Add(new BrowserOpenUrlTool(Browser, Permissions, Web)).Add(new YouTubePlayTool(Browser)).Add(new ChatGptDraftTool(Browser));
        StartupMark("tools-web-browser");
        var wallpaper = new VoxStride.Windows.WindowsDesktopWallpaper();
        Registry
            .Add(new CreateDocumentTool(Scope, new ShellFileOpener(Scope))).Add(new OpenFileTool(Scope, new ShellFileOpener(Scope), UiAutomation, Apps)).Add(new ScreenLookTool(UiAutomation, () => Permissions))
            // P2 (2026-12-04): the wallpaper through Windows' IDesktopWallpaper, read back to verify, previous kept for undo
            .Add(new SetWallpaperTool(Scope, wallpaper)).Add(new GetWallpaperTool(wallpaper))
            // §9 (2026-12-04): a file another app saved (Paint "Save as PNG") is confirmed from its own bytes
            .Add(new SavedFileCheckTool(Scope));
        StartupMark("tools-documents-screen");
        Registry
            // U8 memory: changes only from the user's words in a conversation turn (the conversation authority), never from tasks
            .Add(new RememberTool(Memory, Authority)).Add(new ForgetTool(Memory, Authority)).Add(new CorrectMemoryTool(Memory, Authority))
            .Add(new RecallMemoryTool(Memory, Authority)).Add(new MemorySettingsTool(Memory, Authority)).Add(new ExportMemoryTool(Memory, Scope, Authority, time));
        StartupMark("tools-memory");
        // U4: private reader for research (isolated headless Edge), draft forms, approved downloads, mail/calendar hand-off
        // Startup (handoff item 2): built on first use as a deferred group (same names and order).
        _safeHttp = new SafeHttp(Permissions);   // its connection is itself made on first request
        _reader = new Lazy<PlaywrightWebReader>(() => new PlaywrightWebReader(new HttpWebReader(_safeHttp)), LazyThreadSafetyMode.ExecutionAndPublication);
        Registry.AddDeferred(DeferredToolGroups.WebTools, () => DeferredToolGroups.Web(() => new WebResearchService(_reader.Value, Permissions, time), Web,
            () => new HttpWebDownloader(_safeHttp), Permissions, Scope, new ShellHandoff(Scope), time));
        StartupMark("web");
        // U5 documents: read/compare (bounded, untrusted content), workbook edits with an app-owned backup folder for undo
        var documentBackups = new VoxStride.Core.Documents.DocumentBackups(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "document-backups"), time);
        Registry.Add(new ReadDocumentTool(Scope, ocr: new OcrComponent())).Add(new CompareDocumentsTool(Scope)).Add(new EditWorkbookTool(Scope, documentBackups)).Add(new UndoDocumentEditTool(Scope, documentBackups));
        StartupMark("documents");
        // U6: PC diagnosis (read-only, runs only when asked), Recycle-Bin-only cleanup and user hand-offs (Settings, uninstallers)
        // Final-perf: the PC, package and code/creative families are built on first use (deferred groups, same names and
        // order); the matched startup series attributed ~5-9 ms of this constructor to building them on every start.
        var pc = new Lazy<PcServices>(() =>
        {
            var pcRegistry = new ReadOnlyRegistry();
            return new PcServices(new WindowsPerformanceSource(), new WindowsStartupInventory(pcRegistry), new WindowsInstalledAppInventory(pcRegistry), new WindowsNetworkProbe(),
                new WindowsPowerStatusSource(), new WindowsRecycleBinInfo(), new WindowsSettingsLauncher(), new WindowsUninstallLauncher(), drives, time)
            { Uninstall = WindowsUninstallEnvironment.Create(), MsiProductName = WindowsUninstallEnvironment.MsiProductName };
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        Registry.AddDeferred(DeferredToolGroups.PcTools, () => DeferredToolGroups.Pc(() => pc.Value, Scope, new WindowsKnownFolders(), new WindowsFileRemover(), time));
        StartupMark("pc");
        // G-2 (U11-D): install/update free apps through the Microsoft-signed winget only, fixed argument templates, exact approval
        Registry.AddDeferred(DeferredToolGroups.PackageTools, () => DeferredToolGroups.Packages(() => new PackageServices(new WindowsWingetHost(), pc.Value.Apps, time)
        { StoreApp = new WindowsStoreLauncher(), StoreHandoffEnabled = () => settings.EnableStoreHandoff, Store = new JsonPackageAttemptStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "package-attempts.json")) }));

        StartupMark("packages");
        // U7: code workspaces (read, propose/apply/undo patches with app-owned backups), build checks only through an isolated
        // runner (none is available yet: builds are handed to the user), creative files, labelled maps (B16), PDF combine (B31)
        var vxData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride");
        Registry.AddDeferred(DeferredToolGroups.CodeTools, () => DeferredToolGroups.Code(() => new CodeServices(Scope, new VoxStride.Core.Developer.PatchProposals(time),
            new VoxStride.Core.Developer.PatchBackups(Path.Combine(vxData, "patch-backups"), time), new VoxStride.Core.Developer.UnavailableBuildRunner(), time, Path.Combine(vxData, "build-sandbox")), Scope));
        // the bundled SDK template capability (registered by the capability host, eager)
        new VoxStride.Core.Sdk.CapabilityHost(Registry, Scope).Register(new TemplateCapability());

        StartupMark("code-sdk");
        PendingApprovals = new VoxStride.Core.Ux.PendingApprovals(approvals, time);   // U10: records what waits (never answers)
        LiveApprovals = new LiveApproval(PendingApprovals, time);
        // the conversation waits at most 3 s for the desktop (a background task may be typing); then it says so instead of stalling
        // U11-A F-2: classic runs get careful mode too (a change after reading untrusted content is confirmed with a card)
        var classicCareful = new ConversationCarefulMode(Authority, time);
        var carefulExempt = new VoxStride.Core.Policy.CarefulExemptions(Authority,
            async (id, ct) => await Ui.Ui.GetWindowAsync(id, ct).ConfigureAwait(false) is { } w ? (w.ProcessName, w.Title) : ((string, string)?)null, time);
        Broker = new ToolBroker(Registry, Authority, Store, LiveApprovals, Rules, Events, time)
        { Locks = DesktopLocks, LockWaitTimeout = TimeSpan.FromSeconds(3), Priority = DesktopPriority, RequireConfirmation = classicCareful.RequiresConfirmation,
          // owner decision 2026-12-15: careful mode asks only for harmful kinds of change (CarefulPolicy); tasks still ask for all
          CarefulExempt = carefulExempt.IsHarmlessAsync,
          AppGrants = new AppStepGrants(time) };   // §9/§10: the user's explicit "allow more in this app" (conversation only, never tasks)
        Broker.Completed += classicCareful.OnStepCompleted;
        Broker.Completed += carefulExempt.OnStepCompleted;   // apps the user had opened or focused by name
        FullControl = new VoxStride.Core.Policy.FullControl(time, Path.Combine(vxData, "full-control-log.jsonl"));
        LiveApprovals.FullControl = FullControl;
        LiveApprovals.WordsOf = id => Authority.CommandOf(id)?.FinalizedTranscript;
        // every change made while Full control is on goes to its log, with the words that asked for it and the result
        Broker.Completed += (auth, req, res, mutates) =>
        {
            if (!mutates || !FullControl.IsOn) return;
            FullControl.Record(VoxStride.Core.Ux.ToolLabels.Describe(req.ToolName), Authority.CommandOf(auth.RunId)?.FinalizedTranscript ?? "",
                res.Outcome + (res.Verified ? " (verified)" : "") + (res.Message is { Length: > 0 } m ? ": " + m : ""));
        };
        Usage = new VoxStride.Core.Usage.UsageLedger(time, () => new VoxStride.Core.Usage.BudgetLimits(settings.DailyTokenBudget, settings.MaxTokensPerRun), null,
            (provider, since) => { var (i, o) = Store.GetUsageSinceAsync(since, provider, CancellationToken.None).GetAwaiter().GetResult(); return i + o; });
        StartupMark("broker-usage");
        var toolSelection = new ToolSelector();
        StartupMark("tool-selector");
        Providers = new ProviderSelector(settings, Secrets, Store);

        StartupMark("providers");
        if (enableSpeech)
        {
            try
            {
                var local = new WindowsSpeechSynthesizer(settings.Voice, settings.VoiceRate) { Enabled = settings.SpeakResults, CuesEnabled = settings.AudioCues };
                Speech = new NaturalSpeechSynthesizer(local, CreateCloudVoice());
            }
            catch (Exception) { Speech = null; } // no audio output device; text feedback still works
        }

        Runs = new RunCoordinator(new IntentRouter(Apps), Registry, Broker, Authority, Providers, Events, Speech, Store,
            new RunOptions { UserBrowserConnected = () => Web.UserBrowserAvailable, MaxSteps = settings.MaxSteps, MaxDuration = TimeSpan.FromSeconds(settings.MaxRunSeconds), MaxTokensPerRun = settings.MaxTokensPerRun, SpeakResults = settings.SpeakResults,
                ToolSelection = toolSelection, Usage = Usage, UsageSession = "classic", ProviderHealth = ProviderHealth,
                Persona = () => ActiveCharacter.Persona(Settings) is not null ? Settings.CompanionPersonality ?? ActiveCharacter.Personality(Settings) : null, OpenTask = () => Tasks?.All().Any(t => t.State is TaskState.Running or TaskState.Queued or TaskState.Paused or TaskState.NeedsAttention) == true }, time);

        StartupMark("runs");
        // Background tasks (U2): their own non-exclusive authority (a new conversation turn never revokes a task), a broker
        // gated by each task's grant, the same registry, journal, approvals and desktop locks, and a planner per attempt
        // that never speaks (the voice stays with the conversation). Startup (handoff item 2): the task and workflow system
        // is built on first use (task recovery in StartAsync, the task center, a task/workflow tool or local route); the
        // matched series attributed ~5.8 ms of this constructor to building it. Tool names and order are unchanged.
        var undoLedger = new VoxStride.Core.Routing.UndoLedger(time);
        _taskSystem = new Lazy<TaskSystemParts>(() => BuildTaskSystem(settings, time, toolSelection, elementScopes, undoLedger), LazyThreadSafetyMode.ExecutionAndPublication);
        Registry.AddDeferred(DeferredToolGroups.TaskTools, () => DeferredToolGroups.Tasks(() => _taskSystem.Value.TaskTools));
        Registry.AddDeferred(DeferredToolGroups.WorkflowTools, () => DeferredToolGroups.Workflows(() => _taskSystem.Value.WorkflowServices));
        StartupMark("tasks-workflows");
        // U11-D: the conversation's local routes (task status/control, saved workflows by name, scoped undo); no new tool
        Broker.Completed += undoLedger.OnStepCompleted;
        Runs.Local = new VoxStride.Core.Routing.LocalRoutes(new VoxStride.Core.Routing.CoreLocalRouteSources(() => Tasks, () => Workflows, Scope, time), undoLedger);
        Broker.Completed += Runs.Local.OnStepCompleted;               // the task list read out = the order "the second task" counts in

        StartupMark("local-routes");
        var control = new ControlPhraseDetector(new ControlPhraseOptions { AllowPlainProceed = settings.AllowPlainProceed });
        Microphone = new AudioHub(() => OpenMicrophone(Settings.MicrophoneName), m => Log.Info("mic", m));
        var label = "off";
        _speechEnabled = enableSpeech;
        Recognizer = new SwitchableRecognizer(enableSpeech ? CreateRecognizer(Microphone, out label) : new NullRecognizer(),
            r => r is CloudSpeechRecognizer ? TimeSpan.FromSeconds(8) : TimeSpan.FromMilliseconds(1500));
        SpeechEngineLabel = label;
        Recognizer.Hint += hint => Events.Publish(Guid.Empty, AgentState.Listening, "speech-hint", hint + ".", canCancel: true);
        Recognizer.Switched += name => Log.Info("speech", $"speech engine switched to {name}");
        Conversation = new ConversationCoordinator(Recognizer, Speech, Runs, control, new CoordinatorOptions
        {
            InactivityReminder = TimeSpan.FromSeconds(settings.InactivityReminderSeconds),
            InactivityDiscard = TimeSpan.FromSeconds(settings.InactivityDiscardSeconds),
            Language = settings.SpeechCulture,
            FinalizeFlushTimeout = TimeSpan.FromSeconds(8), // capped per engine by the switchable recognizer
            SelectedProvider = () => settings.ActiveProvider?.ToString(),
            NaturalTurnPause = settings.NaturalMode ? TimeSpan.FromSeconds(Math.Clamp(settings.NaturalPauseSeconds, 0.8, 5)) : null,
        }, time);
        StartupMark("speech-conversation");
    }

    private TaskSystemParts BuildTaskSystem(AppSettings settings, TimeProvider time, ToolSelector toolSelection, ElementScopes elementScopes, VoxStride.Core.Routing.UndoLedger undoLedger)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var taskAuthority = new RunAuthority(time) { Exclusive = false };
        var grants = new TaskGrantIssuer(time);
        var tasks = new TaskService(new JsonFileTaskStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "tasks.json")), grants, time);
        TaskRunner? runner = null;
        // task progress goes to its own event hub (logged), not the conversation's: no Cancel button that cancels nothing and
        // no task replies shown as conversation replies; the user asks for status or sees the task list
        var taskEvents = new EventHub();
        var taskBroker = new ToolBroker(Registry, taskAuthority, Store, LiveApprovals, Rules, taskEvents, time)
        {
            Locks = DesktopLocks,
            Priority = DesktopPriority, YieldToConversation = true,
            Gate = (a, t, args, m) => runner!.Gate(a, t, args, m, TaskWritePaths),
            RequireConfirmation = (a, t, m) => runner!.RequiresConfirmation(a, t, m),
            ApprovalTitlePrefix = "Background task: ",
        };
        var taskOptions = new RunOptions { MaxSteps = Math.Max(settings.MaxSteps, 40), MaxDuration = TimeSpan.FromMinutes(30), MaxTokensPerRun = settings.MaxTokensPerRun, SpeakResults = false,
            ToolSelection = toolSelection, ToolFilter = t => !VoxStride.Core.Tasks.TaskRunner.NeverInTasks(t), Usage = Usage, UsageSession = "task", ProviderHealth = ProviderHealth, UsageOwner = c => runner?.TaskOfCommand(c.CommandId) is { } id ? "task:" + id.ToString("N") : null };
        // U8: saved workflows replay as ordinary tasks through the same task broker, without the AI
        var workflows = new VoxStride.Core.Workflows.WorkflowLibrary(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "workflows.json"), time);
        var workflowEngine = new VoxStride.Core.Workflows.WorkflowEngine(workflows, Registry, taskAuthority, () => taskBroker);
        var workflowRecorder = new VoxStride.Core.Workflows.WorkflowRecorder(time);
        runner = new TaskRunner(tasks, taskAuthority,
            new RunCoordinatorTaskPlanner(() => new RunCoordinator(new IntentRouter(Apps), Registry, taskBroker, taskAuthority, Providers, taskEvents, null, Store, taskOptions, time)), time)
        { PlannerFor = workflowEngine.PlannerFor };
        taskBroker.Completed += runner.OnStepCompleted;
        // U10: "working" in the task center and on the companion comes only from steps the task broker really runs
        var activeSteps = new VoxStride.Core.Ux.ActiveSteps(time);
        taskBroker.Started += (a, r, claims) => { if (runner.TaskIdOf(a) is { } id) activeSteps.Begin(id, r.StepId, r.ToolName, claims); };
        taskBroker.Completed += (a, r, _, _) => { if (runner.TaskIdOf(a) is { } id) activeSteps.End(id, r.StepId, r.ToolName); };
        tasks.Changed += t => { if (t.State != TaskState.Running) activeSteps.Clear(t.Id); };
        taskBroker.Completed += workflowRecorder.Listener(runner.TaskIdOf);
        runner.IsolateElementSessions(elementScopes, Authority);
        runner.AttemptEnded += scope => { Ui.EndScope(scope); Web.EndScope(scope); };
        var taskTools = new TaskToolServices(tasks, grants, runner, Authority, () => Scope.Roots, f => Scope.TryResolve(f, out var p, out _) ? p : null);
        var reminders = new VoxStride.Core.Workflows.WorkflowScheduler(workflows, time);
        reminders.Notice += n => Events.Publish(Guid.Empty, AgentState.Standby, "reminder", n.Text, canCancel: false);   // a notice only; never runs anything
        var workflowServices = new VoxStride.Core.Workflows.WorkflowServices(workflows, workflowEngine, workflowRecorder, reminders, taskTools, Registry, Scope, time);
        // Routines: their own broker and authority (like tasks), so a routine never revokes or is revoked by a conversation turn. The one
        // approval the user gave when creating a routine answers exactly that operation; any other question still goes to the user.
        var routineAuthority = new RunAuthority(time) { Exclusive = false };
        var routineApprovals = new VoxStride.Core.Routines.RoutineApprovals(LiveApprovals, time);
        var routineBroker = new ToolBroker(Registry, routineAuthority, Store, routineApprovals, Rules, new EventHub(), time)
        {
            Locks = DesktopLocks, Priority = DesktopPriority, YieldToConversation = true,
            ApprovalTitlePrefix = "Scheduled routine: ",
        };
        var routineRunner = new VoxStride.Core.Routines.RoutineRunner(routineBroker, routineAuthority, routineApprovals, (r, env, ct) =>
        {
            var task = tasks.Accept(env);
            var granted = (r.Tools ?? []).Where(t => !VoxStride.Core.Tasks.TaskRunner.NeverInTasks(t)).ToList();
            var roots = r.Folders is { Count: > 0 } f ? f : Scope.Roots;
            tasks.Authorize(task.Id, grants.Issue(env, task.Id, granted, roots, TaskToolServices.GrantLifetime));
            return Task.FromResult($"Started it as a background task ({TaskToolServices.ShortId(task)}).");
        }, time);
        var routines = new VoxStride.Core.Routines.RoutineService(
            new VoxStride.Core.Routines.JsonRoutineStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "routines.json")),
            time, () => TimeZoneInfo.Local, routineRunner.RunAsync);
        routines.Finished += (r, res) => Events.Publish(Guid.Empty, AgentState.Standby, "reminder", (res.Ok ? "" : "Couldn't finish: ") + r.Title + ". " + res.Summary, canCancel: false);
        taskTools.Routines = new VoxStride.Core.Routines.RoutineToolServices(routines, Authority, () => Scope.Roots);
        taskBroker.Completed += undoLedger.OnTaskStepCompleted;      // a newer task change is never skipped over by "undo that"
        Log.Info("startup", $"task and workflow system built on first use in {sw.Elapsed.TotalMilliseconds:0.0} ms");
        return new TaskSystemParts(tasks, grants, runner, taskEvents, activeSteps, workflows, reminders, taskTools, workflowServices, routines);
    }

    /// <summary>Opens the chosen microphone, falling back to the Windows default if it's no longer connected.</summary>
    private static WaveInRecorder OpenMicrophone(string? name)
    {
        var id = WaveInRecorder.ResolveDevice(name);
        if (id < 0 && !string.IsNullOrWhiteSpace(name)) Log.Warn("mic", $"saved microphone \"{name}\" is not connected; using the Windows default");
        return new WaveInRecorder(id);
    }

    public static readonly string[] ControlPhrases = ["VoxStride execute", "VoxStride proceed", "assistant proceed", "execute now", "cancel", "never mind", "scratch that", "undo last sentence", "stop listening"];

    /// <summary>The cloud transcriber the settings allow, or null (needs explicit consent and an OpenAI or Gemini key).</summary>
    private ITranscriber? CloudTranscriber()
    {
        if (!Settings.CloudSpeechConsent || Settings.SpeechEngine == SpeechEngine.Windows) return null;
        var openAiKey = Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI));
        var geminiKey = Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini));
        var geminiModel = Settings.Models.GetValueOrDefault(ProviderKind.Gemini, ProviderFactory.DefaultModel(ProviderKind.Gemini));
        return Settings.SpeechEngine switch
        {
            SpeechEngine.OpenAI when !string.IsNullOrEmpty(openAiKey) => new OpenAITranscriber(openAiKey),
            SpeechEngine.Gemini when !string.IsNullOrEmpty(geminiKey) => new GeminiTranscriber(geminiKey, geminiModel),
            SpeechEngine.Auto or SpeechEngine.OpenAI or SpeechEngine.Gemini when !string.IsNullOrEmpty(openAiKey) => new OpenAITranscriber(openAiKey),
            SpeechEngine.Auto or SpeechEngine.OpenAI or SpeechEngine.Gemini when !string.IsNullOrEmpty(geminiKey) => new GeminiTranscriber(geminiKey, geminiModel),
            _ => null,
        };
    }

    /// <summary>True when only the basic offline engine is available (no cloud key/consent).</summary>
    public bool UsingBasicEngine => Recognizer.Current is WindowsSpeechRecognizer;

    /// <summary>
    /// Builds the speech recognizer on the given microphone: cloud speech (accurate with accents) when allowed,
    /// otherwise the offline Windows engine. Used for both live listening and the speech test, so the test
    /// exercises exactly the same pipeline.
    /// </summary>
    private ISpeechRecognizer CreateRecognizer(AudioHub microphone, out string label)
    {
        if (CloudTranscriber() is { } cloud)
        {
            label = cloud.Name;
            return new CloudSpeechRecognizer(cloud, microphone, Settings.MicSensitivity);
        }
        label = "Windows offline (" + (SpeechEnvironment.PickRecognizer(Settings.SpeechCulture)?.Culture.Name ?? Settings.SpeechCulture) + ")";
        return new WindowsSpeechRecognizer(Settings.SpeechCulture, ControlPhrases, microphone);
    }

    /// <summary>
    /// Re-picks the speech engine after a key or voice setting changed (e.g. a Gemini key was saved), without a
    /// restart. If an instruction is being dictated, the new engine takes over when that listening session ends.
    /// </summary>
    public async Task RefreshSpeechEngineAsync(bool force = false)
    {
        if (!_speechEnabled) return;
        var next = CreateRecognizer(Microphone, out var label);
        if (!force && label == SpeechEngineLabel) { await next.DisposeAsync(); return; }
        Log.Info("speech", $"speech engine change requested: {SpeechEngineLabel} -> {label}");
        SpeechEngineLabel = label;
        await Recognizer.ReplaceAsync(next);
    }

    /// <summary>The real-time voice service live conversation uses (see <see cref="VoxStride.Core.Ux.LivePrivacy.Choose"/>):
    /// Gemini Live whenever a Gemini key is saved and the setting is "auto" (unchanged behaviour), OpenAI Realtime when
    /// chosen or when only an OpenAI key is saved.</summary>
    public VoxStride.Core.Ux.LiveService LiveService => VoxStride.Core.Ux.LivePrivacy.Choose(Settings.LiveProvider,
        Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini)) is { Length: > 0 },
        Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI)) is { Length: > 0 });

    /// <summary>True when a real-time conversation is possible (a Gemini or OpenAI key is saved).</summary>
    public bool CanTalkLive => LiveService != VoxStride.Core.Ux.LiveService.None;

    /// <summary>Usage records for live conversation, per service ("GeminiLive" as before; "OpenAILive").</summary>
    public string LiveUsageName => LiveService == VoxStride.Core.Ux.LiveService.OpenAI ? "OpenAILive" : "GeminiLive";
    public static readonly string[] LiveUsageNames = ["GeminiLive", "OpenAILive"];
    /// <summary>Short name of the live service for messages ("Gemini", "OpenAI").</summary>
    public string LiveServiceLabel => LiveService == VoxStride.Core.Ux.LiveService.OpenAI ? "OpenAI" : "Gemini";

    /// <summary>
    /// Builds the real-time companion (Gemini Live). Each call creates a fresh companion with the current settings,
    /// key and memory; the caller owns and disposes it.
    /// </summary>
    public LiveCompanion? CreateCompanion()
    {
        if (LiveService == VoxStride.Core.Ux.LiveService.OpenAI) return CreateOpenAICompanion();
        var key = Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini));
        if (string.IsNullOrEmpty(key)) { Log.Info("live", "no Gemini key: live conversation unavailable"); return null; }
        ILiveAudioOut speaker;
        try { speaker = new WaveOutStream(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Log.Error("live", "no speaker output", ex); return null; }
        var options = new LiveOptions
        {
            ProviderHealth = ProviderHealth,   // P8: the live connection's real outcomes count for Gemini's status
            // Live talks with a Gemini voice: an OpenAI voice choice maps to a Gemini voice of the same gender
            Voice = GeminiVoice.Voices.Contains(Settings.CloudVoiceName) ? Settings.CloudVoiceName
                : VoiceGenders.Matching(null, GeminiVoice.Voices, VoiceGenders.Of(Settings.CloudVoiceName)) ?? GeminiVoice.DefaultVoice,
            HalfDuplex = Settings.LiveUsingSpeakers,
            UserName = Settings.UserName,
            AssistantName = ActiveCharacter.Name(Settings),   // an imported Interactive 3D character talks under the name the user gave it
            Personality = Settings.CompanionPersonality ?? ActiveCharacter.Personality(Settings),
            VoiceDelivery = ActiveCharacter.Delivery(Settings, "live"),           // Gemini Live: delivery is steered by the instructions
            CharacterMoves = Settings.CharacterMode == "interactive",
            Memory = Memory.AsPrompt,
            ScreenForComments = Settings.LiveScreenComments && Settings.ScreenCapture == Core.Policy.ScreenCapturePolicy.WhenNeeded
                ? async ct => await UiAutomation.CaptureScreenAsync(ct) is { } shot ? (shot.Image, shot.MimeType) : null
                : null,
            ScreenCommentInterval = TimeSpan.FromSeconds(Math.Clamp(Settings.LiveScreenCommentSeconds, 30, 900)),
            // U10 privacy: not one microphone frame goes to Gemini without the user's separate live-audio consent
            MayStreamAudio = () => VoxStride.Core.Ux.LivePrivacy.MayStream(Settings.LiveAudioConsentVersion),
        };
        Log.Info("live", $"companion configured voice={options.Voice} halfDuplex={options.HalfDuplex} tools={Registry.Definitions.Count} memoryFacts={Memory.All().Count}");
        return new LiveCompanion(() => new GeminiLiveTransport(key), Microphone, speaker, Registry, Broker, Authority, LiveApprovals, Speech, options, TimeProvider.System)
        { UserBrowserConnected = () => Web.UserBrowserAvailable };
    }

    /// <summary>
    /// The same companion over OpenAI Realtime (owner request 2026-12-05): identical tools, approvals, careful mode,
    /// memory, persona and audio path; only the connection, the voice list, the consent and the usage name differ.
    /// The Gemini path above is unchanged.
    /// </summary>
    private LiveCompanion? CreateOpenAICompanion()
    {
        var key = Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI));
        if (string.IsNullOrEmpty(key)) { Log.Info("live", "no OpenAI key: OpenAI live conversation unavailable"); return null; }
        ILiveAudioOut speaker;
        try { speaker = new WaveOutStream(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Log.Error("live", "no speaker output", ex); return null; }
        var options = new LiveOptions
        {
            ProviderHealth = ProviderHealth,
            HealthProvider = ProviderKind.OpenAI,
            // OpenAI's realtime voices are the same names as its text-to-speech voices; a Gemini voice choice maps to an
            // OpenAI voice of the same gender
            Voice = OpenAIVoice.Voices.Contains(Settings.CloudVoiceName) ? Settings.CloudVoiceName
                : VoiceGenders.Matching(null, OpenAIVoice.Voices, VoiceGenders.Of(Settings.CloudVoiceName)) ?? OpenAIRealtimeCodec.DefaultVoice,
            WebSearch = false,   // no built-in web search in OpenAI Realtime: VoxStride's own browser tools still work
            HalfDuplex = Settings.LiveUsingSpeakers,
            UserName = Settings.UserName,
            AssistantName = ActiveCharacter.Name(Settings),
            Personality = Settings.CompanionPersonality ?? ActiveCharacter.Personality(Settings),
            VoiceDelivery = ActiveCharacter.Delivery(Settings, "live"),
            CharacterMoves = Settings.CharacterMode == "interactive",
            Memory = Memory.AsPrompt,
            ScreenForComments = Settings.LiveScreenComments && Settings.ScreenCapture == Core.Policy.ScreenCapturePolicy.WhenNeeded
                ? async ct => await UiAutomation.CaptureScreenAsync(ct) is { } shot ? (shot.Image, shot.MimeType) : null
                : null,
            ScreenCommentInterval = TimeSpan.FromSeconds(Math.Clamp(Settings.LiveScreenCommentSeconds, 30, 900)),
            // not one microphone frame goes to OpenAI without the user's separate OpenAI live-audio consent
            MayStreamAudio = () => VoxStride.Core.Ux.LivePrivacy.MayStream(VoxStride.Core.Ux.LiveService.OpenAI, Settings.LiveAudioConsentVersionOpenAI),
        };
        Log.Info("live", $"companion configured (OpenAI Realtime) voice={options.Voice} halfDuplex={options.HalfDuplex} tools={Registry.Definitions.Count} memoryFacts={Memory.All().Count}");
        return new LiveCompanion(() => new OpenAIRealtimeTransport(key), Microphone, speaker, Registry, Broker, Authority, LiveApprovals, Speech, options, TimeProvider.System)
        { UserBrowserConnected = () => Web.UserBrowserAvailable };
    }

    public sealed record SpeechTestResult(string Engine, string Device, long Buffers, double Peak, string Heard, IReadOnlyList<string> Problems);

    /// <summary>
    /// End-to-end check: listens on the given microphone with the real recognizer for a few seconds and returns the
    /// words it understood, plus what the microphone delivered. Only runs while no instruction is in progress.
    /// </summary>
    public async Task<SpeechTestResult> TestSpeechAsync(string? microphoneName, TimeSpan duration, Action<double> level, Action<string> heard, CancellationToken ct)
    {
        if (!_conversationIdle) throw new InvalidOperationException("Finish or cancel the current instruction first.");
        await StopWakeAsync();
        var problems = new List<string>();
        var text = new System.Text.StringBuilder();
        try
        {
            using var hub = new AudioHub(() => OpenMicrophone(microphoneName), m => Log.Info("mic", "[test] " + m));
            hub.Level += level;
            using var meter = hub.Acquire("speech-test");
            var rec = CreateRecognizer(hub, out var engine);
            rec.Error += problems.Add;
            if (rec is ISpeechDiagnostics d) d.Hint += problems.Add;
            rec.Transcript += e =>
            {
                if (!e.IsFinal || string.IsNullOrWhiteSpace(e.Text)) return;
                lock (text) { text.Append(text.Length > 0 ? " " : "").Append(e.Text.Trim()); heard(text.ToString()); }
            };
            try
            {
                await rec.StartAsync(Guid.NewGuid(), ct);
                await Task.Delay(duration, ct);
                await rec.StopAsync(rec is CloudSpeechRecognizer ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(2), ct);
            }
            finally { await rec.DisposeAsync(); }
            string result;
            lock (text) result = text.ToString();
            Log.Info("speech", $"speech test engine={engine} device=\"{meter.DeviceLabel}\" buffers={meter.Buffers} peak={meter.Peak:0} words={result.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length} problems={problems.Count} heard={Log.Text(result)}" + (problems.Count > 0 ? " lastProblem=" + problems[^1] : ""));
            return new SpeechTestResult(engine, meter.DeviceLabel, meter.Buffers, meter.Peak, result, problems);
        }
        finally { _ = StartWakeAsync(); }
    }

    /// <summary>Setup check: listens for "Hey VoxStride" for a few seconds on the chosen microphone; returns whether it was heard.</summary>
    public async Task<bool> TestWakeAsync(TimeSpan timeout, CancellationToken ct)
    {
        await StopWakeAsync();
        var heard = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var w = new WindowsWakeWordDetector(Settings.SpeechCulture, Microphone);
        w.WakeDetected += _ => heard.TrySetResult(true);
        try
        {
            await w.StartAsync(ct);
            var done = await Task.WhenAny(heard.Task, Task.Delay(timeout, ct));
            var ok = done == heard.Task;
            Log.Info("wake", $"wake test {(ok ? "heard the wake phrase" : "timed out")}");
            return ok;
        }
        finally
        {
            await w.StopAsync();
            await w.DisposeAsync();
            if (_conversationIdle) _ = StartWakeAsync();
        }
    }

    /// <summary>Applies a newly chosen microphone without a restart.</summary>
    public void MicrophoneChanged()
    {
        Log.Info("mic", $"microphone selected \"{Settings.MicrophoneName ?? "Windows default"}\" (device open={Microphone.IsOpen}, leases={Microphone.LeaseCount})");
        MicrophoneLabel = WaveInRecorder.DescribeDevice(WaveInRecorder.ResolveDevice(Settings.MicrophoneName));
        try { Microphone.Reopen(); } catch (Exception ex) { Log.Error("mic", "re-opening the microphone failed", ex); }
    }

    private ICloudVoice? CreateCloudVoice() => Settings.NaturalVoice ? CreateCloudVoice(Settings.CloudVoiceName) : null;

    private ICloudVoice? CreateCloudVoice(string voiceName) => CloudVoiceFor(voiceName, quiet: false)?.Voice;

    /// <summary>The natural voice for <paramref name="voiceName"/>, which service makes it and the speaking style it uses
    /// (the style is part of a saved sample's identity). Null without a key for it.</summary>
    private (ICloudVoice Voice, string Provider, string? Delivery)? CloudVoiceFor(string voiceName, bool quiet)
    {
        var openAi = Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI));
        var gemini = Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini));
        var useGemini = !string.IsNullOrEmpty(gemini) && (string.IsNullOrEmpty(openAi) || !OpenAIVoice.Voices.Contains(voiceName));
        if (useGemini)
        {
            if (!quiet) Log.Info("tts", $"natural voice: Gemini \"{GeminiVoice.NormalizeVoice(voiceName)}\"");
            var d = ActiveCharacter.Delivery(Settings, "gemini");
            return (new GeminiVoice(gemini!, voiceName, delivery: d), "gemini", d);
        }
        if (!string.IsNullOrEmpty(openAi))
        {
            if (!quiet) Log.Info("tts", $"natural voice: OpenAI \"{voiceName}\"");
            var d = ActiveCharacter.Delivery(Settings, "openai");
            return (new OpenAIVoice(openAi, voiceName, delivery: d), "openai", d);
        }
        if (!quiet) Log.Info("tts", "natural voice needs an OpenAI or Gemini key; using the Windows voice");
        return null;
    }

    public void RefreshVoice() { if (Speech is not null) Speech.Cloud = CreateCloudVoice(); }

    /// <summary>Saved voice samples (owner request 2026-12-05: picking a voice must play at once).</summary>
    public VoiceSampleCache VoiceSamples { get; } = new(Path.Combine(AppSettings.Folder, "voice-samples"));

    public enum PreviewResult { Played, NoKey, Failed, Cancelled }

    /// <summary>
    /// Plays a short sample of the given natural voice (even when spoken results are off), so the user hears which voice
    /// they picked. A saved sample plays at once; otherwise <paramref name="loading"/> is called, the sample is made with
    /// the user's key, saved, then played. A newer pick cancels this one (<paramref name="ct"/>).
    /// </summary>
    public async Task<PreviewResult> PreviewVoiceAsync(string voiceName, Action? loading, CancellationToken ct)
    {
        if (Speech is null || CloudVoiceFor(voiceName, quiet: true) is not { } v) return PreviewResult.NoKey;
        var key = VoiceSampleCache.Key(v.Provider, voiceName, v.Delivery);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var wav = VoiceSamples.TryLoad(key);
        var saved = wav is not null;
        if (wav is null) { loading?.Invoke(); wav = await VoiceSamples.GetOrCreateAsync(v.Voice, key, ct); }
        if (ct.IsCancellationRequested) return PreviewResult.Cancelled;
        if (wav is null) { Log.Info("tts", $"voice preview failed ({voiceName}): the voice service didn't answer"); return PreviewResult.Failed; }
        var ready = sw.ElapsedMilliseconds;
        await Speech.PlayWavAsync(wav, ct);
        Log.Info("tts", $"voice preview played ({voiceName}, {(saved ? "saved sample" : "new sample")}, ready in {ready} ms)");
        return ct.IsCancellationRequested ? PreviewResult.Cancelled : PreviewResult.Played;
    }

    private CancellationTokenSource? _samplePrefetch;

    /// <summary>
    /// Makes the missing samples for these voices in the background, in list order, paced to stay inside the provider's
    /// per-minute limit (Gemini text-to-speech: 10 a minute, so one every 7.5 s; OpenAI: one every 1.5 s). Restarting it
    /// (a new list) cancels the previous run. Only with natural voices on.
    /// </summary>
    public void PrefetchVoiceSamples(IReadOnlyList<string> voices)
    {
        _samplePrefetch?.Cancel();
        if (!Settings.NaturalVoice || voices.Count == 0) return;
        var cts = _samplePrefetch = new CancellationTokenSource();
        var items = voices.Select(n => (Name: n, V: CloudVoiceFor(n, quiet: true))).Where(x => x.V is not null)
            .Select(x => (x.V!.Value.Voice, Key: VoiceSampleCache.Key(x.V.Value.Provider, x.Name, x.V.Value.Delivery), x.V.Value.Provider))
            .Where(x => !VoiceSamples.Has(x.Key)).ToList();
        if (items.Count == 0) return;
        _ = Task.Run(async () =>
        {
            // each service has its own limit, so Gemini and OpenAI samples are made side by side
            var made = (await Task.WhenAll(items.GroupBy(i => i.Provider).Select(group => VoiceSamples.PrefetchAsync(group.Select(i => (i.Voice, i.Key)).ToList(),
                group.Key == "gemini" ? TimeSpan.FromSeconds(7.5) : TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(30), cts.Token)))).Sum();
            Log.Info("tts", $"voice samples: {made} of {items.Count} missing samples made in the background");
        });
    }

    public async Task StartAsync(CancellationToken ct)
    {
        MicrophoneLabel = WaveInRecorder.DescribeDevice(WaveInRecorder.ResolveDevice(Settings.MicrophoneName));
        Log.Info("app", $"host start v{UpdateService.CurrentVersion.ToString(3)} speech={SpeechEngineLabel} mic={MicrophoneLabel} micDevices=[{string.Join(" | ", WaveInRecorder.Devices())}] provider={Settings.ActiveProvider?.ToString() ?? "none"} cloudSpeechConsent={Settings.CloudSpeechConsent}");
        _ = Apps.BuildAsync(ct).ContinueWith(t => MemoryReport.Mark(t.IsCompletedSuccessfully ? "app catalog built" : "app catalog build " + t.Status), TaskScheduler.Default); // catalog builds in the background; direct disk queries never wait for it
        await Rules.RefreshAsync(ct);
        var unresolved = await Store.GetUnresolvedMovesAsync(ct);
        if (unresolved.Count > 0)
            Events.Publish(Guid.Empty, AgentState.Standby, "recovery", $"{unresolved.Count} file move(s) from an interrupted task could not be confirmed. They were not repeated. See History.", canCancel: false);
        // every other interrupted effect (any tool): reported once, recorded as reconciled, never replayed (U1, S-04)
        try
        {
            var reconciled = await Reconciliation.ReconcileAfterRestartAsync(Store, TimeProvider.System, Registry.Mutates, ct);
            if (reconciled.Count > 0)
            {
                Log.Warn("recovery", $"reconciled {reconciled.Count} interrupted effect(s): {string.Join(",", reconciled.Tools)}");
                Events.Publish(Guid.Empty, AgentState.Standby, "recovery", reconciled.Message, canCancel: false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("recovery", "reconciliation failed; startup continues", ex); }
        // background tasks: nothing resumes or repeats on its own after a restart; writes need the user's fresh OK
        try
        {
            var waiting = Tasks.RecoverAfterRestart();
            if (waiting.Count > 0)
                Events.Publish(Guid.Empty, AgentState.Standby, "recovery", $"{waiting.Count} background task(s) were interrupted when VoxStride closed. Nothing was repeated; say \"continue\" to resume.", canCancel: false);
            TaskRunner.Start();
            Memory.PurgeExpired();            // U8: retention applies at startup too
            WorkflowReminders.Start();        // U8: one timer to the next reminder (none if there are none); missed ones are told once
            Routines.Start();                 // recurring routines: one timer to the next one; a routine missed while the PC was off runs once if under a day late
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("tasks", "task recovery failed; tasks are unavailable this session", ex); }
        Bridge.Start();
        Log.Info("http", $"browser bridge listening on pipe {Bridge.PipeName} for extension {ExtensionId}");
        StartMicWatch();
        await StartWakeAsync();
    }

    private Timer? _micWatch;
    private string? _yieldedTo;
    private bool _conversationIdle = true;

    /// <summary>
    /// Checks every 3 s whether another app is using the microphone. If so, VoxStride stops its background
    /// "Hey VoxStride" listening so calls in Teams/Zoom are never affected, and resumes when the mic is free.
    /// </summary>
    private void StartMicWatch() => _micWatch = new Timer(async _ =>
    {
        if (!Settings.YieldMicToOtherApps) return;
        var other = MicrophoneUsage.OtherAppInUse();
        if (other is not null && _yieldedTo is null)
        {
            _yieldedTo = other;
            MicYieldChanged?.Invoke(other);
            await StopWakeAsync();
            Log.Info("mic", $"yielding: {other} is using the microphone; wake word paused");
            Events.Publish(Guid.Empty, AgentState.Standby, "wake-unavailable", $"{other} is using the microphone, so I've stopped listening for \"Hey VoxStride\" until it's done. Ctrl+Alt+V still works.", canCancel: false);
        }
        else if (other is null && _yieldedTo is not null)
        {
            Log.Info("mic", "microphone free again; wake word resumes" + (_conversationIdle ? "" : " after the current instruction"));
            _yieldedTo = null;
            MicYieldChanged?.Invoke(null);
            if (_conversationIdle) await StartWakeAsync();
        }
    }, null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));

    public void SetConversationIdle(bool idle) => _conversationIdle = idle;

    /// <summary>Another app (Teams, Zoom…) started (name) or stopped (null) using the microphone.</summary>
    public event Action<string?>? MicYieldChanged;

    /// <summary>The live companion owns the conversation while it runs, so the classic wake listener stays off.</summary>
    public bool LiveActive { get; set; }

    /// <summary>When set, "Hey VoxStride" starts the live companion instead of classic dictation.</summary>
    public Func<string?, bool>? WakeToLive { get; set; }

    public async Task StartWakeAsync()
    {
        if (LiveActive) { Log.Debug("wake", "wake not started: live conversation is running"); return; }
        if (!Settings.WakeWordEnabled || !Settings.MicrophoneConsent || Recognizer.Current is NullRecognizer) { Log.Debug("wake", $"wake not started (enabled={Settings.WakeWordEnabled}, micConsent={Settings.MicrophoneConsent}, speech={Recognizer.Current is not NullRecognizer})"); return; }
        if (_yieldedTo is not null) { Log.Debug("wake", $"wake not started: {_yieldedTo} is using the microphone"); return; } // another app is using the microphone
        try
        {
            Wake ??= CreateWake();
            await Wake.StartAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            Events.Publish(Guid.Empty, AgentState.Standby, "wake-unavailable", "Wake word is unavailable (" + ex.Message + "). Use Ctrl+Alt+V instead.", canCancel: false);
            Log.Error("wake", "wake word could not start", ex);
        }
    }

    private WindowsWakeWordDetector CreateWake()
    {
        var w = new WindowsWakeWordDetector(Settings.SpeechCulture, Microphone);
        string? trailing = null;
        w.TrailingText += t => trailing = t;
        w.WakeDetected += detectedAt =>
        {
            // VoxStride's own voice (or a cue) must never wake it.
            if (Speech is { } sp && (sp.IsSpeaking || DateTimeOffset.UtcNow - sp.LastSpeechEnded < TimeSpan.FromMilliseconds(700)))
            {
                Log.Info("wake", "wake phrase ignored: VoxStride itself was speaking");
                return;
            }
            if (WakeToLive is { } live)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(30);
                    var said = Interlocked.Exchange(ref trailing, null);
                    await w.StopAsync();
                    if (!live(said)) Conversation.ActivateFromWake(said); // live unavailable: classic dictation
                });
                return;
            }
            var handover = Microphone.Position;
            // TrailingText is raised right after WakeDetected for the same utterance; defer one tick to collect it.
            _ = Task.Run(async () =>
            {
                await Task.Delay(30);
                var text = Interlocked.Exchange(ref trailing, null);
                // Hold the microphone open across the handover so dictation starts on the same open device
                // instead of closing and reopening it (which loses the first words).
                Log.Info("wake", "wake phrase detected; handing the microphone to dictation" + (text is null ? "" : " trailing=" + Log.Text(text)));
                var bridge = Microphone.Acquire("handoff");
                Microphone.ArmReplay(handover, TimeSpan.FromSeconds(3)); // words spoken during the hand-over are replayed into dictation
                await w.StopAsync();
                Conversation.ActivateFromWake(text);
                await Task.Delay(2000);
                bridge.Dispose();
            });
        };
        return w;
    }

    public Task StopWakeAsync() => Wake?.StopAsync() ?? Task.CompletedTask;

    public void ApplyStartup(bool enabled)
    {
        using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (run is null) return;
        if (enabled) run.SetValue("VoxStride", $"\"{Environment.ProcessPath}\" --background");
        else run.DeleteValue("VoxStride", throwOnMissingValue: false);
    }

    public async ValueTask DisposeAsync()
    {
        _micWatch?.Dispose();
        await Runs.CancelActiveAsync("shutdown");
        if (_taskSystem.IsValueCreated)
        {
            WorkflowReminders.Dispose();
            Routines.Dispose();
            await TaskRunner.DisposeAsync();
        }   // stop background task attempts before the services they use go away
        await Conversation.DisposeAsync();
        if (Wake is not null) await Wake.DisposeAsync();
        await Recognizer.DisposeAsync();
        Microphone.Dispose();
        await Browser.DisposeAsync();
        if (_reader.IsValueCreated) await _reader.Value.DisposeAsync();
        _safeHttp.Dispose();
        UiAutomation.Dispose();
        Bridge.Dispose();
        Speech?.Dispose();
        Store.Dispose();
    }
}

/// <summary>Used when speech is disabled (typed-only mode, smoke tests).</summary>
public sealed class NullRecognizer : ISpeechRecognizer
{
    public string Name => "none";
    public event Action<TranscriptEvent>? Transcript { add { } remove { } }
    public event Action<string>? Error;
    public Task StartAsync(Guid sessionId, CancellationToken ct) { Error?.Invoke("Speech input is turned off. Type your instruction instead."); return Task.CompletedTask; }
    public Task StopAsync(TimeSpan flushTimeout, CancellationToken ct) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
