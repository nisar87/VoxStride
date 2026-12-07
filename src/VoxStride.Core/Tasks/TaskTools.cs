using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Tasks;

/// <summary>
/// Conversation functions for background tasks (live voice and classic): delegate, status, pause/resume/cancel/priority
/// and add an instruction. The goal and every instruction are taken from the user's committed words for this turn
/// (<see cref="RunAuthority.CommandOf"/>), never from text the model wrote; the model's arguments only choose a task and a
/// display title. Grants are minted from those words and limited to what this turn already allows (task functions
/// excluded, so a task can never delegate further).
/// </summary>
public sealed class TaskToolServices(TaskService tasks, TaskGrantIssuer grants, TaskRunner runner, RunAuthority turnAuthority,
    Func<IReadOnlyList<string>> defaultWriteRoots, Func<string, string?> resolveFolder)
{
    public TaskService Tasks { get; } = tasks;
    public TaskGrantIssuer Grants { get; } = grants;
    public TaskRunner Runner { get; } = runner;
    public RunAuthority TurnAuthority { get; } = turnAuthority;
    public Func<IReadOnlyList<string>> DefaultWriteRoots { get; } = defaultWriteRoots;
    public Func<string, string?> ResolveFolder { get; } = resolveFolder;
    /// <summary>U10: pause/cancel/priority shared with the task center's buttons (one implementation, no new authority).</summary>
    public VoxStride.Core.Ux.TaskCommands Commands { get; } = new(tasks, runner.Interrupt);
    public static readonly TimeSpan GrantLifetime = TimeSpan.FromHours(4);
    /// <summary>Recurring routines (set by the app when it builds its task system; null in tests that don't need them).</summary>
    public VoxStride.Core.Routines.RoutineToolServices? Routines { get; set; }

    public TaskGrant GrantFor(Guid taskId, CommandEnvelope userWords, RunAuthorization turn, IEnumerable<string>? folders)
    {
        var tools = turn.AllowedTools.Where(t => !TaskRunner.NeverInTasks(t)).ToList();
        var roots = folders?.Select(f => ResolveFolder(f)).Where(r => r is not null).Select(r => r!).ToList() is { Count: > 0 } chosen ? chosen : DefaultWriteRoots();
        return Grants.Issue(userWords, taskId, tools, roots, GrantLifetime);
    }

    /// <summary>A task by full id or by the short id shown to the user (first 8 characters), only if unique.</summary>
    public TaskRecord? Find(string idOrPrefix)
    {
        var s = idOrPrefix.Trim().ToLowerInvariant();
        var hits = Tasks.All().Where(t => t.Id.ToString("N").StartsWith(s.Replace("-", ""), StringComparison.Ordinal)).ToList();
        return s.Length >= 4 && hits.Count == 1 ? hits[0] : null;
    }

    public static string ShortId(TaskRecord t) => t.Id.ToString("N")[..8];
}

public abstract class TaskToolBase(TaskToolServices s) : ToolBase
{
    protected TaskToolServices S { get; } = s;
    protected CommandEnvelope? UserWords(ToolContext ctx) => S.TurnAuthority.CommandOf(ctx.Auth.RunId);
    protected ToolResult NoTask(string id) => ToolResult.Fail("task_not_found", $"I couldn't find a single task matching \"{id}\". Ask for the task list.");
}

