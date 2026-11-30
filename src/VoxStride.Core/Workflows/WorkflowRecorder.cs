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
/// <see cref="MaxSources"/> tasks, <see cref="MaxSteps"/> steps each, results over <see cref="MaxObservedChars"/> dropped.
/// </summary>
public sealed class WorkflowRecorder(TimeProvider time)
{
    public const int MaxSources = 24, MaxSteps = 80, MaxObservedChars = 256_000;
    private readonly ConcurrentDictionary<Guid, List<RecordedStep>> _steps = new();
    private readonly ConcurrentQueue<Guid> _order = new();

    /// <summary>Attach to a broker's Completed event; <paramref name="taskOf"/> names the task of a run (null: not a task).</summary>
    public Action<RunAuthorization, ToolRequest, ToolResult, bool> Listener(Func<RunAuthorization, Guid?> taskOf) => (auth, req, res, mutates) =>
    {
        if (taskOf(auth) is not { } task) return;
        JsonNode? observed = null;
        if (res.ObservedState is { } o && o.ToJsonString().Length <= MaxObservedChars) observed = o.DeepClone();
        var step = new RecordedStep(req.StepId, req.ToolName, (JsonObject)req.Arguments.DeepClone(), observed, ExecutionStatuses.Classify(res, mutates), mutates, time.GetUtcNow());
        var list = _steps.GetOrAdd(task, id => { _order.Enqueue(id); return []; });
        lock (list) { if (list.Count < MaxSteps) list.Add(step); }
        while (_steps.Count > MaxSources && _order.TryDequeue(out var old)) _steps.TryRemove(old, out _);
    };

    public IReadOnlyList<RecordedStep> StepsOf(Guid task)
    {
        if (!_steps.TryGetValue(task, out var list)) return [];
        lock (list) return list.ToList();
    }

    public void Forget(Guid task) => _steps.TryRemove(task, out _);
}
