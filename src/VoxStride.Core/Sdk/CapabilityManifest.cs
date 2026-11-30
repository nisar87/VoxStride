using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Sdk;

/// <summary>Version of the capability SDK contract. Adapters declare the major version they were built for.</summary>
public static class CapabilitySdk
{
    public const int ApiMajor = 1;
    public const string HostVersion = "1.0.0";

    /// <summary>Scopes the host can grant, each backed by a scoped service in <see cref="CapabilityContext"/>.</summary>
    public static readonly IReadOnlyDictionary<string, string> GrantableScopes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["files:read"] = "read files inside the folders the user allowed",
        ["files:create"] = "create NEW files inside the folders the user allowed (never overwrite)",
    };

    /// <summary>Scopes that are never granted to an adapter (master plan §4; CLAUDE.md non-negotiables).</summary>
    public static readonly IReadOnlyDictionary<string, string> ProhibitedScopes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["process:execute"] = "starting programs or commands",
        ["shell"] = "a shell or script interpreter",
        ["network"] = "network access",
        ["registry:write"] = "registry changes",
        ["credentials"] = "credentials or secrets",
        ["system:settings"] = "Windows settings changes",
        ["process:kill"] = "ending processes",
        ["code:load"] = "loading code at run time",
    };
}

public enum CapabilityOrigin { Bundled, ThirdParty }

/// <summary>What data the capability touches and where it goes.</summary>
/// <param name="Reads">Data classes read (e.g. "user-files").</param>
/// <param name="Writes">Data classes written (e.g. "new-user-file").</param>
/// <param name="LeavesDevice">Must be false in this SDK version (no off-device transfer).</param>
/// <param name="OutputUntrusted">Output contains third-party content (file text, names): the host marks it untrusted.</param>
/// <param name="Retention">What the capability keeps after the call ("none", or a stated retention).</param>
public sealed record DataHandling(IReadOnlyList<string> Reads, IReadOnlyList<string> Writes, bool LeavesDevice, bool OutputUntrusted, string Retention);

/// <summary>How the effect is independently confirmed: read-back, hash, parse, or observation-only for read-only tools.</summary>
public sealed record VerifierSpec(string Kind, string Description);

/// <summary>How an effect is undone: backup-restore, remove-created (moved aside, never deleted), not-needed (read-only).</summary>
public sealed record RollbackSpec(string Kind, string Description);

/// <summary>Ids of the cases the adapter's conformance fixture must provide (positive and denial).</summary>
public sealed record TestContract(IReadOnlyList<string> PositiveCases, IReadOnlyList<string> DenialCases);

/// <summary>
/// The developer-facing description of one capability (one tool): identity, version, argument schema, data handling,
/// scopes, risk, preconditions, verifier, rollback, timeout and test contract. The host derives the tool definition from
/// it and enforces it; the adapter cannot widen it at run time.
/// </summary>
public sealed record CapabilityManifest(
    string Id,
    string Version,
    int SdkApiMajor,
    string ToolName,
    string Description,
    JsonObject ArgumentSchema,
    DataHandling Data,
    IReadOnlyList<string> Scopes,
    RiskTier Risk,
    bool Mutates,
    IReadOnlyList<string> Preconditions,
    VerifierSpec Verifier,
    RollbackSpec Rollback,
    int TimeoutSeconds,
    TestContract Tests,
    string Publisher,
    CapabilityOrigin Origin)
{
    public ToolDefinition ToToolDefinition() => new(ToolName, Description, ArgumentSchema, Risk, Mutates);
}

