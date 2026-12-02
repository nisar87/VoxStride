# VoxStride — session handoff (read this first)

Updated 2026-12-02 ~22:30 PKT for the correction phase (branch `feature/correction-p1`). First written ~20:00 PKT at main `8a783d2` (CI 46903432131 green, all 5 jobs incl. the startup series). Latest
release **0.12.1**. A new Claude session should read **only this file** first, then open just the files it needs. The
previous handoff is kept in `docs/intelligence/phases/HANDOFF-2026-12-02-noon.md`.

## 1. End goal

A trustworthy, voice-first Windows assistant (English, Urdu, Roman Urdu) that the owner (Nisar, Pakistan, non-native
English speaker: report in plain, short English) can use for real everyday PC work, and later sell with BYOK (users bring
their own AI key). "Done" means every master-plan phase implemented with evidence, honest reporting, the final report
package in `docs/final/` regenerated from data, and the owner's own review on his PC.

**Waiting for the owner:** he is reviewing the complete code and will send feedback. Start the next thread from that
feedback; do not restart completed work.

## 2. The master documents

| What | Where |
|---|---|
| Master plan (U0–U12 phases, §7 acceptance cases B01–B48 + A01–A16, §8 numeric gates, §13 final delivery) | `docs/intelligence/MASTER_PLAN.md` |
| Standing rules (non-negotiables, CI, release process) | `CLAUDE.md` |
| Progress log + checkpoints | `docs/intelligence/PROGRESS.md` |
| Open gaps / known issues | `docs/intelligence/GAP_REGISTER.md` |
| Owner-only checks (OV-*) | `docs/intelligence/OWNER_VERIFICATION.md` → rendered `docs/final/OWNER_VERIFICATION_CHECKLIST.md` |
| Scorecard (typed acceptance results) | `docs/intelligence/SCORECARD.md` |
| Per-phase records incl. review tables | `docs/intelligence/phases/*.md` |
| Final report package (generated, never hand-edited) | `docs/final/` from `tools/FinalReport/` (data in `docs/final/data/`) |
| Characters | `docs/characters/`, `tools/AvatarArt/characters/*.json`, `docs/characters/OUTSTANDING_ARTWORK_REQUESTS.md` |
| Release docs (notices, SBOM, privacy, signing, permissions, limits) | `docs/release/` |

"C0–C7" (character production pack) is **not defined in the repo**; the report maps it to the character gates. Ask the
owner for that document if needed.

## 3. Rules that must not be broken (summary; CLAUDE.md is authoritative)

- Every OS effect through `ToolBroker`; models never authorize. No shell/PowerShell/registry/process-kill/raw HTTP tools.
- Never claim success without independent verification; use "Action attempted; outcome could not be verified."
- Never weaken tests or raise limits (idle memory 180 MB, startup ≤10 % p95 vs baseline d133566, etc.).
- Never commit secrets (CI gitleaks scans **all** history and branches: build key-shaped test strings at run time;
  never add allowlists or fingerprints). Only sample/synthetic data in tests and screenshots.
- Never force-push. Releases: CLAUDE.md gives standing permission to release after a verified fix, and the owner asked
  for 0.11.0, 0.12.0 and 0.12.1; in his 2026-12-02 findings message he said "do not publish a release" until the work was
  done. If unsure, ask before releasing. Never change Windows/app settings on the owner's PC — suggest instead.
- No paid services. NuGet packages allowed (free, commercially compatible licence, pinned, recorded in notices/SBOM).


## 4. Owner decisions already made

- 2026-11-28 Live companion: talk naturally, no "proceed"; irreversible actions still need a spoken yes or a click.
- 2026-12-01 Live audio needs its own consent and an always-visible "listening / sending" indicator. Done.
- Characters: Nova approved master (SHA `95b57618…b851c`, never change); Zara, Sage approved; Ayaan, Kai candidates;
  Rehan replacement requested.
- OCR runs only when the user asks to read that file (ADR-0014).
- Microsoft Store: hand-off only (opens a Store search; the user installs), **off by default** (Permissions switch),
  per master plan §10 for unverified features (finding 4).
