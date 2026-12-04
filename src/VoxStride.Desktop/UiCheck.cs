using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Ux;

namespace VoxStride.Desktop;

/// <summary>
/// U10 accessibility and DPI check (<c>VoxStride.exe --ui-check --out DIR [--hold READY RELEASE]</c>), run by the Windows CI
/// tests (with <c>--shots DIR</c> it also saves the README screenshots, see UiScreenshots.cs). It opens the real Control Center (every section), the setup wizard (every step), the companion window and a task
/// center filled with synthetic tasks (an in-memory store: nothing is written to the user's task list), then:
/// <list type="bullet">
/// <item>names: every visible, enabled interactive element has an automation name (WPF automation peers = what UI
/// Automation and screen readers get), not a type name;</item>
/// <item>keyboard: each one can take focus and Tab reaches it (list items, tabs and radio groups count as reached when
/// their container is, as Tab enters those once and arrows move inside);</item>
/// <item>DPI: at 100/150/200 % (VisualTreeHelper.SetRootDpi) the windows' minimum sizes fit a 1080p screen and every
/// interactive element is inside the window or inside a scrollable area; a PNG per scale is saved for visual review.</item>
/// </list>
/// With <c>--hold</c> it writes READY after the windows are up and waits (at most 90 s) for RELEASE, so the test can walk
/// the real UI Automation tree out of process. Nothing on the PC is changed; no settings are saved.
/// </summary>
public partial class App
{
    private sealed class DenyAll : IUserApproval
    {
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<Approval?>(null);
    }

    private sealed record Report(string Window, string Page, int Elements, int TabReached, IReadOnlyList<string> Findings);

