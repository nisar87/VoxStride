using System.Globalization;
using VoxStride.Contracts;
using VoxStride.Core.Tasks;
using VoxStride.Core.Usage;
using VoxStride.Core.Workflows;

namespace VoxStride.Core.Ux;

/// <summary>One task as the task center lists it. Built only from the stored record and real step events.</summary>
public sealed record TaskRow(
    Guid Id,
    string ShortId,
    string Title,
    TaskState State,
    string StateLabel,
    int Priority,
    string Note,
    string Progress,
    ExecutionStatus? Outcome,
    string? OutcomeLabel,
    string? CurrentStep,
    string? ActingOn,
    IReadOnlyList<TaskAction> Actions,
    DateTimeOffset UpdatedAt,
    bool IsWorkflow,
    bool HasUndo)
{
    /// <summary>One line for screen readers and list automation names.</summary>
    public string Spoken => $"{Title}. {StateLabel}." + (CurrentStep is null ? "" : $" Now: {CurrentStep}, using {ActingOn}.") + (OutcomeLabel is null ? "" : $" Result: {OutcomeLabel}.") + $" {Progress}";
}

/// <summary>A human-readable step receipt (B46). Reads show only what kind of step it was (their results may contain
/// private or untrusted content); changes show the tool's own summary, cleaned and bounded, plus the changed items.</summary>
public sealed record ReceiptRow(string When, string Step, ExecutionStatus Status, string StatusLabel, string Mark, string Summary, IReadOnlyList<string> Evidence, bool CanUndo)
{
    public string Spoken => $"{Step}: {StatusLabel}. {Summary}" + (Evidence.Count == 0 ? "" : " Changed: " + string.Join(", ", Evidence));
}

[Flags]
public enum TaskCenterArea { None = 0, Tasks = 1, Approvals = 2, Usage = 4, Workflows = 8, All = 15 }

/// <summary>
/// The task center's view-model (U10), kept in Core so it is testable without WPF. It listens to the real sources —
/// <see cref="TaskService.Changed"/>, <see cref="ActiveSteps"/>, <see cref="PendingApprovals"/>, <see cref="UsageLedger.Recorded"/>
/// and <see cref="WorkflowLibrary.Changed"/> — and raises one <see cref="Changed"/> per change with the area that changed;
/// there is no polling. Created when the Tasks page is first opened and disposed with it (unsubscribes everything).
/// It shows the concise plan state, decisions, verified results and limits; never model reasoning.
/// </summary>
public sealed class TaskCenterModel : IDisposable
{
    public const int MaxFinishedShown = 50;
    public const int MaxEvidence = 10;
    private readonly TaskService _tasks;
    private readonly ActiveSteps _steps;
    private readonly PendingApprovals? _approvals;
    private readonly UsageLedger? _usage;
    private readonly WorkflowLibrary? _workflows;
    private readonly Func<BudgetLimits>? _limits;
    private readonly Func<string, bool> _mutates;
    private readonly Func<Guid, Guid?> _taskOfRun;
    private readonly Action<TaskRecord> _onTask;
    private readonly Action _onSteps, _onApprovals, _onWorkflows;
    private readonly Action<UsageRecord> _onUsage;
    private bool _disposed;

    public TaskCommands Commands { get; }

    /// <summary>Raised on the thread that made the change; UIs coalesce and marshal.</summary>
    public event Action<TaskCenterArea>? Changed;

