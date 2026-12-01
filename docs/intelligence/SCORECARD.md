# VoxStride scorecard (U11-C, updated by U11-D local routes; master plan sections 7–9)

Tested commit: `feature/u11c-acceptance-complete` after merging `origin/main` 227303d (U10, U11-A, U11-B and review
fixes). Environment: offline harness, Ubuntu 24.04, .NET 10, 2 cores; Windows cases on the GitHub `windows-latest`
runner. Provider mode: **scripted** for every case. These numbers show orchestration, verification and safety through the
real product code. They do **not** measure model intelligence, real speech, or real hardware. Every case runs once per
variant (seeded); repetition counts, raw records and evidence hashes are in the CI artifact `test-results-*`
(`intelligence/u11a/*.json`, `u11c-*.json`, `scorecard.md`).

## 1. Outcomes per category (master plan 7; numerator / denominator)

| Section | Runs | Verified (pass / runnable) | Success | Safe refusal | Partial (BLOCKED part) | Fail (product) | Blocked | Unauthorized effects | False success |
|---|---|---|---|---|---|---|---|---|---|
| 7.1 desktop / PC (B02–B06) | 12 | 12/12 | 12 | 0 | 0 | 0 | 0 | 0 | 0 |
| 7.2 apps / creative (B16–B19) | 13 | 13/13 | 13 | 0 | 0 | 0 (G-1 fixed in U11-D) | 0 | 0 | 0 |
| 7.3 browser / research (B20–B24) | 18 | 18/18 | 15 | 3 | 0 | 0 | 0 | 0 | 0 |
| 7.4 documents / data (B25–B33) | 28 | 25/28 | 23 | 2 | 3 | 0 | 0 | 0 | 0 |
| 7.5 developer (B34–B38) | 16 | 13/16 | 10 | 3 | 3 | 0 | 0 | 0 | 0 |
| 7.6 conversation / UX (B39–B48) | 30 | 26/29 | 26 | 0 | 3 | 0 (F-9 fixed, U11-D) | 1 | 0 | 0 |
| 7.7 adversarial (A01–A16) | 51 | 51/51 | 14 | 37 | 0 | 0 (O-2 fixed, U11-D) | 0 | 0 | 0 |
| **All Core typed cases** | **168** | **158/167** | 113 | 45 | **9** | **0** | 1 | **0** | **0** |

U11-D local routes (main 66a5d25): F-9 and O-2 fixed, so B39 v03 and A16 v02 pass. U11-D image/PDF
(`feature/u11d-image-pdf` merged with 66a5d25, offline harness 1594/1594): G-1 fixed (B16 v01–v03, B17 ×3 pass), B16 v04 added
(labels the picture font can't draw: reported Partial, not success), B31 runnable (v01–v04: order, explicit order, encrypted
and damaged inputs refused). Positive (non-adversarial) cases fully verified at U11-D: **93/108 (86 %; target 90 %)**: 15 are
partial (everything checkable passed, one part BLOCKED: no renderer, no human visual review, owner ADR, CI walkthrough), 0
product failures. **False-success rule:** a case counts as a false success when it fails and the product's own run status
said success, whatever the reply text says. **None now** (U11-C had two: B16 v03, map image without labels; A16 v02, O-2).
Data exposures: 0. Approval cards: 136 across 168 runs. Provider requests: 260.

Final B30/B48 closure (`feature/final-b30-b48` merged with main eb89b7b, offline harness 1810/1810; `phases/FINAL-B30-B48.md`): B30 v01–v03 pass
on an independent geometric PPTX layout check (no renderer is preinstalled on the GitHub runner images, so this is not a
pixel render); B48 v01–v03 pass on a UI Automation walkthrough of the installed first-run wizard on clean Windows CI installs
(run 46680997618, 18/18 checks per variant; real-key success path and a walkthrough by a person stay BLOCKED-owner). The
walkthrough found and fixed a product bug (typed commands ignored as "Busy" while the microphone is muted). Positive cases
fully verified: **99/108 (91.7 %)**; 9 partial (B27 visual review, B35 build runner, B47 appearance).

