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
| U2 Persistent task orchestrator and live delegation | IN_PROGRESS | Slice 1 (local, review pending): `VoxStride.Core/Tasks` — task records and receipts with a strict state machine; scoped task grants minted only from the user's committed words, separate from turn authorization and void after a restart (S-05); durable JSON task store (atomic, damaged file kept aside, rollback on save failure); reader/writer resource locks with global ordering (reads overlap, writes exclusive, no deadlock, writers not starved); restart recovery without replay (B42); evidence-only status text. Independent review: 3 critical, 5 important, 7 minor findings — all fixed (only a running task may write; finishing revokes the grant before anyone is told; grants cannot be copied or widened; FIFO lock hand-off; hierarchical folder locks; durable flushed saves; incomplete records count as damage; completion needs a verified step). 22 tests; harness 620/620 | CI → merge. Slice 2: broker integration of task grants, step runner on the RunCoordinator planner with goal-level success predicates and bounded replans, live delegate/status/pause/cancel functions, Control Center task list |
| U3–U12 | NOT_STARTED | — | In dependency order (master plan §6) |
| Character gate (U10) | BLOCKED on owner decision + art (five premium masters received as candidates 2026-11-30) | `docs/VoxStride_Character_Production_Benchmark.md` | Batch tool ready (`charkit batch`) |

## Restart checklist (for a new session)

1. Run `cd /home/claude/voxstride && git fetch origin`. If the worktree is gone: `git worktree add /home/claude/vs-udi feature/universal-desktop-intelligence`.
2. Read this file, `MASTER_PLAN.md` §5–§6, `GAP_REGISTER.md` and `THREAT_MODEL.md`.
3. Check CI for the branch head: `gh run list --repo nisar87/VoxStride --branch feature/universal-desktop-intelligence --limit 3`.
4. Run the offline tests: `dotnet run --project tools/LocalTestHarness` (NuGet is blocked in the sandbox; CI runs real xUnit on Linux and Windows).
5. Continue with the "Next action" of the first phase that is not complete. Never mark owner, hardware or art gates as passed.
