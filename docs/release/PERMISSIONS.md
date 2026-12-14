# What VoxStride may do, and when it asks (U12 slice A draft, from the code)

Source of truth: `ToolBroker.DispatchCoreAsync` (`src/VoxStride.Core/Execution/ToolBroker.cs:99-200`), each tool's
`ToolDefinition` risk tier, `LiveApproval` (`src/VoxStride.Core/Live/LiveApproval.cs`), `UserPermissions`
(`src/VoxStride.Core/Policy/UserPermissions.cs`) and `FileScope`/`PathPolicy`. Tool list: 115 tools registered in
`AppHost`, generated with `tools/CapabilityInventory` (`docs/final/data/inventory.json`; CI fails when it differs from the code).

## Fixed rules (cannot be changed in Settings)

- Every action goes through the broker: valid run authorization → known tool → schema check → tool allowed for this
  run → risk check (Prohibited is always refused) → duplicate-effect check → the tool's own validation (folder scope,
  blocked apps/sites, protected windows) → approval if needed → desktop locks → journal → execute → independent
  verification → journal. An effect that could not be verified is reported as not confirmed, never as done.
- There is no tool for arbitrary shell/PowerShell commands, registry writes, killing processes, scripts or unrestricted
  HTTP. AI models never approve anything; only the user's click, Proceed, or (in live mode) spoken yes.
- Software install/update (G-2) only through the Windows Package Manager found as Microsoft's App Installer package
  (Microsoft Authenticode signer checked), with fixed argument templates: exact package id and pinned version, source
  from an allow-list (default: the winget community source only; the Microsoft Store source is off), never `--force`,
  `--override`, `--custom`, `--ignore-security-hash`, local manifests, custom locations or headers. Package or source
  agreements are accepted only when the approval card showed them. VoxStride never elevates and never answers UAC; it
  never stops a running installer. No purchases.
- Windows sign-in/UAC/security screens and VoxStride's own window cannot be controlled
  (`UiTools.cs:100` `ProtectedProcesses`).
- Files: only inside allowed folders (known folders such as Desktop/Documents/Downloads unless switched off, plus folders
  the user added); no path traversal, reparse points, hidden/system or network paths. Deleting files and the
  category cleanup (`files_recycle`, `pc_cleanup_apply`) go only to the Recycle Bin, and items Windows would delete
  permanently are refused. One tool deletes permanently: `cleanup_apply_temp` in `permanent` mode, which the local
  "clean temp files" command and cleanup routines use. Its approval card is titled "Permanently delete temporary files",
  says it cannot be undone and lists the files (`FileTools.cs` `ApplyTempCleanupTool`); it is asked every time, also in
  Full control.
- Closing apps: `apps_close` closes an app the user named exactly, like clicking its X. A match on part of a name or a
  window title is shown and asked first, and apps on the blocked list are never closed (`CloseAndPowerTools.cs`).
  `apps_close_all` and `system_power` always ask, with one exception: locking the PC is answered from the user's own
  words in live conversation and in Full control (classic mode asks once). Nothing is force-closed.
- Full control never answers these for the user: anything after untrusted content, payments, permanent deletion,
  shutdown/restart/sign-out/sleep, uninstalling an app and creating a routine (`FullControl.cs` `MayAutoApprove`).
- Untrusted content (web pages, screen text, documents, chat, and page or video titles returned by browser tools) is
  treated as data. After a conversation run has read such content, a change that sends, submits, deletes, closes,
  installs, types into an app the user didn't name, opens a web address the user didn't name or saves to memory is asked
  first, once ("careful mode", `CarefulPolicy.cs`, owner decision 2026-12-15); every tool that changes something has a
  rule there, and an unlisted one is asked. Background tasks ask before every change. In live conversation, careful mode
  stays on until the live session ends once such content was read.

## Risk tiers and approval

| Tier | Typed / classic voice command | Live conversation (user's own words this turn) | Tools |
|---|---|---|---|
| Read (30 tools; G-2 adds `apps_search_packages`, `apps_check_package`) | runs; `screen_look` asks each time unless the screen policy is changed | runs (also without user words) | `apps_list`, `apps_list_windows`, `browser_observe`, `cleanup_preview_temp`, `desktop_preview_organization`, `files_compare_documents`, `files_list`, `files_read_document`, `files_search`, `pc_check_network`, `pc_check_performance`, `pc_check_uninstall`, `pc_cleanup_preview`, `pc_folder_sizes`, `pc_list_installed_apps`, `pc_list_startup_apps`, `pc_power_status`, `screen_look`, `system_get_free_space`, `system_list_drives`, `task_status`, `ui_capture_window`, `ui_observe`, `web_compare`, `web_download_check`, `web_extract`, `web_research`, `workspace_list` |
| LowReversible (34) | runs after the command is committed (finish phrase / Proceed / push-to-talk release / Enter); a tool may still ask for a specific case | runs | `apps_arrange_windows`, `apps_focus_window`, `apps_launch`, `browser_back`, `browser_chatgpt_draft`, `browser_click`, `browser_fill`, `browser_fill_form`, `browser_open_url`, `browser_search`, `browser_youtube_play`, `calendar_create_event`, `editor_write_new_document`, `files_copy`, `files_create_document`, `files_create_folder`, `files_edit_workbook`, `files_undo_document_edit`, `mail_draft_open`, `memory_forget`, `memory_remember`, `pc_open_settings_page`, `task_control`, `task_delegate`, `task_instruct`, `ui_invoke`, `ui_press_keys`, `ui_scroll`, `ui_select_option`, `ui_set_state`, `ui_set_value`, `ui_type_text`, `workspace_restore`, `workspace_save` |
| Moderate (11) | **always asks** with the exact list of what will change (manifest-bound approval; a saved standing rule can cover only same-folder reversible moves) | reversible moves/renames/organising are auto-approved because the user asked for them; everything else is asked once (spoken yes/no or click) | `browser_submit_form`, `cleanup_apply_temp`, `desktop_apply_organization`, `files_move`, `files_recycle`, `files_rename`, `files_undo_organization`, `pc_cleanup_apply`, `ui_click` (screen coordinates), `ui_drag`, `web_download` |
| High (3) | always asks | always asks (never auto-approved in live mode) | `pc_uninstall_app` (opens the app's own uninstaller; Windows/the uninstaller asks again); `apps_install_package`, `apps_update_package` (G-2: one exact winget package and version; card shows id, publisher, version or old → new, source, licence, cost note, agreements, installer host and checksum, scope; the installer and Windows' administrator prompt ask again; conversation only) |
| Prohibited | refused | refused | — |

In live mode, with no user words in the turn only Read tools run; chat (Twitch) and screen updates never get tools;
silence and reconnects never trigger anything (CLAUDE.md non-negotiables; `LiveApproval.cs:7-17`).

## Settings the user controls

Permissions page: blocked apps, blocked websites, screen pictures (Ask each time — default / When needed / Never),
allowed folders and known folders on/off. Privacy page: microphone consent, cloud speech, transcript retention,
conversation text in the diagnostics log, clear history, forget memory. Budget: tokens per run (200 000), daily tokens
(2 000 000), max steps (30), max run time (180 s) (`AppSettings.cs:86-89`).

## Windows permissions VoxStride itself needs

Per-user install, no administrator rights; microphone access (Windows privacy setting for desktop apps); Credential
Manager for keys; optional HKCU Run entry; native-messaging registration under HKCU for Chrome/Edge. The browser
extension asks the browser for access per site (`optional_host_permissions`).
