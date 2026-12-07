using VoxStride.Core.Tasks;

namespace VoxStride.Core.Ux;

/// <summary>
/// Plain words for tools and the desktop resources they claim (U10). Used by the task center and the companion's
/// background status. Labels never contain arguments, file contents or model text: only fixed words and, for folders and
/// apps, the claim's own key.
/// </summary>
public static class ToolLabels
{
    private static readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal)
    {
        ["system_get_free_space"] = "Reading drive space",
        ["system_list_drives"] = "Listing drives",
        ["apps_launch"] = "Opening an app",
        ["apps_list"] = "Looking up installed apps",
        ["apps_list_windows"] = "Listing open windows",
        ["apps_focus_window"] = "Switching to a window",
        ["apps_arrange_windows"] = "Arranging windows",
        ["desktop_preview_organization"] = "Planning how to organize files",
        ["desktop_apply_organization"] = "Moving files",
        ["files_undo_organization"] = "Undoing the last organization",
        ["cleanup_preview_temp"] = "Measuring temporary files",
        ["cleanup_apply_temp"] = "Removing temporary files",
        ["routine_manage"] = "Setting up a routine",
        ["editor_write_new_document"] = "Writing into the editor",
        ["files_create_document"] = "Creating a document",
        ["files_open"] = "Opening a file",
        ["files_combine_pdfs"] = "Combining PDFs",
        ["files_split_pdf"] = "Splitting a PDF",
        ["files_list"] = "Listing files",
        ["files_search"] = "Searching files",
        ["files_move"] = "Moving files",
        ["files_rename"] = "Renaming a file",
        ["files_copy"] = "Copying files",
        ["files_recycle"] = "Moving files to the Recycle Bin",
        ["files_create_folder"] = "Creating a folder",
        ["browser_open_url"] = "Opening a web page",
        ["browser_search"] = "Searching the web in the browser",
        ["browser_youtube_play"] = "Searching YouTube",
        ["browser_chatgpt_draft"] = "Drafting a ChatGPT prompt",
        ["web_research"] = "Researching on the web",
        ["web_extract"] = "Reading a web page",
        ["web_compare"] = "Comparing web pages",
        ["web_download"] = "Downloading a file",
        ["web_download_check"] = "Checking a download",
        ["mail_draft_open"] = "Preparing an email draft",
        ["calendar_create_event"] = "Creating a calendar event",
        ["screen_look"] = "Looking at the screen",
        ["workspace_save"] = "Saving a window layout",
        ["workspace_restore"] = "Restoring a window layout",
        ["code_build_check"] = "Checking a build",
        // G-2 package tools
        ["apps_search_packages"] = "Looking for apps to install",
        ["apps_install_package"] = "Installing an app",
        ["apps_update_package"] = "Updating an app",
        ["apps_check_package"] = "Checking an app install",
        ["apps_open_store"] = "Opening the Microsoft Store",
    };

    private static readonly (string Prefix, string Label)[] Families =
    [
        ("ui_", "Working in an app window"),
        ("browser_", "Working in the browser"),
        ("web_", "Reading the web"),
        ("files_", "Working with files"),
        ("documents_", "Working with a document"),
        ("pc_", "Checking the PC"),
        ("code_", "Working on code"),
        ("create_", "Creating a file"),
        ("memory_", "Updating memory"),
        ("workflow_", "Managing workflows"),
        ("task_", "Managing tasks"),
        ("workspace_", "Working with window layouts"),
    ];

    /// <summary>A short label for a tool (never its arguments).</summary>
    public static string Describe(string tool)
    {
        if (Exact.TryGetValue(tool, out var s)) return s;
        foreach (var (p, l) in Families) if (tool.StartsWith(p, StringComparison.Ordinal)) return l;
        return "Running a step";
    }

    /// <summary>What a claim means to a person: "keyboard and mouse", "your files", "the folder Documents".</summary>
    public static string Resource(ResourceClaim c)
    {
        var k = c.Key;
        if (k == ResourceClaim.ForegroundInput) return c.Access == ResourceAccess.Write ? "keyboard and mouse" : "the screen (reading)";
        if (k == DesktopResources.Clipboard) return "the clipboard";
        if (k == DesktopResources.Browser) return "the browser page";
        if (k == DesktopResources.UserFiles) return "your files";
        if (k == DesktopResources.Memory) return "VoxStride's memory";
        if (k == DesktopResources.TaskList) return "the task list";
        if (k == DesktopResources.Workspaces) return "saved window layouts";
        if (k == DesktopResources.Workflows) return "the workflow library";
        if (k == DesktopResources.WebReader) return "VoxStride's private web reader";
        if (k == DesktopResources.BuildSandbox) return "the build sandbox";
        if (k == DesktopResources.Packages) return "app installs (Windows Package Manager)";
        if (k.StartsWith("window:", StringComparison.Ordinal)) return "an app window";
        if (k.StartsWith("file:", StringComparison.Ordinal)) return "the folder " + LastSegment(k[5..]);
        if (k.StartsWith("app:", StringComparison.Ordinal)) return "the app " + Clean(k[4..]);
        return "a desktop resource";
    }

    /// <summary>All claims in plain words, changes first, without duplicates ("keyboard and mouse, the clipboard").</summary>
    public static string Resources(IEnumerable<ResourceClaim> claims)
    {
        var words = claims.OrderBy(c => c.Access == ResourceAccess.Write ? 0 : 1).Select(Resource).Distinct(StringComparer.Ordinal).Take(4).ToList();
        return words.Count == 0 ? "nothing on the desktop" : string.Join(", ", words);
    }

    private static string LastSegment(string path)
    {
        var p = path.TrimEnd('\\', '/');
        var i = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
        return Clean(i >= 0 ? p[(i + 1)..] : p);
    }

    /// <summary>No control characters and at most 60 characters.</summary>
    internal static string Clean(string s)
    {
        var t = new string(s.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return t.Length <= 60 ? t : t[..57] + "…";
    }
}
