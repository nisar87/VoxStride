# G-02 — Idle memory (first-run and after-setup)

Branch `feature/idle-memory` (from `main` fe0de35). No threshold, test limit, gate start state or measurement timing
was changed. No working-set trimming (`EmptyWorkingSet`/`SetProcessWorkingSetSize`), no induced GCs.

## Problem

`idle-working-set-below-180mb` (scripts/Test-Installer.ps1) measures the installed app 80 s after start in the
first-run state (`FirstRunCompleted=False`: Control Center + modal setup wizard + companion). It measured
177–181 MB and failed intermittently on `main` (180.3 MB at fe0de35).

## Attribution (new diagnostics)

`src/VoxStride.Desktop/MemoryReport.cs` (+ pure logic `src/VoxStride.Core/Diagnostics/WorkingSetAttribution.cs`) writes
`logs\memory-report.txt` when the app is started with `--memory-report` or `VOXSTRIDE_MEMORY_REPORT=<seconds after
start>` (off by default; read-only). It contains process counters, GC heap, JIT totals, managed-allocation milestones
during startup, native heaps (HeapSummary), loaded assemblies, open windows, WPF render tier, and every resident page
(QueryWorkingSet) attributed to its module, mapped file, W^X section or private reservation class.
Test-Installer.ps1 sets the variable so the report is taken at 88 s (after the 80 s measurement; 56 s in the mode
loop, measured at 50 s) and prints it as `MEMORY-REPORT [...]` lines before the gates (logging only).

Baseline, first-run (CI run 46515797660, all diagnostics, reductions reverted): WS 184.7 MB in the report =
images 88.3 MB (83.6 shareable: CoreLib 9.1, PresentationFramework 7.6, PresentationCore 4.8, **Windows Forms
2.9 + Forms.Primitives 0.8 + Drawing.Common 0.4 + GDI+ 0.5**, windows.storage 2.6, WARP/D3D9/D3DCompiler 4.8 …),
private 57.9 MB (native process heap 27.8 MB resident / 18.0 MB allocated; GC heap 21.7 MB; small reservations 7.8),
mapped no-file sections 30.1 MB (27.5 read-write: WARP/D3D9 surfaces on the GPU-less runner, render tier 2, plus
runtime W^X data views; 4.9 executable W^X code view). JIT: 6 360 methods, 3.4 s JIT time. Managed allocations:
20.7 MB with no GC at all by 88 s, so nearly all of it stays resident.

## Changes and measured effect (CI, ws = working set at the gate)

| # | Change (commit) | First-run ws / private | After-setup ws / private | Classic mode ws |
|---|---|---|---|---|
| – | Baseline (main fe0de35, run 46468952060 / 46461947408) | 180.3 / 72.6 (177.1 / 69.6) | 143.4 / 51.3 | 130.1 |
| – | Baseline with diagnostics (run 46515797660) | 179.6 / 71.8 | 145.7 / 52.1 | 133.1 |
| C1 | Companion built after first-run setup, not behind the modal wizard (9dd5589) | | n/a (after setup unchanged) | |
| C2 | `TieredPGO=false` (65ae4ca) | C1+C2: **157.0 / 57.2** (run 46499482035) | 143.5 / 52.5 | 129.5 |
| C3 | Tray icon on Shell_NotifyIcon, Windows Forms no longer loaded (c7b70b9) | C1+C2+C3: **146.8 / 56.2** (run 46502327229) | **133.0 / 49.7** | 119.6 |
| – | Final, branch head (run 46518462237, all jobs green) | **146.9 / 56.9**, cpu 0.14 % | **133.7 / 50.3**, cpu 0.53 % | 120.1 |

Per-change attribution from the reports:
- C1 (first-run only): the CompanionWindow, character art, BlurEffects and its 10 fps timer are gone while the wizard is
  open. First-run −22 MB together with C2 (C2 alone ≈ −2 MB after setup), and idle CPU 1.18 % → 0.14 %.
- C2: JIT methods 6 360 → 3 365 (first-run) / 5 329 → 4 022 (after setup), JIT time 3.4 s → 0.8 s / 2.7 s → 1.2 s;
  W^X code view 4.9 → 2.6 MB. Small memory effect (≈ 2 MB), large CPU effect. It returns to the .NET 7 default (hot
  ReadyToRun code goes straight to optimized tier-1 code without an instrumented tier). Steady-state code is still
  fully optimized; no latency-sensitive path depends on PGO-specific optimizations. Separately revertible.
