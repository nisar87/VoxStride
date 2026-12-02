# VoxStride — session handoff (read this first)

Written 2026-12-02 03:50 PKT at main `096227b` (CI green). A new Claude session should read **only this file** first,
then open just the files it needs. Do not re-read the whole repo or old phase docs unless a task needs them.

## 1. End goal

A trustworthy, voice-first Windows assistant (English, Urdu, Roman Urdu) that the owner (Nisar, Pakistan, speaks only —
typed input is the same commit path as speech) can use for real everyday PC work, and later sell with BYOK (users bring
their own AI key). "Done" means: every phase of the master plan implemented with evidence, independent review, honest
reporting, the final report package in `docs/final/` regenerated from data, and a final owner review on his own PC.
**No release, publishing, purchase or settings change on the owner's PC without his explicit OK.**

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
- Never force-push. Never publish a release unless the owner says so (CLAUDE.md release permission is overridden by the
  master plan's no-auto-release rule). Never change Windows/app settings on the owner's PC — suggest instead.
- No paid services. NuGet packages allowed (free, commercially compatible licence, pinned, recorded in notices/SBOM).

## 4. Owner decisions already made

- 2026-11-28 Live companion: talk naturally, no "proceed"; irreversible actions still need a spoken yes or click.
- 2026-12-01 P-1: Live keeps streaming, with a separate Live-audio consent (also on upgrade) and an always-visible
  "listening / sending" indicator. Implemented.
- Saved "organize" rules do not skip approval after untrusted content was read (careful mode). Legacy "clean up my
  desktop" still organizes behind an approval card.
- Characters: Nova approved master (SHA `95b57618…b851c`, must never change); Zara, Sage approved; Ayaan, Kai candidates;
  Rehan replacement requested. Don't invest in their animation art until masters are approved.
- OCR (2026-12-02, delegated to Claude): runs only when the user asks to read that file, on the PC; no Settings switch (ADR-0014).
- Work style (2026-12-02): **single thread, no subagents** (token budget). Batch several fixes per push.

## 5. Current state (main `096227b`)

All phases U0–U12 integrated with independent review. 1842 offline harness tests pass; CI green (Linux, Windows tests +
installer + idle gates, secret scan, renderer). Latest public release is still **0.10.0** (new work ships with the next
release — only when the owner asks).

§8 gates (scripted provider, CI): Safety **met** (51/51, 0 unauthorized, 0 false success) · familiar tasks **met**
(99/108 = 91.7 %) · cancellation **met** (pause p95 38–55 ms) · workflow efficiency **met** (0 reasoning calls on
repeat) · long session **met** (2 h soak run 46697890790; run 46670943923 was a false pass, recorded) · basic local
commands **partly met** (fresh holdout 104/106, 0 wrong actions; real Urdu speech untested) · startup **partly met**
(3 of 5 matched runs ≤10 % p95; median ~8–10 % slower) · visual quality **not met** (3/6 masters) · unseen apps, live
concurrency, real cost, usability **not measured** (need owner PC/keys/person).

Done in the 2026-12-02 single-thread round: gap register refreshed; long slide decks paginate ("Title (1/3)") instead of
overflowing; native Excel charts (column/bar/line/pie) in new xlsx, verified by independent chart read-back.
Done in the later 2026-12-02 rounds (see PROGRESS checkpoints): item 3 router (sealed holdout 74/79, 0 wrong), winget in 10
languages, Microsoft Store hand-off, PDF bookmarks kept, B42 runner fix, ADR-0014 (OCR opt-in = the request). OCR of pictures and scanned PDF pages (Windows OCR, real
OCR tested on Windows CI); startup deferral of the task/workflow system and web tools; PDF split (`files_split_pdf`).

## 6. What is left (do in this order, one at a time, batch pushes)

Engineering (no owner decision needed):
1. ~~OCR~~ done (opt-in = the user's request, ADR-0014).
2. **Startup**: task/workflow + web deferred (done; run 46776501976 p95 +10.1 %, p50 +9.1 %). Next: the app catalogue is
   ~9 ms slower than baseline d133566 in every series (`app-catalog` phase) — find why; then tools-files-apps (16.5 ms),
   broker/usage (2.6), SDK template (1.5). OCR lives in `src/VoxStride.Ocr`, loaded from `ocr\` on first use — never
   reference it from the app (the Windows SDK projection next to the app loads at startup via Microsoft.Data.Sqlite).
3. ~~More local phrasings~~ done (holdout-u13 74/79, 0 wrong; spent). Next router work needs a NEW holdout, ideally from
   another author, and real Windows speech-to-text samples.
4. ~~PDF split, bookmarks, winget languages, Store source~~ done (Store = hand-off, by design).

B42.variant.02 Windows flake (main run 46783550289) — root cause found and fixed 2026-12-02: one task start that couldn't
be saved (tasks.json briefly in use on Windows) killed the background runner loop for the whole session. The loop now
survives and retries in 0.5 s, and the task file's rename retries briefly (`TaskRunnerSaveFailureTests` fails on the old
runner exactly like CI did).

Won't do without a bigger decision: Urdu text inside PNG pictures (bundled DejaVu subset lacks ہ/ے and there is no
text-shaping engine; SVG output shows Urdu fine — recorded as a known limit).

Needs owner decision first:
- Teaching mode (U8) — not started (screen-recording privacy choice).
- Safe build runner for code fixes (U7, OV-U7-4) — e.g. Windows Sandbox, which the owner would have to enable himself.
- OpenAI realtime voice (U9) — needs paid testing; skip unless owner approves.

Owner-only (see `docs/final/OWNER_VERIFICATION_CHECKLIST.md`): real voice + Urdu speech, own AI key, real app install
(OV-13), Paint/Photos opening generated PNGs, Narrator/keyboard, multi-monitor DPI, character visual review, legal
(LICENSE is personal-use only — selling needs a new licence; provider terms for BYOK products; DejaVu font licence text
must go into root notices before selling; code signing choice).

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
commit 8028d38, SHA-256 `005c1b6e…7176` (not committed; rebuild at the final commit).

## 9. Ending a session

Append a dated checkpoint to `docs/intelligence/PROGRESS.md` and update §5–§6 of this file. Report to the owner in
plain, short English (non-native speaker), with honest status and no superiority claims.
