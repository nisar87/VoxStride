# Implementation and acceptance report

CI [${ci.primary.run}](${ci.primary.url}) on `${ci.primary.branch}` at `${ci.primary.sha}`: ${ci.primary.conclusion}. Offline harness, last run
at the older commit `${harness.commit}`: ${harness.passed}/${harness.total} passed, 0 skipped (command `${harness.command}`).
**The offline harness numbers are older than the CI numbers**: the harness was last run at `${harness.commit}` and the product code has changed since (it could not be re-run for the external-audit fixes of 2026-12-14). Current test totals are those of the CI run.
Status levels are those of master plan 5.1: `NOT_STARTED`, `IN_PROGRESS`, `BLOCKED`, `IMPLEMENTED_UNVERIFIED`,
`VERIFIED_FIXTURE`, `VERIFIED_WINDOWS` (GitHub Windows runner, not the owner PC), `VERIFIED_LIVE`, `ACCEPTED`.
**No phase is `VERIFIED_LIVE` or `ACCEPTED`**: no real AI provider, real microphone or owner acceptance run has been done.

Character gates C0–C7 are the production gates N0–N7 of `docs/VoxStride_Artwork_Driven_Character_Production.md` (the
repository names them N0–N7).

## 1. Summary per phase

{{phase_summary}}

## 2. Master plan section 8 gates

`met` is always within its stated scope (scripted provider, CI runner). Owner, hardware and live-provider items are never
counted as met.

{{gate_table}}

### Gates not met: failing cases and their class

{{not_met_detail}}

For the gates that are "not measured": unseen apps = (b) live provider + (c) scripted planner (its lexicon makes success
circular); live concurrency, cost, voice latency = (b) owner hardware and keys; usability = (b) fresh-user walkthrough.

## 3. Exit gates per phase

{{phase_details}}

## 4. What changed from the audited baseline

Baseline: `d133566` (v0.10.0, 37 registered tools, harness 577/577, `PERFORMANCE_BASELINE.md`). Now: ${inv.registered}
registered tools (`CAPABILITY_INVENTORY.md`), harness ${harness.passed}/${harness.total}, durable tasks, scoped grants,
generic Windows operator, private web reader, document readers/writers, PC diagnosis, code/creative/SDK tools, memory v2 and
workflows, tool selection and usage budgets, task center, typed acceptance suite. Already working at the baseline and
preserved: explicit-commit classic mode, live companion, broker pipeline, file organisation with undo, character modes.

## 5. Integration state

All planned branches are on `main` (U11-D local routes, packages, image/PDF, live-test race fix). Final base: `main`
`c215f27`, merged into `feature/u12b-final-package` (offline harness at `${harness.commit}`, same product code). **`main` CI
at `c215f27` (run 46663593785) is red**: the Windows test step failed only on `U11CMeasurementTests.Cancel_observed_latency`
(task Pause p95 571.9 ms > 250 ms); every other job passed. Installer and idle numbers come from the later run
${ci.primary.run} on `${ci.primary.branch}` at `${ci.primary.sha}` (newer product code than that base).
