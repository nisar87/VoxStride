# Performance baseline (U0)

**Baseline commit:** `d133566fc5deadbdb632ec8db90ffa7030057ca9` (`main`, v0.10.0)
**Evidence:** CI run [46424666391](https://github.com/nisar87/VoxStride/actions/runs/46424666391), green, 2026-11-30 13:04 UTC

**Environment:**
- GitHub-hosted Windows runner, 4 cores, no GPU (Direct3D on WARP software rendering), no microphone, no audio device.
- Installed build from the Inno Setup installer.
- No reasoning provider configured: deterministic and scripted paths only.
- Character package: `nova_review.vxart` (Nova production art, development mouths).

**Not measured here.** These are owner or hardware gates:
- the owner's PC;
- a physical GPU;
- real microphone-to-speaker latency;
- live Gemini, OpenAI or Claude services;
- multi-monitor and DPI hardware.

## Tests at the baseline

| Suite | Result |
|---|---|
| Core (xUnit, Windows and Linux) | 577 / 577 passed, 0 skipped |
| Persistence (SQLite) | 5 / 5 |
| Windows integration | 35 / 35 |
| Installer: install, smoke, companion self-test, idle, per-mode, demo recording, uninstall | passed |
| Vulnerable packages, secret scan | clean |

## Latency (installed build, smoke test)

| Metric | Value |
|---|---|
| Startup to ready | 319.9 ms; working set at that point 76.5 MB |
| Direct deterministic command, commit → verified | p50 9.5 ms, p95 12.8 ms (30 runs) |
| Earlier record (progress.md, older run) | p50 5.7 ms, p95 8.5 ms |

## Idle resources

| Measurement | CPU (avg) | Working set | Private | Window |
|---|---|---|---|---|
| Default idle gate (`--background`, after the self-test steps) | 1.05 % | **177.6 MB** (gate < 180 MB) | — | 60 s after a 20 s settle |
| Classic, companion visible | 0.29 % | 129.1 MB | 46.7 MB | 30 s after a 20 s settle |
| Premium | 0.69 % | 144.3 MB | 63.1 MB | same |
| Artistic 2.5D (Nova art) | 3.07 % | 260.2 MB | 180.8 MB | same |
| Cinematic 3D (WARP) | 9.79 % | 224.8 MB | 134.3 MB | same |

The Artistic and Cinematic renderers draw 11 and 8 states, at frame times of 87.4 / 102.1 ms and 4.9 / 5.7 ms (median / p95, WARP, 360×450).

Run-to-run variation in single CI samples on the same commit range:
- Artistic CPU: 3.05–3.31 %.
- Default idle working set: 176.8–180.2 MB.

## Findings that bound later phases

1. **The default idle gate has almost no headroom, and its starting state is undefined.**
   - It measures 176.8–180.2 MB against a 180 MB limit. One `main` run failed at 180.1 MB (run 46350860831).
   - It runs right after the self-test and demo, using whatever `settings.json` those steps leave. A fresh install defaults to Classic, which measures 129.1 MB.
   - The difference (≈48 MB) is unexplained. A plausible cause is the first-run setup window or a renderer left selected.
   - The master plan budgets ≤ 25 MB idle for the task engine. That is not achievable against this gate as it stands.
   - **Action (U0/U1):**
     - make the idle gate's starting state explicit and logged;
     - attribute the 48 MB;
     - reduce real idle memory rather than raise the 180 MB threshold.
2. **Direct-command latency rose from p95 8.5 ms to 12.8 ms between the older record and this baseline.** Both are far inside the 2 s target. Track it in U2/U9 as the reference for "no regression of deterministic commands".
3. **The Artistic mode costs ~131 MB more working set than Classic.** That is the 2048² atlas with its CPU copies plus 18.7 k triangles. A candidate optimisation, if owner-PC measurements require it, is releasing the CPU atlas copy after upload.

## Measurement rules for later phases

- Compare only against this commit or a later recorded baseline, with the same runner type, mode, character package and workload.
- Report p50/p95 with sample counts. Separate WARP CI numbers from physical-PC numbers.
- Do not change any threshold to obtain a pass. An exception needs an ADR, evidence and an owner decision.