- C3: System.Windows.Forms, its primitives, System.Drawing.Common, GDI+ and System.Private.Windows.Core no longer load
  (−5 MB images plus loader heaps and WinForms' native window/theming): −10 MB first-run, −10.5 MB after setup,
  −13.5 MB classic mode. Same menu items, left click/Enter opens VoxStride, right click/menu key shows the menu,
  update balloon opens System, icon re-added when Explorer restarts. UseWindowsForms stays on only because the
  companion self-test writes PNGs with System.Drawing (self-test path only).

Startup time ("startup complete in N ms", same runner type): baseline 502 ms (first-run) / 434 ms (after setup);
with the changes 277–426 ms / 233–375 ms (final run: 277 / 233 ms). Not worse.

Final MODE-RESOURCES (run 46518462237): classic 0.25 % / 120.1 MB / 44.8 MB private; premium 0.16 % / 124.9 / 50.5;
cinematic 6.02 % / 219.5 / 137.7; artistic 2.4 % / 252.7 / 180.9 (baseline run 46515797660: 133.1, 137.2, 228.3, 262.6).

## Review round (independent review, after the first report)

- **C2 TieredPGO=false: REVERTED** (2e0d539). Its memory gain (~2 MB) is within run-to-run noise and its effect on
  long-running hot paths (lip-sync and audio loops, SSE parsing) was not measured; voice responsiveness has priority.
  The C2 rows above are kept as history; the final numbers below are without C2.
- Tray icon hardening: failed NIM_ADD falls back to NIM_MODIFY, NIM_SETVERSION always sent, later updates retry the
  add, TaskbarCreated deletes then re-adds, Dispose always deletes, icon sized for the system DPI and reloaded on
  TaskbarCreated/display change (LoadIconMetric needs a module resource; the icon ships as a file), exceptions in
  menu actions are logged instead of ending the app, the double NIN_KEYSELECT for Enter opens VoxStride once.
- C1 behaviour note: when the wizard closes, the deferred companion starts with the normal start rules. If a Gemini
  key already exists (e.g. kept in Credential Manager from an earlier install) AND the user ticked microphone consent
  in the wizard AND "start listening" is on and the mic is not muted, the live conversation starts when the wizard
  closes (before G-02 it would start at the next launch; on main it would even have started behind the wizard if
  consent had been given earlier). Closing the wizard without saving leaves microphone consent off, so no microphone
  or audio starts without the consent tick. The deferred companion is opened in a `finally`, so a wizard exception
  does not lose it.
- `memory-report.txt` is never written unless asked for, and the troubleshooting zip (DiagnosticsReport.Export)
  includes only the voxstride*.log files, not the report. The report holds module/file names and window type names,
  no user content.
- The "app catalog built" milestone now says "app catalog build Faulted/Canceled" when the build did not finish.

## Merged with main a11b42d (U2–U6), without C2 — the measurement that counts

CI run 46523244359 (attempt 2; attempt 1 failed only on the timing-sensitive U5 test
`DocumentReviewTests.F2_the_broker_timeout_interrupts_a_read_in_progress`, unrelated to G-02; it passed on rerun).
For comparison, main a11b42d itself fails the first-run gate at 183.6 MB (run 46521024431).

| State | ws / private | cpu | startup complete |
|---|---|---|---|
| First run | **148.4 / 56.7 MB** | 0.22 % | 328 ms |
| After setup | **137.0 / 49.7 MB** | 0.79 % | 235 ms |
| Classic / premium / cinematic / artistic | 124.5 / 130.5 / 224.3 / 256.5 MB ws | 0.42 / 0.49 / 5.73 / 1.71 % | 231 ms (classic) |

Windows tests 1046/1046 + 47 + 6 passed; offline harness 1046/1046.

## Not reduced, and why
- ~17–23 MB of read-write no-file sections and the WARP/D3D9/D3DCompiler images: WPF renders through D3D9 on the
  WARP software adapter on the GPU-less CI runner (render tier 2). On a PC with a GPU these surfaces live in video
  memory. Forcing software rendering would only flatter CI, so it was not done.
- Native process heap (~13–14 MB allocated): WPF composition, DirectWrite, WARP, SAPI, SQLite. No single owner large
  enough to remove without functional loss.
- Managed garbage from startup (~10–15 MB, never collected because the app goes idle before the first gen-0 GC;
  workstation GC has no supported gen-0 budget setting). The app catalog build allocates ~2.7–3.5 MB of it; a
  lower-allocation catalog is a possible follow-up.
- icu.dll + icudtl.dat (~2 MB): `UseNls` would change globalization behaviour (Urdu/English), not done.
- Control Center pages: already lazy in practice (collapsed pages have no templates applied); splitting the XAML
  would save little.

## Tests
- `tests/VoxStride.Tests/Intelligence/G02IdleMemoryTests.cs` (3 tests: page attribution with the shareable bit,
  region caching over sorted pages, report format). Mutation-checked: reading bit 9 instead of bit 8 fails 2 tests;
  removing the region cache fails the caching test.
- Offline harness: 656/656 passed. Desktop code (MemoryReport, TrayIcon, App changes) compiles and runs only in CI.

## Owner verification
- Tray: left click, right-click menu (all 11 items), keyboard (Win+B, Enter, menu key), update balloon click, and
  icon returning after restarting Explorer.
- First run: companion appears when the setup wizard is finished, skipped or closed.

## For the coordinator
- AppHost.cs: one line changed in `StartAsync` (the `Apps.BuildAsync` call gets a `ContinueWith` milestone); no
  registration lines touched. App.xaml.cs: tray creation, `ShowSetup`, `OnStartup` milestones, `DescribeWindows`.
- GAP_REGISTER G-02: first-run idle 180 → 147 MB, after-setup 146 → 133 MB on CI (see table).