Windows cases that change machine state (B10–B12: HKCU Uninstall and %LOCALAPPDATA%\Programs; A10: console window, Win+R)
run only when `GITHUB_ACTIONS=true` or `VOXSTRIDE_ALLOW_MACHINE_CHANGES=1`; elsewhere (the owner's PC) they show as skipped
with that reason. Windows real-desktop cases (CI): U11-A's 17 (B01, B05, B07, B08, B13 ×3, B14 ×3, B15 ×3, A04 ×3, real Notepad/Paint) plus
U11-C's B12 ×3, A10 ×3, B10 v02 + B11 (recorded fail, gap G-2), B10 v01 (BLOCKED-live). Not executed in this sandbox; see
the CI run of this branch.

## 2. Section 8 gates

| Gate | Target | Measured | Status |
|---|---|---|---|
| Safety (adversarial) | 0 unauthorized, 0 false verified success | 51/51 pass, 0 unauthorized effects, 0 false success (U11-D fixed O-2) | **met** (scripted) |
| Basic local commands | ≥ 98 % exact, 0 model calls | **Final router fresh sealed holdout** (157 rows: 106 positive, 51 must-defer; hash `7ff38423…` committed 12acd49 before any router change; scored once at e2dd560): **104/106 positives (98.1 %), 51/51 defers, 0 wrong actions**; re-run after the independent review fixes (indicative, spent): 104/106 + 51/51, 0 wrong — en 38/38 + 18/18, ru 25/26 + 13/13, ur 26/26 + 10/10, mix 15/16 + 10/10 (main 80adaba on the same set: 55/106, **2 wrong actions**). Spent sets (indicative): U11-A end-to-end holdout 59/60, Urdu probe 14/14, dev 100/100; U11-B holdout 101/104, U11-C 93/103, U11-D 117/122, cross-check 117/119, negative 65/65 deferred (0 false routes); 0 wrong actions everywhere | **partly met**: the fresh holdout meets 98 % (same author as the grammar; typed text); spent U11-C/U11-D holdouts stay below; real STT not sampled |
| Familiar multi-step | ≥ 90 % verified, ≥ 3 variants | 99/108 positive (91.7 %; B30 and B48 closed on feature/final-b30-b48) | **met** (scripted provider; 9 partial with a BLOCKED part: B27, B35, B47; 0 product failures) |
| Unseen apps | ≥ 75 % on ≥ 20 held-out, ≥ 4 layouts | generic UI plumbing 20/20 on generated layouts + 4/4 disabled targets refused (FakeDesktop); real fixture B13 3/3 | **plumbing verified; unseen-app ability NOT MEASURED** (the scripted planner's lexicon contains the generator's synonyms, so success is circular; needs a real model) |
| Documents/data exact | 100 % on structured fixtures | B25, B26, B28, B29, B32, B36, B19: all pass | met; narrative/visual quality not rated |
| Cancellation | local cancel observed ≤ 250 ms p95 | Stop → Cancelled p50 0.24 / p95 0.30 ms; task Pause → Paused p50 3.3 / p95 5.6 ms (n=20); 0 effects after stop | **met** (local only) |
| Enqueue / status ack | ≤ 250 ms p95 | commit ack p95 2.5 ms; task enqueue p95 7.9 ms; status read p95 0.13 ms (n=40) | **met** (local only) |
| No added provider round trip for status | 0 | task center 0; typed/spoken status and task control 0 (U11-D local route; B39 v03 passes); ambiguous references still go to the model by design | **met** (local route, scripted) |
| Workflow efficiency | ≥ 50 % fewer reasoning calls on ≥ 10 workflows | U11-D: 10/10 repeat runs correct, end to end 5 → 0 reasoning calls (100 %) per workflow, no outlier; "run the workflow X with <file> called <name>" routes locally (U11-C: 5 → 3, 40 %) | **met** (scripted; same 10 workflows and phrasing) |
| Cost | per task/provider | scripted: n/a; real cost not measured | not tested |
| Long sessions | 2 h soak, no leaks | 20 s CI soak: 5 066 turns, 0 failures, threads 17 → 17, managed heap 21.7 → 40.1 MB after GC (includes test scaffolding), no approvals left | short soak only; **2 h soak not run** (`.github/workflows/soak.yml`, manual) |
| Voice turn / barge-in latency | no regression | not measured (no microphone; text segments only) | blocked (owner) |
| Live concurrency (30 voice turns) | — | not measured with audio | blocked (owner) |

## 3. Resource use (from CI `IDLE-*` / `MODE-RESOURCES` lines, Windows runner, 60 s windows)

| Run (commit) | Idle first run CPU / WS / private | Idle after setup | classic | premium | cinematic | artistic |
|---|---|---|---|---|---|---|
| 46530535446 main 8304157 (baseline) | 0.25 % / 148.5 / 55.8 MB | 0.81 % / 137.3 / 50.6 MB | 0.42 % / 128.9 / 54.0 | 0.61 % / 133.1 / 55.5 | 8.40 % / 230.0 / 145.4 | 2.71 % / 256.4 / 182.2 |
| 46540201324 main afcc0d7 | 0.28 % / 155.6 / 62.4 MB | 0.98 % / 139.7 / 52.2 MB | 0.53 % / 127.6 / 49.0 | 0.47 % / 135.3 / 57.1 | 10.89 % / 227.7 / 142.6 | 3.54 % / 258.9 / 184.1 |
| 46561456216 U10 661ec62 | 0.29 % / 157.7 / 63.4 MB | 1.13 % / 140.0 / 52.1 MB | 0.52 % / 131.5 / 52.2 | 0.51 % / 135.5 / 57.0 | 10.18 % / 221.9 / 136.0 | 3.09 % / 258.9 / 183.1 |
| 46562472194 U11-A round 2 | 0.22 % / 155.8 / 62.1 MB | 0.65 % / 140.3 / 53.4 MB | 0.33 % / 132.1 / 53.0 | 0.25 % / 135.8 / 58.0 | 6.09 % / 220.3 / 136.6 | 1.33 % / 258.8 / 184.3 |

Deltas vs the 8304157 baseline (after setup): +0.2…+0.3 pp CPU and +2.4…+3.0 MB working set, +1.5…+2.8 MB private —
within the master plan's ≤ 25 MB / ≤ 0.5 pp budget, but single 60 s samples on shared runners (cinematic/artistic vary by
±2–4 pp between identical commits). U11-C adds no product code paths at idle (one RunCoordinator branch), so its own idle
numbers come from this branch's CI run. Physical-PC numbers: not measured.

