using System.Text.Json.Nodes;

namespace VoxStride.Core.Tasks;

/// <summary>
/// What each tool touches on the real desktop, so concurrent work (several tasks, or a task and a live voice command)
/// cannot interfere. Every tool call is serialised through <c>ToolBroker</c> with these claims:
/// <list type="bullet">
/// <item><c>ui:foreground</c> — the one keyboard, mouse and window focus. Anything that types, clicks, focuses or opens a
/// window takes it exclusively; reading the screen (observe, capture, look) takes it shared, so a screenshot is never
/// taken in the middle of someone else's typing.</item>
/// <item><c>ui:clipboard</c> — taken exclusively by anything that types or inserts text (input may pass through the clipboard
/// or the input method).</item>
/// <item><c>window:&lt;id&gt;</c> — the application window a UI step targets (its state).</item>
/// <item><c>app:browser</c> — the browser page state used by browser tools.</item>
/// <item><c>files:user</c>, <c>memory</c> — user files and companion memory (writes exclusive, reads shared). Path-level
/// locks come from the task runner, which knows the resolved paths.</item>
/// </list>
/// Unknown tools get the strictest claim (exclusive foreground) when they change anything.
/// </summary>
public static class DesktopResources
{
    public const string Clipboard = "ui:clipboard";
    public const string Browser = "app:browser";
    public const string UserFiles = "files:user";
    public const string Memory = "memory";
    public const string TaskList = "tasks";
    public const string Workspaces = "workspaces";
    public const string Workflows = "workflows";
    public const string Routines = "routines";
    /// <summary>VoxStride's private, isolated page reader (U4 research tools): a separate headless browser context, so
    /// reading never touches the visible browser page (<c>app:browser</c>) or the foreground.</summary>
    public const string WebReader = "web:reader";
    /// <summary>U7: the isolated build sandbox (one build at a time).</summary>
    public const string BuildSandbox = "build:sandbox";
    /// <summary>G-2: the Windows Package Manager (one install/update at a time; installers share Windows Installer).</summary>
    public const string Packages = "apps:packages";

    private static readonly HashSet<string> TypesText = new(StringComparer.Ordinal) { "ui_type_text", "dictation_type", "ui_set_value", "editor_write_new_document", "browser_chatgpt_draft", "ui_press_keys" /* ctrl+c/v/x */ };
    private static readonly HashSet<string> TakesInput = new(StringComparer.Ordinal)
    {
        "ui_click", "ui_drag_path", "ui_invoke", "ui_set_value", "ui_type_text", "apps_focus_window", "apps_launch", "editor_write_new_document", "files_open",
        "browser_open_url", "browser_youtube_play", "browser_chatgpt_draft",
        "browser_search", // navigates VoxStride's own browser window, which comes to the front (or starts) first
        // U3: keys and mouse; state changes and option lists can open popups that take keyboard focus; arranging and
        // restoring windows changes what is under the mouse for everyone else
        "ui_press_keys", "ui_drag", "ui_set_state", "ui_select_option", "apps_arrange_windows", "workspace_restore",
        "pc_open_settings_page", "pc_uninstall_app", // U6: open a Settings window / an app's own uninstaller window
        "apps_install_package", "apps_update_package", // G-2: the installer's window and Windows' permission prompt come to the front
        "apps_open_store", // item 4: the Microsoft Store window comes to the front
        "apps_close", "apps_close_all", "system_power", // 2026-12-05: closing windows changes what is in front (and a save question may come up)
    };
    private static readonly HashSet<string> ReadsScreen = new(StringComparer.Ordinal) { "ui_observe", "ui_capture_window", "screen_look", "apps_list_windows", "workspace_save", "ui_scroll" /* never while windows are being arranged or input is sent */ };
    private static readonly HashSet<string> ReadOnlyNoDesktop = new(StringComparer.Ordinal)
    {
        "system_get_free_space", "system_list_drives", "apps_list",
        // U6 read-only diagnosis: reads OS counters and inventories only, never the screen, input or user files
        "pc_check_performance", "pc_list_startup_apps", "pc_list_installed_apps", "pc_check_network", "pc_power_status", "pc_check_uninstall",
        // G-2 read-only package queries (a winget child process with no window; never the screen, input or user files)
        "apps_search_packages", "apps_check_package",
    };
    /// <summary>U6 tools that read or change user files (scoped by FileScope; claims files:user like the file tools).</summary>
    private static readonly HashSet<string> PcUserFiles = new(StringComparer.Ordinal) { "pc_folder_sizes", "pc_cleanup_preview", "pc_cleanup_apply" };

