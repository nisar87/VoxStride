# Intelligence track: progress and restart checkpoint

| | |
|---|---|
| Branch | `feature/integration-u7-u9` (worktree `/home/claude/vs-int2`) = `main` `8304157` + U7 (`dde1e07`) + U8 (`ebe1910`) + U9 (`86544bf`) merged in plan order + cross-phase fixes. Not merged to `main` (coordinator decision) |
| `main` | `8304157`: U0–U6, TaskWritePaths hotfix `43c0a1e`, deterministic F2 test `ce8e51d`, G-02 idle-memory reductions; CI 46528118512 green |
| Integration U7–U9 | Offline harness **1303/1303** (after the integration review fixes). CI: see "Integration CI U7–U9" below |
| Character track | Separate: `feature/cinematic` and `feature/character-profiles`. Visual gate open |
| Releases | None (the master plan suspends the standing release permission) |

## Final delivery package U12-B (2026-12-01, final base `main` c215f27)

- Branch `feature/u12b-final-package` = `main` `c215f27` (all U11-D branches: routes, packages `4428f7f`, flaky-test and
  leak fixes `23e1385`, image/PDF up to `96b61ba`, live-test race fix `c215f27`) + `docs/final/` and `tools/FinalReport/`.
  Not merged to `main`.
- Offline harness **1693/1693** at c215f27. `main` CI at c215f27 (46663593785) **red**: only
  `U11CMeasurementTests.Cancel_observed_latency` failed on Windows (task Pause p95 571.9 ms > 250 ms; open, class (a)).
  Last green `main` CI: 46659758725 at 96b61ba (Linux 1692 + 6; Windows 6 + 1692 + 76; 63/63 installer checks;
  `IDLE-FIRST-RUN cpu=0.32% ws=159.5 MB private=63.6 MB`, `IDLE-AFTER-SETUP cpu=0.96% ws=142.5 MB private=52.8 MB`).
- Typed scorecard (scripted): 168 runs, positive 93/108 (86 %, target 90 %; 15 partial, each with one BLOCKED part;
  0 fail), adversarial 51/51, 0 unauthorized effects, 0 false success. Registered tools: 103.
- Section 8: met = existing functionality, safety, workflow efficiency; partly met = cancellation (Windows flake above),
  documents/data, responsiveness, resource use; not met = familiar multi-step, basic local commands, visual quality; not measured = unseen
  apps, live concurrency, cost, startup, usability, long sessions. Failing cases with their class:
  `docs/final/IMPLEMENTATION_AND_ACCEPTANCE_REPORT.md` §2.
- Source archive at `c215f27`: `VoxStride-source-c215f27.zip` SHA-256
  `bbb346ffd59b83ca482e53fbbb3ed781897d5c0d4377a94c8045bc814f264ac2` (927 files included, 64 excluded; delivered
  separately, not committed).
- Refresh: `docs/final/README.md` ("How to refresh"); CI Linux job runs the generator tests and `make_final_report.py check`.
- New owner item OV-13 (real winget install/update) is in `docs/final/OWNER_VERIFICATION_CHECKLIST.md` (section E).

| Phase | Status after U12-B |
|---|---|
| U6 package management | IMPLEMENTED, VERIFIED_FIXTURE (+ real read-only winget in CI 46614893170); real install/update BLOCKED-owner (OV-13) |
| U5 PDF combine (B31) / U7 labelled pictures (G-1) | VERIFIED_FIXTURE (U11-D image/PDF) |
| U11 | U11-A..D complete (scripted); competitors NOT TESTED |
| U12 | U12-A + U12-B done; owner acceptance, signing and licence decisions open |

## Integration U10 + U11-A + U11-B (2026-12-01)

- Branch `feature/integration-u10-u11` (worktree `/home/claude/vs-int3`) = `main` `a3e2091` + U10 (`661ec62`) + U11-A
  (`0ad1730`) + U11-B (`2531d9d`), merge commits in that order, then fixes. Not merged to `main`.
