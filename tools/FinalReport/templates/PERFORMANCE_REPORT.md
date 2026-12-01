# Performance report

All numbers come from the GitHub Windows runner (4 cores, WARP software rendering, no GPU, no microphone) or from the offline
harness (2 cores, Linux). They are **not** owner-PC measurements (OV-05). Single 60 s samples on shared runners vary by
±2–4 pp CPU for the 3D/2.5D modes between identical commits (`SCORECARD.md` §3).

## 1. Idle memory and CPU (installed app)

Gates (unchanged, never raised): working set < 180 MB and CPU < 2 % before and after setup.

{{idle_table}}

Start state of the first gate: `${ci.primary.idleStartState}`.

## 2. Startup and direct commands

{{smoke}}

Two runs of the same commit differ a lot (startup ${ci.46622873699.smoke.startupMs} vs ${ci.46625245237.smoke.startupMs} ms;
direct command p95 ${ci.46622873699.smoke.directCommand.p95Ms} vs ${ci.46625245237.smoke.directCommand.p95Ms} ms): this is
shared-runner noise, so neither an improvement nor a regression against the baseline is claimed; a matched series of clean
runs is needed (section 8 "Startup": not measured).

Baseline `d133566` (run 46424666391): startup 319.9 ms, direct command p50 9.5 / p95 12.8 ms (n=30), default idle 177.6 MB.

## 3. Installer, self-test and UI checks

{{installer_checks}}

## 4. Local orchestration latency

Commit ack p95 ${res.enqueue-status.commitAckMs.p95} ms, task enqueue p95 ${res.enqueue-status.enqueueMs.p95} ms, status
read p95 ${res.enqueue-status.statusReadMs.p95} ms, Stop → Cancelled p95 ${res.cancel-observed.classicCancelMs.p95} ms
(`MEASUREMENTS.md` §3). Tool selection: ${harness.metrics.U9-SELECTION-LATENCY}.

## 5. Not measured

Owner-PC CPU/GPU/memory per mode; real voice turn and barge-in latency; 30-turn live concurrency; owner-PC 2-hour soak
(the CI soak passed, run 46697890790); startup on the owner's PC (the matched CI series is in the gate table).

## 6. CI runs used

{{ci_runs}}