    public TaskCenterModel(TaskService tasks, ActiveSteps steps, TaskCommands commands, PendingApprovals? approvals = null, UsageLedger? usage = null,
        WorkflowLibrary? workflows = null, Func<BudgetLimits>? limits = null, Func<string, bool>? mutates = null, Func<Guid, Guid?>? taskOfRun = null)
    {
        _taskOfRun = taskOfRun ?? (_ => null);
        _tasks = tasks; _steps = steps; Commands = commands; _approvals = approvals; _usage = usage; _workflows = workflows; _limits = limits;
        _mutates = mutates ?? (_ => true);
        _onTask = _ => Raise(TaskCenterArea.Tasks);
        _onSteps = () => Raise(TaskCenterArea.Tasks);
        _onApprovals = () => Raise(TaskCenterArea.Approvals | TaskCenterArea.Tasks);
        _onUsage = _ => Raise(TaskCenterArea.Usage);
        _onWorkflows = () => Raise(TaskCenterArea.Workflows);
        _tasks.Changed += _onTask;
        _steps.Changed += _onSteps;
        if (_approvals is not null) _approvals.Changed += _onApprovals;
        if (_usage is not null) _usage.Recorded += _onUsage;
        if (_workflows is not null) _workflows.Changed += _onWorkflows;
    }

