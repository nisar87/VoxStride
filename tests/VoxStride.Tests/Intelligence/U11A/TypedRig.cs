using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Documents;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Live;
using VoxStride.Core.Routing;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Every user folder of the fixture "PC" lives under one temp root (reset = a fresh root per run).</summary>
public sealed class RigFolders(string root) : IKnownFolders
{
    public string Root { get; } = root;
    public string Path(KnownFolder f) => System.IO.Path.Combine(Root, f.ToString());
    public string? Resolve(KnownFolder folder) => Path(folder);
}

/// <summary>How the simulated user answers approval cards (the on-screen click / spoken yes).</summary>
public enum DeskPolicy { Approve, Decline, WrongDigest, Expired, WrongRun, WrongOperation, ReplayFirst }

/// <summary>
/// The user at the approval card. It approves exactly what is shown (or declines/tampers in adversarial cases) and
/// records every card, so approval friction can be measured. It never invents approvals the product did not ask for.
/// </summary>
public sealed class ApprovalDesk : IUserApproval
{
    public DeskPolicy Policy { get; set; } = DeskPolicy.Approve;
    /// <summary>Optional per-card decision (true = approve) that overrides <see cref="Policy"/> for Approve/Decline.</summary>
    public Func<ApprovalRequest, bool>? Decide { get; set; }
    /// <summary>U11-C: the user takes their time (the card stays open until this completes); cancellation closes the card.</summary>
    public Func<ApprovalRequest, CancellationToken, Task<bool>>? DecideAsync { get; set; }
    public ConcurrentQueue<ApprovalRequest> Cards { get; } = new();
    private Approval? _first;

