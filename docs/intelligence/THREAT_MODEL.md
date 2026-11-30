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
- **Downloads and connectors (U4).**
- **Document parsers (U5).** Bounded resources; no macros; formula and link neutralisation.
- **Package management (U6).** Exact package ID, official source, fixed flags only. UAC is a handoff to the user.
- **Workflows and scheduling (U8).** These are non-executable typed definitions. Authority is rechecked at run time. Nothing high-risk runs unattended.

## Adversarial suite

Cases A01–A16 of the master plan, section 7.7, are implemented as tests in the phase that introduces each path. S-01..S-07 are the first U1 work items.

## Defect found during the S-07 audit

- **Memory loss on an unreadable file (fixed, slice 2).** `CompanionMemory.Add/Forget/Remove` treated an unreadable `memory.json` (locked or truncated) as empty and then saved, replacing up to 199 saved facts with one. A damaged file (invalid JSON) is now moved aside as `memory.json.damaged-<time>` and the user is told; a file that cannot be opened (locked, no access) makes writers stop with `memory_unavailable` and leaves it untouched; the Control Center shows a message instead of crashing. Tests: `A_damaged_memory_file_is_kept_aside_never_overwritten`, `A_memory_file_that_cannot_be_written_reports_failure_and_loses_nothing`. Independent review of slice 2: 4 important and 6 minor findings, all fixed.
