using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Usage;
using VoxStride.Core.Ux;
using VoxStride.Core.Workflows;

namespace VoxStride.Desktop;

/// <summary>
/// Screenshot mode for the README (<c>VoxStride.exe --ui-check --out DIR --shots SHOTS</c>, run by the manually started
/// <c>.github/workflows/screenshots.yml</c>). It shows the real windows at 100 % and saves one PNG per view. Every value
/// shown comes from SAMPLE data held in memory (made-up file names under <c>C:\Users\Sample</c>, made-up usage numbers);
/// no AI provider, key, microphone or user file is used, and nothing is saved to the task list, workflows or settings.
/// The approval card, the companion question and the live-audio badge are the real controls driven with sample requests,
/// not live sessions.
/// </summary>
public partial class App
{
    private const string SampleRoot = @"C:\Users\Sample";

    /// <summary>Never answers: keeps one sample approval visible in "Needs your OK".</summary>
    private sealed class NeverAnswers : IUserApproval
    {
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) => new TaskCompletionSource<Approval?>().Task;
    }

    private async Task SaveScreenshotsAsync(string dir, MainWindow main, SetupWizard wizard, CompanionWindow companion, List<string> log)
    {
        Directory.CreateDirectory(dir);
        var time = TimeProvider.System;

        // ---- sample task center inside the real Control Center ----
        var grants = new TaskGrantIssuer(time);
        var tasks = new TaskService(new InMemoryTaskStore(), grants, time);
        var steps = new ActiveSteps(time);
        SeedSamples(tasks, grants, steps);
        var approvals = new PendingApprovals(new NeverAnswers(), time);
        _ = approvals.RequestAsync(new ApprovalRequest(Guid.NewGuid(), "files_recycle", "files.recycle", "sample",
            PendingApprovals.BackgroundPrefix + "Move 3 items to the Recycle Bin",
            [$@"{SampleRoot}\Desktop\Screenshot 2026-10-02 101512.png", $@"{SampleRoot}\Desktop\Screenshot 2026-10-02 101544.png",
             $@"{SampleRoot}\Desktop\Screenshot 2026-10-03 090210.png", "They go to the Recycle Bin, where you can restore them."], RiskTier.Moderate), CancellationToken.None);
        var usage = new UsageLedger(time, () => new BudgetLimits(Settings.DailyTokenBudget, Settings.MaxTokensPerRun));
        usage.RecordReported("classic", "Gemini", "gemini-2.5-flash", 18_420, 2_310, UsageModality.Text);
        usage.RecordReported("task", "Gemini", "gemini-2.5-flash", 9_870, 1_140, UsageModality.Text);
        usage.RecordReported("classic", "Ollama", "qwen3:8b", 1_200, 300, UsageModality.Text);
        var workflows = new WorkflowLibrary(null, time);   // in memory only
        SeedWorkflows(workflows, time);
        var model = new TaskCenterModel(tasks, steps, new TaskCommands(tasks, _ => { }, _ => { }), approvals, usage, workflows,
            () => new BudgetLimits(Settings.DailyTokenBudget, Settings.MaxTokensPerRun),
            tool => Host!.Registry.TryGet(tool, out var t) && t!.Definition.Mutates);
        var center = new TaskCenterView(model, _ => { }, _ => false);
        main.UseTaskCenter(center);

        main.Width = 1180; main.Height = 820;
        main.ShowPage(Pages.Overview);
        await Settle(400);
        Shot(main, dir, "01-control-center-home.png", log);

        main.ShowPage(Pages.Tasks);
        await Settle(400);
        center.Tabs.SelectedIndex = 0;
        // pick the running task: it shows the current step and the unverified result
        foreach (var item in center.TaskList.Items) if (item is TaskRow { State: TaskState.Running }) { center.TaskList.SelectedItem = item; break; }
        await Settle(300);
        Shot(main, dir, "02-tasks.png", log);
        center.Tabs.SelectedIndex = 1;
        await Settle(300);
        Shot(main, dir, "03-needs-your-ok.png", log);
        center.Tabs.SelectedIndex = 2;
        await Settle(300);
        Shot(main, dir, "04-workflows.png", log);
        center.Tabs.SelectedIndex = 3;
        await Settle(300);
        Shot(main, dir, "05-usage.png", log);
        center.Tabs.SelectedIndex = 0;

        foreach (var (page, name) in new[] { (Pages.Voice, "06-settings-voice.png"), (Pages.Privacy, "07-settings-privacy.png"),
                     (Pages.Providers, "08-settings-providers.png"), (Pages.Studio, "09-companion-studio.png") })
        {
            main.ShowPage(page);
            await Settle(page == Pages.Studio ? 1200 : 400);
            Shot(main, dir, name, log);
        }
        main.ShowPage(Pages.Overview);

        // ---- approval card for a file organize (the real wording, from ApplyOrganizationTool.ApprovalFor) ----
        var approval = new ApprovalWindow(ApplyOrganizationTool.ApprovalFor(SampleOrganization(), Guid.NewGuid()), TimeSpan.FromMinutes(2))
            { WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40, Topmost = false, ShowActivated = false };
        approval.Show();
        await Settle(1300);   // Approve is enabled after 600 ms; the countdown appears after the first second
        Shot(approval, dir, "10-approval-organize.png", log);
        approval.Close();

        // ---- setup wizard, step 2 with the Gemini key guide ----
        wizard.Height = 900;
        wizard.GoTo(2);
        await Settle(200);
        wizard.ShowProviderGuide("Gemini");
        await Settle(400);
        Shot(wizard, dir, "11-setup-provider-guide.png", log);
        wizard.GoTo(1);
        await Settle(300);
        Shot(wizard, dir, "12-setup-live-consent.png", log);

        // ---- companion: listening with the live-audio badge, then asking for a yes ----
        companion.ApplyState(CompanionState.Listening);
        companion.ShowLiveAudio(LiveAudioIndicator.MicOpen);
        companion.ShowTask(new CompanionTaskResult("desktop_apply_organization", "Organize Desktop", ExecutionStatus.Verified,
            "Moved 7 of 7 files into 4 folders. Say \"undo that\" to put them back."));
        await Settle(900);
        ShotOnDesktop(companion, dir, "13-companion-listening.png", log);
        companion.HideTask();
        companion.ApplyState(CompanionState.AwaitingYes);
        companion.ShowQuestion("Move 3 old screenshots from your Desktop to the Recycle Bin? Say \"yes\" or \"no\".");
        companion.ShowLiveAudio(LiveAudioIndicator.Sending);
        await Settle(900);
        ShotOnDesktop(companion, dir, "14-companion-asks.png", log);
        companion.ClearQuestion();
        companion.ShowTask(new CompanionTaskResult("ui_invoke", "Click \"Save\" in Notepad", ExecutionStatus.Unverified, ""));
        companion.ShowLiveAudio(LiveAudioIndicator.Off);
        companion.ApplyState(CompanionState.Off);
        await Settle(900);
        ShotOnDesktop(companion, dir, "15-companion-unverified.png", log);
        companion.HideTask();

        // ---- the one-time live consent dialog (a Windows message box: captured with PrintWindow, then answered "No") ----
        await CaptureConsentDialogAsync(Path.Combine(dir, "16-live-consent-dialog.png"), log);
    }

    private static void SeedSamples(TaskService tasks, TaskGrantIssuer grants, ActiveSteps steps)
    {
        CommandEnvelope Said(string w) => new(Guid.NewGuid(), Guid.NewGuid(), w, RunAuthority.HashTranscript(w), "en-US", [], DateTimeOffset.UtcNow, VoxStride.Contracts.InputMode.Typed, null, null);
        var docs = SampleRoot + @"\Documents";
        TaskRecord Add(string goal, int priority = 0)
        {
            var t = tasks.Accept(Said(goal), priority);
            tasks.Authorize(t.Id, grants.Issue(Said(goal), t.Id, ["files_create_document", "files_move"], [docs], TimeSpan.FromHours(1)));
            return t;
        }
        var done = Add("Make a one-page summary of Quarterly report.docx", 2);
        tasks.StartNext();
        tasks.Checkpoint(done.Id, new StepReceipt("s1", "files_read_document", ToolOutcome.Success, false, "Read Quarterly report.docx (12 pages).", [], null, DateTimeOffset.UtcNow, false));
        tasks.Checkpoint(done.Id, new StepReceipt("s2", "files_create_document", ToolOutcome.Success, true, "Created Quarterly summary.docx.", [docs + @"\Quarterly summary.docx"], "rb-1", DateTimeOffset.UtcNow));
        tasks.Complete(done.Id, "Finished: 1 change(s) verified.");
        var running = Add("Sort the invoices in Documents into folders by month", 1);
        tasks.StartNext();
        tasks.Checkpoint(running.Id, new StepReceipt("s1", "files_move", ToolOutcome.Success, true, "Moved 4 files into Invoices\\2026-10.", [docs + @"\Invoices\2026-10\Invoice 1041.pdf"], "rb-2", DateTimeOffset.UtcNow));
        tasks.Checkpoint(running.Id, new StepReceipt("s2", "files_move", ToolOutcome.Unknown, false, "Moved 2 files into Invoices\\2026-11.", [docs + @"\Invoices\2026-11\Invoice 1050.pdf"], null, DateTimeOffset.UtcNow));
        steps.Begin(running.Id, "s3", "files_move", [new ResourceClaim(DesktopResources.UserFiles, ResourceAccess.Write)]);
        var paused = Add("Draft the weekly team update from Meeting notes.docx");
        tasks.Pause(paused.Id);
        Add("Compare the two price lists in Downloads", -1);
    }

    private static void SeedWorkflows(WorkflowLibrary library, TimeProvider time)
    {
        WorkflowStep Step(string id, string tool, bool mutates, RiskTier risk, params string[] dependsOn) =>
            new(id, tool, new JsonObject(), mutates, risk, "done", "sample", dependsOn, [], null);
        var now = time.GetUtcNow();
        library.Add(new WorkflowDefinition("wf-sample1", "Weekly sales report", 1, WorkflowState.Active, now, now, "learned from a finished task",
            [new WorkflowParameter("salesFile", "file", "The sales spreadsheet for this week")],
            [Step("s1", "files_read_document", false, RiskTier.Read), Step("s2", "files_edit_workbook", true, RiskTier.LowReversible, "s1"),
             Step("s3", "files_create_document", true, RiskTier.LowReversible, "s2")], DryRunPassed: true));
        library.Add(new WorkflowDefinition("wf-sample2", "Tidy my Downloads", 1, WorkflowState.Candidate, now, now, "learned from a finished task", [],
            [Step("s1", "desktop_preview_organization", false, RiskTier.Read), Step("s2", "desktop_apply_organization", true, RiskTier.Moderate, "s1")]));
        library.Add(new WorkflowDefinition("wf-sample3", "Morning news summary", 1, WorkflowState.Disabled, now, now, "saved by voice", [],
            [Step("s1", "web_research", false, RiskTier.Read), Step("s2", "editor_write_new_document", true, RiskTier.LowReversible, "s1")], DryRunPassed: true));
    }

    private static OrganizationManifest SampleOrganization()
    {
        var root = SampleRoot + @"\Desktop";
        OrganizeItem I(string name, string category) => new(Path.Combine(root, name), Path.Combine(root, category, name), category, 1024, DateTime.UtcNow);
        var items = new List<OrganizeItem>
        {
            I("Quarterly report.docx", "Documents"), I("Meeting notes.docx", "Documents"), I("Budget 2026.xlsx", "Spreadsheets"),
            I("Invoice 1041.pdf", "PDFs"), I("Invoice 1050.pdf", "PDFs"), I("Holiday photo.jpg", "Images"), I("Team logo.png", "Images"),
        };
        return new OrganizationManifest("m-000000000001", root, items,
            [new SkippedItem(Path.Combine(root, "Projects"), "folder"), new SkippedItem(Path.Combine(root, "Backup.zip"), "excluded")],
            [Path.Combine(root, "Documents"), Path.Combine(root, "Spreadsheets"), Path.Combine(root, "PDFs"), Path.Combine(root, "Images")],
            "sample", DateTimeOffset.UtcNow);
    }

    private void Shot(Window w, string dir, string name, List<string> log)
    {
        // the accessibility audit tabbed through every page and left them scrolled; pictures start at the top
        w.UpdateLayout();
        foreach (var sv in Descendants(w).OfType<ScrollViewer>()) if (sv.IsVisible) sv.ScrollToTop();
        w.UpdateLayout();
        // Fluent windows without their own background get the system backdrop on screen; the picture uses the theme's
        // window background so the text stays readable (RenderTargetBitmap can't draw the backdrop)
        if (w.Background is null or SolidColorBrush { Color.A: < 255 }) w.Background = (Brush)FindResource("Vx.WindowBackground");
        try { Save(Render(w, 1.0), Path.Combine(dir, name)); log.Add(name); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException) { log.Add($"{name}: failed ({ex.GetType().Name}: {ex.Message})"); }
    }

    /// <summary>The companion has a transparent window: it is drawn over a plain desktop-like background.</summary>
    private void ShotOnDesktop(Window w, string dir, string name, List<string> log)
    {
        try
        {
            w.UpdateLayout();
            var content = (FrameworkElement)w.Content;
            double width = content.ActualWidth, height = content.ActualHeight;
            var bmp = new RenderTargetBitmap((int)Math.Max(1, width), (int)Math.Max(1, height), 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = new LinearGradientBrush(Color.FromRgb(0x1E, 0x3A, 0x6E), Color.FromRgb(0x5B, 0x8F, 0xC9), 90);
                dc.DrawRectangle(bg, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
            }
            bmp.Render(dv);
            Save(bmp, Path.Combine(dir, name));
            log.Add(name);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException) { log.Add($"{name}: failed ({ex.GetType().Name}: {ex.Message})"); }
    }

    // ---------- the native consent message box ----------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint h, nint hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint h, uint msg, nint w, nint l);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private async Task CaptureConsentDialogAsync(string path, List<string> log)
    {
        var name = Path.GetFileName(path);
        var watcher = Task.Run(() =>
        {
            nint h = 0;
            for (var i = 0; i < 100 && h == 0; i++) { Thread.Sleep(100); h = FindWindow("#32770", LiveConsentTitle); }
            if (h == 0) return "dialog not found";
            Thread.Sleep(700);
            string result;
            try
            {
                GetWindowRect(h, out var r);
                using var bmp = new System.Drawing.Bitmap(Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top));
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    var hdc = g.GetHdc();
                    try { result = PrintWindow(h, hdc, 2 /* PW_RENDERFULLCONTENT */) ? "ok" : "PrintWindow failed"; }
                    finally { g.ReleaseHdc(hdc); }
                }
                if (result == "ok") bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch (Exception ex) { result = ex.GetType().Name + ": " + ex.Message; }
            for (var i = 0; i < 20 && FindWindow("#32770", LiveConsentTitle) == h; i++)
            {
                PostMessage(h, 0x0111 /* WM_COMMAND */, 7 /* IDNO */, 0);   // the answer is always "No": nothing is consented
                Thread.Sleep(250);
            }
            return result;
        });
        var said = AskTopmost(LiveConsentQuestion, LiveConsentTitle);
        var outcome = await watcher;
        log.Add(outcome == "ok" && !said ? name : $"{name}: {outcome}{(said ? " (unexpected yes)" : "")}");
    }
}