public sealed class DelegateTaskTool(TaskToolServices s) : TaskToolBase(s)
{
    public override ToolDefinition Definition { get; } = new("task_delegate",
        "Start a background task for longer work the user asked for (several steps, several apps, or something that takes a while), so the conversation can continue. The task works from the user's own words in this turn. Give a short title. Optionally name the folders it may change (e.g. Documents); otherwise the usual user folders.",
        Schema.Object(("title", Schema.Str("Short title, e.g. 'Weekly sales report'", null, 80), true),
                      ("folders", Schema.Array("Folders the task may change", Schema.Str("Folder", null, 260), 8), false),
                      ("priority", Schema.Int("Higher runs first (-10..10), default 0", -10, 10), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (UserWords(ctx) is not { } words) return ValueTask.FromResult(ToolResult.Fail("no_user_words", "A task can only start from something you said or typed."));
        if (!S.Runner.IsStarted) return ValueTask.FromResult(ToolResult.Fail("tasks_unavailable", "Background tasks aren't available right now, so I didn't start one. I can do it here in the conversation instead."));
        TaskRecord task;
        try { task = S.Tasks.Accept(words, Int(args, "priority", 0)); }
        catch (IOException) { return ValueTask.FromResult(ToolResult.Fail("tasks_unavailable", "I couldn't save a new task just now, so I didn't start one.")); }
        var folders = args["folders"] is JsonArray a ? a.Select(n => n?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() : null;
        S.Tasks.Authorize(task.Id, S.GrantFor(task.Id, words, ctx.Auth, folders));
        var stored = S.Tasks.Get(task.Id);
        var ok = stored is { GrantId: not null } && stored.State != TaskState.Cancelled;   // read back: durably accepted and authorized (it may already be running)
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["taskId"] = TaskToolServices.ShortId(task), ["title"] = Str(args, "title") },
            $"I've started \"{Str(args, "title")}\" in the background (task {TaskToolServices.ShortId(task)}). We can keep talking; ask me anytime how it's going.", ok));
    }
}

public sealed class TaskStatusTool(TaskToolServices s) : TaskToolBase(s)
{
    public override ToolDefinition Definition { get; } = new("task_status",
        "Report genuine progress of background tasks from their recorded evidence. Without a task id: all unfinished tasks and the most recent finished one.",
        Schema.Object(("taskId", Schema.Str("Task id (the short id is fine)", "^[0-9a-fA-F-]{4,36}$", 36), false)), RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var id = Str(args, "taskId");
        if (id.Length > 0)
            return ValueTask.FromResult(S.Find(id) is { } t
                ? ToolResult.Ok(new JsonObject { ["taskId"] = TaskToolServices.ShortId(t), ["state"] = t.State.ToString() }, S.Tasks.Describe(t.Id), true)
                : NoTask(id));
        var all = S.Tasks.All();
        // the shared order (task center = readout = what "the second task" counts in), numbered as read out
        var ordered = TaskOrdering.ForUser(all);
        var show = ordered.Where(t => !TaskStates.IsTerminal(t.State)).Concat(ordered.Where(t => TaskStates.IsTerminal(t.State)).Take(1)).ToList();
        var list = new JsonArray(show.Select(t => (JsonNode)new JsonObject { ["taskId"] = TaskToolServices.ShortId(t), ["state"] = t.State.ToString(), ["priority"] = t.Priority }).ToArray());
        var text = show.Count == 0 ? "There are no background tasks." : string.Join(" ", show.Select((t, i) => $"{i + 1}. [{TaskToolServices.ShortId(t)}] {S.Tasks.Describe(t.Id)}"));
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["tasks"] = list }, text, true));
    }
}

