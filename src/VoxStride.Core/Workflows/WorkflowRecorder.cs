using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Workflows;

/// <summary>One dispatched step as seen by the broker (arguments and result), kept only in memory.</summary>
public sealed record RecordedStep(string StepId, string Tool, JsonObject Args, JsonNode? Observed, ExecutionStatus Status, bool Mutates, DateTimeOffset At);

/// <summary>
/// Keeps the arguments and results of recent task steps in memory (never on disk: they can hold file names and document
/// text) so a workflow can be derived from a task whose durable receipts show it finished verified. Bounded: the newest
/// <see cref="MaxSources"/> tasks, <see cref="MaxSteps"/> steps each, results over <see cref="MaxObservedChars"/> dropped,
/// and at most <see cref="MaxTotalChars"/> characters in all (oldest tasks dropped first), so it stays within a few MB.
/// </summary>
public sealed class WorkflowRecorder(TimeProvider time)
{
    public const int MaxSources = 12, MaxSteps = 80, MaxObservedChars = 64_000, MaxTotalChars = 1_500_000;
    private long _chars;
    private readonly ConcurrentDictionary<Guid, long> _sizeOf = new();
    private readonly ConcurrentDictionary<Guid, List<RecordedStep>> _steps = new();
    private readonly ConcurrentQueue<Guid> _order = new();

    /// <summary>Attach to a broker's Completed event; <paramref name="taskOf"/> names the task of a run (null: not a task).</summary>
    public Action<RunAuthorization, ToolRequest, ToolResult, bool> Listener(Func<RunAuthorization, Guid?> taskOf) => (auth, req, res, mutates) =>
    {
        if (taskOf(auth) is not { } task) return;
        JsonNode? observed = null;
        var size = (long)req.Arguments.ToJsonString().Length;
        if (res.ObservedState is { } o && o.ToJsonString().Length is var n && n <= MaxObservedChars) { observed = o.DeepClone(); size += n; }
        var step = new RecordedStep(req.StepId, req.ToolName, (JsonObject)req.Arguments.DeepClone(), observed, ExecutionStatuses.Classify(res, mutates), mutates, time.GetUtcNow());
        var list = _steps.GetOrAdd(task, id => { _order.Enqueue(id); return []; });
        lock (list)
        {
            if (list.Count >= MaxSteps) return;
            list.Add(step);
        }
        _sizeOf.AddOrUpdate(task, size, (_, s) => s + size);
        Interlocked.Add(ref _chars, size);
        while ((_steps.Count > MaxSources || Interlocked.Read(ref _chars) > MaxTotalChars) && _order.TryDequeue(out var old))
        {
            if (old == task) { _order.Enqueue(old); break; }                // never evict the task being recorded
            Drop(old);
        }
    };

    private void Drop(Guid task)
    {
        _steps.TryRemove(task, out _);
        if (_sizeOf.TryRemove(task, out var s)) Interlocked.Add(ref _chars, -s);
    }

    /// <summary>Characters currently held (for tests and diagnostics).</summary>
    public long HeldChars => Interlocked.Read(ref _chars);

    public IReadOnlyList<RecordedStep> StepsOf(Guid task)
    {
        if (!_steps.TryGetValue(task, out var list)) return [];
        lock (list) return list.ToList();
    }

    public void Forget(Guid task) => Drop(task);
}