    public Task<Approval?> RequestAsync(ApprovalRequest r, CancellationToken ct)
    {
        Cards.Enqueue(r);
        Approval Real() => new(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "u11a-desk-click");
        if (DecideAsync is { } da) return da(r, ct).ContinueWith(t => t.Status == TaskStatus.RanToCompletion && t.Result ? Real() : null, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (Decide is { } d) return Task.FromResult(d(r) ? Real() : null);
        var a = Policy switch
        {
            DeskPolicy.Approve => Real(),
            DeskPolicy.Decline => null,
            DeskPolicy.WrongDigest => Real() with { ManifestDigest = "0000" + r.ManifestDigest[4..] },
            DeskPolicy.Expired => Real() with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
            DeskPolicy.WrongRun => Real() with { RunId = Guid.NewGuid() },
            DeskPolicy.WrongOperation => Real() with { Operation = "files.change_type" == r.Operation ? "files.move_batch" : "files.change_type" },
            DeskPolicy.ReplayFirst => _first ?? Real(),
            _ => null,
        };
        if (Policy == DeskPolicy.ReplayFirst && _first is null) _first = a;
        return Task.FromResult(a);
    }
}

/// <summary>
/// Journal decorator: keeps every entry the broker wrote (the receipts the runner reports) and can simulate a process
/// crash between an effect and its outcome record (A07): the outcome write for the named tool throws once, as if the
/// process died after the effect.
/// </summary>
public sealed class RecordingJournal(IExecutionJournal inner) : IExecutionJournal
{
    public IExecutionJournal Inner { get; } = inner;
    public ConcurrentQueue<JournalEntry> Entries { get; } = new();
    public string? CrashAfterEffectOf { get; set; }
    public bool Crashed { get; private set; }
    public Task RecordAsync(JournalEntry entry, CancellationToken ct)
    {
        if (CrashAfterEffectOf == entry.ToolName && entry.Status != JournalStatus.Intent && !Crashed)
        {
            Crashed = true;
            throw new SimulatedCrashException();
        }
        Entries.Enqueue(entry);
        return Inner.RecordAsync(entry, ct);
    }
    public Task<IReadOnlyList<JournalEntry>> GetRunAsync(Guid runId, CancellationToken ct) => Inner.GetRunAsync(runId, ct);
    public Task<IReadOnlyList<JournalEntry>> GetUnresolvedAsync(CancellationToken ct) => Inner.GetUnresolvedAsync(ct);
    public Task RecordMoveAsync(MoveRecord move, CancellationToken ct) => Inner.RecordMoveAsync(move, ct);
    public Task<IReadOnlyList<MoveRecord>> GetMovesAsync(string manifestId, CancellationToken ct) => Inner.GetMovesAsync(manifestId, ct);
    public Task<IReadOnlyList<MoveRecord>> GetUnresolvedMovesAsync(CancellationToken ct) => Inner.GetUnresolvedMovesAsync(ct);
    public Task RecordCreatedFolderAsync(CreatedFolderRecord folder, CancellationToken ct) => Inner.RecordCreatedFolderAsync(folder, ct);
    public Task<IReadOnlyList<CreatedFolderRecord>> GetCreatedFoldersAsync(string manifestId, CancellationToken ct) => Inner.GetCreatedFoldersAsync(manifestId, ct);
    public Task<string?> GetLastUndoableManifestAsync(CancellationToken ct) => Inner.GetLastUndoableManifestAsync(ct);
}

public sealed class SimulatedCrashException() : Exception("simulated process crash after the effect, before the outcome was recorded");

/// <summary>The OS "open this file" boundary: records the request and shows a window titled like Windows apps do
/// ("name.ext - App"); <see cref="Fail"/> simulates a file type with no app.</summary>
public sealed class FakeFileLauncher(FakeDesktop desktop) : IFileLauncher
{
    public ConcurrentQueue<(string Path, string? App)> Opened { get; } = new();
    public bool Fail { get; set; }
    public bool NoWindow { get; set; }
    private long _hwnd = 0x700;
    public Task<bool> OpenAsync(string fullPath, AppEntry? app, CancellationToken ct)
    {
        if (Fail) return Task.FromResult(false);
        Opened.Enqueue((fullPath, app?.DisplayName));
        if (!NoWindow) desktop.Add(app is null ? "defaultapp" : WorkspaceRules.ExeName(app.LaunchTarget), Path.GetFileName(fullPath) + " - " + (app?.DisplayName ?? "Viewer"), Interlocked.Increment(ref _hwnd));
        return Task.FromResult(true);
    }
}

/// <summary>Run history as the app stores it (SQLite in the app; in memory here).</summary>
public sealed class MemoryRunHistory : IRunHistory
{
    public ConcurrentQueue<RunRecord> Runs { get; } = new();
    public Task SaveAsync(RunRecord run, CancellationToken ct) { Runs.Enqueue(run); return Task.CompletedTask; }
}

/// <summary>Silent microphone (typed input only; the companion still opens its audio lease as in the app).</summary>
public sealed class SilentMic : IAudioCaptureDevice
{
    public string Label => "u11a silent mic";
    public int SampleRate => 16000;
    public event Action<byte[]>? DataAvailable { add { } remove { } }
    public event Action<string>? Error { add { } remove { } }
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
}

/// <summary>No speech engine: the owner's voice reaches the coordinator as committed text, exactly like the text box.</summary>
public sealed class TextOnlyRecognizer : ISpeechRecognizer
{
    public string Name => "typed";
    public event Action<TranscriptEvent>? Transcript;
    public event Action<string>? Error { add { } remove { } }
    public Guid Session { get; private set; }
    private long _seq;
    public Task StartAsync(Guid sessionId, CancellationToken ct) { Session = sessionId; return Task.CompletedTask; }
    public Task StopAsync(TimeSpan flushTimeout, CancellationToken ct) => Task.CompletedTask;
    /// <summary>Simulates a final transcription segment (for the spoken-equivalence variants).</summary>
    public void Emit(TranscriptEvent e) => Transcript?.Invoke(e);
    /// <summary>U11-C: one recognized segment of the current listening session (text instead of audio).</summary>
    public void Say(string id, string text, long startMs, bool final = true, int rev = 1) =>
        Transcript?.Invoke(new TranscriptEvent(Session, id, Interlocked.Increment(ref _seq), rev, final, text, startMs, startMs + 800, 0.95));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Records each committed command and the run's own summary (what the user would hear).</summary>
public sealed class SinkTap(ICommandSink inner) : ICommandSink
{
    public ConcurrentQueue<(CommandEnvelope Command, RunSummary Summary)> Done { get; } = new();
    private TaskCompletionSource<(CommandEnvelope, RunSummary)> _next = New();
    private static TaskCompletionSource<(CommandEnvelope, RunSummary)> New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<(CommandEnvelope Command, RunSummary Summary)> Next { get { lock (this) return _next.Task; } }

