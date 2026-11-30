# Intelligence track: progress and restart checkpoint

| | |
|---|---|
| Branch | `feature/universal-desktop-intelligence` (worktree `/home/claude/vs-udi`), rebased on `main` at `97c8f7d` |
| Latest verified SHA | `2f0978a` on `main` (U0 + U1), CI 46443295754 green on every job. Idle after setup 142.6 MB working set / 48.6 MB private (gate 180 MB): 37 MB headroom, so the task engine's 25 MB idle budget fits (G-02 resolved by measurement) |
| Character track | Separate: `feature/cinematic` and `feature/character-profiles`. Visual gate open (Nova body kit, five masters) |
| Releases | None (the master plan suspends the standing release permission) |
| Integration | `integration/u3-u6` = `main` `fe0de35` + U2 record + TaskRunner shutdown fix + U3, U4, U5, U6 merged in master-plan order + independent-review fixes. Offline harness 1043/1043. Not merged to `main` (coordinator decision after CI) |
| Integration CI | Run 46495836551 at `d422cb1` (workflow_dispatch). Attempt 1: Linux core + persistence, secret scan, renderers green; Windows tests 6 + 1035 + 47 passed; installed-app gate `idle-working-set-below-180mb` (first-run state: `FirstRunCompleted=False`, classic, companion visible) **failed at 180.3 MB** (limit 180 MB, not changed). Attempt 2 (failed job rerun): **all jobs green**; pre-setup gate 179 MB, CPU 1.13 %; `IDLE-AFTER-SETUP cpu=0.9% ws=147.4 MB private=53.2 MB`; `MODE-RESOURCES` classic 0.46 % / 139.8 MB / 55.5 MB private, premium 0.48 % / 138.3 / 53.7, cinematic 10.49 % / 239.6 / 148.3, artistic 3.61 % / 263.2 / 181.4. The pre-setup gate is marginal on `main` too (separate memory work). Review-fix commit `96b2e39`: run 46516794316, **all jobs green on the first attempt** (Windows tests 6 + 1043 + 47); pre-setup gate 179.6 MB; `IDLE-AFTER-SETUP cpu=0.92% ws=146.3 MB private=52.1 MB`; `MODE-RESOURCES` classic 0.38 % / 133.3 MB / 47.7 MB private, premium 0.53 % / 138.7 / 53.9, cinematic 10.51 % / 237.6 / 144.4, artistic 2.68 % / 263.8 / 181.6 |

## Phase status