    private async Task<int> RunUiCheckAsync(string[] args)
    {
        var outDir = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "voxstride-ui-check");
        var hold = args.SkipWhile(a => a != "--hold").Skip(1).Take(2).ToArray();
        Directory.CreateDirectory(outDir);
        DiagnosticsLog.Start(includeContent: false);
        var reports = new List<Report>();
        var dpi = new List<object>();
        try
        {
            Settings = new AppSettings { FirstRunCompleted = true, ActiveProvider = null, SpeakResults = false, WakeWordEnabled = false, LiveMode = false, CompanionVisible = true };
            // screenshots show the app as users see it: the default theme (Signature Dark) with the Fluent controls the normal start applies
            if (args.Contains("--shots")) ThemeManager.Apply("signature-dark");
            Host = new AppHost(Settings, new DenyAll(), enableSpeech: false);

            // 1) the Control Center, every section
            var main = new MainWindow(this, _vm) { Width = 1100, Height = 760, Left = 20, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
            main.Show(); main.Activate();
            await Settle();
            var pages = new[] { "Overview", "Tasks", "Companion Studio", "AI models and providers", "Voice and conversation", "Activity and history", "Memory and personality", "Integrations", "Privacy and security", "Appearance", "System and diagnostics", "Full control" };
            for (var i = 0; i < pages.Length; i++)
            {
                main.ShowPage(i);
                await Settle(i == Pages.Studio ? 800 : 200);
                reports.Add(Audit(main, "Control Center", pages[i]));
            }

            // 2) the task center with synthetic tasks (in memory)
            var time = TimeProvider.System;
            var grants = new TaskGrantIssuer(time);
            var tasks = new TaskService(new InMemoryTaskStore(), grants, time);
            var steps = new ActiveSteps(time);
            Seed(tasks, grants, steps);
            var center = new TaskCenterView(new TaskCenterModel(tasks, steps, new TaskCommands(tasks, _ => { }, _ => { }), new PendingApprovals(new DenyAll(), time)),
                _ => { }, _ => false);
            var host = new Window { Title = "VoxStride task center check", Content = center, Width = 1000, Height = 720, Left = 40, Top = 40, Background = (Brush)FindResource("Vx.WindowBackground") };
            host.Show(); host.Activate();
            await Settle(300);
            foreach (TabItem tab in center.Tabs.Items)
            {
                center.Tabs.SelectedItem = tab;
                await Settle(200);
                reports.Add(Audit(host, "Task center", (string)tab.Header));
            }
            center.Tabs.SelectedIndex = 0;

            // 3) the setup wizard, every step (closing it without Finish saves nothing)
            var wizard = new SetupWizard(this) { Left = 60, Top = 60, WindowStartupLocation = WindowStartupLocation.Manual };
            wizard.Show(); wizard.Activate();
            for (var step = 1; step <= 4; step++)
            {
                await Settle(200);
                reports.Add(Audit(wizard, "Setup", "Step " + step));
                if (step < 4) wizard.GoTo(step + 1);
            }
            wizard.GoTo(2);

            // 4) the companion window (no live session: nothing is streamed)
            var companion = new CompanionWindow(this) { Left = 1200, Top = 100 };
            companion.Show(); companion.Activate();
            await Settle(300);
            reports.Add(Audit(companion, "Companion", "bar"));

            // 5) DPI: minimum sizes and clipping at 100/150/200 %
            foreach (var scale in new[] { 1.0, 1.5, 2.0 })
            {
                foreach (var (w, name) in new (Window, string)[] { (main, "control-center"), (wizard, "setup") })
                {
                    var fit = AccessibilityAudit.FitsAtScale(w.MinWidth, w.MinHeight, 1920, 1080, scale);
                    VisualTreeHelper.SetRootDpi(w, new DpiScale(scale, scale));
                    w.Width = Math.Max(w.MinWidth, fit.WorkWidth); w.Height = Math.Max(w.MinHeight, fit.WorkHeight);
                    if (w == main) main.ShowPage(Pages.Tasks);
                    await Settle(250);
                    var clipped = Clipped(w);
                    Save(Render(w, scale), Path.Combine(outDir, $"{name}-{(int)(scale * 100)}.png"));
                    dpi.Add(new { window = name, scale, fits = fit.Fits, workWidth = Math.Round(fit.WorkWidth), workHeight = Math.Round(fit.WorkHeight), clipped });
                    VisualTreeHelper.SetRootDpi(w, new DpiScale(1, 1));
                }
            }
            main.Width = 1100; main.Height = 760; main.ShowPage(Pages.Tasks);

            // 6) optional README screenshots (sample data in memory; see UiScreenshots.cs), after the audit so they don't change it
            var shots = args.SkipWhile(a => a != "--shots").Skip(1).FirstOrDefault();
            if (shots is not null)
            {
                var saved = new List<string>();
                await SaveScreenshotsAsync(shots, main, wizard, companion, saved);
                File.WriteAllText(Path.Combine(shots, "shots.json"), JsonSerializer.Serialize(new { shots = saved, note = "Real VoxStride windows at 100 % on the CI runner, filled with in-memory sample data only." }, new JsonSerializerOptions { WriteIndented = true }));
            }

            if (hold.Length == 2)
            {
                File.WriteAllText(hold[0], Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                for (var i = 0; i < 900 && !File.Exists(hold[1]); i++) await Task.Delay(100);
            }

            var findings = reports.SelectMany(r => r.Findings.Select(f => $"{r.Window} › {r.Page}: {f}")).ToList();
            var dpiOk = dpi.All(d => (bool)d.GetType().GetProperty("fits")!.GetValue(d)! && ((IReadOnlyList<string>)d.GetType().GetProperty("clipped")!.GetValue(d)!).Count == 0);
            var ok = findings.Count == 0 && dpiOk;
            File.WriteAllText(Path.Combine(outDir, "ui-check.json"), JsonSerializer.Serialize(new
            {
                status = ok ? "passed" : "failed",
                windows = reports.Select(r => new { r.Window, r.Page, r.Elements, r.TabReached, r.Findings }),
                findings,
                dpi,
                note = "Names and keyboard reachability from WPF automation peers and Tab traversal; DPI by VisualTreeHelper.SetRootDpi on a 96-DPI CI desktop (real per-monitor DPI and screen readers are owner checks).",
            }, new JsonSerializerOptions { WriteIndented = true }));
            foreach (var w in new Window[] { companion, wizard, host, main }) { try { w.Close(); } catch (InvalidOperationException) { } }
            IsExiting = true;
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(outDir, "ui-check.json"), JsonSerializer.Serialize(new { status = "error", error = ex.ToString() }));
            return 2;
        }
    }

    private static async Task Settle(int ms = 150)
    {
        await Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await Task.Delay(ms);
    }