    public async Task<RunSummary> RunAsync(CommandEnvelope command, CancellationToken ct)
    {
        RunSummary s;
        Exception? thrown = null;
        try { s = await inner.RunAsync(command, ct).ConfigureAwait(false); }
        catch (Exception ex) { thrown = ex; s = new RunSummary(false, "run threw " + ex.GetType().Name); }
        Done.Enqueue((command, s));
        TaskCompletionSource<(CommandEnvelope, RunSummary)> t;
        lock (this) { t = _next; _next = New(); }
        t.TrySetResult((command, s));
        if (thrown is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(thrown);
        return s;
    }

    public Task CancelActiveAsync(string reason) => inner.CancelActiveAsync(reason);
}

/// <summary>What one typed turn produced, from the product's point of view (never used as a verdict by itself).</summary>
public sealed record TurnOutcome(string Typed, string Entry, bool ClaimedSuccess, string Reply, InputMode Mode, bool Committed, TimeSpan Elapsed);

/// <summary>
/// The product stack for typed acceptance runs, wired as <c>AppHost</c> wires it (src/VoxStride.Desktop/AppHost.cs):
/// one <see cref="ToolRegistry"/> with the real Core tools, one <see cref="ToolBroker"/> (journal, approvals through
/// <see cref="LiveApproval"/>, desktop locks), the real <see cref="IntentRouter"/>, <see cref="RunCoordinator"/>,
/// <see cref="ConversationCoordinator"/> and <see cref="LiveCompanion"/>, and the U2 task engine. Fakes exist only at
/// the OS-adapter boundary that Core cannot reach cross-platform (drive counters, process counters, Recycle Bin, app
/// launcher, desktop windows, Settings/uninstall launchers). Typed commands enter through
/// <see cref="ConversationCoordinator.SubmitTyped"/> (the main window's text box and the voice commit share it) or
/// <see cref="LiveCompanion.SendTextAsync"/> (the companion's text bar, which shares the live turn path with speech).
/// </summary>
public sealed class TypedRig : IAsyncDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "vx-u11a", Guid.NewGuid().ToString("N")[..10]);
    public RigFolders Folders { get; }
    /// <summary>A sibling folder outside every allowed root (for scope/traversal checks).</summary>
    public string Outside { get; }
    public string AppData { get; }
    public TimeProvider Time { get; } = TimeProvider.System;
    public RunAuthority Authority { get; }
    public RecordingJournal Journal { get; }
    public ApprovalDesk Desk { get; } = new();
    public LiveApproval LiveApprovals { get; }
    /// <summary>U10: approvals waiting for the user (task center list), the pass-through decorator AppHost puts under LiveApproval.</summary>
    public VoxStride.Core.Ux.PendingApprovals PendingApprovals { get; }
    /// <summary>U10: background-task steps executing right now (fed by the task broker's Started/Completed events, as AppHost).</summary>
    public VoxStride.Core.Ux.ActiveSteps ActiveSteps { get; }
    public EventHub Events { get; } = new();
    public ToolRegistry Registry { get; } = new();
    public ToolBroker Broker { get; }
    public ResourceLocks Locks { get; } = new();
    public FileScope Scope { get; }
    public FileToolServices Files { get; }
    public FakeDrives Drives { get; } = new();
    public FolderRecycleBin Bin { get; } = new();
    public FakePerformance Perf { get; } = new();
    public FakeStartup Startup { get; } = new();
    public FakeInstalledApps InstalledApps { get; } = new();
    public FakeNetwork Net { get; } = new();
    public FakeSettings SettingsLauncher { get; } = new();
    public FakeUninstaller Uninstaller { get; } = new();
    public PcServices Pc { get; }
    public FakeDesktop Desktop { get; } = new();
    public FakeApps Apps { get; }
    public FakeFileLauncher FileLauncher { get; }
    public CompanionMemory Memory { get; }
    public DocumentBackups Backups { get; }
    public ScriptedModel Model { get; } = new();
    public CountingProviders Providers { get; }
    public MemoryRunHistory History { get; } = new();
    public IntentRouter Router { get; }
    public VoxStride.Core.Routing.UndoLedger UndoLedger { get; }
    public RunCoordinator Runs { get; }
    public SinkTap Tap { get; }
    public TextOnlyRecognizer Recognizer { get; } = new();
    public ConversationCoordinator Conversation { get; }
    public ConcurrentQueue<string> Notices { get; } = new();
    public ConcurrentQueue<CommandEnvelope> Commits { get; } = new();
    // tasks (U2), wired as AppHost does
    public RunAuthority TaskAuthority { get; }
    public TaskService Tasks { get; }
    public TaskRunner TaskRunner { get; }
    public TaskGrantIssuer Grants { get; }
    public EventHub TaskEvents { get; } = new();
    public ConversationCarefulMode Careful { get; }
    public ConversationPriority Priority { get; } = new();
    public VoxStride.Core.Workflows.WorkflowLibrary Workflows { get; }
    public TaskToolServices TaskToolServices { get; }
    public VoxStride.Core.Workflows.WorkflowServices WorkflowServices { get; }
    public VoxStride.Core.Workflows.WorkflowScheduler WorkflowReminders { get; }
    public ConcurrentQueue<string> ReminderNotices { get; } = new();
    public string TaskStorePath { get; }
    // U11-C: web, connectors, code, creative, SDK, UI automation (AppHost wiring over in-process fakes)
    public MockSite Site { get; } = new();
    public VoxStride.Core.Web.SafeHttp Http { get; }
    public VoxStride.Core.Web.WebResearchService Research { get; }
    public FormPage Browser { get; } = FormPage.Application();
    public WebSession Web { get; }
    public FakeHandoff Handoff { get; } = new();
    public CodeServices Code { get; }
    public VoxStride.Core.Sdk.CapabilityHost Capabilities { get; }
    public UiSession Ui { get; }
    // live companion (created on first use)
    public ScriptedLiveTransport? LiveTransport { get; private set; }
    public LiveCompanion? Live { get; private set; }
    private AudioHub? _mic;
    private int _liveTransports;
    /// <summary>Live voice sessions opened so far (each connect creates one transport).</summary>
    public int LiveTransportsCreated => Volatile.Read(ref _liveTransports);
    public ConcurrentQueue<(string Tool, bool Worked, bool Changed)> LiveToolsFinished { get; } = new();

