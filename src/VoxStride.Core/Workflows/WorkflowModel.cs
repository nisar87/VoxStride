using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VoxStride.Contracts;

namespace VoxStride.Core.Workflows;

/// <summary>
/// Lifecycle of a saved workflow (master plan U8). A <c>Candidate</c> was derived from verified receipts (or imported) and
/// has not been reviewed: it cannot run. <c>Active</c>: reviewed and promoted by the user. <c>Disabled</c>: kept but not
/// runnable. <c>Stale</c>: a tool it uses changed (or a selector no longer matched): it must be reviewed again.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowState>))]
public enum WorkflowState { Candidate, Active, Disabled, Stale }

/// <summary>A value the user gives each time (a file, a name). Only folders may carry a default; file names, text and
/// data are never stored from the run the workflow was learned from.</summary>
public sealed record WorkflowParameter(string Name, string Kind, string Description, bool Required = true, string? Default = null);

/// <summary>A check on a replayed step's result (a stable flag such as a document read being complete).</summary>
public sealed record WorkflowCondition(string Path, JsonNode? EqualsValue);

/// <summary>
/// One typed step: a registered tool and an argument template. Templates are data, never code. A value is either a
/// constant or one of these bindings (objects with a single "$" key):
/// <list type="bullet">
/// <item><c>{"$param":"name"}</c> — a parameter value.</item>
/// <item><c>{"$from":"s1","path":"a.b"}</c> — a value from an earlier step's fresh result in this run (ids, paths).</item>
/// <item><c>{"$pick":"s1","array":"elements","field":"id","match":{...}}</c> — a stable selector: the one entry of an
/// earlier step's list whose role/automation id/app (etc.) match. None or several matches stop the run (stale selector).</item>
/// <item><c>{"$table":"s1"}</c> — the rows of a table read by an earlier step (a CSV read), never stored rows.</item>
/// <item><c>{"$text":"=SUM(Data!C2:C{rows:s1})"}</c> — a constant with the row count of a bound table filled in.</item>
/// </list>
/// </summary>
public sealed record WorkflowStep(
    string Id,
    string Tool,
    JsonObject Args,
    bool Mutates,
    RiskTier Risk,
    string Expect,
    string SchemaHash,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<WorkflowCondition> Conditions,
    string? Rollback);

public sealed record WorkflowDefinition(
    string Id,
    string Name,
    int Version,
    WorkflowState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Origin,
    IReadOnlyList<WorkflowParameter> Parameters,
    IReadOnlyList<WorkflowStep> Steps,
    string? StaleReason = null,
    bool DryRunPassed = false)
{
    [JsonIgnore] public string Ref => $"{Id}@{Version}";
    [JsonIgnore] public bool Mutates => Steps.Any(s => s.Mutates);
}

/// <summary>A reminder for a workflow (opt-in, created from the user's words). It never runs anything by itself.</summary>
public sealed record WorkflowSchedule(
    string Id,
    string WorkflowId,
    RecurrenceRule Rule,
    string TimeZoneId,
    bool Enabled,
    DateTimeOffset CreatedAt,
    string CreatedFromTurnHash,
    DateTimeOffset NextDueUtc,
    DateTimeOffset? LastFiredUtc = null);

public static class WorkflowIds
{
    public static string New(string prefix) => prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    /// <summary>Identity of a tool's contract: a workflow step recorded against another contract is stale.</summary>
    public static string SchemaHash(ToolDefinition d) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{d.Name}\n{d.ParametersSchema.ToJsonString()}\n{d.Risk}\n{d.Mutates}")))[..16].ToLowerInvariant();
}
