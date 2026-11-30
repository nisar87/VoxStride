# Traceability: intelligence track

Each row runs from a requirement in `MASTER_PLAN.md` to its implementation, its tests, its evidence and its status. The status levels are those of master plan §5.1. Earlier product requirements remain in `docs/traceability.md`.

| Req | Requirement | Implementation | Tests | Evidence | Status |
|---|---|---|---|---|---|
| U0-INV | Capability inventory generated from the real tool definitions | `tools/CapabilityInventory` (reflection) → `capabilities.json`, `CAPABILITY_INVENTORY.md` | n/a (generator output reviewed) | 37 tools, 37 registered in `AppHost` | VERIFIED_FIXTURE |
| U0-BASE | Performance baseline at an exact SHA | `PERFORMANCE_BASELINE.md` | CI installer job | Run 46424666391 at `d133566` | VERIFIED_WINDOWS (CI runner; owner PC open) |
| U0-HARN | Benchmark case manifests, independent verifiers, result records | `tests/fixtures/intelligence/`, `tests/VoxStride.Tests/Intelligence/` | `BenchmarkCaseTests` (manifest contract, B03, B06, A02, A03) | Local harness 582/582; CI pending | VERIFIED_FIXTURE |
| U0-SEC | Safety core review with findings S-01..S-07 | `THREAT_MODEL.md` | — | Source review at `d133566` | IMPLEMENTED_UNVERIFIED (independent review pending) |
| U0-COMP | Dated competitor evidence, gap register | `competitive-matrix.md`, `competitors.json`, `GAP_REGISTER.md` | — | Desk research 2026-11-30 | IN_PROGRESS |
