using VoxStride.Core.Tasks;

namespace VoxStride.Core.Ux;

/// <summary>What the task center's buttons (and the voice functions) can ask for.</summary>
public enum TaskAction { Pause, Resume, Continue, Cancel, PriorityUp, PriorityDown, RunAgain }

public sealed record TaskCommandResult(bool Ok, string Message, bool Verified, string? Code = null)
{
    public static TaskCommandResult Fail(string code, string message) => new(false, message, false, code);
}

/// <summary>
/// The one implementation of task control used by both the voice function <c>task_control</c> and the task center's
/// buttons (U10). No new authority path: pause, cancel and priority only ever reduce or reorder work (the same
/// <see cref="TaskService"/> calls the voice path makes); resume only re-queues a paused task whose grant is still valid.
/// Anything that needs a fresh OK (continuing a task that waits for the user, running a finished one again) is NOT
/// granted here: it is handed to the conversation as the user's own instruction (<c>submitUserText</c>), exactly as if
/// they had said it, and goes through the normal turn authority, task grant and broker.
/// </summary>
public sealed class TaskCommands(TaskService tasks, Action<Guid> interrupt, Action<string>? submitUserText = null)
{
    public TaskCommandResult Pause(Guid id)
    {
        var t = tasks.Get(id);
        if (t is null) return TaskCommandResult.Fail("task_not_found", "That task no longer exists.");
        if (!tasks.Pause(id, "Paused at your request.")) return TaskCommandResult.Fail("not_pausable", $"That task is {t.State.ToString().ToLowerInvariant()}, so it can't be paused.");
        interrupt(id);
        return new(true, "Paused. What's done so far is kept.", tasks.Get(id)?.State == TaskState.Paused);
    }

    public TaskCommandResult Cancel(Guid id)
    {
        if (tasks.Get(id) is null) return TaskCommandResult.Fail("task_not_found", "That task no longer exists.");
        if (!tasks.Cancel(id, "Cancelled at your request.")) return TaskCommandResult.Fail("not_cancellable", "That task has already finished.");
        interrupt(id);
        return new(true, "Cancelled. Anything already done stays done; nothing else will run.", tasks.Get(id)?.State == TaskState.Cancelled);
    }

    public TaskCommandResult SetPriority(Guid id, int priority)
    {
        var want = Math.Clamp(priority, -10, 10);
        if (!tasks.SetPriority(id, want)) return TaskCommandResult.Fail("not_changeable", "That task has already finished.");
        return new(true, "Priority changed.", tasks.Get(id)?.Priority == want);
    }

    /// <summary>Re-queues a paused task whose grant is still valid. Without one the task waits for the user's words
    /// (the same rule as voice); the button then offers "Continue", which asks through the conversation.</summary>
    public TaskCommandResult Resume(Guid id)
    {
        var t = tasks.Get(id);
        if (t is null) return TaskCommandResult.Fail("task_not_found", "That task no longer exists.");
        if (t.State != TaskState.Paused) return TaskCommandResult.Fail("not_resumable", $"That task is {t.State.ToString().ToLowerInvariant()}.");
        if (tasks.Resume(id)) return new(true, "Resumed.", tasks.Get(id)?.State is TaskState.Queued or TaskState.Running or TaskState.Completed);
        return new(false, "This task needs your OK in your own words before it continues. Press Continue or say \"continue task " + TaskToolServices.ShortId(t) + "\".", false, "needs_user_words");
    }

    /// <summary>The words a Continue press stands for (sent to the conversation as the user's instruction).</summary>
    public static string ContinueWords(TaskRecord t) => $"Continue background task {TaskToolServices.ShortId(t)}.";

    /// <summary>The words a Run-again press stands for: the user's own original goal, as a new background task.</summary>
    public static string RunAgainWords(TaskRecord t) => "Start this again as a background task: " + t.Goal;

    public TaskCommandResult Execute(Guid id, TaskAction action)
    {
        var t = tasks.Get(id);
        if (t is null) return TaskCommandResult.Fail("task_not_found", "That task no longer exists.");
        switch (action)
        {
            case TaskAction.Pause: return Pause(id);
            case TaskAction.Cancel: return Cancel(id);
            case TaskAction.Resume: return Resume(id);
            case TaskAction.PriorityUp: return SetPriority(id, t.Priority + 1);
            case TaskAction.PriorityDown: return SetPriority(id, t.Priority - 1);
            case TaskAction.Continue:
                if (t.State is not (TaskState.NeedsAttention or TaskState.Paused)) return TaskCommandResult.Fail("not_resumable", $"That task is {t.State.ToString().ToLowerInvariant()}.");
                return Submit(ContinueWords(t), "Asked VoxStride to continue it. It will say if it needs anything else.");
            case TaskAction.RunAgain:
                if (!TaskStates.IsTerminal(t.State)) return TaskCommandResult.Fail("not_finished", "That task hasn't finished yet.");
                return Submit(RunAgainWords(t), "Asked VoxStride to start it again as a new task.");
            default: return TaskCommandResult.Fail("unknown_action", "Unknown action.");
        }
    }

    private TaskCommandResult Submit(string words, string message)
    {
        if (submitUserText is null) return TaskCommandResult.Fail("unavailable", "That needs the conversation, which isn't available here.");
        submitUserText(words);
        // nothing has changed yet: the conversation decides (and reports) what happens; never claimed as done
        return new(true, message, false, "submitted");
    }

    /// <summary>Which buttons make sense in a state (the same transitions <see cref="TaskStates.CanMove"/> allows).</summary>
    public static IReadOnlyList<TaskAction> ActionsFor(TaskRecord t) => t.State switch
    {
        TaskState.Queued or TaskState.Running => [TaskAction.Pause, TaskAction.Cancel, TaskAction.PriorityUp, TaskAction.PriorityDown],
        TaskState.Paused => [TaskAction.Resume, TaskAction.Cancel, TaskAction.PriorityUp, TaskAction.PriorityDown],
        TaskState.NeedsAttention => [TaskAction.Continue, TaskAction.Cancel],
        _ => [TaskAction.RunAgain],
    };

    public static string Label(TaskAction a) => a switch
    {
        TaskAction.Pause => "Pause",
        TaskAction.Resume => "Resume",
        TaskAction.Continue => "Continue",
        TaskAction.Cancel => "Cancel",
        TaskAction.PriorityUp => "Higher priority",
        TaskAction.PriorityDown => "Lower priority",
        _ => "Run again",
    };

    /// <summary>Screen-reader help text for each button.</summary>
    public static string Help(TaskAction a) => a switch
    {
        TaskAction.Pause => "Stops the task at the next step. Finished steps are kept.",
        TaskAction.Resume => "Lets a paused task carry on if its permission is still valid.",
        TaskAction.Continue => "Asks VoxStride to continue this task, as if you said continue. It gets a fresh OK from you.",
        TaskAction.Cancel => "Stops the task for good. Finished steps stay done; nothing else runs.",
        TaskAction.PriorityUp => "Runs this task before lower-priority tasks.",
        TaskAction.PriorityDown => "Lets other tasks go first.",
        _ => "Asks VoxStride to start this task again as a new task with your original words.",
    };
}
