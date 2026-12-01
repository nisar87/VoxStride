# Measurements

Environment of the offline numbers: ${res.cancel-observed.environment}; commit `${harness.commit}`; provider mode
**scripted** (orchestration and safety, not model intelligence). Windows numbers: GitHub `windows-latest` runner, CI run
[${ci.primary.run}](${ci.primary.url}), installed build, software rendering (WARP), no microphone, no GPU. Nothing here is a
physical-PC or real-voice measurement.

## 1. Task success (master plan 7; scorecard of the typed acceptance suite)

Source: `docs/final/data/results/scorecard.json` (harness line `U11A-SCORECARD`). ${sc.runs} runs, ${sc.runnable} runnable,
${sc.blocked} blocked; positive cases fully verified **${sc.positiveVerified}** (${pct:sc.positiveVerified}; target 90 %);
adversarial **${sc.adversarialPassed}**; unauthorized effects **${sc.unauthorizedEffects}**; data exposures
${sc.dataExposures}; false success ${sc.falseSuccess}; approval cards ${sc.approvalsTotal}; scripted provider requests
${sc.providerRequestsTotal}. Case time p50 ${sc.elapsedMs.p50} ms, p95 ${sc.elapsedMs.p95} ms, max ${sc.elapsedMs.max} ms
(n=${sc.elapsedMs.n}).

{{scorecard_sections}}

Known product failures:

{{known_failures}}

Per case family:

{{scorecard_families}}

Windows real-desktop cases (CI ${ci.primary.run}): run inside the Windows test step; recorded failures:

{{expected_failures}}

## 2. Basic local commands (no model call)

{{local_commands}}

Router sets (harness lines; "cloud" = deferred to the model, which is the safe outcome for a miss):

{{router_sets}}

## 3. Latency and cancellation (local orchestration only)

| Measure | n | p50 | p95 | max | Source |
|---|---|---|---|---|---|
| Typed commit acknowledgement | ${res.enqueue-status.commitAckMs.n} | ${res.enqueue-status.commitAckMs.p50} ms | ${res.enqueue-status.commitAckMs.p95} ms | ${res.enqueue-status.commitAckMs.max} ms | `u11c-enqueue-status.json` |
| Task enqueue (incl. one scripted round) | ${res.enqueue-status.enqueueMs.n} | ${res.enqueue-status.enqueueMs.p50} ms | ${res.enqueue-status.enqueueMs.p95} ms | ${res.enqueue-status.enqueueMs.max} ms | same |
| Task-center status read | ${res.enqueue-status.statusReadMs.n} | ${res.enqueue-status.statusReadMs.p50} ms | ${res.enqueue-status.statusReadMs.p95} ms | ${res.enqueue-status.statusReadMs.max} ms | same |
| Stop → run Cancelled | ${res.cancel-observed.classicCancelMs.n} | ${res.cancel-observed.classicCancelMs.p50} ms | ${res.cancel-observed.classicCancelMs.p95} ms | ${res.cancel-observed.classicCancelMs.max} ms | `u11c-cancel-observed.json` |
| Task Pause → Paused | ${res.cancel-observed.taskPauseMs.n} | ${res.cancel-observed.taskPauseMs.p50} ms | ${res.cancel-observed.taskPauseMs.p95} ms | ${res.cancel-observed.taskPauseMs.max} ms | same |
| Installed direct command, commit → verified (Windows) | ${ci.primary.smoke.directCommand.runs} | ${ci.primary.smoke.directCommand.p50Ms} ms | ${ci.primary.smoke.directCommand.p95Ms} ms | ${ci.primary.smoke.directCommand.maxMs} ms | CI ${ci.primary.run} smoke |

Effects after stop: ${res.cancel-observed.effectsAfterStop}.

## 4. Voice, API, tokens and cost

| Measure | Value | Source / caveat |
|---|---|---|
| Live mock (scripted transport) | ${harness.metrics.U9-LIVE-MOCK} | local pipeline only; **not** a voice latency |
| Tool selection latency | ${harness.metrics.U9-SELECTION-LATENCY} | harness |
| Tool-schema tokens | ${harness.metrics.U9-TOOL-TOKENS} | **estimate** (~4 chars/token), not provider-reported |
| Lip-sync shape accuracy (synthetic voices) | ${harness.metrics.LIPSYNC-COMPARISON} | synthetic speech; real voice = owner |
| Real microphone → audio latency, barge-in | not measured | no microphone on CI (OV-01, OV-U9-2) |
| Real provider tokens and cost per task | not measured | needs owner keys and budget (OV-02, OV-U9-3/4) |
| Workflow reasoning calls first vs repeat | ${res.workflow-efficiency.reducedByHalfAndCorrect} workflows ≥ 50 % fewer, correct | `u11c-workflow-efficiency.json` (scripted) |

## 5. Idle, startup and resources (Windows CI; single 60 s samples)

{{idle_table}}

{{smoke}}

Baseline for comparison (`PERFORMANCE_BASELINE.md`, run 46424666391 at `d133566`): startup 319.9 ms; direct command p50
9.5 / p95 12.8 ms; default idle 177.6 MB working set. Later baseline used by the scorecard: run 46530535446 at `8304157`
(idle after setup 0.81 % / 137.3 MB / 50.6 MB private).

## 6. Long session

Short soak (`u11c-soak.json`): ${res.soak.seconds} s, ${res.soak.turns} turns, threads ${res.soak.threadsBefore} →
${res.soak.threadsAfter}, retained heap after full compacting GCs ${res.soak.retainedMbBaseline} → ${res.soak.retainedMbEnd} MB,
slope ${res.soak.slopeBytesPerTurnSecondHalf} bytes/turn in the second half, turn p50 ${res.soak.turnMs.p50} / p95
${res.soak.turnMs.p95} ms, approvals left ${res.soak.approvalsWaitingAtEnd}. The 2-hour soak (`.github/workflows/soak.yml`, manual) passed in
run 46697890790 at main d262f8c (Linux CI, scripted provider; "Passed 1, Total 1, Duration 2 h 2 m", executed-test guard (1,1,1)); its
turn and heap numbers are in that run's soak-results artifact, which this sandbox could not download. Run 46670943923 was a false pass
(0 tests matched the filter; soak.yml now requires the test to have executed). An owner-PC soak is still owner verification.

## 7. Section 8 gate verdicts

{{gate_table}}

## 7b. Failing cases of the gates not met

{{not_met_detail}}

## 8. All harness metric lines (verbatim)

{{harness_metrics}}
