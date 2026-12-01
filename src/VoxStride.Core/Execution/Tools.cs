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

/// <summary>A tool of a deferred group as declared at registration: its name and whether it changes anything, so callers
/// (the task center, journals) can ask without building the group.</summary>
public sealed record DeferredTool(string Name, bool Mutates);

public sealed class ToolRegistry
{
    private static readonly System.Text.RegularExpressions.Regex ValidName = new("^[a-z][a-z0-9_]{2,63}$");

    /// <summary>An eager tool, or one tool of a deferred group (declared metadata until the group is built).</summary>
    private sealed class Entry(ITool? tool, DeferredGroup? group, bool mutates)
    {
        public ITool? Tool => tool ?? group!.Get(Name);
        public string Name = "";
        public bool Mutates => mutates;
        public bool Unavailable => tool is null && group!.Failed;
        public bool Built => tool is not null || group!.IsBuilt;
    }

    /// <summary>
    /// Builds once, on first use, under its own lock (two first uses at once build it once). A build that throws or does
    /// not match the declaration is logged once and leaves only this group unavailable for the rest of this app session
    /// (no retry until the next start): its tools are not found, listings skip them, every other tool keeps working.
    /// </summary>
    private sealed class DeferredGroup(IReadOnlyList<DeferredTool> declared, Func<IReadOnlyList<ITool>> create)
    {
        private readonly Lock _gate = new();
        private IReadOnlyDictionary<string, ITool>? _tools;
        private volatile bool _done;
        public bool Failed { get; private set; }
        public string? FailureReason { get; private set; }
        public bool IsBuilt => _done && !Failed;

        public ITool? Get(string name)
        {
            if (!_done)
                lock (_gate)
                    if (!_done) { Build(); _done = true; }
            return _tools is { } t && t.TryGetValue(name, out var tool) ? tool : null;
        }

        private void Build()
        {
            try
            {
                var built = create();
                foreach (var t in built) Check(t);
                var byName = built.ToDictionary(t => t.Definition.Name, StringComparer.Ordinal);
                var ok = byName.Count == built.Count && byName.Count == declared.Count
                         && declared.All(d => byName.TryGetValue(d.Name, out var t) && t.Definition.Mutates == d.Mutates);
                if (!ok) throw new InvalidOperationException($"built [{string.Join(", ", built.Select(t => t.Definition.Name + (t.Definition.Mutates ? "*" : "")))}], declared [{string.Join(", ", declared.Select(d => d.Name + (d.Mutates ? "*" : "")))}] (* = changes something)");
                _tools = byName;
            }
            catch (Exception ex)
            {
                Failed = true;
                FailureReason = ex.Message;
                Log.Error("tools", $"tool group [{string.Join(", ", declared.Select(d => d.Name))}] could not be set up; its tools are unavailable until VoxStride restarts", ex);
            }
        }
    }

    // insertion order is registration order (deferred entries keep their place)
    private readonly Dictionary<string, Entry> _tools = new(StringComparer.Ordinal);

    public ToolRegistry Add(ITool tool)
    {
        Check(tool);
        _tools.Add(tool.Definition.Name, new Entry(tool, null, tool.Definition.Mutates) { Name = tool.Definition.Name });
        return this;
    }

    /// <summary>
    /// Final-perf (startup): registers a group of tools under declared names (and whether each changes anything) whose
    /// services and tool objects are built the first time one of them is needed (a dispatch, or a listing of definitions),
    /// not while the app starts. Names and <see cref="Mutates"/> answer at once without building. When the group is built,
    /// its tools must match the declaration exactly and pass the same checks as <see cref="Add"/>; otherwise (or if
    /// building throws) only this group becomes unavailable for the session.
    /// </summary>
    public ToolRegistry AddDeferred(IReadOnlyList<DeferredTool> tools, Func<IReadOnlyList<ITool>> create)
    {
        foreach (var d in tools)
            if (!ValidName.IsMatch(d.Name)) throw new ArgumentException($"Invalid tool name '{d.Name}'.");
        if (tools.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count() != tools.Count) throw new ArgumentException("A deferred group declares a name twice.");
        foreach (var d in tools)
            if (_tools.ContainsKey(d.Name)) throw new ArgumentException($"A tool named '{d.Name}' is already registered.");
        var group = new DeferredGroup(tools, create);
        foreach (var d in tools) _tools.Add(d.Name, new Entry(null, group, d.Mutates) { Name = d.Name });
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
        if (_tools.TryGetValue(name, out var e) && e.Tool is { } t) { tool = t; return true; }
        tool = null!;
        return false;
    }

    /// <summary>Does this registered tool change anything? From the definition or the declaration; never builds a group.
    /// False for unknown names.</summary>
    public bool Mutates(string name) => _tools.TryGetValue(name, out var e) && e.Mutates;

    /// <summary>Why a registered tool can't be used right now (its group failed to set up), or null.</summary>
    public string? UnavailableReason(string name) =>
        _tools.TryGetValue(name, out var e) && e.Unavailable ? "This capability couldn't be set up in this session; restarting VoxStride may help." : null;

    /// <summary>Registered names in registration order, without building deferred tools (a group known to have failed is left out).</summary>
    public IReadOnlyList<string> Names => _tools.Values.Where(e => !e.Unavailable).Select(e => e.Name).ToList();

    /// <summary>For tests: has this tool been built?</summary>
    internal bool IsBuilt(string name) => _tools.TryGetValue(name, out var e) && e.Built;

    /// <summary>Every usable tool's definition (builds deferred groups; a group that fails is skipped).</summary>
    public IReadOnlyList<ToolDefinition> Definitions => _tools.Values.Select(e => e.Tool).OfType<ITool>().Select(t => t.Definition).ToList();
    public IReadOnlyList<ToolDefinition> Select(IEnumerable<string> names) =>
        names.Where(_tools.ContainsKey).Select(n => _tools[n].Tool).OfType<ITool>().Select(t => t.Definition).ToList();
}
