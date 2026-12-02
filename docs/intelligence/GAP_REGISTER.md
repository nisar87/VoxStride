# Gap register (U0)

**Sources:**
- VoxStride evidence: `CAPABILITY_INVENTORY.md`, `PERFORMANCE_BASELINE.md`, `THREAT_MODEL.md` (all at `d133566`).
- Market evidence: `competitive-matrix.md` and `competitors.json`. This is documentation-only research (2026-11-30). A competitor marked **D** documents the capability; that is not verified behaviour, and marketing silence is not counted as a weakness.

**Prioritising rule** (master plan §2.4, in this order):
1. reliability and security blockers;
2. high-frequency PC management;
3. differentiation.

Effort scale: S < 1 day, M a few days, L about a week or more. Priority runs 1 (highest) to 3.

| Gap | Evidence | Users / use case | VoxStride today | Market | Expected improvement | Risk | Effort | Prio | Phase | Acceptance cases |
|---|---|---|---|---|---|---|---|---|---|---|
| G-01 | THREAT_MODEL S-01..S-07 | Everyone (trust) | Broker sound, but: dedupe in memory only, unbounded verification, name-only redaction, only moves reconciled, tool-level scope, approval TOCTOU | D11 binds approvals to exact actions; D4 treats a timeout as deny | Zero duplicate or false-success effects across restarts; no personal text in journal | Low (local code) | M | **1** | U1 | A02, A03, A05, A07, A12, B41 |
| G-02 | PERFORMANCE_BASELINE finding 1 | Everyone (CI gate, low-end PCs) | Default idle gate at 175.6–180.2 MB vs a 180 MB limit. **Attributed (U1 slice 2):** that gate runs before setup is finished, so the Control Center and setup wizard are open; steady-state Classic background idle is 132 MB / 49.5 MB private. A second gate now measures steady-state background idle at the same 180 MB limit | — | Explain the ~48 MB; restore headroom so new components can meet the ≤ 25 MB idle budget without raising the limit | Low | S–M | **1** | U0/U1 | idle gate with logged start state |
| G-03 | Inventory: no task orchestration | Users delegating long work | Single classic run (30 steps); no background, queue, status, pause/resume or restart recovery | D1 documents several background agents with a live workspace view | Delegate a goal, keep talking, see status, pause/cancel/resume, survive restart | Medium (new state machine) | L | **1** | U2 | B39, B40, B41, B42, B46 |
| G-04 | IntentRouter: 7 local recipes | Daily quick commands | Free space, drives, undo, temp cleanup, organize, launch; everything else needs a cloud model | D5, S3 and S4 document local commands and macros; S3 runs on-device | Wider deterministic coverage (window arrange, workspace, volume, clipboard, simple file finds): no model round trip, ≥ 98 % correct | Low | M | **1** | U3/U9 | 100-command local fixture |
| G-05 | Inventory: documents create-only | Office work | Creates xlsx/csv/txt/md/html; cannot read PDF/DOCX/XLSX/PPTX or edit existing files | D1, D3, D5, D6 document PDF/DOCX/XLSX reading or summarising | Read/extract with page and sheet references; verified DOCX/XLSX/PPTX output; workbook edits that preserve content | Medium (parser safety) | L | **1** | U5 | B25–B32, A11 |
| G-06 | Inventory: UI operations limited | Unfamiliar apps | Observe/invoke/set value/type/click; no scroll, select, expand, drag, key combinations, DPI-aware arrangement, workspace save/restore | D1–D6, D10, D11 document UI control; S2 workspaces; S5 selectors | Generic operator for apps not coded into the router | Medium–high (input safety) | L | **1** | U3 | B01, B13–B15, B19, A04 |
| G-07 | Inventory: diagnostics = free space, drives | "Why is my PC slow / what can I remove" | No CPU/RAM/process/startup/network diagnostics; cleanup = temp only | S1 health check and cleanup; D9, D11 diagnostics | Measured, read-only diagnosis; scoped, byte-counted cleanup | Low (read-only) | M | **2** | U6 | B05–B08 |
| G-08 | Inventory: no workflows or schedules | Repeated chores | Memory facts only (200 cap) | D5, D6, D9; S2–S5 macros/routines; D6 replays taught steps without a model | Verified reusable workflows; ≥ 50 % fewer model calls on repeats; opt-in schedules | Medium | L | **2** | U8 | B33, B37, B43, B44 |
| G-09 | Inventory: languages untested | Urdu-speaking users (owner market) | Gemini Live multilingual by provider; never tested in Urdu or mixed | Only D1 and D2 document Urdu | Verified English, Urdu and mixed commands, including corrections | Low | M (needs owner audio) | **2** | U9 | B45, OV-03 |
| G-10 | Inventory: no package management | Installing and updating apps | None | D9 (winget fallback), D4 (install behind approval) | Exact-ID winget adapter with preview, approval and verification, on a disposable VM first | High (installs) | L | **2** | U6 | B10–B12, A10 |
| G-11 | Inventory: browser lacks tabs, extraction, downloads | Research, forms | Observe/search/click/fill/back in real Edge; no multi-tab, pagination extraction, downloads or cited research | D1, D2, D3, D10, D11 document browser automation; D3 pauses for login/2FA | Cited research, structured extraction, safe downloads, draft-only forms | Medium | L | 2 | U4 | B20–B24, A01 |
| G-12 | — | Dictation into any app | Untested | D3, D5, S3 | Typed dictation via existing UIA type, with live correction | Low | M | 3 | U3/U9 | to define |
| G-13 | Inventory: no task center | Non-technical users | Control center has no task list, evidence, workflows or usage dashboard | D1 agent workspace view; D4 widgets | Task center with evidence, partial results, undo and usage | Low | M | 2 | U10 | B46, B48 |
| G-14 | Remote access (phone/messaging) | — | Not present | D1 WhatsApp, D5 mobile, D7/D8 Telegram | **Not in scope**: a new security boundary the master plan does not authorise (§4); would need an ADR and owner decision | High | — | — | — | — |