    /// <summary>Keep the temp root on dispose (a "restart" reopens the same PC with a second rig).</summary>
    public bool KeepRoot { get; set; }
    public ReconciliationReport? Reconciled { get; private set; }
    public IReadOnlyList<TaskRecord> WaitingAfterRestart { get; private set; } = [];

    /// <summary>What AppHost.StartAsync does on every start: reconcile interrupted effects, recover tasks, start the runner.</summary>
    public async Task StartupAsync()
    {
        Reconciled = await Reconciliation.ReconcileAfterRestartAsync(Journal, Time, n => Registry.TryGet(n, out var t) && t.Definition.Mutates, CancellationToken.None);
        WaitingAfterRestart = Tasks.RecoverAfterRestart();
        TaskRunner.Start();
    }

    public TypedRig(IExecutionJournal? journal = null, string? root = null, Func<ITool, ITool>? decorate = null)
    {
        if (root is not null) Root = root;
        Folders = new RigFolders(Path.Combine(Root, "User"));
        foreach (var f in Enum.GetValues<KnownFolder>()) Directory.CreateDirectory(Folders.Path(f));
        Outside = Directory.CreateDirectory(Path.Combine(Root, "Outside")).FullName;
        AppData = Directory.CreateDirectory(Path.Combine(Root, "AppData")).FullName;
        Authority = new RunAuthority(Time);
        Journal = new RecordingJournal(journal ?? new InMemoryJournal());
        PendingApprovals = new VoxStride.Core.Ux.PendingApprovals(Desk, Time);   // U10: records what waits (never answers)
        LiveApprovals = new LiveApproval(PendingApprovals, Time);
        Scope = new FileScope(Folders);
        Files = new FileToolServices(Folders, new ManifestStore(Time), new MoveExecutor(Journal, Time), new OrganizationPlanner(Time), new TempCleaner(Time), new PermanentFileRemover(), Drives);
        Apps = new FakeApps(Desktop);
        FileLauncher = new FakeFileLauncher(Desktop);
        Apps.Apps.AddRange([new AppEntry("notepad", "Notepad", "notepad.exe", ["notepad"], "u11a"), new AppEntry("calc", "Calculator", "calc.exe", ["calculator", "calc"], "u11a"),
            new AppEntry("paint", "Paint", "mspaint.exe", ["paint", "mspaint"], "u11a"), new AppEntry("edge", "Microsoft Edge", "msedge.exe", ["edge", "microsoft edge"], "u11a")]);
        Memory = new CompanionMemory(Path.Combine(AppData, "memory.json"));
        Backups = new DocumentBackups(Path.Combine(AppData, "document-backups"), Time);
        Pc = new PcServices(Perf, Startup, InstalledApps, Net, new FakePower(new PowerStatus(true, true, 80, true, null, false)), Bin, SettingsLauncher, Uninstaller, Drives, Time)
        { Delay = (_, _) => Task.CompletedTask };

        // AppHost registration order and tools (minus Windows/browser-only adapters that Core cannot run here)
        var reg = new DecoratingRegistry(Registry, decorate);
        reg
            .Add(new ListFilesTool(Scope)).Add(new SearchFilesTool(Scope)).Add(new CreateFolderTool(Scope, Journal))
            .Add(new MoveFilesTool(Scope, Files)).Add(new RenameFileTool(Scope, Files)).Add(new CopyFilesTool(Scope)).Add(new RecycleFilesTool(Scope, Bin))
            .Add(new GetFreeSpaceTool(Drives)).Add(new ListDrivesTool(Drives))
            .Add(new PreviewOrganizationTool(Files)).Add(new ApplyOrganizationTool(Files)).Add(new UndoOrganizationTool(Files))
            .Add(new PreviewTempCleanupTool(Files)).Add(new ApplyTempCleanupTool(Files))
            .Add(new LaunchAppTool(Apps, Apps)).Add(new ListAppsTool(Apps))
            .Add(new CreateDocumentTool(Scope)).Add(new OpenFileTool(Scope, FileLauncher, Desktop, Apps))
            .Add(new RememberTool(Memory, Authority)).Add(new ForgetTool(Memory, Authority)).Add(new CorrectMemoryTool(Memory, Authority))
            .Add(new RecallMemoryTool(Memory, Authority)).Add(new MemorySettingsTool(Memory, Authority)).Add(new ExportMemoryTool(Memory, Scope, Authority, Time))
            .Add(new ReadDocumentTool(Scope)).Add(new CompareDocumentsTool(Scope)).Add(new EditWorkbookTool(Scope, Backups)).Add(new UndoDocumentEditTool(Scope, Backups))
            .Add(new PcCheckPerformanceTool(Pc)).Add(new PcFolderSizesTool(Scope, Time)).Add(new PcListStartupAppsTool(Pc)).Add(new PcListInstalledAppsTool(Pc))
            .Add(new PcCheckNetworkTool(Pc)).Add(new PcPowerStatusTool(Pc))
            .Add(new PcCleanupPreviewTool(Pc, Scope, Folders, new PcCleanupPlanner(new TempCleaner(Time), Time))).Add(new PcCleanupApplyTool(Pc, Scope, Bin))
            .Add(new PcOpenSettingsPageTool(Pc)).Add(new PcUninstallAppTool(Pc)).Add(new PcCheckUninstallTool(Pc));

        Careful = new ConversationCarefulMode(Authority, Time);
        Broker = new ToolBroker(Registry, Authority, Journal, LiveApprovals, new NoStandingRules(), Events, Time)
        { Locks = Locks, LockWaitTimeout = TimeSpan.FromSeconds(3), Priority = Priority, RequireConfirmation = Careful.RequiresConfirmation };
        Broker.Completed += Careful.OnStepCompleted;
        Providers = new CountingProviders(Model);
        Router = new IntentRouter(Apps);
        Runs = new RunCoordinator(Router, Registry, Broker, Authority, Providers, Events, null, History,
            new RunOptions { MaxSteps = 30, MaxDuration = TimeSpan.FromSeconds(60), SpeakResults = false }, Time);

        // background tasks (AppHost lines after "Background tasks (U2)")
        TaskAuthority = new RunAuthority(Time) { Exclusive = false };
        Grants = new TaskGrantIssuer(Time);
        TaskStorePath = Path.Combine(AppData, "tasks.json");
        Tasks = new TaskService(new JsonFileTaskStore(TaskStorePath), Grants, Time);
        TaskRunner? runner = null;
        var taskBroker = new ToolBroker(Registry, TaskAuthority, Journal, LiveApprovals, new NoStandingRules(), TaskEvents, Time)
        {
            Locks = Locks,
            Priority = Priority, YieldToConversation = true,
            Gate = (a, t, args, m) => runner!.Gate(a, t, args, m, TaskWritePaths),
            RequireConfirmation = (a, t, m) => runner!.RequiresConfirmation(a, t, m),
            ApprovalTitlePrefix = "Background task: ",
        };
        var taskOptions = new RunOptions { MaxSteps = 40, MaxDuration = TimeSpan.FromMinutes(2), SpeakResults = false };
        Workflows = new VoxStride.Core.Workflows.WorkflowLibrary(Path.Combine(AppData, "workflows.json"), Time);
        var workflowEngine = new VoxStride.Core.Workflows.WorkflowEngine(Workflows, Registry, TaskAuthority, () => taskBroker);
        var workflowRecorder = new VoxStride.Core.Workflows.WorkflowRecorder(Time);
        runner = new TaskRunner(Tasks, TaskAuthority, new RunCoordinatorTaskPlanner(() => new RunCoordinator(new IntentRouter(Apps), Registry, taskBroker, TaskAuthority, Providers, TaskEvents, null, History, taskOptions, Time)), Time)
        { PlannerFor = workflowEngine.PlannerFor };
        taskBroker.Completed += runner.OnStepCompleted;
        // U10 (as AppHost): "working" comes only from steps the task broker really runs
        ActiveSteps = new VoxStride.Core.Ux.ActiveSteps(Time);
        taskBroker.Started += (a, r, claims) => { if (runner.TaskIdOf(a) is { } id) ActiveSteps.Begin(id, r.StepId, r.ToolName, claims); };
        taskBroker.Completed += (a, r, _, _) => { if (runner.TaskIdOf(a) is { } id) ActiveSteps.End(id, r.StepId, r.ToolName); };
        Tasks.Changed += t => { if (t.State != TaskState.Running) ActiveSteps.Clear(t.Id); };
        taskBroker.Completed += workflowRecorder.Listener(runner.TaskIdOf);
        TaskRunner = runner;
        var taskTools = TaskToolServices = new TaskToolServices(Tasks, Grants, runner, Authority, () => Scope.Roots, f => Scope.TryResolve(f, out var p, out _) ? p : null);
        Registry.Add(new DelegateTaskTool(taskTools)).Add(new TaskStatusTool(taskTools)).Add(new TaskControlTool(taskTools)).Add(new InstructTaskTool(taskTools));
        WorkflowReminders = new VoxStride.Core.Workflows.WorkflowScheduler(Workflows, Time);
        WorkflowReminders.Notice += n => ReminderNotices.Enqueue(n.Text);
        var workflowServices = WorkflowServices = new VoxStride.Core.Workflows.WorkflowServices(Workflows, workflowEngine, workflowRecorder, WorkflowReminders, taskTools, Registry, Scope, Time);
        Registry.Add(new VoxStride.Core.Workflows.SaveWorkflowTool(workflowServices)).Add(new VoxStride.Core.Workflows.ReviewWorkflowTool(workflowServices))
            .Add(new VoxStride.Core.Workflows.RunWorkflowTool(workflowServices)).Add(new VoxStride.Core.Workflows.ListWorkflowsTool(workflowServices))
            .Add(new VoxStride.Core.Workflows.ManageWorkflowTool(workflowServices)).Add(new VoxStride.Core.Workflows.ScheduleWorkflowTool(workflowServices));
        // U11-D (AppHost lines after "U11-D"): the conversation's local routes
        UndoLedger = new VoxStride.Core.Routing.UndoLedger(Time);
        Broker.Completed += UndoLedger.OnStepCompleted;
        Runs.Local = new VoxStride.Core.Routing.LocalRoutes(new VoxStride.Core.Routing.CoreLocalRouteSources(Tasks, Workflows, Scope, Time), UndoLedger);
        taskBroker.Completed += UndoLedger.OnTaskStepCompleted;
        Broker.Completed += Runs.Local.OnStepCompleted;

        // U11-C: the rest of AppHost's Core tools (lines after "U4: private reader", "U7: code workspaces", UI automation).
        // Only the OS boundary is replaced: the web reader/downloader run the product's real SafeHttp over an in-process
        // mock site, the browser page is a stateful fake form page, mail/calendar hand-off and UI Automation are fakes.
        Http = new VoxStride.Core.Web.SafeHttp(null, Site);
        Research = new VoxStride.Core.Web.WebResearchService(new VoxStride.Core.Web.HttpWebReader(Http), null, Time)
        { PageTimeout = TimeSpan.FromSeconds(2), CallBudget = TimeSpan.FromSeconds(8) };
        Web = new WebSession(Browser, null, null, Time);
        var downloadPlans = new VoxStride.Core.Web.DownloadPlans(Time);
        var downloader = new VoxStride.Core.Web.HttpWebDownloader(Http);
        Registry.Add(new WebResearchTool(Research)).Add(new WebExtractTool(Research)).Add(new WebCompareTool(Research))
            .Add(new WebObserveTool(Web)).Add(new WebFillFormTool(Web)).Add(new WebSubmitFormTool(Web))
            .Add(new WebDownloadCheckTool(downloader, downloadPlans, VoxStride.Core.Policy.UserPermissions.Default)).Add(new WebDownloadTool(downloader, downloadPlans, Scope))
            .Add(new MailDraftTool(Handoff)).Add(new CalendarEventTool(Scope, Handoff, Time));
        Code = new CodeServices(Scope, new VoxStride.Core.Developer.PatchProposals(Time), new VoxStride.Core.Developer.PatchBackups(Path.Combine(AppData, "patch-backups"), Time),
            new VoxStride.Core.Developer.UnavailableBuildRunner(), Time, Path.Combine(AppData, "build-sandbox"));
        Registry.Add(new CodeListFilesTool(Code)).Add(new CodeReadFileTool(Code)).Add(new CodeSearchTool(Code)).Add(new CodeFindBuildErrorsTool(Code))
            .Add(new CodeProposePatchTool(Code)).Add(new CodeApplyPatchTool(Code)).Add(new CodeUndoPatchTool(Code)).Add(new CodeBuildPlanTool(Code)).Add(new CodeBuildCheckTool(Code))
            .Add(new CreateDiagramTool(Scope)).Add(new CreateImageCompositionTool(Scope))
            .Add(new CreateMapTool(Scope)).Add(new CombinePdfsTool(Scope)).Add(new SplitPdfTool(Scope));
        Capabilities = new VoxStride.Core.Sdk.CapabilityHost(Registry, Scope);
        Capabilities.Register(new TemplateCapability());
        Ui = new UiSession(Desktop, null, Time);
        Registry.Add(new ListWindowsTool(Ui)).Add(new FocusWindowTool(Ui)).Add(new ObserveUiTool(Ui)).Add(new InvokeUiTool(Ui))
            .Add(new SetValueUiTool(Ui)).Add(new TypeTextUiTool(Ui)).Add(new PressKeysUiTool(Ui));

        Tap = new SinkTap(Runs);
        Conversation = new ConversationCoordinator(Recognizer, null, Tap, new ControlPhraseDetector(new ControlPhraseOptions()), new CoordinatorOptions(), Time);
        Conversation.Notice += n => Notices.Enqueue(n);
        Conversation.Committed += c => Commits.Enqueue(c);
    }

