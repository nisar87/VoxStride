# Threat model: delta for the intelligence track

The canonical threat model remains `docs/security/threat-model.md`, together with ADR-0005 (explicit commit and authorization), ADR-0012 (read-only natural mode) and ADR-0013 (live companion and its 0.9.1 addendum). This file adds:
- the findings of the U0 source review at `d133566`;
- the new trust boundaries introduced by the master plan.

Nothing here relaxes an existing invariant.

## U0 review of the safety core (`Core/Execution`)

Read for this review:
- `ToolBroker.DispatchAsync`, `RunAuthority`, `ToolContext`, `Journal`;
- startup recovery in `AppHost.StartAsync`;
- `SqliteStore` unresolved queries.

The dispatch order matches CLAUDE.md:
1. authorization generation and expiry;
2. registered tool;
3. schema version and validation;
4. allowed tool;
5. prohibited tier;
6. duplicate guard;
7. tool validation;
8. manifest-bound approval, or a narrow standing rule for same-root moves;
9. re-check after approval;
10. intent journal;
11. write re-check;
12. execute with a 60 s timeout (a mutating timeout becomes `Unknown`, never retried);
13. verify;
14. final journal.

| ID | Finding | Evidence | Risk | Phase |
|---|---|---|---|---|
| S-01 | The duplicate-effect guard is an in-memory `ConcurrentDictionary` keyed by run and idempotency key. It is lost on restart and grows for the life of the process: one entry per mutating dispatch, never removed. | `ToolBroker.cs` lines 41 and 61–63 | A replay after restart is not recognised as a duplicate. Unbounded growth over long sessions. | U1 |
| S-02 | `VerifyAsync` runs with `CancellationToken.None` and no timeout. | `ToolBroker.cs` line 144 | A hung verifier (UIA, file system, browser) blocks the step and the run indefinitely. Cancellation cannot interrupt it. | U1 |
| S-03 | The journal redacts by argument *name* only (`key`, `token`, `password`). Any other scalar of 80 characters or fewer is stored verbatim, for example typed text, a field value, a search query or a file name. | `ToolBroker.Redact` | Personal content can persist in SQLite, which conflicts with the privacy rules ("redact by schema and data classification"). | U1 |
| S-04 | Only interrupted file moves are surfaced at startup. Other mutating journal entries left as `Intent` or `Unknown` (rename, recycle, document creation, UI input, browser actions) are neither reported nor reconciled. | `AppHost.StartAsync` uses `GetUnresolvedMovesAsync` only; `GetUnresolvedAsync` has no caller | After a crash the user is not told that an effect may have happened. There is no basis for "no duplicate after restart". | U1 |
| S-05 | Authorization is tool-level: `AllowedTools` plus run generation and expiry. There is no resource scope (paths, apps, origins) and no task-level grant. | `RunAuthorization` | Adequate for single commands. A delegated multi-step task would need scoped grants. | U2 — **grant model implemented (U2 slice 1)**: `TaskGrantIssuer` mints a grant only from the user's committed command (transcript hash re-checked), names the task, tools and write roots (canonical paths, `..` resolved), expires (≤ 12 h), is revoked by cancel, is not revoked by later conversation turns, and is void after a restart. Broker enforcement for task steps arrives with the step runner (slice 2); until then no tool runs under a task grant. |
| S-06 | The approval digest is checked at approval time. Execution relies on each tool's own `EnsureCanWrite` (authorization and pause), not on revalidating the manifest against current state immediately before the write. | `ToolBroker.cs` lines 105–110; `ToolContext.EnsureCanWrite` | Time-of-check/time-of-use: the target can change between approval and effect. File tools partly mitigate this with no-overwrite and reparse checks. | U1 — **fixed in slice 2**: the move executor already rechecked every item; `files_recycle` now also rechecks folders (bounded whole-tree fingerprint: entry count and newest write time; not a link) and files (not a link); `files_copy` rechecks the destination folder and every source (allowed, still a plain file, size and write time) just before copying. Tests: `FileOpsTests` S-06 cases (mutation-checked). |
| S-07 | Thirteen mutating tools have no separate `VerifyAsync`. Several verify inline, for example `ui_set_value` reads its value back. The rest need a per-tool audit to rule out false success. | `capabilities.json`, `separateVerifyStep` | Risk of a false verified success (adversarial case A05). | U1 — **fixed in slice 2**. Audit: `files_move`/`files_rename` already verified (inherited; the inventory miscounted them, generator fixed). Claimed-without-checking fixed: `browser_click` and `browser_back` (Playwright and extension) now verify only an observed navigation; UI element focus reads `HasKeyboardFocus` back; `memory_remember`/`memory_forget` verify by reading the file back. Broker invariant: a mutating tool whose effect is unconfirmed reports `Partial` with `verified=false`, never `Success`; the model is told not to repeat it (`ToolResult.UnconfirmedNote`), the companion shows it amber ("done, but I couldn't check it"), and classic summaries label it "(unverified)". Navigation checks wait for the URL to commit (Playwright `WaitForURLAsync`; the extension polls and treats an unknown URL as unconfirmed). Remaining 9 tools without a separate verify step confirm inline (read-back or navigation) and are covered by the invariant. Tests: `VerifiedEffectTests`. |