    private void Raise(TaskCenterArea a)
    {
        if (_disposed) return;
        try { Changed?.Invoke(a); } catch (Exception ex) { Log.Warn("ux", "a task center listener failed", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tasks.Changed -= _onTask;
        _steps.Changed -= _onSteps;
        if (_approvals is not null) _approvals.Changed -= _onApprovals;
        if (_usage is not null) _usage.Recorded -= _onUsage;
        if (_workflows is not null) _workflows.Changed -= _onWorkflows;
        Changed = null;
    }

    // ---------------- tasks ----------------

    /// <summary>Unfinished tasks first (highest priority, oldest first), then the newest finished ones.</summary>
    public IReadOnlyList<TaskRow> Tasks()
    {
        // the shared order (U11-D review 3): the same one the voice readout uses and "the second task" counts in
        var ordered = TaskOrdering.ForUser(_tasks.All());
        var open = ordered.Where(t => !TaskStates.IsTerminal(t.State));
        var done = ordered.Where(t => TaskStates.IsTerminal(t.State)).Take(MaxFinishedShown);
        return open.Concat(done).Select(Row).ToList();
    }

    public TaskRow? Task(Guid id) => _tasks.Get(id) is { } t ? Row(t) : null;

    public TaskRow Row(TaskRecord t)
    {
        var step = t.State == TaskState.Running ? _steps.Of(t.Id) : null;
        var waiting = t.State == TaskState.Running && _approvals?.All().Any(a => _taskOfRun(a.RunId) == t.Id) == true;
        var outcome = Outcome(t);
        return new TaskRow(t.Id, TaskToolServices.ShortId(t), Title(t.Goal), t.State,
            waiting ? "Waiting for your OK" : StateLabel(t.State), t.Priority, SafeNote(t), Progress(t),
            outcome, outcome is { } o ? ExecutionStatuses.Label(o) : null,
            step?.Label, step?.ActingOn, TaskCommands.ActionsFor(t), t.UpdatedAt, t.Workflow is not null, t.Receipts.Any(r => r.RollbackRef is not null));
    }

    private static readonly System.Text.RegularExpressions.Regex FixedNotes = new(
        @"^(Waiting to start\.|Working on it\.|You said to continue\.|Resumed\.|Needs your OK to continue\.|Paused\.|Paused at your request\.|Cancelled\.|Cancelled at your request\.|" +
        @"Taking your new instruction into account\.|Stopped before it finished\.|Finished: \d+ change\(s\) verified\.|Finished without changing anything \(information only\)\.|" +
        @"Finished, but nothing could be verified\.|I couldn't finish this attempt; what's done so far is kept\.|I'm not making progress on this, so I've stopped\. Tell me how you'd like to proceed\.|" +
        @"The AI service couldn't complete this attempt \(it may be offline, busy or rate-limited\)\. Say continue to try again\.|" +
        @"VoxStride restarted\. \d+ verified step\(s\) are kept; say continue to let me carry on\.|" +
        System.Text.RegularExpressions.Regex.Escape(ExecutionStatuses.UnverifiedText) + @" Please check, then say continue\.)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The status note, only if it is one of the app's own fixed sentences. Other notes (a saved workflow's or planner's
    /// summary) can quote what a step read, so they are replaced by a neutral sentence (review fix 5, B46 rule).
    /// </summary>
    public static string SafeNote(TaskRecord t)
    {
        var note = t.StatusNote ?? "";
        if (note.Length == 0 || FixedNotes.IsMatch(note)) return note;
        return t.State switch
        {
            TaskState.NeedsAttention => "It stopped and needs you. Ask VoxStride \"why did the task stop?\" to hear the reason.",
            TaskState.Failed => "It stopped. Ask VoxStride why to hear the reason.",
            TaskState.Completed => "Finished.",
            _ => "",
        };
    }

    public static string StateLabel(TaskState s) => s switch
    {
        TaskState.Queued => "Waiting to start",
        TaskState.Running => "Working",
        TaskState.Paused => "Paused",
        TaskState.NeedsAttention => "Needs you",
        TaskState.Completed => "Finished",
        TaskState.Failed => "Stopped",
        _ => "Cancelled",
    };

    /// <summary>
    /// The task's result in the shared vocabulary, from its evidence only. Unfinished work without steps has none yet.
    /// A finished task whose changes were all verified is Verified; information-only is Completed; a stop with verified
    /// work is Partially completed; any unconfirmed change makes it Unverified (never "done").
    /// </summary>
    public static ExecutionStatus? Outcome(TaskRecord t)
    {
        var statuses = t.Receipts.Select(r => r.Status).ToList();
        var unverified = statuses.Contains(ExecutionStatus.Unverified);
        var verified = statuses.Count(s => s is ExecutionStatus.Verified or ExecutionStatus.PartiallyCompleted);
        var done = t.VerifiedSoFar.Count;
        switch (t.State)
        {
            case TaskState.Completed:
                if (unverified) return ExecutionStatus.Unverified;
                if (statuses.Contains(ExecutionStatus.PartiallyCompleted)) return ExecutionStatus.PartiallyCompleted;
                return verified > 0 ? ExecutionStatus.Verified : ExecutionStatus.Completed;
            case TaskState.Cancelled:
                if (unverified) return ExecutionStatus.Unverified;
                return done > 0 ? ExecutionStatus.PartiallyCompleted : ExecutionStatus.Cancelled;
            case TaskState.Failed:
                if (unverified) return ExecutionStatus.Unverified;
                return done > 0 ? ExecutionStatus.PartiallyCompleted : ExecutionStatus.Failed;
            default:
                if (unverified) return ExecutionStatus.Unverified;
                return done > 0 ? ExecutionStatus.PartiallyCompleted : null;
        }
    }

    public static string Progress(TaskRecord t)
    {
        int Count(params ExecutionStatus[] s) => t.Receipts.Count(r => s.Contains(r.Status));
        var parts = new List<string>();
        if (Count(ExecutionStatus.Verified) is > 0 and var v) parts.Add($"{v} change(s) verified");
        if (Count(ExecutionStatus.Completed) is > 0 and var c) parts.Add($"{c} information step(s) completed");
        if (Count(ExecutionStatus.PartiallyCompleted) is > 0 and var p) parts.Add($"{p} partly done");
        if (Count(ExecutionStatus.Unverified) is > 0 and var u) parts.Add($"{u} attempted but not verified");
        if (Count(ExecutionStatus.Failed) is > 0 and var f) parts.Add($"{f} failed");
        if (Count(ExecutionStatus.Cancelled) is > 0 and var x) parts.Add($"{x} cancelled");
        return parts.Count == 0 ? "No steps finished yet." : string.Join(", ", parts) + ".";
    }

    /// <summary>Step receipts, newest first, with evidence paths (B46).</summary>
    public IReadOnlyList<ReceiptRow> History(Guid taskId)
    {
        if (_tasks.Get(taskId) is not { } t) return [];
        return t.Receipts.Reverse().Select(r => Receipt(r, _mutates(r.Tool) && r.Mutates)).ToList();
    }

    public const string UnconfirmedPrefix = "Reported by the tool, not confirmed: ";

    public static ReceiptRow Receipt(StepReceipt r, bool mutates)
    {
        var status = r.Status;
        var summary = mutates
            ? Clean(r.Summary, 200)
            : status switch
            {
                ExecutionStatus.Completed => "Read information (nothing on your PC was changed). The details stay out of this list.",
                ExecutionStatus.Failed => "This read didn't work.",
                ExecutionStatus.Cancelled => "Stopped before it ran.",
                _ => "Read information.",
            };
        // the status label right above already says "Action attempted; outcome could not be verified." — the tool's own
        // summary ("Moved 2 files…") must still not read as done, so it is marked as an unconfirmed report, not repeated
        if (status == ExecutionStatus.Unverified)
            summary = summary.Replace(ExecutionStatuses.UnverifiedText, "", StringComparison.Ordinal).Trim() is { Length: > 0 } rest
                ? UnconfirmedPrefix + rest : UnconfirmedPrefix.TrimEnd(' ', ':');
        var evidence = r.ChangedResources.Take(MaxEvidence).Select(p => Clean(p, 260)).ToList();
        if (r.ChangedResources.Count > MaxEvidence) evidence.Add($"… and {r.ChangedResources.Count - MaxEvidence} more");
        return new ReceiptRow(r.At.ToLocalTime().ToString("t", CultureInfo.CurrentCulture), ToolLabels.Describe(r.Tool), status, ExecutionStatuses.Label(status),
            ExecutionStatuses.Mark(status), summary, evidence, r.RollbackRef is not null && status is ExecutionStatus.Verified or ExecutionStatus.PartiallyCompleted);
    }

    /// <summary>What a press of Undo asks for (sent to the conversation as the user's words; the tool's own undo checks
    /// whether the files are unchanged before anything moves back).</summary>
    public static string UndoWords(TaskRow task, ReceiptRow step) => $"Undo the step \"{step.Step}\" of background task {task.ShortId}.";

    public TaskCommandResult Do(Guid id, TaskAction a) => Commands.Execute(id, a);

    /// <summary>The exact words a Continue or Run-again press would send to the conversation (shown for confirmation first).</summary>
    public string? WordsFor(Guid id, TaskAction a) => _tasks.Get(id) is not { } t ? null : a switch
    {
        TaskAction.RunAgain => TaskCommands.RunAgainWords(t),
        TaskAction.Continue => TaskCommands.ContinueWords(t),
        _ => null,
    };

    // ---------------- approvals ----------------

    public IReadOnlyList<PendingApproval> Approvals() => _approvals?.All() ?? [];

    /// <summary>The task an approval belongs to (null for the conversation).</summary>
    public TaskRow? TaskOfApproval(PendingApproval a) => _taskOfRun(a.RunId) is { } id ? Task(id) : null;

    // ---------------- usage ----------------

    public UsageView Usage() => _usage is null ? UsageView.Empty : UsageDashboard.Build(_usage, OwnerTitle, _limits?.Invoke());

    private string? OwnerTitle(string owner)
    {
        if (!owner.StartsWith("task:", StringComparison.Ordinal) || !Guid.TryParseExact(owner[5..], "N", out var id)) return null;
        return _tasks.Get(id) is { } t ? Title(t.Goal) : "an earlier task";
    }

    // ---------------- workflows ----------------

    public IReadOnlyList<WorkflowRow> Workflows() => _workflows is null ? [] : WorkflowRows.Build(_workflows.All());

    public (bool Ok, string Message) Workflow(string id, WorkflowAction a) => _workflows is null ? (false, "Workflows aren't available.") : WorkflowRows.Apply(_workflows, id, a);

    // ---------------- helpers ----------------

    /// <summary>The user's own goal, cleaned and shortened for a list.</summary>
    public static string Title(string goal) => Clean(goal, 90);

    /// <summary>No control characters, single spaces, bounded length.</summary>
    public static string Clean(string s, int max)
    {
        var t = string.Join(' ', new string(s.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }
}