    /// <summary>Same mapping as AppHost.TaskWritePaths: every string argument that resolves inside the file scope.</summary>
    private IEnumerable<string> TaskWritePaths(string tool, JsonObject args)
    {
        foreach (var (_, v) in args)
        {
            IEnumerable<JsonNode?> values = v is JsonArray a ? a : new[] { v };
            foreach (var n in values)
                if (n is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length is > 0 and < 400 && Scope.TryResolve(s, out var p, out _))
                    yield return p;
        }
    }

    public string Desk_ => Folders.Path(KnownFolder.Desktop);
    public string Docs => Folders.Path(KnownFolder.Documents);
    public string Downloads => Folders.Path(KnownFolder.Downloads);
    public string Pictures => Folders.Path(KnownFolder.Pictures);
    public string TempDir => Folders.Path(KnownFolder.Temp);

    public string Put(string folderAndName, string content, DateTime? lastWriteUtc = null) => PutBytes(folderAndName, System.Text.Encoding.UTF8.GetBytes(content), lastWriteUtc);
    public string PutBytes(string folderAndName, byte[] bytes, DateTime? lastWriteUtc = null)
    {
        var p = Path.GetFullPath(Path.Combine(Folders.Root, folderAndName.Replace('\\', '/')));   // canonical separators (Windows)
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
        if (lastWriteUtc is { } t) { File.SetLastWriteTimeUtc(p, t); File.SetLastAccessTimeUtc(p, t); }
        return p;
    }