| Phase | Status | Evidence | Next action |
|---|---|---|---|
| U0 Baseline, inventory, harness, research | COMPLETE | `phases/U00.md`; merged `97c8f7d` | — |
| U1 Scoped authorization and verified effects | COMPLETE (S-05 continues in U2) | Slice 1 (S-01..S-04) merged `97c8f7d`: durable bounded dedupe, bounded verification, schema redaction, reconciliation; 10 tests; review findings fixed; CI green | Slice 2 (local, review pending): S-06 recheck-before-write for recycle folders/links and copy sources; S-07 verified-effect audit and broker invariant (unconfirmed change = Partial); memory-loss defect fixed; G-02 second idle gate (steady-state background, same 180 MB limit); harness 598/598 | Independent review → fixes → CI → merge. Then S-05 with the U2 task engine; G-02 memory reduction if the new gate shows < 25 MB headroom |
| U2 Persistent task orchestrator and live delegation | COMPLETE (engine; owner verification open) | `phases/U02.md`; merged `fe0de35`, CI 46466574576 green | Owner: real three-app task and live voice on Windows |
| U3 Windows operator | COMPLETE (engine; owner verification open) | `phases/U03.md`; merged on `integration/u3-u6` (merge `fe1272a`). Per-run element scopes (`ElementScopes`, `TaskRunner.IsolateElementSessions`), 9 operator tools (scroll, set state, select option, key chords under `KeyPolicy`, drag, window arrangement, workspaces), extension protocol 2 with per-observation nonces; B01, B13, B14, B15, B19, A04 runnable: pass (scripted); Windows CI `OperatorTests` on the fixture app | Owner: OV-U3-1..5. Later slices: canvas strokes, clipboard/selected text, screenshot+UIA fusion, OCR, app capability catalog (B09, B16, B18) |
| U4 Web intelligence | COMPLETE (engine; owner verification open) | `phases/U04.md`; merged on `integration/u3-u6` (merge `a0dca6d`). Private reader (`SafeHttp` + offline headless Edge render, no page scripts), cited research, paginated extraction, comparison, draft forms and approved submit (change detector), approved downloads, mail/calendar hand-offs; careful mode by untrusted content; B20–B24, A01 runnable: pass; real Edge renderer in Windows CI (`PrivateReaderTests`) | Owner: OV-09, OV-U4-1..3. Benchmark flows through real Edge with an in-process fixture handler; JS-rendered pages; form fill/submit in tasks (now possible with U3 scopes, still excluded) |
| U5 Documents and data | COMPLETE (engine; owner verification open) | `phases/U05.md`; merged on `integration/u3-u6` (merge `e90e22f`). Bounded readers (PDF/DOCX/XLSX/PPTX/CSV/TXT/MD/JSON) with references, DOCX/PPTX/XLSX writers verified by re-reading, workbook edits (copy by default; in place with approval, backup, undo), comparison; B25–B30, A11 runnable: pass | Owner: OV-U5-1..4. BLOCKED: B31 PDF merge/split (needs a PDF writer package decision); NOT_STARTED: OCR, charts, B32 |
| U6 System and software | COMPLETE (engine: diagnosis, cleanup, hand-offs; owner verification open). Package management NOT_STARTED | `phases/U06.md`; merged on `integration/u3-u6` (merge `e3fc59b`). 11 `pc_` tools: read-only diagnosis (performance, startup, installed apps, network, power, folder sizes), Recycle-Bin-only cleanup with exact manifest, Settings page and own-uninstaller hand-offs; `IFileRemover.CanRecycle`; B05, B06.variant.02, B07, B08 runnable: pass; Windows adapters CI-compiled (`PcWindowsTests`) | Owner: OV-11, OV-12. Next slice: winget adapter (G-10, B10–B12, A10; disposable VM, OV-07) |
| U7–U12 | NOT_STARTED | — | After the U3–U6 batch is merged to `main` |
| Character gate (U10) | BLOCKED on owner decision + art (five premium masters received as candidates 2026-11-30) | `docs/VoxStride_Character_Production_Benchmark.md` | Batch tool ready (`charkit batch`) |

## Restart checklist (for a new session)

1. Run `cd /home/claude/voxstride && git fetch origin integration/u3-u6:refs/remotes/origin/integration/u3-u6`. The U3–U6 batch lives on `integration/u3-u6` (worktree `/home/claude/vs-integration`; recreate with `git worktree add /home/claude/vs-integration integration/u3-u6`). It goes to `main` only by the coordinator's decision; after that, work continues from `main`.
2. Read this file, `MASTER_PLAN.md` §5–§6, `GAP_REGISTER.md` and `THREAT_MODEL.md`.
3. Check CI for the branch head: `gh run list --repo nisar87/VoxStride --branch integration/u3-u6 --limit 3`. Pushes to `integration/**` do not start CI (the workflow runs on `main` and `feature/**`): start it with `gh workflow run ci.yml --repo nisar87/VoxStride --ref integration/u3-u6`.
4. Run the offline tests: `dotnet run --project tools/LocalTestHarness` (NuGet is blocked in the sandbox; CI runs real xUnit on Linux and Windows).
5. Continue with the "Next action" of the first phase that is not complete. Never mark owner, hardware or art gates as passed.

## U2 known limits (recorded, not hidden)