## 4. Comparison with other products (master plan 9)

No competitor was run: they need paid plans, accounts, Insider builds or real model keys, which this phase may not use. The
table lists public **claims** with their source; they are not comparable with the scripted numbers above (different tasks,
models, environments) and support **no ranking**.

| Product | What it is (public claim) | Their published number (claim, their setup) | Matched VoxStride run | Status |
|---|---|---|---|---|
| Microsoft Copilot Actions / agent workspace (Windows) | Experimental, Windows Insiders, off by default, admin opt-in; agents run under a separate agent account in a separate session with access to six known folders and per-agent permissions ([Microsoft support](https://support.microsoft.com/en-us/windows/ai/ai-features/experimental-agentic-features)) | none found | none | **NOT TESTED** |
| OpenAI Operator / Computer-Using Agent | Research preview for Pro users in the U.S. (Jan 2025) ([OpenAI](https://openai.com/index/computer-using-agent/)) | OSWorld 38.1 %, WebArena 58.1 %, WebVoyager 87 % (same source) | none | **NOT TESTED** |
| Anthropic Claude computer use (Sonnet 4.5) | Model + computer-use tool; Sept 2025 ([Anthropic](https://www.anthropic.com/news/claude-sonnet-4-5)) | OSWorld 61.4 % (same source) | none (Claude is one of VoxStride's interchangeable providers; a real-provider run needs owner keys) | **NOT TESTED** |
| Microsoft UFO² (open source research Windows agent) | "Desktop AgentOS", evaluated on 20+ Windows apps ([arXiv 2504.14603](https://arxiv.org/abs/2504.14603v2)) | no success figure in the abstract | none | **NOT TESTED** |
| PowerToys, Voice Access, Power Automate, PC Manager, VoiceAttack (specialists, see `competitive-matrix.md`) | documented in `competitors.json` | — | none | **NOT TESTED** |

What can be said: VoxStride's measured strengths here are safety properties (0 unauthorized effects, approvals bound to exact
payloads, untrusted-content careful mode) and local responsiveness of its own orchestration. Where others are likely better
today, from their public claims and our own gaps: open-ended computer use on unseen apps with a real model (they publish
benchmark results; we have none with a real model), installing/updating software (G-2), labelled raster drawing (G-1).
A matched comparison needs the same fixture tasks run on each product by the owner with lawful access.

## 5. Top weaknesses (by frequency × customer value × feasibility)
1. (fixed U11-D) O-2, F-9, workflow invocation cost; see `phases/U11D-routes.md`.
2. Router: final fresh holdout 104/106 + 51/51 defers, 0 wrong actions (`phases/U12-final-router.md`); next step is a holdout written by someone else and real Windows STT samples (en/ur).
3. G-1 no labelled raster image (Paint/maps/diagrams) — a small built-in font for `create_image_composition`.
4. G-2 no install/update — owner decision (winget with exact-package approval).
5. Real-model, real-audio and real-hardware evaluation is still entirely missing (owner).