## Status after U3–U9 (U3–U6 on `main`; U7–U9 on `feature/integration-u7-u9`)

| Gap | Status | Evidence | Remaining |
|---|---|---|---|
| G-05 documents | **Mostly closed** (VERIFIED_FIXTURE) | U5: bounded PDF/DOCX/XLSX/PPTX/CSV/TXT/MD/JSON reading with references; DOCX/PPTX/XLSX creation verified by re-reading; workbook edits with backup and undo; comparison. B25–B30, A11 pass | (PDF split done 2026-12-02: `files_split_pdf`; merge done in U11-D: `files_combine_pdfs`, active content stripped, B31 passes; bookmarks/forms not kept), invoice extraction (B32) (OCR of pictures/scanned pages and native charts done 2026-12-02); Office apps opening outputs (OV-U5-1/2) |
| G-06 Windows operator | **Mostly closed** (VERIFIED_FIXTURE + Windows CI fixture app) | U3: scroll, set state, select option, key chords under `KeyPolicy`, drag, DPI-aware arrangement, workspaces; per-run element scopes so tasks can operate apps. B01, B13, B14, B15, B19, A04 pass (scripted) | Canvas strokes, clipboard/selected text, visual fusion, OCR, app capability catalog (B09, B16, B18); real apps and displays (OV-U3-*) |
| G-07 diagnostics | **Mostly closed** (VERIFIED_FIXTURE; Windows adapters CI-compiled) | U6: performance, startup, installed apps, network, power, folder sizes; Recycle-Bin-only cleanup with exact manifest. B05, B06.v02, B07, B08 pass | Startup-impact rating, scheduled-task/service start-ups; real-PC accuracy (OV-11/OV-12) |
| G-10 package management | **Closed in code; real install is owner verification** (VERIFIED_FIXTURE) | U11-D: winget adapter (Microsoft-signed winget only, fixed argument templates, exact id+version+scope approval digest, re-check before start, verification against Windows installed-apps list), `apps_search_packages`/`apps_install_package`/`apps_update_package`/`apps_check_package`; security review fixed | Real install/update on a PC (OV-13). Since 2026-12-02: `show` read in winget's 10 UI languages (others refuse safely); Microsoft Store as a hand-off (`apps_open_store`: Store opens at a search, the user installs; VoxStride never accepts Store terms or buys) |
| G-11 browser | **Mostly closed** (VERIFIED_FIXTURE; real Edge renderer in Windows CI) | U4: cited research, paginated extraction, comparison through a private reader (`SafeHttp`); draft forms, approved submit, approved downloads, mail/calendar hand-offs. B20–B24, A01 pass | Benchmark flows through real Edge; JS-rendered pages; automated search (owner decision: account/paid API); live sites (OV-09) |
| G-08 workflows and memory | **Mostly closed** (VERIFIED_FIXTURE; integrated with U7/U9 on `feature/integration-u7-u9`) | U8: memory v2 (grounded writes, recall, correct, export, retention), workflows learned from verified receipts, reviewed before use, replayed as tasks without the AI, opt-in reminders that only notify. B33, B37, B43, B44 pass | Teaching mode; ≥ 10-workflow efficiency measurement; conversation-run workflows; Settings UI for memory choices; OV-U8-1..4 |
| G-09 Urdu and mixed language | **Partly closed** (VERIFIED_FIXTURE for selection and yes/no) | U9: tool selection on English, Urdu-script and Roman-Urdu fixture prompts; Urdu yes/no answers | Real voice in Urdu and mixed (OV-U9-1, OV-03, B45) |