| Limit | Impact | Resolution |
|---|---|---|
| On-screen element tools (ui_observe/invoke/set_value/type_text/click/capture, browser_observe/click/fill/back) were excluded from background tasks | — | **Resolved by U3**: each task attempt gets its own element scope (`ElementScopes`, `TaskRunner.IsolateElementSessions` wired in `AppHost`); element tools run in tasks only with isolation, under careful mode. U4 form fill/submit, downloads and mail/calendar stay excluded (need the user present) |
| Manifest-based file operations (desktop organisation, undo, temp cleanup, U6 `pc_cleanup_apply`) and memory are excluded from tasks; so are U6 uninstall and Settings hand-offs | These stay conversation-only | Tools that declare their exact targets; revisit in U8 |
| A conversation command waits at most 3 s for the desktop while a task holds it, then says it is busy | No stall, but the command is refused | Task steps yield to the conversation at step boundaries (U9 responsiveness work) |
| Conversation history marks classify without the error code (a declined step shows as failed there; the journal says cancelled) | Cosmetic inconsistency in History only | Store the error code with history steps (persistence schema change) |
| Live goals use the words heard up to the tool call (now extended as more words arrive within the same turn) | A goal could still miss words spoken after the call | Owner verification with real live voice (OV list) |
| Real Windows verification of tasks (three-app assignment) | Not run in CI: needs a real AI provider and desktop | Owner verification; CI covers the engine end to end with a scripted planner |

## U3–U6 known limits (recorded, not hidden; details in each phase record)

| Limit | Phase | Resolution |
|---|---|---|
| Real apps, multi-monitor, mixed DPI, IME and the extension in the owner's browser not run (CI has one 96-DPI display) | U3 | OV-04, OV-U3-1..5 |
| Canvas strokes, raw mouse move, clipboard/selected text, vision fusion, OCR, app capability catalog not built | U3 | Later U3 slice (B09, B16, B18) |
| Benchmark web flows run in Core with a fake reader; real Edge only renders offline in Windows CI; JS-only pages are not read; no automated web search (account/paid API = owner decision) | U4 | In-process fixture handler through `PlaywrightWebReader`; owner decision for search |
| `browser_fill_form`/`browser_submit_form` stay excluded from tasks although U3 now gives tasks their own browser observations (tested: a task can never use the conversation's observation) | U4/U3 | Re-enable deliberately with a test (needs the user present for submit approvals anyway) |
| `browser_submit_form` refuses pages whose page helper reports no change detector (older extension or page script); the user submits those | U4 | Update the extension to 1.2.0 (OV-U3-5) |
| No PDF writer (B31), OCR, workbook charts, invoice extraction (B32); built-in PDF reader is conservative | U5 | Package decision (PdfPig/PDFsharp, CI-only project); Windows OCR slice |
| winget adapter not started; Windows diagnosis adapters unverified on real hardware; no startup-impact rating; MSIX apps not uninstallable | U6 | Next U6 slice; OV-07, OV-11, OV-12 |
| Installed-app idle gate before setup (`idle-working-set-below-180mb`) sits at 179–181 MB on `main` and every branch | all | Separate memory-reduction work; the limit is not raised |
| Tool schema grew to 74 tools (U6 alone +~1.4 k tokens per request) | U9 | Load tool groups by request (U9 cost work) |

## Next steps (exact, for resuming)

1. **Merge the U3–U6 batch.** When CI for `integration/u3-u6` is green (or only the known pre-setup idle gate is marginal and the memory work has landed), fast-forward `main` to it. Independent review of the integrated whole is recommended (U3 and U6 had only self-reviews plus the coordinator's review).
2. **Owner verification** of U2–U6 items in `OWNER_VERIFICATION.md` (OV-01, OV-04, OV-09, OV-11, OV-12, OV-U3-*, OV-U4-*, OV-U5-*).
3. **Remaining slices:** U3 visual/canvas/clipboard (B09, B16, B18); U4 real-Edge benchmark flows; U5 PDF writer decision (B31), OCR, charts, B32; U6 winget adapter (G-10).
4. **U7–U12** in master-plan order (§6): creative/extensible, workflows and memory (G-08), voice and API cost (U9: tasks yield to the conversation at step boundaries; tool groups by request), premium UX and characters (U10), independent benchmarking (U11), commercial readiness (U12).
5. **Characters:** Nova's remaining art, Zara and Sage kits, Rehan replacement master and the Ayaan/Kai decision are owner deliveries; process each with `charkit batch` (installs only after 8/8 QA per voice).
