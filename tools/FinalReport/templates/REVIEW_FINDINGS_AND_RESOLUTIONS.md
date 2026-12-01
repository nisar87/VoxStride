# Review findings and resolutions

Collected automatically from every review/bug/finding table in `docs/intelligence/phases/*.md` and the finding table of
`docs/intelligence/THREAT_MODEL.md`. Rows are quoted as written (long cells truncated). The **Open?** flag is a text
rule on the resolution column only (it starts with "Recorded", "Open", "Pending", "Blocked", or names an owner decision, and is not marked fixed); later fixes recorded elsewhere come from `docs/final/data/review_overrides.json` (each with its source). Read the row, not only the flag. Reviews were done by separate agent sessions or the coordinator; the
same-model independence limitation is recorded in the phase records.

Reviews written as bullet lists or tables without a "Finding" column are not tabulated here; read them in place:
`phases/U02.md` (Reviews), `phases/U10.md` (Independent review fixes), `phases/U11A.md` (integration fix table),
`phases/U11B.md` (tests and mutation checks), `phases/G02-idle-memory.md` (Review round).

## Counts

{{review_counts}}

## Flagged open

{{review_open}}

## Open items not in a review table (from the phase records and the scorecard)

| Item | Status | Where tracked |
|---|---|---|
| Real app install/update end to end | blocked-owner (OV-13) | `phases/U11D-packages.md` |
| DejaVu font licence text must ship with the notices | owner decision before commercial release (like L-1) | `phases/U11D-image-pdf.md` |
| Isolated build runner | blocked: owner ADR (OV-U7-4) | `phases/U07.md` |
| "clean up my <folder>" legacy routing | owner decision | `GAP_REGISTER.md` U10+U11 table |
| Fresh router holdout below 98 % | open (misses are safe model calls) | `SCORECARD.md` §2 |
| Teaching mode (U8), OpenAI realtime (U9), canvas/clipboard/on-screen OCR (U3) | not started (document OCR and workbook charts were built 2026-12-02) | phase records |
| L-1..L-6 licensing findings (notices, AI art, icon, product licence, provider terms, SBOM scope) | owner decisions | `docs/release/THIRD_PARTY_NOTICES.md` |
| Signing (OV-10) | owner decision | `docs/release/SIGNING_AND_DISTRIBUTION.md` |

## All collected findings

{{review_findings}}