public sealed class TaskControlTool(TaskToolServices s) : TaskToolBase(s)
{
    public override ToolDefinition Definition { get; } = new("task_control",
        "Pause, resume, cancel or reprioritize a background task when the user asks. Resuming a task that is waiting for the user counts as their OK to continue.",
        Schema.Object(("taskId", Schema.Str("Task id (the short id is fine)", "^[0-9a-fA-F-]{4,36}$", 36), true),
                      ("action", Schema.Str("What to do", null, 10, ["pause", "resume", "cancel", "priority"]), true),
                      ("priority", Schema.Int("New priority for action=priority (-10..10)", -10, 10), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) => ValueTask.FromResult(Run(args, ctx));

    private ToolResult Run(JsonObject args, ToolContext ctx)
    {
        if (S.Find(Str(args, "taskId")) is not { } t) return NoTask(Str(args, "taskId"));
        var action = Str(args, "action");
        TaskState? expect = null; string msg;
        switch (action)
        {
            case "pause":
            {
                // U10: the same implementation the task center's Pause button uses
                var r = S.Commands.Pause(t.Id);
                if (!r.Ok) return ToolResult.Fail(r.Code ?? "not_pausable", r.Message);
                expect = TaskState.Paused; msg = r.Message;
                break;
            }
            case "resume":
                if (UserWords(ctx) is not { } words) return ToolResult.Fail("no_user_words", "Resuming needs your OK in your own words.");
                if (t.State == TaskState.Paused && S.Tasks.Resume(t.Id)) { expect = TaskState.Queued; msg = "Resumed."; break; }
                if (t.State is TaskState.Paused or TaskState.NeedsAttention)
                {
                    S.Tasks.Authorize(t.Id, S.GrantFor(t.Id, words, ctx.Auth, null));   // your "continue" is a fresh OK
                    if (S.Tasks.Get(t.Id)?.State == TaskState.Paused) S.Tasks.Resume(t.Id);
                    expect = TaskState.Queued; msg = "Continuing. I won't repeat anything already done.";
                    break;
                }
                return ToolResult.Fail("not_resumable", $"That task is {t.State.ToString().ToLowerInvariant()}.");
            case "cancel":
            {
                var r = S.Commands.Cancel(t.Id);
                if (!r.Ok) return ToolResult.Fail(r.Code ?? "not_cancellable", r.Message);
                expect = TaskState.Cancelled; msg = r.Message;
                break;
            }
            default:
            {
                var r = S.Commands.SetPriority(t.Id, Int(args, "priority", 0));
                if (!r.Ok) return ToolResult.Fail(r.Code ?? "not_changeable", r.Message);
                return ToolResult.Ok(new JsonObject { ["taskId"] = TaskToolServices.ShortId(t) }, r.Message, r.Verified);
            }
        }
        var now = S.Tasks.Get(t.Id)?.State;
        // read back: a resumed task may already be running or even finished by now; it only must have left Paused/waiting
        var verified = expect == TaskState.Queued ? now is TaskState.Queued or TaskState.Running or TaskState.Completed : now == expect;
        return ToolResult.Ok(new JsonObject { ["taskId"] = TaskToolServices.ShortId(t), ["state"] = now?.ToString() }, msg, verified);
    }
}

public sealed class InstructTaskTool(TaskToolServices s) : TaskToolBase(s)
{
    public override ToolDefinition Definition { get; } = new("task_instruct",
        "Give a running or waiting background task an additional instruction from the user (for example a change of format or an extra step). The instruction is what the user just said; progress so far is kept.",
        Schema.Object(("taskId", Schema.Str("Task id (the short id is fine)", "^[0-9a-fA-F-]{4,36}$", 36), true)), RiskTier.LowReversible, true);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct) => ValueTask.FromResult(Run(args, ctx));

    private ToolResult Run(JsonObject args, ToolContext ctx)
    {
        if (S.Find(Str(args, "taskId")) is not { } t) return NoTask(Str(args, "taskId"));
        if (UserWords(ctx) is not { } words) return ToolResult.Fail("no_user_words", "An instruction has to come from what you said or typed.");
        if (TaskStates.IsTerminal(t.State)) return ToolResult.Fail("finished", "That task has already finished; start a new one instead.");
        var updated = S.Tasks.AddInstruction(t.Id, words);
        S.Runner.RestartWithInstruction(t.Id);
        var ok = S.Tasks.Get(t.Id)?.AllInstructions.LastOrDefault() == words.FinalizedTranscript;   // read back
        return ToolResult.Ok(new JsonObject { ["taskId"] = TaskToolServices.ShortId(updated) }, "Got it. I'll take that into account and keep what's already done.", ok);
    }
}