/// <summary>Validates manifests. Errors make a capability unregistrable; there is no override.</summary>
public static class CapabilityValidator
{
    private static readonly Regex IdPattern = new(@"^[a-z][a-z0-9]*(\.[a-z][a-z0-9-]*){1,4}$", RegexOptions.CultureInvariant);
    private static readonly Regex SemVer = new(@"^(0|[1-9][0-9]{0,3})\.(0|[1-9][0-9]{0,3})\.(0|[1-9][0-9]{0,3})$", RegexOptions.CultureInvariant);
    private static readonly Regex ToolPattern = new("^[a-z][a-z0-9_]{2,63}$", RegexOptions.CultureInvariant);
    public static readonly IReadOnlySet<string> VerifierKinds = new HashSet<string>(StringComparer.Ordinal) { "read-back", "hash", "parse", "observation-only" };
    public static readonly IReadOnlySet<string> RollbackKinds = new HashSet<string>(StringComparer.Ordinal) { "backup-restore", "remove-created", "not-needed" };
    /// <summary>Prefixes of core tool families; an SDK adapter can't impersonate them (bundled U7 tools describe themselves
    /// with manifests but are checked with <see cref="CheckNativeTool"/>).</summary>
    private static readonly string[] CorePrefixes = ["files_", "ui_", "browser_", "web_", "apps_", "pc_", "system_", "task_", "memory_", "desktop_", "cleanup_", "workspace_", "code_", "mail_", "calendar_", "editor_", "screen_"];

    public static List<string> Validate(CapabilityManifest m, bool native = false)
    {
        var e = new List<string>();
        if (!IdPattern.IsMatch(m.Id)) e.Add("id: must look like 'publisher.name' (lowercase, dots)");
        if (!SemVer.IsMatch(m.Version)) e.Add("version: must be MAJOR.MINOR.PATCH");
        if (m.SdkApiMajor != CapabilitySdk.ApiMajor) e.Add($"sdkApiMajor: built for SDK {m.SdkApiMajor}, host supports {CapabilitySdk.ApiMajor} (incompatible version)");
        if (!ToolPattern.IsMatch(m.ToolName)) e.Add("toolName: lowercase letters, digits and '_' (3-64)");
        else if (!native && CorePrefixes.Any(p => m.ToolName.StartsWith(p, StringComparison.Ordinal))) e.Add("toolName: uses a core tool prefix; SDK adapters must use their own prefix (e.g. 'cap_')");
        if (string.IsNullOrWhiteSpace(m.Description) || m.Description.Length > 1000) e.Add("description: 1-1000 characters");
        if (m.ArgumentSchema["type"]?.GetValue<string>() != "object" || m.ArgumentSchema["additionalProperties"] is not JsonValue ap || ap.GetValueKind() != System.Text.Json.JsonValueKind.False)
            e.Add("argumentSchema: must be an object schema with additionalProperties false");
        else SchemaShape(m.ArgumentSchema, "argumentSchema", e, 0);
        if (m.Risk is RiskTier.Prohibited) e.Add("risk: prohibited capabilities can't be registered");
        if (m.Mutates && m.Risk == RiskTier.Read) e.Add("risk: a capability that changes anything can't be 'Read'");
        if (!m.Mutates && m.Risk != RiskTier.Read) e.Add("risk: a read-only capability must be 'Read'");
        foreach (var s in m.Scopes)
        {
            if (CapabilitySdk.ProhibitedScopes.TryGetValue(s, out var why)) e.Add($"scopes: '{s}' ({why}) is never granted");
            else if (!native && !CapabilitySdk.GrantableScopes.ContainsKey(s)) e.Add($"scopes: unknown scope '{s}'");
        }
        if (m.Scopes.Distinct(StringComparer.Ordinal).Count() != m.Scopes.Count) e.Add("scopes: duplicates");
        if (m.Data.LeavesDevice) e.Add("data: sending data off the device isn't allowed for adapters in this SDK version");
        if (m.Data.Writes.Count > 0 && !m.Mutates) e.Add("data: declares writes but mutates=false");
        if (m.Scopes.Contains("files:create") && (!m.Mutates || m.Risk == RiskTier.Read)) e.Add("scopes: 'files:create' changes the computer, so mutates must be true and risk above Read");
        if (m.Mutates && m.Data.Writes.Count == 0) e.Add("data: mutates=true must declare what it writes");
        if (!native && m.Data.Writes.Count > 0 && !m.Scopes.Contains("files:create")) e.Add("scopes: writes need 'files:create'");
        if (!native && m.Data.Reads.Contains("user-files") && !m.Scopes.Contains("files:read")) e.Add("scopes: reading user files needs 'files:read'");
        if (string.IsNullOrWhiteSpace(m.Data.Retention)) e.Add("data.retention: required");
        if (!VerifierKinds.Contains(m.Verifier.Kind)) e.Add($"verifier.kind: one of {string.Join(", ", VerifierKinds)}");
        if (m.Mutates && m.Verifier.Kind == "observation-only") e.Add("verifier: a capability that changes anything needs an independent verifier (read-back, hash or parse)");
        if (!RollbackKinds.Contains(m.Rollback.Kind)) e.Add($"rollback.kind: one of {string.Join(", ", RollbackKinds)}");
        if (m.Mutates && m.Rollback.Kind == "not-needed") e.Add("rollback: a capability that changes anything must say how it is undone");
        if (m.TimeoutSeconds is < 1 or > 60) e.Add("timeoutSeconds: 1-60 (the broker's step limit)");
        if (m.Tests.PositiveCases.Count == 0) e.Add("tests: at least one positive case");
        if (m.Tests.DenialCases.Count == 0) e.Add("tests: at least one denial case (permission or scope refused)");
        if (string.IsNullOrWhiteSpace(m.Publisher)) e.Add("publisher: required");
        if (m.Preconditions.Any(p => string.IsNullOrWhiteSpace(p))) e.Add("preconditions: empty entry");
        return e;
    }