- Merges: no textual conflicts. Semantic: the U11-A typed rig now mirrors the merged AppHost (U10 `PendingApprovals` under
  `LiveApproval`, `ActiveSteps` from the task broker's `Started`/`Completed`, Live consent gate); `files_open` has a task
  center label; its family (`files`), claim (`ui:foreground`) and task decision (`NeverInTasks`) came with U11-A.
- `DocumentReviewTests.F2` made deterministic (broker timeout on its `TimeProvider`; parse held mid-way while the test
  fires it). Independent review of U11-A and U11-B: 13 items fixed with mutation-checked tests (details `phases/U11A.md`,
  `phases/U11B.md`; decisions in `GAP_REGISTER.md`).
- Local commands with U11-B's router: dev 100/100, holdout 50/60 (83 %), Urdu probe 13/14, 0 wrong actions. Router sets:
  holdout 101/104 (partially seen after the review), negative 0/65 false routes. Typed acceptance: positive 53/53,
  adversarial 34/34, 0 unauthorized effects, exposures, false success.
- Offline harness: **1499/1499**. CI 46600253021 green (below).

## Integration CI U10–U11

Run 46600253021 at `d24ea45` (code; docs-only commit follows): **all jobs green on the first attempt** — secret scan
(full history, gitleaks v8.28.0, after the owner deleted the old `feature/u11a-typed-acceptance` branch), Linux core +
persistence, cinematic prototypes, Windows build/tests/installer (Windows tests 6 + 1499 + 63 passed; all U11-A Windows
typed cases incl. B13 ×3 with the stricter press verification). Idle memory (limit 180 MB, unchanged):
`IDLE-FIRST-RUN cpu=0.21% ws=160 MB private=64.3 MB`, `IDLE-AFTER-SETUP cpu=0.87% ws=142.8 MB private=54.6 MB`.

## Integration U7–U9 (2026-12-01)

- Merges: U7 clean. U8 conflicts: `AppHost.TaskWritePaths` → `Scope.PathsIn` (no JsonNode re-parenting: `new[] { v }` / `a.ToList()`); `DesktopResources` = U7 code/create/SDK claims + U8 `memory_export`/`workflow_*` claims + `main`'s `OpensApp`; benchmark case list union (44 cases). U9 conflict: `AppHost` task `RunOptions` (U9 selection/usage) followed by U8 workflow construction and `PlannerFor`. Auto-merged `ToolBroker`, `RunCoordinator`, `LiveCompanion` (U8 `TrustedOutput` + U9 answer settle), `TaskRunner` checked line by line.
- Cross-phase fixes (`IntegrationU7U9Tests`, mutation-checked): (a) `files_create_document` in a background task is checked against its real default folder (`FileScope.PathsIn(tool, args)`); before, a file name such as "Desktop" passed the write-root check while the file landed in Documents outside the grant (reproduced); (b) every registered tool has an explicit desktop-claim and background-task decision (decision tables in the test; a changing tool that falls to the default foreground claim fails); (c) workflow replays run through the task broker and yield to the conversation only on a conflicting interactive claim (both cases tested). U9 tool selection gained families `code`, `creative`, `workflows` and the full U8 `memory` family; `U9Catalog` now builds all **96** registered tools and the registration check also matches namespace-qualified tools and SDK capabilities.

- Integration review of `99e8dd2` (no critical/important findings) — fixes with tests in `IntegrationU7U9Tests`: (1) source-text check that `AppHost.TaskWritePaths` uses `Scope.PathsIn(tool, args)`; (2) an SDK capability whose scopes write user files (e.g. `cap_*` with `files:create`) and whose arguments name no target is refused in tasks like `create_*` (`task_grant_unknown_target`; synthetic `cap_note_maker`); (3) "changing tool with a default folder ⇒ in `FileScope.ImplicitTargetFolders` or `NeverInTasks`" enforced over all registered tools; (4) duplicate `<summary>` on `LiveCompanion.TrustedOutput` removed; (5) task planners get `RunOptions.ToolFilter = !NeverInTasks`, so memory/workflow/task tools are never offered to them (not even through `tools_load`); (6) `code_apply_patch`/`code_undo_patch` in tasks: checked — their arguments are only `workspace` + `patchId` (project-relative paths live in the stored proposal), so `PathsIn` sees just the workspace; no wrong refusal, regression test added. Mutation checks: reverting (1), (2) or (5) fails its test.

## Integration CI U7–U9

Run 46532701463 at `35f7363` (push to `feature/integration-u7-u9`): **all jobs green on the first attempt** — Linux core + persistence, Windows build/tests/installer (Windows tests 6 + 1298 + 47 passed), cinematic renderer prototypes, secret scan. Installed-app gates (limit 180 MB, unchanged): `IDLE-FIRST-RUN cpu=0.3% ws=151 MB private=58 MB` (pre-setup gate passed at 151 MB; the U7–U9 branches alone measured 180.4–180.8 MB before the G-02 work), `IDLE-AFTER-SETUP cpu=1.1% ws=140 MB private=52.6 MB`. `MODE-RESOURCES` classic 0.34 % / 127.6 MB / 49.1 MB private, premium 0.59 % / 132.3 / 54.0, cinematic 10.17 % / 232.4 / 147.6, artistic 3.37 % / 259.2 / 184.3. The docs-only commit after it is recorded in its own run.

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
| U7 Creative / developer / SDK | COMPLETE (engine; build sandbox BLOCKED; owner verification open) | `phases/U07.md`; integrated on `feature/integration-u7-u9`. 12 tools (9 `code_*`, `create_diagram`, `create_image_composition`, `create_from_template` via the SDK host); B17, B34, B35.01–02, B38, A10, A14 runnable: pass | Owner: OV-U7-1..4. Next: isolated build runner ADR, Roslyn, PNG diagram rendering, B36 |
| U8 Workflows and memory | COMPLETE (engine; teaching mode NOT_STARTED; owner verification open) | `phases/U08.md`; integrated. Memory v2 (6 `memory_*` tools), workflows (6 `workflow_*` tools) replayed as tasks without the AI, opt-in reminders; B33, B37, B43, B44 runnable: pass | Owner: OV-U8-1..4. Next: teaching mode, ≥ 10-workflow efficiency measurement |
| U9 Voice and cost | COMPLETE (engine; owner verification open; OpenAI realtime NOT_STARTED) | `phases/U09.md`; integrated. Answer settle, Urdu yes/no, `ConversationPriority`, usage ledger and budgets, tool selection by family (−76 % mean tool tokens on fixtures before U7/U8 families) | Owner: OV-U9-1..4 |
| U10 Premium task UX | COMPLETE (engine + UI; owner verification open; character art gate separate) | `phases/U10.md`; integrated on `feature/integration-u10-u11`. Task center, B46–B48, accessibility, Live consent P-1 | Owner: real UI walkthrough |
| U11 Independent benchmarking | PARTIAL: U11-A (typed acceptance) and U11-B (router languages) integrated | `phases/U11A.md`, `phases/U11B.md` | Remaining §7 cases, adversarial gaps, scorecard (see "What is left") |
| U12 Commercial readiness | PARTIAL: U12-A readiness documents on `main` | `phases/U12A.md` | Final report package §13 |
| Character gate (U10) | BLOCKED on owner decision + art (five premium masters received as candidates 2026-11-30) | `docs/VoxStride_Character_Production_Benchmark.md` | Batch tool ready (`charkit batch`) |

## Restart checklist (for a new session)

1. `cd /home/claude/voxstride && git fetch origin +refs/heads/main:refs/remotes/origin/main +refs/heads/feature/integration-u7-u9:refs/remotes/origin/feature/integration-u7-u9` (explicit refspecs; a plain fetch may leave stale refs). Worktree: `git worktree add /home/claude/vs-int2 feature/integration-u7-u9` if missing.
2. Read this file, `MASTER_PLAN.md` §5–§6, `GAP_REGISTER.md`, `THREAT_MODEL.md` and the phase records `phases/U07.md`–`U09.md`.
3. CI: `gh run list --repo nisar87/VoxStride --branch feature/integration-u7-u9 --limit 3` (pushes to `feature/**` start CI).
4. Offline tests: `dotnet run --project tools/LocalTestHarness` (NuGet blocked in the sandbox; CI runs real xUnit on Linux and Windows).
5. Never mark owner, hardware or art gates as passed.

## U2 known limits (recorded, not hidden)

| Limit | Impact | Resolution |
|---|---|---|
| On-screen element tools (ui_observe/invoke/set_value/type_text/click/capture, browser_observe/click/fill/back) were excluded from background tasks | — | **Resolved by U3**: each task attempt gets its own element scope (`ElementScopes`, `TaskRunner.IsolateElementSessions` wired in `AppHost`); element tools run in tasks only with isolation, under careful mode. U4 form fill/submit, downloads and mail/calendar stay excluded (need the user present) |
| Manifest-based file operations (desktop organisation, undo, temp cleanup, U6 `pc_cleanup_apply`) and memory are excluded from tasks; so are U6 uninstall and Settings hand-offs | These stay conversation-only | Tools that declare their exact targets; revisit in U8 |
| A conversation command waits at most 3 s for the desktop while a task holds it, then says it is busy | Narrowed by U9: task steps with conflicting interactive claims yield at step boundaries (`ConversationPriority`); a task step already holding the keyboard > 3 s still makes the conversation busy | OV-U9-2 |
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
| Installed-app idle gate before setup (`idle-working-set-below-180mb`) sat at 179–181 MB; U7–U9 branches alone measured 180.4–180.8 MB | all | G-02 idle-memory reductions on `main`; integration result in "Integration CI U7–U9". The limit is not raised |
| Tool schema grew to 96 tools after U7/U8 | U9 | Resolved for classic runs and tasks by U9 families (every tool now has one); live mode still sends all tools (API limitation) |

## Next steps (exact, for resuming)

1. **Merge U7–U9 to `main`** (coordinator decision) when the integration CI is green: fast-forward `main` to `feature/integration-u7-u9`. Then regenerate `capabilities.json` / `CAPABILITY_INVENTORY.md` with `tools/CapabilityInventory` on Windows (96 tools) and add the U7/U8 THREAT_MODEL boundaries from `phases/U07.md` and `phases/U08.md` "For the coordinator".
2. **Owner verification** in `OWNER_VERIFICATION.md`: OV-01..12, OV-U3-*, OV-U4-*, OV-U5-*, OV-U7-1..4, OV-U8-1..4, OV-U9-1..4 (OV-U7-4 and the build sandbox are owner decisions).
3. **U10 premium UX and characters** (master plan §6 U10): task center with evidence, partial results, undo and usage (G-13, B46, B48) on top of `TaskService`, `UsageLedger` and `WorkflowLibrary`; workflow/memory Settings UI (U8 limit); character gate stays BLOCKED on owner art (`charkit batch`). Every new tool: add it to `U9Catalog.AllTools()`, a `ToolSelector` family, `DesktopResources` and the decision tables in `IntegrationU7U9Tests` (those tests fail otherwise).
4. **U11 independent benchmarking**: run the runnable smoke set on Windows CI with recorded results; owner/independent runs of the competitor comparison (`competitive-matrix.md`) — no superiority claims without evidence.
5. **U12 commercial readiness**: signing and distribution (OV-10, purchase decision), installer/update hardening, privacy documentation for memory and workflows. No releases until the owner restores the release permission.
6. **Open slices**: U3 canvas/clipboard/OCR (B09, B16, B18); U5 PDF writer (B31), OCR, charts, B32; U6 winget (G-10); U7 isolated build runner, Roslyn, PNG diagrams; U8 teaching mode; U9 OpenAI realtime.

## What is left (after U10 + U11-A + U11-B)

1. **U11 rest.** Remaining master plan §7 cases not yet run: B10–B12 (package management, G-10), B16–B24 where not covered by
   U3/U4 fixtures, B27, B30, B31 (PDF writer), B34, B35, B38, B39, B45 (owner audio), B47, B48 (U10 fixtures exist; add the
   typed/scorecard runs), B16–B18 (canvas/clipboard/OCR). Adversarial A04, A08, A10, A15, A16 where not covered (A04 has
   Windows CI cases; A10 needs package management). Final **scorecard** with p50/p95 per family and the competitor
   comparison split into *measured* vs *not tested* (no superiority claims without evidence). A fresh sealed router holdout.
2. **U12 rest.** Final report package (master plan §13): evidence index, owner-verification list, known limits, signing and
   distribution decision (OV-10). No releases until the owner restores the release permission.
3. Owner decisions from this integration: organize rule after preview (F-2), legacy "clean up my <folder>" routing.

## Checkpoint 2026-12-01 04:50 PKT (main = ffb57ab) — superseded by the integration above
In flight (not on main yet):
- U10 task UX/accessibility + owner decision P-1 (keep Live streaming; correct "audio never leaves the PC" wording; separate Live consent incl. upgrade path; always-visible listening indicator) — branch feature/u10-task-ux.
- U11-A typed acceptance runner — branch feature/u11a-typed-acceptance (merge main, enable B33/B37/B43/B44).
- U12-A readiness — branch feature/u12a-readiness (578b266, CI 46536314480 green): needs independent review, then merge. Open findings: L-1..L-5, IU-02/04–07, upgrade test, small privacy items (see docs/intelligence/phases/U12A.md on that branch).
Resume: review + merge each branch in one batch, then U11 full suite/scorecard, then U12 final package (§13). A scheduled resume fires at 09:00 PKT.

## Final checkpoint 2026-12-02 (main = a090125, CI green)
All master-plan phases U0–U12 implemented and integrated, each with independent review and fixes; final package in docs/final (generated by tools/FinalReport, `check` runs in CI). Final sanitized source archive built at a090125 (SHA-256 2f5fab922b0a176b6ae9a9d1f18d70949363a28e88d92ab5ff36cc48bc4a4c5e; not committed). Gates not fully met are recorded honestly in docs/final (startup partly met; basic local commands partly met pending real Urdu speech; visual quality blocked on character art; live concurrency/cost/usability/unseen apps need owner hardware, keys or review). No release published. Next: owner external review and docs/final/OWNER_VERIFICATION_CHECKLIST.md.

## Checkpoint 2026-12-02 03:50 PKT (main 096227b)
Single-thread round: gap register refreshed; slide pagination; native Excel charts. New session starts from docs/intelligence/HANDOFF.md (goal, rules, decisions, state, ordered remaining work, final-report commands).

## Checkpoint 2026-12-02 (single thread, handoff items 1, 2 and part of 4)
- **OCR** (item 1): `IOcrEngine` + `DocumentOcr` in Core; `WindowsOcrEngine` (Windows.Media.Ocr, Windows.Data.Pdf render) in
  its own project `src/VoxStride.Ocr`, copied to an `ocr` subfolder and loaded by `OcrComponent` (own load context) on the
  first OCR request. Why: with the projection next to the app, Microsoft.Data.Sqlite loaded it at startup (run
  46771911617: Microsoft.Windows.SDK.NET + WinRT.Runtime loaded at ready, host 57 → 93 ms, p50 +18 %). The app stays
  `net10.0-windows`; the installed smoke test now checks the component is NOT loaded at startup and does load and read a picture.
  `files_read_document` reads pictures (png/jpg/bmp/gif/tif) and scanned PDF pages (≤ 20 per read), text marked
  "ocr-text", page status `ocr` ("text from OCR, may contain errors"), still untrusted. An earlier attempt moved the
  whole app to `net10.0-windows10.0.19041.0`: Playwright then shipped Node.js for every OS (installer 89 → 220 MB, run
  46768170360) and startup regressed; both are gone with the component design (`PlaywrightPlatform=win` is now pinned).
  Evidence: 12 core tests (scripted engine); 4 Windows CI tests with real Windows OCR (rendered PDF page, PNG, damaged
  picture, truly scanned PDF end to end) — run 46768170360. The plan said "scanned OCR opt-in": decided as "only when
  the user asks to read that file, on the PC", no switch (ADR-0014).
- **Startup** (item 2): task/workflow system and web/research tools built on first use (deferred groups, same names and
  order): host:tasks-workflows 5.83 → 0.39 ms, host:web 1.42 → 0.78 ms. Matched series with the final OCR design, run
  46776501976: p95 +10.1 % (256.2 vs 232.6 ms), p50 +9.1 %; host +7.2 ms vs baseline, app catalogue +9.3 ms (the catalogue
  is slower than d133566 in every run, not touched here). Verdict stays **partly met**. Not deferred: broker/usage
  (2.6 ms), SDK template (1.5 ms). Biggest remaining: tools-files-apps 16.5 ms, store 14.6 ms, app catalogue.
  Note: in the full app, task recovery in `StartAsync` still builds the task system before the first window.
- **PDF split** (item 4, done early while CI ran): `files_split_pdf`, references to left-out pages written as null.
- Sandbox note: `F8_worksheets_are_streamed_not_loaded_as_a_tree` fails only in this sandbox's .NET 10.0.115 (zip ratio),
  also without these changes; CI passes it.

## Checkpoint 2026-12-02 (second single-thread round: remaining handoff items)
- OCR decision (delegated): the user's request to read a file is the opt-in; no switch (ADR-0014).
- **Item 3 router**: sealed `holdout-u13.tsv` (124 rows) pushed with its hash before any change (one disclosed label fix
  before the first score). Result 74/79 positives + 45/45 defers, **0 wrong** (router before: 70/79). Dev 75/75; all
  earlier sets still 0 wrong. Record: `phases/U13-router-item3.md`.
- **Item 4**: winget `show` read in winget's 10 UI languages (`WingetLabels`, MIT strings); Microsoft Store as a hand-off
  (`apps_open_store`: opens the Store at a search, the user installs; no terms accepted, nothing bought); PDF combine and
  split keep bookmarks to their own pages (verified by re-reading the written file).
- **B42 flake root cause**: one failed task-start save killed the background runner loop; fixed (loop survives, retries;
  task-file rename retries). Reproduced by `TaskRunnerSaveFailureTests` on the old runner.
- Capability inventory now counts tools in deferred groups (105 tools, all registered).

## Checkpoint 2026-12-02 (owner findings after the audit; release 0.11.0 published at the owner's request)
- **Release 0.11.0** published (release run 46808311884; installer 93.8 MB, SHA256SUMS, SBOM).
- **Finding 1, startup:** catalogue timed in the installed smoke test (CI 46809388398): 124 ms, of which 104 ms resolving 164
  shortcuts serially and 5.8 ms launch policy (the post-baseline addition). Shortcuts now resolved in parallel by Windows'
  own shell-link object (same order and checks; no own parser, no disk cache); exact installer-word prefilter
  (`AppLaunchPolicyPrefilterTests`). CI 46812422057: startup p50 −18.3 %, p95 −14.2 % vs d133566; catalogue 158 → 109 ms.
- **Finding 2:** both versions of the sealed item-3 holdout kept (`holdout-u13-original.tsv`, seal 93c92bd6, and the
  revised set); new separate dev set `dev-u14.tsv` (speech robustness, 25 rows, all exact); 0 wrong on every set.
- **Finding 3:** `delegation-u14.tsv` (development set, 38 unfamiliar commands): 38/38 delegated to the reasoning engine,
  right tool family up front 38/38 (36 before two generic keywords), loader always offered (`U14DelegationTests`).
- **Finding 4:** Store hand-off off by default (§10), Permissions switch, wording "hand-off only, not an installation";
  OV-STORE-1.
- **Audit:** `docs/final/PRODUCT_AUDIT.md` generated from committed evidence (phases, cases, gates, R-* requirements,
  105 tools in 13 groups, workflows, remaining work). README brought up to date.
- **Finding 5 / release:** final main 21f28a2, CI 46815568431 complete and uncancelled, all 5 jobs green including the
  matched startup series (p95 −15.1 %, p50 −15.2 %, catalogue 141 → 103 ms; 2 extra framework assemblies from Parallel.For,
  accepted). Release **0.12.0** published from it (release run 46818470766; installer, SHA256SUMS, SBOM). Final report
  re-rendered with that run (primary), harness 1885/1885 and source archive VoxStride-source-21f28a2.zip
  (sha256 7ad5c623…, 1035 files).

## Checkpoint 2026-12-02 evening (owner test of 0.12.0)
- **Two voices (live):** `LiveCompanion` read the approval question with the local voice while the character was talking
  and kept reading after the answer. Now one voice at a time: the question waits for the character, stops on the answer,
  on new character audio and on stop (`LiveCompanionTests.OneVoiceAtATime_*`, 3 tests). OV-VOICE-1.
- **Flag:** `create_image_composition` gained `ellipse` and `star` (with `rotate`) layers; test builds the Pakistan flag
  from the published construction and checks the crescent, star and band pixels. OV-FLAG-1.
- **Map:** `create_map` gained `country`: Natural Earth 1:50m outlines (public domain, `tools/MapData`, 132 KB embedded,
  loaded on first use), neighbours, sea, disputed areas shaded and named in the footer. Test checks pixels at
  independently projected places. OV-MAP-1. Selector: flag/logo/jhanda/جھنڈا/پرچم select the creative family.
- Harness 1891/1891 locally. CI 46903432131 green (all 5 jobs). Release 0.12.1 published (run 46907885926). New HANDOFF.md written for the next thread.

## Checkpoint 2026-12-02 night (owner correction phase: reliability before features)
Owner tested 0.12.0 on his PC and stopped feature work. Fixed in priority order on `feature/correction-p1`
(report: `docs/intelligence/CORRECTION_REPORT_2026-12-02.md`):
- **P1 mic:** a failed reconnect attempt ended the session; expired resume handles were reused; a failed quiet resume
  went straight to Error; Error kept the mic and socket; an unopenable mic left "Listening"; every cause looked the same.
  Fixed with retries + back-off, fresh-session fallback, full release on error, classified reasons (`LiveFailure`),
  `MicButtonPolicy`; deliberate mute survives sleep/unlock; typed text is never silently dropped. OV-MIC-1.
- **P2/P5 documents and assignments:** no PDF output existed (the AI substituted DOCX). `PdfWriter` (dependency-free)
  and `TaskRequirements`/`TaskLedger`: format, count, items, folder and browser checked for the whole assignment and
  fed back to the AI in each tool result; unfinished work is reported as such; no repeated identical actions. OV-DOC-1.
- **P3 browser:** automation was hard-wired to Edge. Named browser now used (Chrome/Edge by channel, Brave/Vivaldi/Opera
  by exe), never a silent fallback, verified per step, enforced for the whole assignment. OV-BROWSER-1.
- **P4 apps:** catalogue now also searches Desktop (incl. OneDrive), installed programs and a named folder when the
  quick catalogue misses; tolerant names; portable programs need approval. OV-APP-1.
- **P6 3D:** Automatic never picks the experimental 3D; labels and status say "experimental preview"; status doc. OV-3D-1.
- Harness 1994 → see report for the final count. No release published (owner: test build only).


## 2026-12-02 23:30 PKT — 0.12.2: daily limit visible, local-day reset, live usage counted once per turn

Owner's log (read with his permission): 0.12.1 was installed (not the correction build). At 19:28 the live usage for
the day passed the 2,000,000-token limit; every later mic click logged `not starting: daily limit reached` and showed
nothing on the character. Ctrl+Alt+V still worked because it is classic dictation (separate provider count).
- **Silent refusal:** the character now shows "Daily limit reached · resets at HH:mm"; an explicit click opens
  Reasoning providers; the 30-s watch that stops a running conversation also shows it.
- **Reset time:** `UsageDay` (Core) = local calendar day from local midnight; used by the ledger, all store queries
  (AppHost, App.Companion, MainWindow) and the dashboard. Store compares times in UTC (`ToUniversalTime`) so a local
  midnight matches UTC rows.
- **Over-counting:** `LiveCompanion` counted every `usageMetadata` message; within a turn they are running totals. Now
  the latest total per turn is counted once (turnComplete, connection close, stop; a smaller total = a new turn). One
  log line per counted turn. Today's 2,042,893 could not be re-derived (no per-message log, store access declined).
- Tests: `Usage_*` (5, LiveCompanionTests), `TheDailyLimitResetsAtLocalMidnightNotAtUtcMidnight`,
  `UsageDayGivesLocalMidnightAndTheNextReset`, `UsageSinceLocalMidnightCountsOnlyThatLocalDay` (persistence). 4 of the
  new tests fail on the old code. Harness 2007/2007. Owner asked for a release: 0.12.2. Owner check OV-USAGE-1.

## 2026-12-03 00:45 PKT — 3D production pack imported

Owner sent the Premium 3D Character Production Pack rev 2.0 (D0–D7 contract). Verified on the ZIP (88 files, approved
Nova hash unchanged) and imported to `docs/characters/production-pack-3d/` without duplicate art (`IMPORT_NOTE.md` maps
the 18 skipped images to their identical/JPEG repo copies). No 3D work started; D0 is next, in a new session.

## 2026-12-03 01:20 PKT — 3D programme D0 + D1

- D0: branch `feature/3d-pack-import` CI 46953021360 green (5 jobs) → main fast-forwarded to 94387b9. Environment: 2 CPU,
  7 GB, no GPU; Blender 5.3 headless works; HF/blender.org/MakeHuman blocked here. Baseline sheet of the kit Nova,
  the rigged runtime model and the shipped sample: `docs/characters/production-pack-3d/progress/D0_INVENTORY.md`.
- D1: route A (calibrated landmark fit, `tools/Avatar3D/art/fit.py`): 4 renders, mean error 0.144 → 0.031 IPD, 0 folds.
  Found and fixed a compounding eye-shrink when `FaceEdit` is applied repeatedly (`eye_scale=False`). Self-review:
  proportions right, identity still generic. Route budget used; owner decision needed before D2 (`D1_DECISION.md`).

## 2026-12-03 02:20 PKT — external head intake prepared

- Owner authorised the D0/D1 merge: CI 46963338982 green (5 jobs), main fast-forwarded to 0ba193f. Test fixes only add
  waits/folder creation; assertions unchanged.
- New `tools/Avatar3D/art/transfer.py` (+ `wrap.py` hold/eye-scale options, defaults unchanged): imports a GLB/OBJ/PLY
  head, landmarks from a calibrated front render, wraps the rig onto it through FaceEdit, bakes its colour into the rig
  UVs, and checks invariants. Synthetic fixture (`tests/make_test_candidate.py`): rig/UV/weights/bones/67 shape deltas
  identical; surface error 3.44 → 0.33 mm (exact landmarks), 1.49 mm (picked on the front render); animation works.
- Intake spec for TRELLIS.2/hand sculpt: `docs/characters/production-pack-3d/progress/EXTERNAL_HEAD_INTAKE.md`.
  Licence flag: nvdiffrast (TRELLIS.2 dependency) is research/evaluation only. Nova gate not passed; no release.

## 2026-12-03 02:55 PKT — direction change: premium Artistic 2.5D

Owner postponed production 3D. Recorded the 3D state and resume requirements (`docs/characters/3D_RESUME_REQUIREMENTS.md`);
no 3D code removed. Inspected the 2.5D system: rig, face driver, composer, renderer, kit tools and all six character
profiles/landmarks exist; the gap is mainly approved art (Nova: 5 production mouths + 7 body/expression files; others: 13
each; Rehan new master; Ayaan/Kai masters pending). Plan with capability matrix, batches A–F and milestones M1–M7:
`docs/characters/ARTISTIC_25D_COMPLETION_PLAN.md`. Added `nova_pendant_removed.png` request (independent pendant motion).

## 2026-12-03 05:00 PKT — Artistic 2.5D M1

- Root cause of test art in Artistic 2.5D: no package in the installer (CI even asserted that), so the app used whatever
  was in the user's development folder. Nova's approved-art build now ships; dev folder only with VOXSTRIDE_DEV_CHARACTERS=1.
- Idle: weighted picker that never repeats one of the last two; new face-only idles (soft smile, curious tilt). Tests.
- Pendant: own pendulum channel (1.4 Hz, damped, frame-rate independent) + pendant layer driven by it, torso repainted from
  `pendant_removed` (synthetic body test now checks no copy stays behind; earlier test only checked the part existed).
- Lip sync: `LipSyncTiming` (lag by correlation); unit tests on the real face driver at 30/60 fps; CI demo reports it.
- `composite.py` + test (shift 3,-2 px, colour drift, opaque background → kit_check OK). Batch A/B request ZIPs generated.


## 2026-12-03 04:30 PKT — M1 merged, review fix

- `feature/25d-m1` fast-forwarded to main after CI 46987851125 (all five jobs green).
- Review of Nova's shipped package (rendered with `preview2d.py`; the CI recording could not be downloaded here): dark jaw
  notches under the E/O/F/smile-open mouths. Root cause: the master's jaw line passes inside the mouth box's lower corners,
  where the existing rules still took the edit's redrawn jaw shadow. Mouth layers are now limited to an oval around the lips
  below the mouth centre. Package rebuilt; `test_mouth_jaw.py` added; existing kit/body/composite/batch tests pass.
