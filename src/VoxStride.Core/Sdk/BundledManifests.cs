using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Sdk;

/// <summary>
/// Capability manifests of the bundled U7 tools (code workspace and creative tools). They are written here by hand, not
/// derived from the tools, so <see cref="CapabilityValidator.CheckNativeTool"/> catches a tool whose risk, mutation flag or
/// name drifts from its declared contract. The argument schema is the tool's own (one source of truth).
/// </summary>
public static class BundledManifests
{
    private sealed record Spec(RiskTier Risk, bool Mutates, string[] Scopes, string[] Reads, string[] Writes, bool Untrusted, string[] Pre,
        string VerifierKind, string Verifier, string RollbackKind, string Rollback, int Timeout, string[] Positive, string[] Denial);

    private static readonly Dictionary<string, Spec> Specs = new(StringComparer.Ordinal)
    {
        ["code_list_files"] = new(RiskTier.Read, false, ["workspace:read"], ["project-files"], [], true, ["workspace inside the allowed folders", "not a top-level folder"],
            "observation-only", "read-only listing", "not-needed", "read-only", 30, ["lists-source-files"], ["outside-scope-refused", "hidden-and-secret-files-skipped"]),
        ["code_read_file"] = new(RiskTier.Read, false, ["workspace:read"], ["project-files"], [], true, ["relative path inside the workspace", "UTF-8 text", "not a credential file"],
            "observation-only", "read-only", "not-needed", "read-only", 30, ["reads-with-hash"], ["traversal-refused", "secret-file-refused", "binary-refused"]),
        ["code_search"] = new(RiskTier.Read, false, ["workspace:read"], ["project-files"], [], true, ["literal text only (no regular expressions)"],
            "observation-only", "read-only", "not-needed", "read-only", 30, ["finds-literal-text"], ["outside-scope-refused"]),
        ["code_find_build_errors"] = new(RiskTier.Read, false, ["workspace:read"], ["project-files", "build-log"], [], true, ["log inside the workspace", "paths in the log re-checked before reading"],
            "observation-only", "read-only", "not-needed", "read-only", 30, ["maps-errors-to-source"], ["paths-outside-workspace-not-read"]),
        ["code_propose_patch"] = new(RiskTier.Read, false, ["workspace:read"], ["project-files"], [], true, ["each find text occurs exactly once", "optional expected SHA-256 matches", "no executables or script-host files"],
            "observation-only", "nothing is written; the diff is computed in memory", "not-needed", "nothing to undo", 30, ["diff-for-edit"], ["ambiguous-edit-refused", "script-file-refused"]),
        ["code_apply_patch"] = new(RiskTier.Moderate, true, ["workspace:read", "workspace:write"], ["project-files"], ["project-files"], false,
            ["user approved the exact digest (paths + before/after hashes)", "every file still has its proposed-from hash", "paths re-resolved, no links"],
            "hash", "every file is re-read and must have the proposed SHA-256", "backup-restore", "originals kept in an app-owned folder; code_undo_patch restores them if unchanged since", 60,
            ["applies-and-verifies"], ["changed-file-refused", "declined-approval-no-effect"]),
        ["code_undo_patch"] = new(RiskTier.LowReversible, true, ["workspace:read", "workspace:write"], ["project-files"], ["project-files"], false,
            ["every file still holds exactly what the patch wrote"], "hash", "files re-read: originals restored, created files gone",
            "backup-restore", "created files are kept in the backup folder; restored originals are the backed-up bytes", 60, ["undo-restores"], ["conflict-refused"]),
        ["code_build_plan"] = new(RiskTier.Read, false, ["workspace:read"], ["project-files"], [], true, ["known project type (.sln/.slnx/.csproj)"],
            "observation-only", "nothing is run", "not-needed", "read-only", 30, ["manual-gate-shown"], ["unknown-project-refused"]),
        ["code_build_check"] = new(RiskTier.High, true, ["workspace:read", "build:isolated"], ["project-files"], ["disposable-copy"], true,
            ["isolation report meets every BuildIsolationPolicy requirement", "user approved the exact command and project state", "project unchanged since approval"],
            "hash", "the user's project folder is re-hashed and must equal the approved manifest", "remove-created", "the disposable copy is deleted after the run", 60,
            ["isolated-runner-builds-copy"], ["refused-without-isolation", "changed-project-refused"]),
        ["create_diagram"] = new(RiskTier.LowReversible, true, ["files:read", "files:create"], ["user-images"], ["new-user-file"], false,
            ["valid typed scene", "new file only", "images are the user's own files"], "parse",
            "the saved file is re-read: an SVG is parsed without DTDs (every label, arrow and size; no active content); a PNG is decoded (size, every node outline and arrowhead, every label legible at its place; a missing label makes it partial)", "remove-created", "a new file; nothing existing changes", 30,
            ["flowchart-labels-and-edges"], ["invalid-scene-refused", "outside-scope-image-refused"]),
        // U11-D (B16): labelled point maps from coordinates the user supplied
        ["create_map"] = new(RiskTier.LowReversible, true, ["files:create"], ["user-provided-values"], ["new-user-file"], false,
            ["named points inside the map area", "attribution given", "new file only"], "parse",
            "the saved map is decoded: every marker found at its projected pixel and inverted back within 0.75 px of its source coordinates, every label legible next to its own marker, the source/'no borders' footer legible; a missing label makes it partial",
            "remove-created", "a new file; nothing existing changes", 30, ["labels-at-projected-points"], ["point-outside-area-refused", "missing-attribution-refused"]),
        ["create_image_composition"] = new(RiskTier.LowReversible, true, ["files:read", "files:create"], ["user-images"], ["new-user-file"], false,
            ["PNG/BMP inputs inside the allowed folders", "bounded size"], "parse", "the PNG is decoded again and its size and pixels compared",
            "remove-created", "a new file; nothing existing changes", 30, ["composes-pixels"], ["jpeg-refused", "outside-scope-refused"]),
    };

    public static IReadOnlyCollection<string> Tools => Specs.Keys;

    public static CapabilityManifest? For(ITool tool)
    {
        if (!Specs.TryGetValue(tool.Definition.Name, out var s)) return null;
        return new CapabilityManifest("voxstride." + tool.Definition.Name.Replace('_', '-'), "1.0.0", CapabilitySdk.ApiMajor, tool.Definition.Name, tool.Definition.Description,
            tool.Definition.ParametersSchema, new DataHandling(s.Reads, s.Writes, false, s.Untrusted, "none (patch backups: 30 days / 100 patches)"),
            s.Scopes, s.Risk, s.Mutates, s.Pre, new VerifierSpec(s.VerifierKind, s.Verifier), new RollbackSpec(s.RollbackKind, s.Rollback), s.Timeout,
            new TestContract(s.Positive, s.Denial), "VoxStride", CapabilityOrigin.Bundled);
    }
}