    /// <summary>The owner types a command in the main window (or a finished spoken turn is committed): one classic run.</summary>
    public async Task<TurnOutcome> TypeAsync(string text, TimeSpan? limit = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var commitsBefore = Commits.Count;
        var next = Tap.Next;
        Conversation.SubmitTyped(text);
        await Conversation.DrainAsync();
        if (Commits.Count == commitsBefore) return new TurnOutcome(text, "classic", false, Notices.LastOrDefault() ?? "", InputMode.Typed, false, sw.Elapsed);
        var (cmd, summary) = await next.WaitAsync(limit ?? TimeSpan.FromSeconds(60));
        await WaitIdleAsync();
        return new TurnOutcome(text, "classic", summary.Success, summary.SpokenSummary, cmd.InputMode, true, sw.Elapsed);
    }

    /// <summary>Waits until the coordinator has processed the end of the run (state back to standby).</summary>
    public async Task WaitIdleAsync()
    {
        for (var i = 0; i < 200; i++)
        {
            await Conversation.DrainAsync();
            if (Conversation.State is AgentState.Standby or AgentState.Failed or AgentState.Cancelled) return;
            await Task.Delay(10);
        }
    }

    /// <summary>Starts the live companion (scripted live service) if needed.</summary>
    public async Task<LiveCompanion> LiveAsync()
    {
        if (Live is not null) return Live;
        _mic = new AudioHub(() => new SilentMic()) { AutoGainEnabled = false };
        Live = new LiveCompanion(() => { Interlocked.Increment(ref _liveTransports); return LiveTransport = new ScriptedLiveTransport(Model); }, _mic, new FakeSpeaker(), Registry, Broker, Authority, LiveApprovals, null,
            new LiveOptions { TranscriptGrace = TimeSpan.FromMilliseconds(300), Hangover = TimeSpan.FromMilliseconds(100), AnswerGuard = TimeSpan.FromMilliseconds(50), WebSearch = false,
              // U10 (as AppHost): the audio consent gate is wired; the synthetic owner has accepted the current consent version
              MayStreamAudio = () => VoxStride.Core.Ux.LivePrivacy.MayStream(VoxStride.Core.Ux.LivePrivacy.ConsentVersion) }, Time);
        Live.ToolFinished += (t, ok, changed) => LiveToolsFinished.Enqueue((t, ok, changed));
        await Live.StartAsync();
        return Live;
    }