    /// <summary>The schema subset the broker's validator enforces (strings bounded, objects closed, arrays bounded).</summary>
    private static void SchemaShape(JsonObject s, string path, List<string> e, int depth)
    {
        if (depth > 6) { e.Add($"{path}: nested too deeply"); return; }
        var type = s["type"]?.GetValue<string>();
        switch (type)
        {
            case "object":
                if (s["additionalProperties"] is not JsonValue ap || ap.GetValueKind() != System.Text.Json.JsonValueKind.False) e.Add($"{path}: objects must set additionalProperties false");
                foreach (var (k, v) in s["properties"] as JsonObject ?? []) if (v is JsonObject o) SchemaShape(o, $"{path}.{k}", e, depth + 1);
                break;
            case "string":
                if (s["maxLength"] is null && s["enum"] is null) e.Add($"{path}: strings need maxLength");
                break;
            case "array":
                if (s["maxItems"] is null) e.Add($"{path}: arrays need maxItems");
                if (s["items"] is JsonObject items) SchemaShape(items, path + "[]", e, depth + 1); else e.Add($"{path}: arrays need items");
                break;
            case "integer" or "number":
                if (s["minimum"] is null || s["maximum"] is null) e.Add($"{path}: numbers need minimum and maximum");
                break;
            case "boolean": break;
            default: e.Add($"{path}: unsupported type '{type}'"); break;
        }
    }

    /// <summary>For bundled native tools that describe themselves with a manifest: the manifest must match the registered
    /// definition exactly (name, risk, mutates, schema), so the description can't drift from what runs.</summary>
    public static List<string> CheckNativeTool(ITool tool, CapabilityManifest m)
    {
        var e = Validate(m, native: true);
        var d = tool.Definition;
        if (d.Name != m.ToolName) e.Add($"toolName: manifest '{m.ToolName}' vs tool '{d.Name}'");
        if (d.Risk != m.Risk) e.Add($"risk: manifest {m.Risk} vs tool {d.Risk}");
        if (d.Mutates != m.Mutates) e.Add($"mutates: manifest {m.Mutates} vs tool {d.Mutates}");
        if (d.ParametersSchema.ToJsonString() != m.ArgumentSchema.ToJsonString()) e.Add("argumentSchema: differs from the tool's schema");
        return e;
    }
}

/// <summary>Implemented by bundled tools that publish a capability manifest.</summary>
public interface IDescribedCapability
{
    CapabilityManifest Manifest { get; }
}
