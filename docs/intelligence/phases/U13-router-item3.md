# Handoff item 3 — more local phrasings (router)

Status: **VERIFIED_FIXTURE** (router level, offline harness; typed text). Scope: `src/VoxStride.Core/Routing` only. No new
intent, tool, approval or commit semantics.

## Evaluation discipline
1. `tests/fixtures/intelligence/router/holdout-u13.tsv` (124 rows: 79 positive, 45 must-defer; en 58, ru 31, ur 18,
   mix 17) was written first, without reading the router source for these phrasings, and pushed with its hash
   (`SEALED-u13.sha256`, branch `feature/router-u13`) before any router change.
2. One label was corrected **before the first score** and disclosed in the file header: "list every drive and then delete
   temp files" is a sequence of two supported commands, positive by the existing grammar (it had been labelled defer). The
   mismatch was found on the dev set, not from holdout results. New hash pushed before scoring.
3. The router was built against `dev-u13.tsv` (75 rows incl. 16 safety probes). The holdout was scored once, at the end.
   It is now spent. Caveat as before: the sets share an author with the grammar.

## Changes
| Where | Change |
|---|---|
| `IntentRouter.Desire.cs` | "get X up and running", "get X opened" |
| `IntentRouter.Language.cs` | "bring paint up" / "pull spotify up" (particle at the end); "chrome (please) open it"; "still" in free-space words; "every drive(s)/(hard) disk(s)" read as "all drives" (still a stop word anywhere else: "every morning", "every day"); Urdu "سی میں …" (normalized "si mein") = C only as the first word before mein/par/pe |
| `CommandNormalizer.cs` | Urdu رہ → "reh" |

Deliberately unchanged: Roman Urdu "saaf" (clean) does not organize (it can mean delete; earlier review decision).

## Results (router level)
| Set | Before item 3 | After | Wrong actions |
|---|---|---|---|
| **Item-3 holdout** (79 + 45) | 70/79 + 45/45 | **74/79 + 45/45** (en 34/35, ru 18/20, ur 10/12, mix 12/12) | **0** |
| Item-3 dev (75) | — | 75/75 | 0 |
| Final holdout (spent) | 104/106 + 51/51 | 104/106 + 51/51 | 0 |
| Negative set and all earlier sets | no wrong actions | no wrong actions | 0 |

Holdout misses (all go to the model): "get google chrome opened up for me", "spotify on kar do", "desktop saaf kar do"
(design), Urdu "ڈی میں کتنی جگہ رہ گئی ہے", "ڈرائیوز کی فہرست دکھاؤ".
Evidence: `U13RouterTests` (harness lines `U13-ROUTER-HOLDOUT`, `U13-ROUTER-LANG-*`).
