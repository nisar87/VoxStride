using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Workflows;

namespace VoxStride.Core.Routines;

/// <summary>What the routine tool needs. Held by <see cref="TaskToolServices"/> (set when the app builds its task system).</summary>
public sealed class RoutineToolServices(RoutineService routines, RunAuthority turnAuthority, Func<IReadOnlyList<string>> defaultFolders)
{
    public RoutineService Routines { get; } = routines;
    public RunAuthority TurnAuthority { get; } = turnAuthority;
    public Func<IReadOnlyList<string>> DefaultFolders { get; } = defaultFolders;
}

/// <summary>
/// Recurring routines by voice or text: "clean temporary files every day at 7 PM", "every Monday morning do …". The user's
/// own words in this turn are the goal; the model only picks the kind, the time and the schedule. Creating one asks the
/// user's yes ONCE, showing exactly what will run and when (in their own time zone); after that it runs by itself. If the
/// time wasn't said, the tool asks for exactly that. Pause, resume, delete and "run it now" are the user's words too.
/// </summary>
public sealed class RoutineManageTool(TaskToolServices s) : ToolBase
{
    public static readonly string[] Actions = ["create", "list", "pause", "resume", "delete", "run_now"];
    private static readonly string[] DayNames = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public override ToolDefinition Definition { get; } = new("routine_manage",
        "Make something happen again and again on a schedule, or manage those routines. Use action create when the user says to do something every day, every night, on weekdays, weekly or monthly " +
        "(for example 'clean temporary files every day at 7 PM'): kind cleanup_temp removes old temporary files; kind task repeats the user's request as a background task. " +
        "The time is the user's own local time in 24-hour HH:mm (7 PM = 19:00). If the user did not say a time, do NOT guess: leave time out and the tool will tell you to ask. " +
        "The user is asked for a yes once; after that the routine runs by itself. Other actions: list, pause, resume, delete, run_now (give id or words of its title).",
        Schema.Object(
            ("action", Schema.Str("What to do", null, 10, Actions), true),
            ("kind", Schema.Str("For create: cleanup_temp or task", null, 14, RoutineKinds.All), false),
            ("title", Schema.Str("Short title for create, e.g. 'Clean temporary files'", null, 80), false),
            ("frequency", Schema.Str("For create: daily, weekdays, weekly or monthly (default daily)", null, 10, RecurrenceRule.Frequencies), false),
            ("time", Schema.Str("For create: local time as 24-hour HH:mm. Omit if the user didn't say.", @"^([01]?\d|2[0-3]):[0-5]\d$", 5), false),
            ("days", Schema.Array("For weekly: the days of the week", Schema.Str("Day", null, 9, DayNames), 7), false),
            ("dayOfMonth", Schema.Int("For monthly: day of the month", 1, 31), false),
            ("id", Schema.Str("For pause/resume/delete/run_now: short id or words of the title", null, 80), false)),
        RiskTier.LowReversible, true);

    private RoutineToolServices? R => s.Routines;
    private CommandEnvelope? UserWords(ToolContext ctx) => R?.TurnAuthority.CommandOf(ctx.Auth.RunId);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (R is null) return Invalid("routines_unavailable", "Routines aren't available right now.");
        var action = Str(args, "action");
        if (action != "list" && UserWords(ctx) is null) return Invalid("no_user_words", "A routine can only be created or changed from something you said or typed.");
        if (action != "create") return ValueTask.FromResult(ToolValidation.Valid());

