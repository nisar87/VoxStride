using VoxStride.Contracts;

namespace VoxStride.Core.Diagnostics;

/// <summary>One stage of a command: what was heard, how it was routed, each tool and its real outcome, the reply.</summary>
public sealed record TraceStage(DateTimeOffset At, string Stage, string Detail);

/// <summary>Everything that happened for one user command, under one short id the user can quote ("VX-3F9A1C").</summary>
public sealed class CommandTrace(string id, Guid commandId, string source, DateTimeOffset started)
{
    private readonly List<TraceStage> _stages = [];
    public string Id { get; } = id;
    public Guid CommandId { get; } = commandId;
    public string Source { get; } = source;
    public DateTimeOffset Started { get; } = started;
    public IReadOnlyList<TraceStage> Stages { get { lock (_stages) return _stages.ToList(); } }
    internal void Add(TraceStage s) { lock (_stages) if (_stages.Count < 60) _stages.Add(s); }

    /// <summary>"VX-3F9A1C 14:02:11 voice | heard: … → route: Direct (LaunchApp) → tool apps_launch: Verified → reply: …"</summary>
    public string Format() =>
        $"{Id} {Started.ToLocalTime():HH:mm:ss} {Source} | " + string.Join(" → ", Stages.Select(s => $"{s.Stage}: {s.Detail}"));
}

/// <summary>
/// Production Intelligence §17 (per-command trace, 2026-12-04). Before, a command's path was spread over separate log lines
/// (live turn, run, route, tool, result) joined only by internal run GUIDs, so "it said OK but nothing happened" could not
/// be followed from what was heard to what was done. Now every stage is logged with the same short id derived from the
/// command, and the last <see cref="Keep"/> commands are kept in memory for the diagnostics report. Text follows the log's
/// content setting (<see cref="Log.Text"/>) and the report scrubs names, e-mails and numbers.
/// </summary>
public static class CommandTraces
{
    /// <summary>How many commands the diagnostics report lists.</summary>
    public const int Keep = 50;
    /// <summary>Hard memory bound; below it, a trace is kept for at least <see cref="MinAge"/> so a running command never
    /// loses its trace because many others started meanwhile.</summary>
    public const int HardCap = 500;
    public static readonly TimeSpan MinAge = TimeSpan.FromMinutes(10);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<Guid, CommandTrace> ById = [];
    private static readonly Queue<Guid> Order = new();

    public static TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>The id shown to the user and written in every log line of this command.</summary>
    public static string IdOf(Guid commandId) => "VX-" + commandId.ToString("N")[..6].ToUpperInvariant();

    /// <summary>Starts (or finds) the trace of a command and records what was heard or typed.</summary>
    public static string Heard(CommandEnvelope command)
    {
        var source = command.InputMode switch
        {
            InputMode.Live => "live voice",
            InputMode.Typed => "typed",
            InputMode.VoiceNatural => "voice (pause)",
            var m => m.ToString().ToLowerInvariant(),
        };
        var t = GetOrStart(command.CommandId, source, out var isNew);
        if (isNew) Add(t, "heard", Log.Text(command.FinalizedTranscript, 160));
        return t.Id;
    }

    /// <summary>Adds a stage to an existing trace (nothing happens for an unknown command).</summary>
    public static void Note(Guid commandId, string stage, string detail)
    {
        CommandTrace? t;
        lock (Gate) ById.TryGetValue(commandId, out t);
        if (t is not null) Add(t, stage, detail);
    }

    /// <summary>A tool step and its real outcome (from the broker, the one path every step takes).</summary>
    public static void Tool(Guid commandId, string tool, ToolResult r, bool mutates)
    {
        var status = ExecutionStatuses.Classify(r.Outcome, r.Verified, r.ErrorCode, mutates);
        Note(commandId, "tool " + tool, status + (r.ErrorCode is { Length: > 0 } c ? $" ({c})" : "") + $" {r.Duration.TotalMilliseconds:0} ms");
    }

    public static CommandTrace? Find(Guid commandId) { lock (Gate) return ById.GetValueOrDefault(commandId); }

    /// <summary>The most recent commands, newest first.</summary>
    public static IReadOnlyList<CommandTrace> Recent(int max = Keep)
    {
        lock (Gate) return Order.Reverse().Take(max).Select(id => ById[id]).ToList();
    }

    /// <summary>For tests: forget everything.</summary>
    public static void Clear() { lock (Gate) { ById.Clear(); Order.Clear(); } }

    private static CommandTrace GetOrStart(Guid commandId, string source, out bool isNew)
    {
        lock (Gate)
        {
            if (ById.TryGetValue(commandId, out var t)) { isNew = false; return t; }
            t = new CommandTrace(IdOf(commandId), commandId, source, Time.GetUtcNow());
            ById[commandId] = t;
            Order.Enqueue(commandId);
            var now = Time.GetUtcNow();
            while (Order.Count > Keep && Order.TryPeek(out var oldest)
                   && (Order.Count > HardCap || now - ById[oldest].Started > MinAge))
            {
                Order.Dequeue();
                ById.Remove(oldest);
            }
            isNew = true;
            return t;
        }
    }

    private static void Add(CommandTrace t, string stage, string detail)
    {
        t.Add(new TraceStage(Time.GetUtcNow(), stage, detail));
        Log.Info("trace", $"{t.Id} {stage}: {detail}");
    }
}
