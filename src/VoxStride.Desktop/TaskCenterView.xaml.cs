using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VoxStride.Contracts;
using VoxStride.Core.Tasks;
using VoxStride.Core.Ux;

namespace VoxStride.Desktop;

/// <summary>
/// The task center (U10): background tasks with their current step, the resource being acted on, controls, receipts and
/// evidence; approvals waiting for the user; the workflow library; and usage. All logic is in
/// <see cref="TaskCenterModel"/> (Core, unit-tested); this view only renders it. Updates come from the model's events,
/// coalesced into one refresh per dispatcher turn, and only while the view is visible (no timers, no polling).
/// Buttons call the same <see cref="TaskCommands"/> as the voice functions; nothing here grants permission.
/// </summary>
public partial class TaskCenterView : UserControl, IDisposable
{
    private readonly TaskCenterModel _model;
    private readonly Action<string> _submit;
    private readonly Func<string, bool> _confirm;
    private TaskCenterArea _dirty = TaskCenterArea.All;
    private bool _refreshQueued;
    private Guid? _selected;

    public TaskCenterView(TaskCenterModel model, Action<string> submitUserText, Func<string, bool> confirm)
    {
        _model = model;
        _submit = submitUserText;
        _confirm = confirm;
        InitializeComponent();
        UsageDisclaimer.Text = UsageView.Disclaimer;
        _model.Changed += OnModelChanged;
        IsVisibleChanged += (_, _) => { if (IsVisible) Queue(TaskCenterArea.None); };
        Loaded += (_, _) => Refresh();
    }

    /// <summary>For tests and the UI check: the model behind the view.</summary>
    public TaskCenterModel Model => _model;

    private void OnModelChanged(TaskCenterArea area) => Dispatcher.BeginInvoke(() => Queue(area));

    private void Queue(TaskCenterArea area)
    {
        _dirty |= area;
        if (_refreshQueued || !IsVisible) return;                 // hidden: refreshed when shown again
        _refreshQueued = true;
        Dispatcher.BeginInvoke(Refresh, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Re-renders the areas that changed.</summary>
    public void Refresh()
    {
        _refreshQueued = false;
        var dirty = _dirty;
        _dirty = TaskCenterArea.None;
        if (dirty.HasFlag(TaskCenterArea.Tasks)) RefreshTasks();
        if (dirty.HasFlag(TaskCenterArea.Approvals)) RefreshApprovals();
        if (dirty.HasFlag(TaskCenterArea.Workflows) && Tabs.SelectedItem == WorkflowsTab) RefreshWorkflows();
        else if (dirty.HasFlag(TaskCenterArea.Workflows)) _dirty |= TaskCenterArea.Workflows;   // rendered when its tab is opened
        if (dirty.HasFlag(TaskCenterArea.Usage) && Tabs.SelectedItem == UsageTab) RefreshUsage();
        else if (dirty.HasFlag(TaskCenterArea.Usage)) _dirty |= TaskCenterArea.Usage;
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Tabs) || !IsLoaded) return;
        if (Tabs.SelectedItem == WorkflowsTab && _dirty.HasFlag(TaskCenterArea.Workflows)) { _dirty &= ~TaskCenterArea.Workflows; RefreshWorkflows(); }
        if (Tabs.SelectedItem == UsageTab && _dirty.HasFlag(TaskCenterArea.Usage)) { _dirty &= ~TaskCenterArea.Usage; RefreshUsage(); }
    }

    // ---------------- tasks ----------------

    private void RefreshTasks()
    {
        var rows = _model.Tasks();
        var keep = _selected;
        TaskList.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var sel = rows.FirstOrDefault(r => r.Id == keep) ?? rows.FirstOrDefault();
        TaskList.SelectedItem = sel;
        ShowDetails(sel);
    }

