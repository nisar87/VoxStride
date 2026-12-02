# VoxStride — session handoff (read this first)

Written 2026-12-02 ~20:00 PKT at main `8a783d2` (CI 46903432131 green, all 5 jobs incl. the startup series). Latest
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

## 5. Current state (main `8a783d2`, release 0.12.1)

- Offline harness **1891/1891**. CI green on all jobs. 105 tools in 13 user-facing groups (`docs/final/PRODUCT_AUDIT.md`).
- Startup (§8 gate ≤ +10 % p95 vs d133566): **met on the GitHub Windows runner** — final runs p95 −15.1 % (46815568431),
  latest 46903432131 p50 194.7 vs 238.4 ms, p95 236.6 vs 283.1 ms. Cost: `Parallel.For` in the app catalogue loads 2
  extra framework assemblies (65 vs 63), accepted. Not measured on the owner's PC.
- Today's fixes from the owner's own test of 0.12.0 (all in 0.12.1, VERIFIED_FIXTURE, owner checks open):
  - **Two voices at once** (live mode): the approval question is now read by the Windows voice only after the character
    finished, stops when answered / when the character speaks / on stop (`LiveCompanion.AskAloudAsync`, OV-VOICE-1).
  - **Flag without crescent and star**: `create_image_composition` has `ellipse` and `star` (`rotate`) layers; test builds
    the Pakistan flag from the published construction (OV-FLAG-1).
  - **Map was dots on a grid**: `create_map` has `country` (outline, neighbours, sea, disputed areas). PNG only; SVG stays
    points only. Data: `src/VoxStride.Core/Creative/Data/outlines-ne50m.txt.gz` (132 KB, built by
    `tools/MapData/make_outlines.py` from natural-earth-vector ca96624; loaded on first use, never at startup) (OV-MAP-1).
- Owner findings 1–5 of 2026-12-02 are done (startup, dev set, delegation, Store, uncancelled CI). Audit:
  `docs/final/PRODUCT_AUDIT.md`. Source archive of 0.12.0 code: `VoxStride-source-21f28a2.zip` (sha256 7ad5c623…), not
  committed.

## 6. What is left

1. **Owner feedback** from his code review (coming) — highest priority.
2. Owner checks on his PC: OV-VOICE-1, OV-FLAG-1, OV-MAP-1, OV-STORE-1, startup on his PC, real voice/Urdu speech,
   own AI key, Paint/Photos opening PNGs (`docs/final/OWNER_VERIFICATION_CHECKLIST.md`).
3. Score the owner's independent acceptance commands when they arrive (seal first, then run once, 0 wrong actions).
4. Optional engineering: AppHost `tools-files-apps` startup phase (~18 ms); flags still depend on the AI choosing the
   right geometry (a library of exact national flags would be a product decision).
5. Needs an owner decision first: teaching mode (U8), safe build runner (U7, Windows Sandbox), OpenAI realtime (paid),
   map boundary convention (see §4), licence for selling (LICENSE is personal use; DejaVu licence text into root notices),
   code signing.
6. Known limits: Urdu text inside PNG pictures (font lacks some letters; SVG works); visual-quality gate not met
   (character masters); unseen-app, live concurrency, real cost and usability gates not measured (need owner PC/keys).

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