## Top 10 for implementation (U0 exit deliverable)

| # | Gap | Why first |
|---|---|---|
| 1 | G-01 effect safety | Absolute gate: every later capability inherits it |
| 2 | G-02 idle memory headroom | Without it the task engine cannot meet its memory budget, and the CI gate is flaky |
| 3 | G-03 durable tasks with live delegation | Biggest documented market gap (D1) and the backbone for U3–U8 |
| 4 | G-06 generic Windows operator | Core of "unfamiliar tasks" |
| 5 | G-05 document intelligence | High-frequency office value; 4 direct competitors document it |
| 6 | G-04 deterministic local coverage | Speed, cost and offline reliability on everyday commands |
| 7 | G-07 PC diagnostics and cleanup | High-frequency PC management; safe (read-only first) |
| 8 | G-11 browser research and extraction | Frequent; extends an existing verified base |
| 9 | G-08 workflows and schedules | Cost reduction and retention; needs U2 receipts first |
| 10 | G-09 Urdu and mixed language | The owner's market; only two competitors document it |

## U10 + U11 integration: decisions and residual gaps (2026-12-01)

| Item | Status | Detail / owner decision |
|---|---|---|
| U11-A F-1 `files_open` | Closed (fixture) | Viewer/editor app allow-list (no interpreters/script hosts/shells/installers), ':' streams refused, verified by a new window of the named app. **Decision recorded:** legacy .doc/.xls/.ppt stay allowed (Office: macros off by default, Protected View); low risk |
| U11-A F-2 careful mode vs standing rules | Closed (careful mode wins) | After an untrusted read in a classic run, a saved same-folder move rule no longer approves organization apply/undo. Because `desktop_preview_organization` (file names) itself counts as untrusted, a saved organize rule no longer skips the card in a classic run that previewed first. **Owner decision:** keep (safer) or treat the run's own preview as trusted |
| U11-A F-4 redaction | Closed for text; images open | Whole-line scanning, span-only masks, credential-shape check for ambiguous keys; context and memory prompts redacted. Images (screenshots, live screen updates, pictures in documents) cannot be redacted; they are sent only under the user's screen/live consent. Pattern-based: unusual secret formats can still be missed |
| U11-A F-7 press verification | Closed (fixture) | Requires the pressed control, a new same-app window, the window closing or a settled non-ticking text change; otherwise Unverified. Real apps: Windows CI B13 + owner verification. Focus changes are not observable through the snapshot model yet (would need `HasFocus` in `UiElement`) |
| U11-B "clean up my <folder>" | Open (owner decision) | U11-B's "clean"/"saaf"/"safai" + folder now defer (could mean delete). The legacy English "clean up my desktop" (main since before U11, approval card lists the moves) still organizes; decide whether it should defer too (U11-A dev corpus has three such phrasings) |
| U11-B holdout | Partially seen | Review-driven changes and one display of the holdout misses: a fresh sealed holdout is needed for a clean generalization estimate |
| Local paraphrases | Open | "get X open", "I want to use X, open it", "remains", "list every drive" defer to the model (U11-A holdout 50/60) |
