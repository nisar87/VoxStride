# Capability inventory

Generated from the code: 105 tools found by reflection over `VoxStride.Core` (`tools/CapabilityInventory`), 105 registered in `AppHost`. Status legend: verified_windows: exercised by Windows integration tests or the installed-app self-test; verified_fixture: exercised by cross-platform tests with fixtures/fakes; implemented_unverified: no test references it. `separate verify step` = the tool implements `VerifyAsync`; many others verify inline (read-back inside execute); the per-tool false-success audit is a U1 item.

| Tool | Family | Risk | Mutates | Separate verify step | Tests | Status | Source |
|---|---|---|---|---|---|---|---|
| `apps_arrange_windows` | apps | LowReversible | yes | yes | 6 | verified_windows | `src/VoxStride.Core/Tools/WindowTools.cs` |
| `apps_check_package` | apps | Read | no | no | 5 | verified_fixture | `src/VoxStride.Core/Tools/PackageTools.cs` |
| `apps_focus_window` | apps | LowReversible | yes | no | 8 | verified_windows | `src/VoxStride.Core/Tools/UiTools.cs` |
| `apps_install_package` | apps | High | yes | yes | 5 | verified_fixture | `src/VoxStride.Core/Tools/PackageTools.cs` |
| `apps_launch` | apps | LowReversible | yes | yes | 11 | verified_windows | `src/VoxStride.Core/Tools/AppTools.cs` |
| `apps_list` | apps | Read | no | no | 4 | verified_windows | `src/VoxStride.Core/Tools/AppTools.cs` |
| `apps_list_windows` | apps | Read | no | no | 12 | verified_windows | `src/VoxStride.Core/Tools/UiTools.cs` |
| `apps_open_store` | apps | LowReversible | yes | yes | 3 | verified_fixture | `src/VoxStride.Core/Tools/PackageTools.cs` |
| `apps_search_packages` | apps | Read | no | no | 4 | verified_fixture | `src/VoxStride.Core/Tools/PackageTools.cs` |
| `apps_update_package` | apps | High | yes | yes | 5 | verified_fixture | `src/VoxStride.Core/Tools/PackageTools.cs` |
| `editor_write_new_document` | apps | LowReversible | yes | yes | 4 | verified_windows | `src/VoxStride.Core/Tools/AppTools.cs` |
| `browser_back` | browser | LowReversible | yes | no | 2 | verified_fixture | `src/VoxStride.Core/Tools/WebTools.cs` |
| `browser_chatgpt_draft` | browser | LowReversible | yes | yes | 2 | verified_fixture | `src/VoxStride.Core/Tools/BrowserTools.cs` |
| `browser_click` | browser | LowReversible | yes | no | 4 | verified_fixture | `src/VoxStride.Core/Tools/WebTools.cs` |
| `browser_fill` | browser | LowReversible | yes | no | 2 | verified_fixture | `src/VoxStride.Core/Tools/WebTools.cs` |
| `browser_fill_form` | browser | LowReversible | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Tools/WebFormTools.cs` |
| `browser_observe` | browser | Read | no | no | 9 | verified_fixture | `src/VoxStride.Core/Tools/WebTools.cs` |
| `browser_open_url` | browser | LowReversible | yes | yes | 4 | verified_fixture | `src/VoxStride.Core/Tools/BrowserTools.cs` |
| `browser_search` | browser | LowReversible | yes | no | 3 | verified_fixture | `src/VoxStride.Core/Tools/WebTools.cs` |
| `browser_submit_form` | browser | Moderate | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Tools/WebFormTools.cs` |
| `browser_youtube_play` | browser | LowReversible | yes | yes | 3 | verified_fixture | `src/VoxStride.Core/Tools/BrowserTools.cs` |
| `web_compare` | browser | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/WebResearchTools.cs` |
| `web_download` | browser | Moderate | yes | yes | 7 | verified_fixture | `src/VoxStride.Core/Tools/WebDownloadTools.cs` |
| `web_download_check` | browser | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/WebDownloadTools.cs` |
| `web_extract` | browser | Read | no | no | 5 | verified_fixture | `src/VoxStride.Core/Tools/WebResearchTools.cs` |
| `web_research` | browser | Read | no | no | 9 | verified_fixture | `src/VoxStride.Core/Tools/WebResearchTools.cs` |
| `calendar_create_event` | calendar | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/ConnectorTools.cs` |
| `cleanup_apply_temp` | cleanup | Moderate | yes | yes | 7 | verified_fixture | `src/VoxStride.Core/Tools/FileTools.cs` |
| `cleanup_preview_temp` | cleanup | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/FileTools.cs` |
| `code_apply_patch` | code | Moderate | yes | yes | 9 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_build_check` | code | High | yes | yes | 9 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_build_plan` | code | Read | no | no | 7 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_find_build_errors` | code | Read | no | no | 7 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_list_files` | code | Read | no | no | 5 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_propose_patch` | code | Read | no | no | 8 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_read_file` | code | Read | no | no | 9 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_search` | code | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `code_undo_patch` | code | LowReversible | yes | yes | 7 | verified_fixture | `src/VoxStride.Core/Tools/CodeTools.cs` |
| `create_diagram` | create | LowReversible | yes | yes | 11 | verified_fixture | `src/VoxStride.Core/Tools/CreativeTools.cs` |
| `create_from_template` | create | LowReversible | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Tools/CreativeTools.cs` |
| `create_image_composition` | create | LowReversible | yes | yes | 8 | verified_fixture | `src/VoxStride.Core/Tools/CreativeTools.cs` |
| `create_map` | create | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/CreativeTools.cs` |
| `desktop_apply_organization` | desktop | Moderate | yes | yes | 13 | verified_fixture | `src/VoxStride.Core/Tools/FileTools.cs` |
| `desktop_preview_organization` | desktop | Read | no | no | 12 | verified_fixture | `src/VoxStride.Core/Tools/FileTools.cs` |
| `files_combine_pdfs` | files | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/CombinePdfsTool.cs` |
| `files_compare_documents` | files | Read | no | no | 5 | verified_fixture | `src/VoxStride.Core/Tools/DocumentIntelligenceTools.cs` |
| `files_copy` | files | LowReversible | yes | yes | 9 | verified_fixture | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_create_document` | files | LowReversible | yes | yes | 37 | verified_windows | `src/VoxStride.Core/Tools/DocumentTools.cs` |
| `files_create_folder` | files | LowReversible | yes | yes | 5 | verified_fixture | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_edit_workbook` | files | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/DocumentIntelligenceTools.cs` |
| `files_list` | files | Read | no | no | 17 | verified_fixture | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_move` | files | Moderate | yes | yes | 15 | verified_fixture | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_open` | files | LowReversible | yes | yes | 10 | verified_windows | `src/VoxStride.Core/Tools/OpenFileTool.cs` |
| `files_read_document` | files | Read | no | no | 19 | verified_fixture | `src/VoxStride.Core/Tools/DocumentIntelligenceTools.cs` |
| `files_recycle` | files | Moderate | yes | yes | 9 | verified_windows | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_rename` | files | Moderate | yes | yes | 8 | verified_windows | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_search` | files | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/FileOpsTools.cs` |
| `files_split_pdf` | files | LowReversible | yes | yes | 4 | verified_fixture | `src/VoxStride.Core/Tools/SplitPdfTool.cs` |
| `files_undo_document_edit` | files | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/DocumentIntelligenceTools.cs` |
| `files_undo_organization` | files | Moderate | yes | yes | 9 | verified_fixture | `src/VoxStride.Core/Tools/FileTools.cs` |
| `mail_draft_open` | mail | LowReversible | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Tools/ConnectorTools.cs` |
| `memory_correct` | memory | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/MemoryManageTools.cs` |
| `memory_export` | memory | LowReversible | yes | yes | 4 | verified_fixture | `src/VoxStride.Core/Tools/MemoryManageTools.cs` |
| `memory_forget` | memory | LowReversible | yes | yes | 6 | verified_fixture | `src/VoxStride.Core/Tools/MemoryTools.cs` |
| `memory_recall` | memory | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/MemoryManageTools.cs` |
| `memory_remember` | memory | LowReversible | yes | yes | 11 | verified_windows | `src/VoxStride.Core/Tools/MemoryTools.cs` |
| `memory_settings` | memory | LowReversible | yes | yes | 4 | verified_fixture | `src/VoxStride.Core/Tools/MemoryManageTools.cs` |
| `pc_check_network` | pc | Read | no | no | 8 | verified_windows | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_check_performance` | pc | Read | no | no | 8 | verified_windows | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_check_uninstall` | pc | Read | no | no | 8 | verified_windows | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_cleanup_apply` | pc | Moderate | yes | yes | 10 | verified_fixture | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_cleanup_preview` | pc | Read | no | no | 8 | verified_fixture | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_folder_sizes` | pc | Read | no | no | 4 | verified_fixture | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_list_installed_apps` | pc | Read | no | no | 8 | verified_windows | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_list_startup_apps` | pc | Read | no | no | 7 | verified_windows | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_open_settings_page` | pc | LowReversible | yes | yes | 7 | verified_fixture | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_power_status` | pc | Read | no | no | 6 | verified_fixture | `src/VoxStride.Core/Tools/PcTools.cs` |
| `pc_uninstall_app` | pc | High | yes | yes | 10 | verified_windows | `src/VoxStride.Core/Tools/PcTools.cs` |
| `screen_look` | screen | Read | no | no | 4 | verified_windows | `src/VoxStride.Core/Tools/ScreenTools.cs` |
| `system_get_free_space` | system | Read | no | no | 19 | verified_windows | `src/VoxStride.Core/Tools/SystemTools.cs` |
| `system_list_drives` | system | Read | no | no | 5 | verified_fixture | `src/VoxStride.Core/Tools/SystemTools.cs` |
| `task_control` | task | LowReversible | yes | no | 6 | verified_fixture | `src/VoxStride.Core/Tasks/TaskTools.cs` |
| `task_delegate` | task | LowReversible | yes | no | 13 | verified_fixture | `src/VoxStride.Core/Tasks/TaskTools.cs` |
| `task_instruct` | task | LowReversible | yes | no | 4 | verified_fixture | `src/VoxStride.Core/Tasks/TaskTools.cs` |
| `task_status` | task | Read | no | no | 7 | verified_fixture | `src/VoxStride.Core/Tasks/TaskTools.cs` |
| `ui_capture_window` | windows-ui | Read | no | no | 4 | verified_fixture | `src/VoxStride.Core/Tools/UiTools.cs` |
| `ui_click` | windows-ui | Moderate | yes | no | 5 | verified_fixture | `src/VoxStride.Core/Tools/UiTools.cs` |
| `ui_drag` | windows-ui | Moderate | yes | yes | 6 | verified_windows | `src/VoxStride.Core/Tools/OperatorTools.cs` |
| `ui_invoke` | windows-ui | LowReversible | yes | no | 13 | verified_windows | `src/VoxStride.Core/Tools/UiTools.cs` |
| `ui_observe` | windows-ui | Read | no | no | 16 | verified_windows | `src/VoxStride.Core/Tools/UiTools.cs` |
| `ui_press_keys` | windows-ui | LowReversible | yes | yes | 9 | verified_windows | `src/VoxStride.Core/Tools/OperatorTools.cs` |
| `ui_scroll` | windows-ui | LowReversible | yes | yes | 5 | verified_fixture | `src/VoxStride.Core/Tools/OperatorTools.cs` |
| `ui_select_option` | windows-ui | LowReversible | yes | yes | 6 | verified_windows | `src/VoxStride.Core/Tools/OperatorTools.cs` |
| `ui_set_state` | windows-ui | LowReversible | yes | yes | 6 | verified_windows | `src/VoxStride.Core/Tools/OperatorTools.cs` |
| `ui_set_value` | windows-ui | LowReversible | yes | no | 10 | verified_windows | `src/VoxStride.Core/Tools/UiTools.cs` |
| `ui_type_text` | windows-ui | LowReversible | yes | no | 12 | verified_windows | `src/VoxStride.Core/Tools/UiTools.cs` |
| `workflow_list` | workflow | Read | no | no | 8 | verified_fixture | `src/VoxStride.Core/Workflows/WorkflowTools.cs` |
| `workflow_manage` | workflow | LowReversible | yes | no | 6 | verified_fixture | `src/VoxStride.Core/Workflows/WorkflowTools.cs` |
| `workflow_review` | workflow | LowReversible | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Workflows/WorkflowTools.cs` |
| `workflow_run` | workflow | LowReversible | yes | no | 9 | verified_fixture | `src/VoxStride.Core/Workflows/WorkflowTools.cs` |
| `workflow_save` | workflow | LowReversible | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Workflows/WorkflowTools.cs` |
| `workflow_schedule` | workflow | LowReversible | yes | no | 8 | verified_fixture | `src/VoxStride.Core/Workflows/WorkflowTools.cs` |
| `workspace_list` | workspace | Read | no | no | 5 | verified_windows | `src/VoxStride.Core/Tools/WindowTools.cs` |
| `workspace_restore` | workspace | LowReversible | yes | yes | 6 | verified_windows | `src/VoxStride.Core/Tools/WindowTools.cs` |
| `workspace_save` | workspace | LowReversible | yes | yes | 5 | verified_windows | `src/VoxStride.Core/Tools/WindowTools.cs` |

Totals: verified_fixture 75, verified_windows 30.

## Capability families beyond the tool registry (audited from source and CI evidence)

| Family | What exists (source anchors) | Status | Evidence / gaps |
|---|---|---|---|
| Deterministic local routing | `Core/Routing/IntentRouter.cs` (169 lines): 7 local recipes: free space, check drive, list drives, undo, temp cleanup, organize desktop/folder (with exclusions), launch app. Corrections and quoted text go to the cloud. | verified_windows | Installed build: direct command p50 5.7 ms / p95 8.5 ms (30 runs), 0/240 premature commits. Gap: narrow local coverage; most everyday requests need a cloud model. |
| Classic command execution | `Core/Agent/RunCoordinator.cs` bounded model loop (30 steps, 200k tokens/run, 2M tokens/day), explicit commit (finish phrase, Proceed, push-to-talk release, Enter), natural read-only mode (ADR-0012) | verified_fixture | RunCoordinatorTests, FailoverTests. Gap: no durable task (state lives only for one run), no background tasks, no checkpoint/restart. |
| Live companion (voice) | `Core/Live/LiveCompanion.cs`, `Providers/GeminiLive.cs` (native Gemini Live audio), per-turn authority, barge-in, context turns without tools, careful mode, live approvals (ADR-0013) | verified_fixture | Scripted-transport tests and installed self-test; real Gemini Live service and owner microphone are owner tests (not run by CI). |
| Speech pipeline | `Speech/` Windows speech + cloud speech, shared microphone pipeline (ADR-0009), wake word, pre-roll, own-voice gating, `Core/Voice/SwitchableRecognizer.cs` | verified_windows | Windows speech E2E on runner (2/2 sessions). Urdu and mixed English/Urdu not tested. |
| Reasoning providers | `Providers/`: Claude, OpenAI, Gemini (HTTPS+SSE), Ollama (local); `ProviderFactory`, failover before any action, usage logging (SQLite `UsageEvents`) | verified_fixture | ProviderContractTests on recorded fixtures; real-key tests are owner tests. Token budgets only; no currency budget or price table. |
| Safety core | `Core/Execution/ToolBroker.cs` (auth generation, schema, allowed tool, risk, validation, approval, journal, recheck, execute, verify, journal), `RunAuthority.cs`, `Core/Policy/PathPolicy.cs`, `UserPermissions.cs`, `Live/LiveApproval.cs` | verified_fixture | Broker/policy tests; external audit 28 Nov fixes F-01..F-22. Gaps for U1: tool-level (not resource-level) task scope, in-memory dedupe, verification under CancellationToken.None, no durable intent/receipt reconciliation across restart. |
| Persistence | `Persistence/SqliteStore.cs` tables: ToolEvents, FileMoveManifest, RollbackRecords, Commands, PlanSteps, UsageEvents, PermissionRules | verified_windows | 5/5 persistence tests on Linux and Windows. No task/checkpoint/evidence/workflow tables; no versioned migration framework. |
| Memory | `Core/Tools/MemoryTools.cs` remember/forget, JSON facts capped at 200, passed to models as data, instruction-like facts refused (F-12) | verified_fixture | Gap: no provenance, scope, sensitivity, export, or reusable workflows. |
| Windows UI automation | `Windows/UiAutomation.cs` worker with timeouts (ADR-0010): list/focus windows, observe, invoke, set value, type text (terminal/Run/address-bar refused), capture window (consented), approved coordinate click | verified_windows | 100/100 set value, 100/100 invoke+verify, 100/100 toggle on the fixture app. Gaps: no scroll, selection, expand/collapse, drag, key combinations, DPI/multi-monitor-aware arrangement, workspace save/restore, clipboard. |
| Browser | `Browser/PlaywrightBrowserController.cs` (Edge), `Core/Tools/WebTools.cs`, `BrowserTools.cs`, `ExtensionBridge.cs`, `extension/` (native messaging) | verified_windows | 100/100 observe-fill-submit-verify-back on fixture site, real Edge in CI. Gaps: multi-tab, pagination/extraction to structured data, downloads, cited research workflow. |
| Documents | `Core/Tools/DocumentTools.cs` create xlsx/csv/txt/md/html (formula neutralising, xlsx parts parsed in verification) | verified_windows | Create only. Gaps: no read/extract (PDF, DOCX, XLSX, PPTX), no edit of existing documents, no DOCX/PPTX creation, no charts. |
| Files and cleanup | `Core/Tools/FileTools.cs`, `FileOpsTools.cs`, `Core/Files/` organizer with undo, temp cleanup with measured bytes, recycle, scoped list/search/copy/move/rename | verified_windows | Organizer/cleanup/undo tests; reparse and no-overwrite protections. Gaps: content-aware search, duplicate candidates, disk-usage analysis beyond free space. |
| System diagnostics / software management | free space, drives, app catalog + launch | partial | Gaps: CPU/RAM/process/startup/network diagnostics, installed-software inventory, package manager adapter, update/uninstall. |
| Task orchestration (durable, background, parallel) | none beyond the single classic run | missing | U2 target. |
| Reusable workflows / scheduling | none | missing | U8 target. |
| Characters | Classic, Premium vector, Artistic 2.5D (`Core/Artistic/`, `Render3D/`), Cinematic 3D preview; lip sync, natural motion, gestures, captions; `tools/AvatarArt` pipeline with batch processing and provenance | partial | Nova face kit integrated (mouths are development assets); body kit and five more masters pending owner art (visual gate). CI per-mode measurements on Nova review art. |
| Control center, setup, approvals UI | `Desktop/MainWindow`, `SetupWizard`, `ApprovalWindow`, `CompanionWindow`, `OverlayWindow` | verified_windows | Installer smoke + companion self-test. Gaps: no task center, evidence view, workflow library or usage dashboard. |
| Twitch co-host | `Core/Live/TwitchCoHost.cs`: chat is context only (no tools) | verified_fixture | Live Twitch is an owner test. |
| Updates and installer | `Core/Updates/`, `installer/` (Inno Setup), exact host/path and hash checks (F-06) | verified_windows | Installer unsigned; same-origin SHA-256 only. |

## Unsupported operations (by design or missing)

- Arbitrary shell, PowerShell, registry writes, process killing, unrestricted HTTP, script execution (prohibited by design, CLAUDE.md)
- Typing into terminals, the Run box or Explorer's address bar (refused, F-01)
- Password fields (refused)
- Elevated/secure desktop input (UIPI; handoff)
- Package install/update/uninstall (missing; U6 adapter planned)
- Reading PDF/DOCX/PPTX, editing existing Office documents (missing; U5)
- Durable background tasks, restart recovery, parallel tasks (missing; U2)

## Documentation vs implementation discrepancies

- docs/progress.md reports idle working set about 158 MB with the companion; CI at d133566 measures default idle 176.8 MB (limit 180 MB, one main run failed at 180.1 MB on 2026-11-30, run 46350860831). The rise has not been explained; it leaves under 4 MB headroom for any new idle component.
- docs/progress.md test table cites CI run 46159642002 (older); current totals at d133566 are 577 core, 5 persistence, 35 Windows.
- docs/architecture.md and progress.md predate the Artistic 2.5D production pipeline and batch processing; the character benchmark document is current for that area.
