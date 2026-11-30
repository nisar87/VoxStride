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

    private static readonly HashSet<string> TypesText = new(StringComparer.Ordinal) { "ui_type_text", "ui_set_value", "editor_write_new_document", "browser_chatgpt_draft" };
    private static readonly HashSet<string> TakesInput = new(StringComparer.Ordinal)
    {
        "ui_click", "ui_invoke", "ui_set_value", "ui_type_text", "apps_focus_window", "apps_launch", "editor_write_new_document",
        "browser_open_url", "browser_youtube_play", "browser_chatgpt_draft",
        "pc_open_settings_page", "pc_uninstall_app", // U6: open a Settings window / an app's own uninstaller window
    };
    private static readonly HashSet<string> ReadsScreen = new(StringComparer.Ordinal) { "ui_observe", "ui_capture_window", "screen_look", "apps_list_windows" };
    private static readonly HashSet<string> ReadOnlyNoDesktop = new(StringComparer.Ordinal)
    {
        "system_get_free_space", "system_list_drives", "apps_list",
        // U6 read-only diagnosis: reads OS counters and inventories only, never the screen, input or user files
        "pc_check_performance", "pc_list_startup_apps", "pc_list_installed_apps", "pc_check_network", "pc_power_status", "pc_check_uninstall",
    };
    /// <summary>U6 tools that read or change user files (scoped by FileScope; claims files:user like the file tools).</summary>
    private static readonly HashSet<string> PcUserFiles = new(StringComparer.Ordinal) { "pc_folder_sizes", "pc_cleanup_preview", "pc_cleanup_apply" };

    public static IReadOnlyList<ResourceClaim> ClaimsFor(string tool, JsonObject args, bool mutates)
    {
        var claims = new List<ResourceClaim>();
        if (TakesInput.Contains(tool)) claims.Add(ResourceClaim.Foreground());
        else if (ReadsScreen.Contains(tool)) claims.Add(new ResourceClaim(ResourceClaim.ForegroundInput, ResourceAccess.Read));
        if (TypesText.Contains(tool)) claims.Add(new ResourceClaim(Clipboard, ResourceAccess.Write));
        if (tool.StartsWith("ui_", StringComparison.Ordinal) && args["windowId"] is JsonValue w && w.TryGetValue<string>(out var id) && id.Length is > 0 and <= 64)
            claims.Add(new ResourceClaim("window:" + id, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("browser_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Browser, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("files_", StringComparison.Ordinal) || tool.StartsWith("desktop_", StringComparison.Ordinal) || tool.StartsWith("cleanup_", StringComparison.Ordinal) || PcUserFiles.Contains(tool))
            claims.Add(new ResourceClaim(UserFiles, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("memory_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(Memory, mutates ? ResourceAccess.Write : ResourceAccess.Read));
        if (tool.StartsWith("task_", StringComparison.Ordinal)) claims.Add(new ResourceClaim(TaskList, mutates ? ResourceAccess.Write : ResourceAccess.Read)); // task bookkeeping, not the desktop
        if (claims.Count == 0 && mutates && !ReadOnlyNoDesktop.Contains(tool)) claims.Add(ResourceClaim.Foreground()); // unknown change: strictest
        return claims;
    }
}
