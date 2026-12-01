using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Events;

namespace VoxStride.Core.Execution;

public sealed record ToolValidation(bool Ok, string? ErrorCode = null, string? Message = null, ApprovalRequest? ApprovalNeeded = null)
{
    public static ToolValidation Valid() => new(true);
    public static ToolValidation Invalid(string code, string message) => new(false, code, message);
    public static ToolValidation NeedsApproval(ApprovalRequest req) => new(true, ApprovalNeeded: req);
}

public sealed record ToolVerification(bool Verified, ToolOutcome Outcome, string? Message = null);

/// <summary>Context passed to tools for a single dispatch. Tools must call <see cref="EnsureCanWrite"/> before each individual write.</summary>
public sealed class ToolContext
{
    private readonly Func<bool> _canWrite;
    internal ToolContext(RunAuthorization auth, IExecutionJournal journal, IEventSink events, string stepId, Func<bool> canWrite)
    {
        Auth = auth; Journal = journal; Events = events; StepId = stepId; _canWrite = canWrite;
    }
    public RunAuthorization Auth { get; }
    public IExecutionJournal Journal { get; }
    public IEventSink Events { get; }
    public string StepId { get; }
    /// <summary>Set by the broker once a manifest-bound approval or a standing local rule covers this step.</summary>
    public Approval? Approval { get; internal set; }
    /// <summary>Per-dispatch scratch state shared between Validate/Execute/Verify of the same request.</summary>
    public Dictionary<string, object> Items { get; } = new(StringComparer.Ordinal);

    /// <summary>Rechecks cancellation/run generation immediately before a side effect.</summary>
    public void EnsureCanWrite(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_canWrite()) throw new OperationCanceledException("Run authorization revoked before write.");
    }
}

public interface ITool
{
    ToolDefinition Definition { get; }
    ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext context, CancellationToken ct);
    ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext context, CancellationToken ct);
    /// <summary>Independently re-observes state. Never trusts the execute result's own claims.</summary>
    ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext context, CancellationToken ct);
}

public sealed class ToolRegistry
{
    private static readonly System.Text.RegularExpressions.Regex ValidName = new("^[a-z][a-z0-9_]{2,63}$");
    // insertion order is registration order (deferred entries keep their place)
    private readonly Dictionary<string, Lazy<ITool>> _tools = new(StringComparer.Ordinal);

    public ToolRegistry Add(ITool tool)
    {
        Check(tool);
        _tools.Add(tool.Definition.Name, new Lazy<ITool>(tool));
        return this;
    }

    /// <summary>
    /// Final-perf (startup): registers a group of tools under fixed names whose services and tool objects are built the
    /// first time any of them is needed (a dispatch, or a listing of definitions), not while the app starts. The names are
    /// declared up front so routing, tool selection and allow-lists see them at once; when the group is built, its tools
    /// must have exactly these names and pass the same checks as <see cref="Add"/>, or nothing in it can be used.
    /// </summary>
    public ToolRegistry AddDeferred(IReadOnlyList<string> names, Func<IReadOnlyList<ITool>> create)
    {
        foreach (var n in names)
            if (!ValidName.IsMatch(n)) throw new ArgumentException($"Invalid tool name '{n}'.");
        var group = new Lazy<IReadOnlyDictionary<string, ITool>>(() =>
        {
            var built = create();
            foreach (var t in built) Check(t);
            var byName = built.ToDictionary(t => t.Definition.Name, StringComparer.Ordinal);
            if (byName.Count != built.Count || !names.All(byName.ContainsKey) || byName.Count != names.Count)
                throw new InvalidOperationException($"Deferred tool group built [{string.Join(", ", built.Select(t => t.Definition.Name))}], declared [{string.Join(", ", names)}].");
            return byName;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        foreach (var n in names) _tools.Add(n, new Lazy<ITool>(() => group.Value[n], LazyThreadSafetyMode.ExecutionAndPublication));
        return this;
    }

    private static void Check(ITool tool)
    {
        if (!ValidName.IsMatch(tool.Definition.Name))
            throw new ArgumentException($"Invalid tool name '{tool.Definition.Name}'.");
        if (tool.Definition.Risk == RiskTier.Prohibited) throw new ArgumentException("Prohibited tools cannot be registered.");
    }

    public bool TryGet(string name, out ITool tool)
    {
        if (_tools.TryGetValue(name, out var t)) { tool = t.Value; return true; }
        tool = null!;
        return false;
    }

    /// <summary>Registered names in registration order, without building deferred tools.</summary>
    public IReadOnlyList<string> Names => _tools.Keys.ToList();

    /// <summary>For tests: has this tool been built?</summary>
    internal bool IsBuilt(string name) => _tools.TryGetValue(name, out var t) && t.IsValueCreated;

    public IReadOnlyList<ToolDefinition> Definitions => _tools.Values.Select(t => t.Value.Definition).ToList();
    public IReadOnlyList<ToolDefinition> Select(IEnumerable<string> names) =>
        names.Where(_tools.ContainsKey).Select(n => _tools[n].Value.Definition).ToList();
}
