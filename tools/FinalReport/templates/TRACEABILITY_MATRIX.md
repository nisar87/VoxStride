# Traceability matrix

Source rows: `docs/intelligence/TRACEABILITY.md` (copied verbatim), plus rows that are not there yet. The last column
reconciles each row with the evidence at `${harness.commit}`. Earlier product requirements remain in `docs/traceability.md`.

{{traceability}}

## Reconciliation summary

- `TRACEABILITY.md` and `capabilities.json` are owned by the coordinator; this package does not edit them. The rows marked
  "added in the final package" and the reconciliation notes should be copied there at the next integration.
- Statuses never move to `VERIFIED_LIVE` or `ACCEPTED` here: no live-provider or owner acceptance evidence exists.