    /// <summary>Tools that hand a file or draft to another app, which then comes to the front: the mail draft always; a
    /// calendar event and a created document unless <c>open</c> is false (HTML documents are never opened, audit F-11).</summary>
    private static bool OpensApp(string tool, JsonObject args)
    {
        var open = !(args["open"] is JsonValue ov && ov.TryGetValue<bool>(out var o) && !o);
        return tool switch
        {
            "mail_draft_open" => true,
            "calendar_create_event" => open,
            "files_create_document" => open && !(args["format"] is JsonValue fv && fv.TryGetValue<string>(out var f) && f == "html"),
            _ => false,
        };
    }

    public static IReadOnlyList<ResourceClaim> ClaimsFor(string tool, JsonObject args, bool mutates)
    {
        // P1: VoxStride's own mic and character: no window, input, clipboard or user file of the desktop is touched
        if (tool == "companion_control") return [];
        var claims = new List<ResourceClaim>();
        if (TakesInput.Contains(tool)) claims.Add(ResourceClaim.Foreground());
        else if (ReadsScreen.Contains(tool)) claims.Add(new ResourceClaim(ResourceClaim.ForegroundInput, ResourceAccess.Read));
        if (TypesText.Contains(tool)) claims.Add(new ResourceClaim(Clipboard, ResourceAccess.Write));
        if (tool.StartsWith("ui_", StringComparison.Ordinal) && args["windowId"] is JsonValue w && w.TryGetValue<string>(out var id) && id.Length is > 0 and <= 64)
            claims.Add(new ResourceClaim("window:" + id, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (args["windowIds"] is JsonArray ids)                                      // U3: every window a multi-window tool touches
            foreach (var wid in ids.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(s => s is { Length: > 0 and <= 64 }).Distinct(StringComparer.Ordinal).Take(16))
                claims.Add(new ResourceClaim("window:" + wid, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("workspace_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Workspaces, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("browser_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Browser, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("files_", StringComparison.Ordinal) || tool.StartsWith("desktop_", StringComparison.Ordinal) || tool.StartsWith("cleanup_", StringComparison.Ordinal) || PcUserFiles.Contains(tool))
            claims.Add(new ResourceClaim(UserFiles, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        // U7: code workspace tools read/patch user files (paths are under the user's chosen project folder); the build check
        // reads the project and uses the sandbox; creative tools write new files; SDK capabilities claim what their scopes say
        if (tool.StartsWith("code_", StringComparison.Ordinal))
            claims.Add(new ResourceClaim(UserFiles, mutates && tool != "code_build_check" ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool == "code_build_check") claims.Add(new ResourceClaim(BuildSandbox, ResourceAccess.Write));
        if (VoxStride.Core.Sdk.CapabilityClaims.TryGet(tool, out var capClaims)) claims.AddRange(capClaims);
        else if (tool.StartsWith("create_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(UserFiles, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("memory_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Memory, mutates && tool != "memory_export" ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool == "memory_export") claims.Add(new ResourceClaim(UserFiles, ResourceAccess.Write)); // U8: writes a copy into a user folder
        // U4: research reads use the private reader only; downloads and calendar files write user files; the mail draft
        // and opening a calendar file bring another app to the front
        if (tool is "web_research" or "web_extract" or "web_compare") claims.Add(new ResourceClaim(WebReader, ResourceAccess.Read));
        if (tool is "web_download" or "calendar_create_event") claims.Add(new ResourceClaim(UserFiles, ResourceAccess.Write));
        if (OpensApp(tool, args)) claims.Add(ResourceClaim.Foreground());
        // U8: the workflow library and reminders (bookkeeping, not the desktop); export writes and import reads a user file
        if (tool.StartsWith("workflow_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Workflows, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool == "workflow_manage") claims.Add(new ResourceClaim(UserFiles, ResourceAccess.Write));
        if (tool is "apps_install_package" or "apps_update_package") claims.Add(new ResourceClaim(Packages, ResourceAccess.Write));
        if (tool.StartsWith("routine_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Routines, mutates ? ResourceAccess.Write : ResourceAccess.Read)); // routine bookkeeping, not the desktop
        if (tool.StartsWith("task_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(TaskList, mutates ? ResourceAccess.Write : ResourceAccess.Read)); // task bookkeeping, not the desktop
        if (claims.Count == 0 && mutates && !ReadOnlyNoDesktop.Contains(tool)) claims.Add(ResourceClaim.Foreground()); // unknown change: strictest
        return claims;
    }
}
