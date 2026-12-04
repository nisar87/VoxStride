namespace VoxStride.Core.Execution;

/// <summary>§14: what kind of failure a tool reported, decided by the app from the tool's own error code (never by the model).</summary>
public enum FailureKind { Input, NotFound, Ambiguous, Permission, StaleState, Timeout, Connectivity, Unsupported, Verification, Conflict, Cancelled, AlreadyDone, ActionFailed, Other }

/// <summary>
/// §14 (2026-12-04): a failure's kind and the safe next step, given to the assistant with the error so it recovers the
/// right way (look again and retry once, try a different method, ask the user, or stop and explain) instead of answering
/// "a technical issue" or repeating the same call. Permission refusals are never retried; effects with an unknown outcome
/// are never blindly repeated (they are reported by <c>ToolResult.UnconfirmedNote</c>).
/// </summary>
public static class FailureKinds
{
    public static FailureKind Classify(string? code)
    {
        if (string.IsNullOrEmpty(code)) return FailureKind.Other;
        var c = code.ToLowerInvariant();
        bool Has(params string[] parts) => parts.Any(c.Contains);
        if (c is "cancelled" or "canceled" || Has("declined")) return FailureKind.Cancelled;
        if (Has("already_", "nothing_to_do", "finished")) return FailureKind.AlreadyDone;
        if (Has("ambiguous", "duplicate_window")) return FailureKind.Ambiguous;
        if (Has("not_allowed", "denied", "blocked", "refused", "scope_", "sensitive", "password_field", "no_user_words", "self_uninstall", "secret_not_saved", "approval_mismatch", "unsafe_link", "screenshots_off", "store_handoff_off", "memory_needs_user", "memory_paused", "import_refused", "command_window"))
            return FailureKind.Permission;
        if (Has("changed", "stale", "gone", "moved", "dpi_", "observe_first", "element_hidden", "element_disabled", "element_unknown", "outside_", "same_element", "wrong_window"))
            return FailureKind.StaleState;
        if (Has("timeout")) return FailureKind.Timeout;
        if (Has("unavailable", "not_ready", "disconnected", "not_connected")) return FailureKind.Connectivity;
        if (Has("not_found", "unknown", "missing", "not_installed", "no_such", "no_page", "no_windows", "no_mail_app", "no_displays", "no_text_field", "no_option", "no_installer", "no_update"))
            return FailureKind.NotFound;
        if (Has("verify", "wrong_", "mismatch", "type_mismatch")) return FailureKind.Verification;
        if (Has("unsupported", "not_launchable", "not_editable", "not_resumable", "not_revisable", "not_learnable", "no_edit", "no_layout", "no_geometry", "key_unsupported"))
            return FailureKind.Unsupported;
        if (Has("stationary", "movement_paused", "no_room", "live_off", "no_3d_character")) return FailureKind.Unsupported;   // VoxStride's own state
        if (c.EndsWith("_failed", StringComparison.Ordinal) || Has("_error", "handoff")) return FailureKind.ActionFailed;
        if (Has("exists", "same_name", "in_progress", "destination_is_file", "load_limit", "repeated_failure")) return FailureKind.Conflict;
        if (Has("invalid", "malformed", "bad_", "required", "empty", "too_", "no_", "not_a", "nothing_to", "size", "type_not", "file_type", "level_"))
            return FailureKind.Input;
        return FailureKind.Other;
    }

    /// <summary>Whether running the same call again (after looking again where it says so) is safe and may succeed.</summary>
    public static bool RetrySafe(FailureKind k) => k is FailureKind.StaleState or FailureKind.Timeout or FailureKind.Connectivity;

    /// <summary>The next step, in words the assistant follows.</summary>
    public static string NextStep(FailureKind k) => k switch
    {
        FailureKind.Input => "Fix the request from what the user said, or ask them for the missing detail; don't guess it.",
        FailureKind.NotFound => "Try a different way to find it once (search or list), or tell the user exactly what wasn't found.",
        FailureKind.Ambiguous => "Ask the user which one they mean; don't pick one yourself.",
        FailureKind.Permission => "Don't retry or work around it. Tell the user what was refused and why, and what they can do.",
        FailureKind.StaleState => "The screen changed: look again (observe) and retry once with fresh ids.",
        FailureKind.Timeout => "Retry once only if nothing was changed yet; otherwise check the result first.",
        FailureKind.Connectivity => "It may be temporary: retry once shortly, then tell the user what is unavailable.",
        FailureKind.Unsupported => "Use a different method if one exists; otherwise say plainly that this can't be done here.",
        FailureKind.Verification => "Don't call it done. Check the actual result, fix what differs once, or report it as not verified.",
        FailureKind.Conflict => "Something is in the way (an existing item or another job): tell the user and ask how to proceed.",
        FailureKind.Cancelled => "The user stopped or declined it: don't retry.",
        FailureKind.ActionFailed => "The action itself failed: try one materially different method if there is one (another app, the menu instead of a shortcut…), otherwise report the specific error.",
        FailureKind.AlreadyDone => "It is already in the requested state: report that, don't repeat it.",
        _ => "Tell the user the specific error and one next step; don't say just 'a technical issue'.",
    };
}