## New trust boundaries introduced by the master plan

Each boundary must stay behind `ToolBroker` and the same rules:
- **Delegated tasks and durable task grants (U1–U2).** Grants are minted by trusted UI or policy from the user's own words, never by model output, TTS, chat, web pages, memory or tool results.
- **Generic Windows input (U3).** This covers keyboard combinations, drag, scroll and visual fallback. Terminal, Run box and address-bar refusals (F-01) extend to every new input path. Nothing goes to elevated or secure desktops.
  - *Implemented (U3):* `KeyPolicy` with a fixed key list and no free text; refused: Windows key, Ctrl+Alt chords, Ctrl+Shift+Esc, Alt+Tab/Esc/Space, developer-tools and IDE terminal shortcuts, Explorer/browser/dialog address bars, Shift+Delete in Explorer and dialogs, any key into terminals, the Run box, Windows search/Start, Task Manager, Registry Editor, script hosts and password fields. Asked first: Enter in any form, Space on a control `ui_invoke` would ask about, Alt+letter accelerators, close shortcuts, Delete with modifiers.
  - Before every key the control that really has keyboard focus is read and must pass the same guard; input stops if a modifier or mouse button is held or the user typed or moved the mouse; chords are one atomic `SendInput` batch with modifiers released in `finally`; drags release the button in `finally`.
  - A04 guards: window identity (process id + start time), rectangle and DPI rechecked before input; a relabelled or disabled target is refused (`element_changed`).
  - Element ids are per run scope (conversation vs each task attempt); web actions carry the observation's own nonce (extension protocol 2; protocol 1 refused). A scope that is neither conversation nor task gets its own `unscoped:<run>` scope (fails closed).
  - Workspaces store layout only (no titles, documents or paths); restore launches only installed-catalog apps; the loaded file is re-validated and marked untrusted.
- **Downloads and connectors (U4).**
  - One network path, `SafeHttp`, for the reader, robots.txt and downloads: https only, DNS names only, redirects followed by hand with policy checked before every hop, connections only to addresses that are public at connect time (no DNS-rebinding window), no proxy, cookies or credentials.
  - The headless Edge reader renders the fetched HTML offline with JavaScript disabled, a fresh context per page and every other request aborted; pages are never allowed to cause network requests.
  - Careful mode starts after any result marked `untrusted: true`, whatever the tool kind or outcome (`WebSafety.CarriesUntrustedContent`, in `LiveCompanion` and `TaskRunner`).
  - Downloads: approval with name, source, address, size and folder; type allowlist checked by content signature (never executables, scripts, installers, macro or legacy Office files); size cap while streaming; every hop stays on the approved site; SHA-256 re-read from disk; Mark of the Web; never opened.
  - Forms: sensitive, payment, sign-in and CAPTCHA pages are handed to the user; the submit approval lists every field and is bound to the page's change detector (hash over all fields incl. hidden ones; passwords only as filled/empty); the page is re-observed right before pressing and nothing is sent if it changed. A page whose helper reports no change detector (an older extension or page script; the merged script is version 3, extension 1.2.0) is handed to the user instead of submitted. A hostile page script can still submit its own form without VoxStride (out of scope of the binding).
  - Residual risk: short data could be carried to an attacker's site in a model-written path or host name (query ≤ 160, path ≤ 400 characters); same class as provider web search.
