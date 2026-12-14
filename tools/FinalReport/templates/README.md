# VoxStride final delivery package

Master plan section 13 ("Final delivery definition"), section 11.2/11.3 and U12. CI run [${ci.primary.run}](${ci.primary.url}) on `${ci.primary.branch}` at `${ci.primary.sha}` (${ci.primary.conclusion}).
**The offline harness numbers are older than the CI numbers**: the harness was last run at `${harness.commit}` and the product code has changed since (it could not be re-run for the external-audit fixes of 2026-12-14). Current test totals are those of the CI run.

**What this package is.** An honest record of what VoxStride does today, with evidence. It is **not** a release, not an
acceptance by the owner, and not a claim that VoxStride can do every task. No release, tag, publish or purchase was done.

**Evidence rules used everywhere.** Every number names its source (CI run id, test, data file). "Scripted provider" results
prove orchestration, verification and safety through the real product code, not model intelligence. Items that need the
owner's PC, microphone, displays, AI keys or judgement are **owner verification**: they are never counted as passed.

## Documents

| Document | Content |
|---|---|
| [IMPLEMENTATION_AND_ACCEPTANCE_REPORT.md](IMPLEMENTATION_AND_ACCEPTANCE_REPORT.md) | Phase by phase U0–U12 and character gates C0–C7, exit gates, section 8 gate table |
| [TRACEABILITY_MATRIX.md](TRACEABILITY_MATRIX.md) | Requirement → code → tests → evidence, reconciled with `docs/intelligence/TRACEABILITY.md` |
| [CAPABILITY_INVENTORY.md](CAPABILITY_INVENTORY.md) | Every registered tool: family, risk, mutates, task/live policy, desktop claims, verification method |
| [REVIEW_FINDINGS_AND_RESOLUTIONS.md](REVIEW_FINDINGS_AND_RESOLUTIONS.md) | All review tables of all phases, open items explicit |
| [MEASUREMENTS.md](MEASUREMENTS.md) | Task success, latency p50/p95, cancel, voice/API/token/cost, idle/startup/resources |
| [COMPETITOR_COMPARISON.md](COMPETITOR_COMPARISON.md) | Measured vs not tested; claims cited as claims |
| [CHARACTER_STATUS.md](CHARACTER_STATUS.md) | Six characters, masters, hashes, provenance, asset tracker |
| [SECURITY_REPORT.md](SECURITY_REPORT.md) | Safety invariants, threat findings, adversarial results, open risks |
| [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md) | Idle, startup, per-mode resources, latency against the baseline |
| [PRODUCT_AUDIT.md](PRODUCT_AUDIT.md) | Consolidated audit of the whole product against both master plans: every phase, case, gate, original requirement and tool, with grade, remaining work and what needs the owner |
| [LIMITATIONS.md](LIMITATIONS.md) | Known limits and gaps, with where they are tracked |
| [OWNER_VERIFICATION_CHECKLIST.md](OWNER_VERIFICATION_CHECKLIST.md) | One ordered, plain-language checklist of everything only the owner can do |
| [DEMO_EVIDENCE.md](DEMO_EVIDENCE.md) | Which visual evidence exists in CI, and which recordings the owner must make |

## Key results (details and sources in the documents)

{{gate_compact}}

## Sanitized source archive

Built with `tools/SourceArchive/make_source_archive.py` (policy v${archive.policyVersion}) at commit `${archive.commit}`:
`${archive.zip}`, SHA-256 `${archive.sha256}`; manifest `${archive.manifest}` (SHA-256 `${archive.manifestSha256}`);
${archive.included} files included, ${archive.excluded} excluded:

{{archive_reasons}}

The zip is not committed (it is delivered separately). Two builds at the same commit produced the same SHA-256. Rebuild:
`${archive.command}`.

## How to refresh these numbers

Everything above is generated. After new branches land on `main`:

```
git checkout main && git pull
dotnet run --project tools/CapabilityInventory -c Release -- . docs/final/data/inventory.json
INTELLIGENCE_RESULTS_DIR=/tmp/vs-results dotnet run --project tools/LocalTestHarness -c Release > /tmp/harness.log
python3 -I tools/FinalReport/make_final_report.py ingest-harness /tmp/harness.log --results /tmp/vs-results
gh run view <RUN> --repo nisar87/VoxStride --log > /tmp/ci.log
gh api repos/nisar87/VoxStride/actions/runs/<RUN>/jobs -q .jobs > /tmp/jobs.json
gh api repos/nisar87/VoxStride/actions/runs/<RUN>/artifacts -q .artifacts > /tmp/arts.json
python3 -I tools/FinalReport/make_final_report.py ingest-ci /tmp/ci.log --run <RUN> --sha <SHA> --branch main --conclusion success --jobs /tmp/jobs.json --artifacts /tmp/arts.json --primary
python3 -I tools/SourceArchive/make_source_archive.py --repo . --commit <SHA> --out <outdir>/VoxStride-source-<sha7>.zip
python3 -I tools/FinalReport/make_final_report.py ingest-archive <outdir>/VoxStride-source-<sha7>.MANIFEST.json <outdir>/VoxStride-source-<sha7>.zip.sha256 --zip-name VoxStride-source-<sha7>.zip
python3 -I tools/FinalReport/make_final_report.py render     # and `check` to confirm the docs match the data
```

Hand-maintained inputs (each cites its evidence): `docs/final/data/phases.json` (phase status), `gates.json` (section 8
verdicts; measured values are references into the data), `owner_checklist.json` (rendering fails if any `OV-*` id in
`docs/` is not covered), `traceability_extra.json`. Review status in `phases.json`/`gates.json` after a refresh: a number
changes automatically, a verdict does not.