    /// <summary>Synthetic tasks in every state, with receipts, a running step and an approval-free fixture.</summary>
    private static void Seed(TaskService tasks, TaskGrantIssuer grants, ActiveSteps steps)
    {
        CommandEnvelope Said(string w) => new(Guid.NewGuid(), Guid.NewGuid(), w, RunAuthority.HashTranscript(w), "en-US", [], DateTimeOffset.UtcNow, VoxStride.Contracts.InputMode.Typed, null, null);
        var root = Path.Combine(Path.GetTempPath(), "voxstride-ui-check-fixture");
        TaskRecord Add(string goal, int priority = 0)
        {
            var t = tasks.Accept(Said(goal), priority);
            tasks.Authorize(t.Id, grants.Issue(Said(goal), t.Id, ["files_create_document"], [root], TimeSpan.FromHours(1)));
            return t;
        }
        var done = Add("Make a one-page summary of the fixture notes", 2);
        tasks.StartNext();
        tasks.Checkpoint(done.Id, new StepReceipt("s1", "files_list", ToolOutcome.Success, false, "listed", [], null, DateTimeOffset.UtcNow, false));
        tasks.Checkpoint(done.Id, new StepReceipt("s2", "files_create_document", ToolOutcome.Success, true, "Created summary.docx.", [Path.Combine(root, "summary.docx")], "rb-1", DateTimeOffset.UtcNow));
        tasks.Complete(done.Id, "Finished: 1 change(s) verified.");
        var running = Add("Sort the fixture invoices by month", 1);
        tasks.StartNext();
        tasks.Checkpoint(running.Id, new StepReceipt("s1", "files_move", ToolOutcome.Unknown, false, "Moved 2 files.", [Path.Combine(root, "a.pdf")], null, DateTimeOffset.UtcNow));
        steps.Begin(running.Id, "s2", "files_move", [new ResourceClaim(DesktopResources.UserFiles, ResourceAccess.Write)]);
        var paused = Add("Draft the weekly fixture report");
        tasks.Pause(paused.Id);
        Add("Compare two fixture price lists", -1);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            yield return d;
            if (d is not Visual and not System.Windows.Media.Media3D.Visual3D) continue;
            for (var i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
    }

    /// <summary>Parts of a control's own template (a combo box's drop-down button, a slider's thumb) are checked as the control.</summary>
    private static bool IsTemplatePart(FrameworkElement e) =>
        e.TemplatedParent is ComboBox or Slider or TextBoxBase or PasswordBox or ScrollBar or ScrollViewer or ProgressBar;

    private static bool IsInteractive(FrameworkElement e) =>
        e is ButtonBase or TextBoxBase or PasswordBox or ComboBox or Slider or ListBoxItem or TabItem && !IsTemplatePart(e);

    /// <summary>Where Tab "reaches" an element: list items, tabs and radio groups through their container.</summary>
    private static string ReachKey(FrameworkElement e) => e switch
    {
        _ when e.TemplatedParent is ComboBox combo => Key(combo),      // an editable combo box takes focus in its text part
        ListBoxItem li when ItemsControl.ItemsControlFromItemContainer(li) is { } list => Key(list),
        TabItem ti when ti.Parent is TabControl tc => Key(tc),
        RadioButton rb when !string.IsNullOrEmpty(rb.GroupName) => "radio:" + rb.GroupName,
        _ => Key(e),
    };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string> Keys = new();
    private static int _keySeq;
    private static string Key(FrameworkElement e) => Keys.GetValue(e, x => $"{x.GetType().Name}#{(string.IsNullOrEmpty(((FrameworkElement)x).Name) ? "" : ((FrameworkElement)x).Name)}#{Interlocked.Increment(ref _keySeq)}");

    private Report Audit(Window w, string window, string page)
    {
        w.UpdateLayout();
        var elements = Descendants(w).OfType<FrameworkElement>().Where(e => IsInteractive(e) && e.IsVisible && e.IsEnabled && e.ActualWidth > 0).ToList();
        // Tab traversal over the real focus engine
        var reached = new HashSet<string>(StringComparer.Ordinal);
        w.Activate();
        Keyboard.ClearFocus();
        var first = elements.FirstOrDefault(e => e.Focusable);
        first?.Focus();
        if (Keyboard.FocusedElement is FrameworkElement start)
        {
            var current = start;
            for (var i = 0; i < 800; i++)
            {
                reached.Add(ReachKey(current));
                current.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                if (Keyboard.FocusedElement is not FrameworkElement next || ReferenceEquals(next, start) || !IsDescendantOf(next, w)) break;
                current = next;
            }
        }
        var audit = elements.Select(e =>
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(e);
            var name = peer?.GetName() ?? "";
            var focusable = peer?.IsKeyboardFocusable() ?? e.Focusable;
            return new A11yElement(ReachKey(e), e.GetType().Name, name, true, focusable, true, true);
        }).ToList();
        var findings = AccessibilityAudit.Check(audit, reached).Select(f => f.ToString()).ToList();
        return new Report(window, page, elements.Count, reached.Count, findings);
    }

    private static bool IsDescendantOf(DependencyObject d, Window w) => Window.GetWindow(d) == w;

    /// <summary>Interactive elements outside the window that no scrollable area can bring into view.</summary>
    private static List<string> Clipped(Window w)
    {
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        var list = new List<string>();
        foreach (var e in Descendants(root).OfType<FrameworkElement>().Where(e => IsInteractive(e) && e.IsVisible && e.ActualWidth > 0))
        {
            if (FindAncestor<ScrollViewer>(e) is not null || FindAncestor<Popup>(e) is not null) continue;   // reachable by scrolling
            Rect r;
            try { r = e.TransformToAncestor(root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)); }
            catch (InvalidOperationException) { continue; }
            if (r.Right > bounds.Right + 1 || r.Bottom > bounds.Bottom + 1 || r.Left < -1 || r.Top < -1)
                list.Add($"{e.GetType().Name} '{UIElementAutomationPeer.CreatePeerForElement(e)?.GetName()}' at {r.Left:0},{r.Top:0}");
        }
        return list;
    }

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is T t) return t;
        return null;
    }

    private static BitmapSource Render(Window w, double scale)
    {
        w.UpdateLayout();
        var content = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)Math.Max(1, content.ActualWidth * scale), (int)Math.Max(1, content.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background ?? Brushes.Black, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        }
        bmp.Render(dv);
        return bmp;
    }
}