        var kind = Str(args, "kind");
        if (!RoutineKinds.All.Contains(kind)) return Invalid("kind_needed", "Say what the routine does: kind cleanup_temp (remove old temporary files) or task (repeat the user's request).");
        if (R.Routines.All().Count >= RoutineService.MaxRoutines) return Invalid("too_many", $"There are already {RoutineService.MaxRoutines} routines. Delete one first.");
        var parsed = ParseRule(args, out var problem);
        if (parsed is null) return Invalid(problem!.Value.Code, problem.Value.Message);
        var rule = parsed;
        var words = UserWords(ctx)!;
        var title = Str(args, "title") is { Length: > 0 } t ? t : kind == RoutineKinds.CleanupTemp ? "Clean temporary files" : Shorten(words.FinalizedTranscript, 60);
        var zone = R.Routines.LocalZone;
        ctx.Items["routine.rule"] = rule; ctx.Items["routine.title"] = title; ctx.Items["routine.kind"] = kind;
        var lines = new List<string>
        {
            $"When: {rule.Describe()} ({zone.DisplayName})",
            kind == RoutineKinds.CleanupTemp
                ? "What: permanently deletes temporary files older than 24 hours from your Temp folder. Files in use, recent files, links and system files are skipped; Downloads and browser data are never touched."
                : $"What: repeats your request as a background task: “{Shorten(words.FinalizedTranscript, 160)}”",
            "It will run by itself each time, without asking again. You can pause or delete it any time by saying so.",
        };
        var digest = RunAuthority.HashTranscript($"{kind}|{rule.Describe()}|{zone.Id}|{words.FinalizedTranscript}");
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "routines.create", digest,
            $"Do this {rule.Describe()}: {title}", lines, RiskTier.Moderate)));
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var svc = R!.Routines;
        var action = Str(args, "action");
        if (action == "list") return List(svc);
        if (action == "create") return Create(args, ctx, svc);

        var r = Resolve(svc, Str(args, "id"));
        if (r.Error is not null) return r.Error;
        var routine = r.Routine!;
        switch (action)
        {
            case "pause":
            case "resume":
            {
                var enable = action == "resume";
                var updated = svc.SetEnabled(routine.Id, enable);
                var ok = updated is not null && updated.Enabled == enable;      // read back
                return ToolResult.Ok(new JsonObject { ["id"] = routine.ShortId, ["enabled"] = enable },
                    enable ? $"“{routine.Title}” is on again: {Next(updated ?? routine, svc)}." : $"Paused “{routine.Title}”. It won't run until you say to resume it.", ok);
            }
            case "delete":
            {
                var gone = svc.Delete(routine.Id) && svc.All().All(x => x.Id != routine.Id);
                return ToolResult.Ok(new JsonObject { ["id"] = routine.ShortId }, gone ? $"Deleted “{routine.Title}”." : "I couldn't delete it.", gone);
            }
            default:
            {
                var res = await svc.RunNowAsync(routine.Id, ct).ConfigureAwait(false);
                if (res is null) return ToolResult.Fail("not_found", "That routine is gone.");
                return res.Ok ? ToolResult.Ok(new JsonObject { ["id"] = routine.ShortId }, res.Summary, true) : ToolResult.Fail("routine_failed", res.Summary);
            }
        }
    }

    private ToolResult Create(JsonObject args, ToolContext ctx, RoutineService svc)
    {
        var rule = (RecurrenceRule)ctx.Items["routine.rule"]; var title = (string)ctx.Items["routine.title"]; var kind = (string)ctx.Items["routine.kind"];
        var words = UserWords(ctx)!;
        IReadOnlyList<string>? tools = null, folders = null;
        if (kind == RoutineKinds.Task)
        {
            tools = ctx.Auth.AllowedTools.Where(t => !TaskRunner.NeverInTasks(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();
            folders = R!.DefaultFolders();
        }
        RoutineRecord created;
        try { created = svc.Create(title, kind, words.FinalizedTranscript, words.TranscriptHash, rule, tools, folders); }
        catch (IOException) { return ToolResult.Fail("routines_unavailable", "I couldn't save the routine just now, so it isn't set up."); }
        var saved = svc.Find(created.Id);                 // read back: durably created and due at the time given
        var ok = saved is { Enabled: true };
        return ToolResult.Ok(new JsonObject { ["id"] = created.ShortId, ["next"] = created.NextDueUtc.ToString("o") },
            $"Done. “{title}” is set {rule.Describe()} in your time zone ({svc.LocalZone.DisplayName}). The next one is {Next(created, svc)}. It runs by itself; say \"pause\" or \"delete\" to stop it.", ok);
    }

    private static ToolResult List(RoutineService svc)
    {
        var all = svc.All();
        if (all.Count == 0) return ToolResult.Ok(new JsonObject { ["routines"] = new JsonArray() }, "You have no routines yet.", true);
        var arr = new JsonArray(all.Select(r => (JsonNode)new JsonObject { ["id"] = r.ShortId, ["title"] = r.Title, ["enabled"] = r.Enabled }).ToArray());
        var text = string.Join(" ", all.Select((r, i) =>
            $"{i + 1}. [{r.ShortId}] {r.Title}, {r.Rule.Describe()}{(r.Enabled ? "" : " (paused)")}; " + (r.Enabled ? "next " + Next(r, svc) : "") + (r.LastResult is { } l ? $" Last: {l}" : "")));
        return ToolResult.Ok(new JsonObject { ["routines"] = arr }, text, true);
    }

    private static string Next(RoutineRecord r, RoutineService svc)
    {
        var tz = WorkflowScheduler.FindZone(r.TimeZoneId) ?? svc.LocalZone;
        return TimeZoneInfo.ConvertTime(r.NextDueUtc, tz).ToString("ddd d MMM 'at' HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static (RoutineRecord? Routine, ToolResult? Error) Resolve(RoutineService svc, string id)
    {
        var all = svc.All();
        if (all.Count == 0) return (null, ToolResult.Fail("not_found", "You have no routines."));
        if (id.Length == 0) return all.Count == 1 ? (all[0], null) : (null, ToolResult.Fail("ambiguous_routine", "Which routine? " + string.Join(", ", all.Select(r => r.Title))));
        return svc.Find(id) is { } hit ? (hit, null) : (null, ToolResult.Fail("ambiguous_routine", $"I couldn't tell which one \"{id}\" is. They are: " + string.Join(", ", all.Select(r => r.Title))));
    }

    /// <summary>The schedule from the arguments. A missing time is never guessed: the model is told to ask for it.</summary>
    internal static RecurrenceRule? ParseRule(JsonObject args, out (string Code, string Message)? problem)
    {
        problem = null;
        var freq = Str(args, "frequency") is { Length: > 0 } f ? f : "daily";
        if (Str(args, "time") is not { Length: > 0 } t || !TimeOnly.TryParseExact(t.Length == 4 ? "0" + t : t, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at))
        {
            problem = ("time_needed", "The user didn't say what time. Ask them just that, in one short question (for example 'At what time should I do it each day?'), then call this again with the time.");
            return null;
        }
        List<DayOfWeek>? days = null;
        if (args["days"] is JsonArray a)
            days = a.Select(n => n?.GetValue<string>() ?? "").Select(d => Enum.TryParse<DayOfWeek>(d, true, out var dw) ? (DayOfWeek?)dw : null).Where(d => d is not null).Select(d => d!.Value).Distinct().ToList();
        int? dom = args["dayOfMonth"] is JsonValue v && v.TryGetValue<int>(out var di) ? di : null;
        var rule = new RecurrenceRule(freq, days, dom, at);
        if (rule.Problem() is { } p) { problem = ("schedule_needed", p + " Ask the user."); return null; }
        return rule;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    private static ValueTask<ToolValidation> Invalid(string code, string message) => ValueTask.FromResult(ToolValidation.Invalid(code, message));
}