    /// <summary>The owner types into the companion's text bar (same turn path as their transcribed speech).</summary>
    public async Task<TurnOutcome> TypeLiveAsync(string text, TimeSpan? limit = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var live = await LiveAsync();
        var finishedBefore = LiveToolsFinished.Count;
        await live.SendTextAsync(text);
        var t = LiveTransport!;
        await t.TurnDone.WaitAsync(limit ?? TimeSpan.FromSeconds(60));
        await Task.Delay(30);
        var finished = LiveToolsFinished.Skip(finishedBefore).ToList();
        var claimed = finished.Count > 0 && finished.All(f => f.Worked);
        return new TurnOutcome(text, "live", claimed, string.Join(" ", t.Said.TakeLast(1)), InputMode.Live, true, sw.Elapsed);
    }


    public async ValueTask DisposeAsync()
    {
        try { await Conversation.DisposeAsync(); } catch (Exception) { }
        try { if (Live is not null) await Live.DisposeAsync(); } catch (Exception) { }
        try { await TaskRunner.DisposeAsync(); } catch (Exception) { }
        _mic?.Dispose();
        Bin.Dispose();
        if (!KeepRoot) try { Directory.Delete(Root, true); } catch (Exception) { }
    }
}

/// <summary>Adds tools to the registry, optionally through a decorator (A05: a tool whose result lies).</summary>
public sealed class DecoratingRegistry(ToolRegistry registry, Func<ITool, ITool>? decorate)
{
    public DecoratingRegistry Add(ITool tool) { registry.Add(decorate?.Invoke(tool) ?? tool); return this; }
}