    private void TaskList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TaskList.SelectedItem is TaskRow r) ShowDetails(r);
    }

    private void ShowDetails(TaskRow? r)
    {
        _selected = r?.Id;
        Details.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        if (r is null) return;
        DetailTitle.Text = r.Title;
        DetailState.Text = $"{r.StateLabel} · task {r.ShortId} · priority {r.Priority}" + (r.IsWorkflow ? " · saved workflow" : "");
        DetailNow.Text = r.CurrentStep is null ? "" : $"Now: {r.CurrentStep} — using {r.ActingOn}.";
        DetailNow.Visibility = r.CurrentStep is null ? Visibility.Collapsed : Visibility.Visible;
        DetailOutcome.Text = r.OutcomeLabel is null ? "" : "Result so far: " + r.OutcomeLabel;
        DetailProgress.Text = r.Progress;
        DetailNote.Text = r.Note;
        ActionButtons.Children.Clear();
        foreach (var a in r.Actions)
        {
            var b = new Button { Content = TaskCommands.Label(a), Style = (Style)FindResource("PlainButton"), Margin = new Thickness(0, 0, 8, 6), Tag = a };
            AutomationProperties.SetHelpText(b, TaskCommands.Help(a));
            b.Click += Action_Click;
            ActionButtons.Children.Add(b);
        }
        Receipts.ItemsSource = _model.History(r.Id);
    }

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } id || sender is not Button { Tag: TaskAction a }) return;
        if (a == TaskAction.Cancel && !_confirm("Cancel this task? Steps already done stay done; nothing else will run.")) return;
        if (a == TaskAction.RunAgain && _model.WordsFor(id, a) is { } words
            && !_confirm("VoxStride will be asked, exactly as if you said it:\n\n\"" + words + "\"\n\nSend this?")) return;
        var r = _model.Do(id, a);
        ActionResult.Text = (r.Ok ? "" : "✖ ") + r.Message;
        Log.Info("ui", $"task center {a} task={id.ToString("N")[..8]} ok={r.Ok} code={r.Code ?? "-"}");
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ReceiptRow step } || TaskList.SelectedItem is not TaskRow task) return;
        _submit(TaskCenterModel.UndoWords(task, step));
        ActionResult.Text = "Asked VoxStride to undo that step. It checks first and tells you what it did.";
    }

    // ---------------- approvals ----------------

    private void RefreshApprovals()
    {
        var list = _model.Approvals();
        ApprovalList.ItemsSource = list;
        NoApprovals.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApprovalsTab.Header = list.Count == 0 ? "Needs your OK" : $"Needs your OK ({list.Count})";
        AutomationProperties.SetName(ApprovalsTab, list.Count == 0 ? "Approvals waiting for you: none" : $"Approvals waiting for you: {list.Count}");
    }

    // ---------------- workflows ----------------

    private void RefreshWorkflows()
    {
        var rows = _model.Workflows();
        WorkflowList.ItemsSource = rows;
        NoWorkflows.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Workflow(object sender, WorkflowAction a)
    {
        if (sender is not FrameworkElement { DataContext: WorkflowRow w }) return;
        if (a == WorkflowAction.Delete && !_confirm($"Delete the workflow \"{w.Name}\" and its reminders?")) return;
        var (ok, message) = _model.Workflow(w.Id, a);
        WorkflowResult.Text = (ok ? "" : "✖ ") + message;
    }

    private void WorkflowEnable_Click(object sender, RoutedEventArgs e) => Workflow(sender, WorkflowAction.Enable);
    private void WorkflowDisable_Click(object sender, RoutedEventArgs e) => Workflow(sender, WorkflowAction.Disable);
    private void WorkflowDelete_Click(object sender, RoutedEventArgs e) => Workflow(sender, WorkflowAction.Delete);

    // ---------------- usage ----------------

    private void RefreshUsage()
    {
        var u = _model.Usage();
        UsageLimits.Text = u.LimitsText;
        UsageToday.ItemsSource = u.Today;
        UsageSession.ItemsSource = u.Session;
        UsageLast.ItemsSource = u.LastRun;
        UsageTasks.ItemsSource = u.ByTask;
        UsageEmpty.Visibility = u.Session.Count == 0 && u.Today.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Dispose()
    {
        _model.Changed -= OnModelChanged;
        _model.Dispose();
    }
}
