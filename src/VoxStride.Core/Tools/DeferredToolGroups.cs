using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;

namespace VoxStride.Core.Tools;

/// <summary>
/// Final-perf (startup): tool families that are not needed before the first window or tray icon, registered with
/// <see cref="ToolRegistry.AddDeferred"/> so their services and tools are built on first use. The matched startup series
/// (baseline d133566 vs this build, same runner) attributed ~5-9 ms of AppHost's constructor to them (phases pc,
/// packages, code-sdk). Names and whether each tool changes anything are declared here next to the factories, so the UI
/// and journals can ask without building; DeferredToolGroupsTests builds every group with fakes and checks the declaration
/// is exactly the tools' own, in order.
/// </summary>
public static class DeferredToolGroups
{
    public static readonly IReadOnlyList<DeferredTool> PcTools =
    [
        new("pc_check_performance", false), new("pc_folder_sizes", false), new("pc_list_startup_apps", false), new("pc_list_installed_apps", false),
        new("pc_check_network", false), new("pc_power_status", false), new("pc_cleanup_preview", false), new("pc_cleanup_apply", true),
        new("pc_open_settings_page", true), new("pc_uninstall_app", true), new("pc_check_uninstall", false),
    ];

    /// <summary>PC diagnosis, Recycle-Bin-only cleanup and hand-offs (U6). <paramref name="pc"/> is called once, when the group is built.</summary>
    public static IReadOnlyList<ITool> Pc(Func<PcServices> pc, FileScope scope, IKnownFolders folders, IFileRemover remover, TimeProvider time)
    {
        var s = pc();
        return
        [
            new PcCheckPerformanceTool(s), new PcFolderSizesTool(scope, time), new PcListStartupAppsTool(s), new PcListInstalledAppsTool(s),
            new PcCheckNetworkTool(s), new PcPowerStatusTool(s),
            new PcCleanupPreviewTool(s, scope, folders, new PcCleanupPlanner(new TempCleaner(time), time)), new PcCleanupApplyTool(s, scope, remover),
            new PcOpenSettingsPageTool(s), new PcUninstallAppTool(s), new PcCheckUninstallTool(s),
        ];
    }

    public static readonly IReadOnlyList<DeferredTool> PackageTools =
    [
        new("apps_search_packages", false), new("apps_install_package", true), new("apps_update_package", true), new("apps_check_package", false),
    ];

    /// <summary>winget search/install/update/check (G-2).</summary>
    public static IReadOnlyList<ITool> Packages(Func<PackageServices> packages)
    {
        var s = packages();
        return [new AppsSearchPackagesTool(s), new AppsInstallPackageTool(s), new AppsUpdatePackageTool(s), new AppsCheckPackageTool(s)];
    }

    public static readonly IReadOnlyList<DeferredTool> CodeTools =
    [
        new("code_list_files", false), new("code_read_file", false), new("code_search", false), new("code_find_build_errors", false),
        new("code_propose_patch", false), new("code_apply_patch", true), new("code_undo_patch", true), new("code_build_plan", false), new("code_build_check", true),
        new("create_diagram", true), new("create_image_composition", true), new("create_map", true), new("files_combine_pdfs", true),
    ];

    /// <summary>Code workspaces (U7), creative files, labelled maps (B16) and PDF combine (B31).</summary>
    public static IReadOnlyList<ITool> Code(Func<CodeServices> code, FileScope scope)
    {
        var s = code();
        return
        [
            new CodeListFilesTool(s), new CodeReadFileTool(s), new CodeSearchTool(s), new CodeFindBuildErrorsTool(s), new CodeProposePatchTool(s),
            new CodeApplyPatchTool(s), new CodeUndoPatchTool(s), new CodeBuildPlanTool(s), new CodeBuildCheckTool(s),
            new CreateDiagramTool(scope), new CreateImageCompositionTool(scope), new CreateMapTool(scope), new CombinePdfsTool(scope),
        ];
    }
}
