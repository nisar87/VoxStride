# Intelligence track: progress and restart checkpoint

| | |
|---|---|
| Branch | `feature/universal-desktop-intelligence` (worktree `/home/claude/vs-udi`), based on `main` at `d133566` |
| Latest verified SHA | `d133566` (baseline, CI 46424666391). U0 commit `8f3954d`: CI pending at the time of writing. |
| Character track | Separate: `feature/cinematic` and `feature/character-profiles`. Visual gate open (Nova body kit, five masters) |
| Releases | None (the master plan suspends the standing release permission) |

## Phase status

| Phase | Status | Evidence | Next action |
|---|---|---|---|
| U0 Baseline, inventory, harness, research | IN_PROGRESS → exit pending CI | `CAPABILITY_INVENTORY.md`, `PERFORMANCE_BASELINE.md`, `BENCHMARK_PROTOCOL.md` (4 runnable cases pass), `THREAT_MODEL.md`, `competitive-matrix.md`, `GAP_REGISTER.md` | CI green on the U0 commit → merge → `phases/U00.md` |
| U1 Scoped authorization and verified effects | IN_PROGRESS | Slice 1 (S-01..S-04): durable bounded dedupe, bounded verification, schema redaction, reconciliation of every interrupted effect; 5 tests; harness 587/587; independent review running | Review fixes → commit → slice 2 (S-05 task grants and resource scope, S-06 revalidation before write, S-07 per-tool verifier audit), G-02 idle memory |
| U2–U12 | NOT_STARTED | — | In dependency order (master plan §6) |
| Character gate (U10) | BLOCKED on owner art | `docs/VoxStride_Character_Production_Benchmark.md` | Batch tool ready (`charkit batch`) |

## Restart checklist (for a new session)

1. Run `cd /home/claude/voxstride && git fetch origin`. If the worktree is gone: `git worktree add /home/claude/vs-udi feature/universal-desktop-intelligence`.
2. Read this file, `MASTER_PLAN.md` §5–§6, `GAP_REGISTER.md` and `THREAT_MODEL.md`.
3. Check CI for the branch head: `gh run list --repo nisar87/VoxStride --branch feature/universal-desktop-intelligence --limit 3`.
4. Run the offline tests: `dotnet run --project tools/LocalTestHarness` (NuGet is blocked in the sandbox; CI runs real xUnit on Linux and Windows).
5. Continue with the "Next action" of the first phase that is not complete. Never mark owner, hardware or art gates as passed.
