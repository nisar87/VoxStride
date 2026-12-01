using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;

namespace VoxStride.Core.Tools;

/// <summary>
/// Final-perf (startup): tool families that are not needed before the first window or tray icon, registered with
/// <see cref="ToolRegistry.AddDeferred"/> so their services and tools are built on first use. The matched startup series
/// (baseline d133566 vs this build, same runner) attributed ~5-9 ms of AppHost's constructor to them (phases pc,
/// packages, code-sdk). Names are declared here next to the factories; DeferredToolGroupsTests builds every group with
/// fakes and checks that the declared names are exactly the tools' own, in order.
/// </summary>
public static class DeferredToolGroups
{
    public static readonly IReadOnlyList<string> PcNames =
    [
        "pc_check_performance", "pc_folder_sizes", "pc_list_startup_apps", "pc_list_installed_apps", "pc_check_network", "pc_power_status",
        "pc_cleanup_preview", "pc_cleanup_apply", "pc_open_settings_page", "pc_uninstall_app", "pc_check_uninstall",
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

    public static readonly IReadOnlyList<string> PackageNames = ["apps_search_packages", "apps_install_package", "apps_update_package", "apps_check_package"];

    /// <summary>winget search/install/update/check (G-2).</summary>
    public static IReadOnlyList<ITool> Packages(Func<PackageServices> packages)
    {
        var s = packages();
        return [new AppsSearchPackagesTool(s), new AppsInstallPackageTool(s), new AppsUpdatePackageTool(s), new AppsCheckPackageTool(s)];
    }

    public static readonly IReadOnlyList<string> CodeNames =
    [
        "code_list_files", "code_read_file", "code_search", "code_find_build_errors", "code_propose_patch", "code_apply_patch", "code_undo_patch",
        "code_build_plan", "code_build_check", "create_diagram", "create_image_composition", "create_map", "files_combine_pdfs",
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