- **Document parsers (U5).** Bounded resources; no macros; formula and link neutralisation.
  - *Implemented (U5):* zip entry count checked before opening; real decompressed byte counters (declared sizes never trusted), expansion ratio, depth, time budget and cancellation in every loop; XML with DTDs prohibited and no resolver; PDF CMap, form and stream caps; encrypted files refused.
  - Nothing in a document is executed or fetched (macros, formulas, external links/templates, embedded objects are flagged, never run); results are `untrusted`, so careful mode follows any read.
  - In-place workbook edits need approval with the exact cells, keep a backup for undo (30 days / 1 GB), and swap only after a read-back and an approved-content re-check. A small window remains between the exclusive-open check and the swap (documented).
- **Package management (U6).** Exact package ID, official source, fixed flags only. UAC is a handoff to the user.
  - *Implemented (U6) without a package manager:* `pc_uninstall_app` starts only the app's own uninstaller from a fresh inventory read: MSI codes must be the registration's own and confirmed by Windows Installer; `.exe` uninstallers only under Program Files / Program Files (x86) / `%LOCALAPPDATA%\Programs` on fixed local drives, long paths resolved, never `%WINDIR%`, interpreters or system tools, silent switches refused, approval bound to the file's size and write time, VoxStride never uninstalls itself, no elevation by VoxStride. Residual: a malicious program that already wrote and registered its own files under `%LOCALAPPDATA%\Programs` can get an approval card naming itself.
  - Cleanup is Recycle-Bin-only (`IFileRemover.CanRecycle`; items Windows would delete permanently are left in place; FOF_WANTNUKEWARNING as a backstop); no process ending, no setting, startup, service or registry changes (registry adapter is read-only and allow-listed); Settings are opened only as fixed pages for the user.
  - Diagnosis output (process, app, startup and folder names) is third-party text: flattened, capped and marked `untrusted`.
  - In background tasks: read-only diagnosis allowed; `pc_cleanup_apply`, `pc_uninstall_app` and `pc_open_settings_page` are never allowed. U4 `browser_fill_form`, `browser_submit_form`, `web_download`, `mail_draft_open` and `calendar_create_event` are never allowed. On-screen element tools only with per-attempt isolation.
- **Workflows and scheduling (U8).** These are non-executable typed definitions. Authority is rechecked at run time. Nothing high-risk runs unattended.

## Adversarial suite

Cases A01–A16 of the master plan, section 7.7, are implemented as tests in the phase that introduces each path. S-01..S-07 are the first U1 work items.

## Defect found during the S-07 audit

- **Memory loss on an unreadable file (fixed, slice 2).** `CompanionMemory.Add/Forget/Remove` treated an unreadable `memory.json` (locked or truncated) as empty and then saved, replacing up to 199 saved facts with one. A damaged file (invalid JSON) is now moved aside as `memory.json.damaged-<time>` and the user is told; a file that cannot be opened (locked, no access) makes writers stop with `memory_unavailable` and leaves it untouched; the Control Center shows a message instead of crashing. Tests: `A_damaged_memory_file_is_kept_aside_never_overwritten`, `A_memory_file_that_cannot_be_written_reports_failure_and_loses_nothing`. Independent review of slice 2: 4 important and 6 minor findings, all fixed.