- Router: both sealed u13 holdout label sets are kept (`holdout-u13.tsv` revised, `holdout-u13-original.tsv`, two hashes
  in `SEALED-u13.sha256`). Development uses separate sets (`dev-u14.tsv`, `delegation-u14.tsv`). The owner will send
  independently written acceptance commands — keep them sealed and unseen until scored.
- Unfamiliar commands go to the reasoning engine (not more fixed phrases); keyword families only choose which tools are
  offered, and the loader is always offered.
- Maps (2026-12-02): country outlines from Natural Earth 1:50m (public domain, de facto lines), disputed areas shaded and
  named in the footer. If the owner wants a different convention (e.g. Pakistan's official view), Natural Earth publishes
  point-of-view datasets; that would be his decision.
- Work style: **single thread, no subagents**, batch fixes, never change settings on the owner's PC.

## 5. Current state (branch `feature/correction-p1`, not yet on main; release still 0.12.1)

- **Owner correction phase (2026-12-02 night):** the owner's test of 0.12.0 found the mic never reconnected, "separate
  PDFs per city" made one DOCX, "use Chrome" ran in Edge, a desktop app (NetMerge) was not found, and the 3D character
  looked unfinished. All fixed on `feature/correction-p1`; full write-up with root causes, files and tests:
  `docs/intelligence/CORRECTION_REPORT_2026-12-02.md`. Feature work is paused until the owner has tested this.
- New architecture pieces: `LiveFailure` (Contracts) + `TryConnect/EnterError/ReleaseSession` in `LiveCompanion`;
  `MicButtonPolicy`; `PdfWriter`; `TaskRequirements`/`TaskLedger` (requirements of the whole assignment, checked in
  live and classic runs, fed back in each tool result, no repeated identical actions); `BrowserChoice`/`IBrowserSelector`
  (named browser, never a silent fallback); `AppResolver`/`AppDiscovery` + `WindowsAppCatalog.Find`; `CharacterModes`.
- Offline harness **2000/2000**. Owner checks: checklist group 0 (OV-MIC-1 first, then OV-DOC-1, OV-BROWSER-1, OV-APP-1,
  OV-3D-1). The owner asked for a test build only, **no release**.
- Log access to the owner's PC was declined in this session; if OV-MIC-1 fails, ask him for the "live" lines of
  `%LOCALAPPDATA%\VoxStride\logs\voxstride.log` (the new lines name the cause).

- **0.12.2 (2026-12-02 ~23:30 PKT):** the owner's mic "stopped working" on 0.12.1 because the daily token limit was
  reached (refusal was silent). Fixed: visible refusal + opens Reasoning providers, reset at local midnight
  (`UsageDay`), live usage counted once per turn. Released at the owner's request with the correction phase included.
  Owner checks: group 0 + OV-USAGE-1. Owner rule (2026-12-02): always publish a release after a major fix.

- **3D programme (owner 2026-12-03):** the owner's Premium 3D Character Production Pack rev 2.0 is the new contract:
  `docs/characters/production-pack-3d/` (start with `READ_FIRST.md`, `CLAUDE_START_HERE.md`, `IMPORT_NOTE.md`).
  Goal: one premium rigged, naturally animated 3D Nova in the real app, then Zara to prove the data-driven pipeline,
  then Ayaan, Kai, Sage, Rehan. Phases D0–D7 in order. No subagents, no purchases or paid credits, **no automatic
  release** for this programme (the pack overrides the release-after-fix rule here: CI test artifact only).
  **D0 + D1 done and on main (`0ba193f`)**; Nova's art gate NOT passed (D1 fit: proportions right, face generic).
  Owner decision 2026-12-03: no more procedural face iterations; the next face comes from an **external** high-quality
  candidate (owner evaluating GPUs + TRELLIS.2). Ready: `tools/Avatar3D/art/transfer.py` (GLB/OBJ/PLY → rig: rig, UVs,
  weights, 67 shape deltas bit-exact; colour baked into rig UVs; synthetic test 0.33 mm / 2D-picked 1.49 mm surface error).
  Spec for the owner: `docs/characters/production-pack-3d/progress/EXTERNAL_HEAD_INTAKE.md`. **TRELLIS.2 depends on
  nvdiffrast (non-commercial licence) → owner licence decision before any output ships.** Waiting for a candidate.
  Sandbox: `uv venv -p 3.13 /tmp/bl53 && uv pip install bpy==5.3.0 pillow numpy`; MPFB2 d9648f3 in /tmp/mpfb2;
  `base.blend` decoded from the log of character-build run 46268333154; fitted rig = `fit.py` v4 settings
  (FIT_SIGMA=0.035 FIT_SMOOTH=0.2, --iters 5).

## 6. What is left

1. CI must be green on the final branch commit (see the report's "Final commit and CI"), then fast-forward main.
2. Owner tests the correction build (checklist group 0, microphone first) and sends results.
3. Earlier owner checks: OV-VOICE-1, OV-FLAG-1, OV-MAP-1, OV-STORE-1, startup on his PC, Urdu speech, own key.
4. Known limits from the correction: PDF Latin script only; Firefox not automatable; Store apps without a shortcut not
   found; icon-only recognition needs the label; production 3D Nova not started (owner decision).
5. Still needing owner decisions: teaching mode (U8), safe build runner (U7), OpenAI realtime (paid), map convention,
   licence for selling, code signing, how to commission a production 3D Nova.

## 7. How to work (token-saving)

- Worktree: `git -C /home/claude/voxstride fetch origin +refs/heads/main:refs/remotes/origin/main && git -C
  /home/claude/voxstride worktree add /home/claude/vs-next -b next origin/main` (reuse if it exists; always fetch with
  an explicit refspec — plain fetch can leave stale refs).
- Offline tests: `dotnet run --project tools/LocalTestHarness [-- filter]` (Desktop/Windows code compiles only in CI).
  Set `INTELLIGENCE_RESULTS_DIR` to a private folder.
- Pipe long outputs through `tail`/`cut`; never print whole files, XML parts or CI logs.
- Push a batch to a `feature/*` branch (CI runs automatically), wait with a single loop
  (`gh run list --repo nisar87/VoxStride --branch <b> --workflow CI --limit 1`), then fast-forward main only if green and
  main is an ancestor (`git push origin HEAD:refs/heads/main`). If main moved, rebase the local branch first.
- Branch deletion and CI artifact downloads are blocked by the session proxy; screenshots come from the manual
  `screenshots.yml` workflow (commits to branch `screenshots/latest`).

## 8. Final report generation (after each batch that changes numbers or status)

```
python3 -I tools/FinalReport/make_final_report.py ingest-harness <harness.log> --results <INTELLIGENCE_RESULTS_DIR>
python3 -I tools/FinalReport/make_final_report.py ingest-ci <ci.log> --run <RUN> --sha <SHA> --branch main --conclusion success --jobs <jobs.json> --artifacts <arts.json> --primary
python3 tools/SourceArchive/make_source_archive.py --repo . --commit <sha> --out <dir>/VoxStride-source-<sha7>.zip
python3 -I tools/FinalReport/make_final_report.py ingest-archive <dir>/VoxStride-source-<sha7>.MANIFEST.json <dir>/VoxStride-source-<sha7>.zip.sha256 --zip-name VoxStride-source-<sha7>.zip
python3 -I tools/FinalReport/make_final_report.py render && python3 -I tools/FinalReport/make_final_report.py check
```
Hand-kept verdicts live in `docs/final/data/gates.json` and `phases.json` (numbers update automatically, verdicts do
not). CI's Linux job runs `check`, so a phase-doc change without re-rendering turns CI red. Last source archive:
commit 21f28a2, SHA-256 `7ad5c623…` (not committed; rebuild at the final commit).


## 9. Ending a session

Append a dated checkpoint to `docs/intelligence/PROGRESS.md`, update §5–§6 here, re-render the final report (CI runs
`check`), and report to the owner in plain, short English with honest status. When the chat gets long, tell the owner in
one line to start a new chat and give a short paste-able summary.
