# Intelligence track: progress and restart checkpoint

| | |
|---|---|
| Branch | `feature/universal-desktop-intelligence` (worktree `/home/claude/vs-udi`), rebased on `main` at `97c8f7d` |
| Latest verified SHA | `2f0978a` on `main` (U0 + U1), CI 46443295754 green on every job. Idle after setup 142.6 MB working set / 48.6 MB private (gate 180 MB): 37 MB headroom, so the task engine's 25 MB idle budget fits (G-02 resolved by measurement) |
| Character track | Separate: `feature/cinematic` and `feature/character-profiles`. Visual gate open (Nova body kit, five masters) |
| Releases | None (the master plan suspends the standing release permission) |

## Phase status

| Phase | Status | Evidence | Next action |
|---|---|---|---|
| U0 Baseline, inventory, harness, research | COMPLETE | `phases/U00.md`; merged `97c8f7d` | — |
| U1 Scoped authorization and verified effects | COMPLETE (S-05 continues in U2) | Slice 1 (S-01..S-04) merged `97c8f7d`: durable bounded dedupe, bounded verification, schema redaction, reconciliation; 10 tests; review findings fixed; CI green | Slice 2 (local, review pending): S-06 recheck-before-write for recycle folders/links and copy sources; S-07 verified-effect audit and broker invariant (unconfirmed change = Partial); memory-loss defect fixed; G-02 second idle gate (steady-state background, same 180 MB limit); harness 598/598 | Independent review → fixes → CI → merge. Then S-05 with the U2 task engine; G-02 memory reduction if the new gate shows < 25 MB headroom |
| U2 Persistent task orchestrator and live delegation | IN_PROGRESS — slice 2 implemented, review fixed, CI pending | Slice 1 (durable tasks, grants, locks, recovery) merged `0de4c66`. Slice 2: shared status vocabulary (verified / completed / partially completed / unverified "Action attempted; outcome could not be verified." / failed / cancelled) on every surface; desktop interaction locks in ToolBroker (keyboard, mouse, focus, clipboard, windows, browser, files, memory); background tasks through the planner with task_delegate/status/control/instruct from the user's own words; careful mode in tasks after untrusted reads; restart recovery without replay. Independent review: 1 critical, 7 important, 6 minor — fixed (see U02 record when closed). Harness 653/653 | CI → merge → `phases/U02.md`. Open limits listed below |
| U3–U12 | NOT_STARTED | — | In dependency order (master plan §6) |
| Character gate (U10) | BLOCKED on owner decision + art (five premium masters received as candidates 2026-11-30) | `docs/VoxStride_Character_Production_Benchmark.md` | Batch tool ready (`charkit batch`) |

## Restart checklist (for a new session)

1. Run `cd /home/claude/voxstride && git fetch origin`. If the worktree is gone: `git worktree add /home/claude/vs-udi feature/universal-desktop-intelligence`.
2. Read this file, `MASTER_PLAN.md` §5–§6, `GAP_REGISTER.md` and `THREAT_MODEL.md`.
3. Check CI for the branch head: `gh run list --repo nisar87/VoxStride --branch feature/universal-desktop-intelligence --limit 3`.
4. Run the offline tests: `dotnet run --project tools/LocalTestHarness` (NuGet is blocked in the sandbox; CI runs real xUnit on Linux and Windows).
5. Continue with the "Next action" of the first phase that is not complete. Never mark owner, hardware or art gates as passed.

## U2 known limits (recorded, not hidden)

| Limit | Impact | Resolution |
|---|---|---|
| On-screen element tools (ui_observe/invoke/set_value/type_text/click/capture, browser_observe/click/fill/back) are excluded from background tasks | Tasks can use files, documents, apps, editor, browser open/search, but cannot drive arbitrary app UIs | U3: per-task UI and browser sessions (own element-id snapshots), then re-enable under careful mode |
| Manifest-based file operations (desktop organisation, undo, temp cleanup) and memory are excluded from tasks | These stay conversation-only | Tools that declare their exact targets; revisit in U6/U8 |
| A conversation command waits at most 3 s for the desktop while a task holds it, then says it is busy | No stall, but the command is refused | Task steps yield to the conversation at step boundaries (U9 responsiveness work) |
| Conversation history marks classify without the error code (a declined step shows as failed there; the journal says cancelled) | Cosmetic inconsistency in History only | Store the error code with history steps (persistence schema change) |
| Live goals use the words heard up to the tool call (now extended as more words arrive within the same turn) | A goal could still miss words spoken after the call | Owner verification with real live voice (OV list) |
| Real Windows verification of tasks (three-app assignment) | Not run in CI: needs a real AI provider and desktop | Owner verification; CI covers the engine end to end with a scripted planner |
