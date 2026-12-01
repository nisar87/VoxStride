# U12 final router — paraphrases, desire/need constructions, Urdu-script app names

Status: **VERIFIED_FIXTURE** (router level, offline harness; typed text). Branch `feature/final-router` from `main` 80adaba.
Scope: `src/VoxStride.Core/Routing` and its tests/fixtures. No new intent, tool, approval or commit semantics.

## Evaluation discipline
1. `tests/fixtures/intelligence/router/holdout-final.tsv` (157 rows: en 56, ru 39, ur 36, mix 26; 106 positive, 51 must-defer)
   and its catalog `FinalEvalCatalog` (the U11-B catalog + 13 common apps) were written **first**, without reading the router
   source for those phrasings, and committed with the hash (`SEALED-final.sha256`, 12acd49) before any router change.
2. The router was built against a separate dev set (`dev-final.tsv`, 69 rows) and unit probes; the holdout was scored once,
   at the end (e2dd560); misses are shown only with `FINAL_SHOW_HOLDOUT_MISSES=1`. Not tuned afterwards: **the set is now spent**.
3. Caveat: the holdout and the grammar have the same author (the phrasing habits overlap). An independent-author set is needed.

## What changed
| File | Change |
|---|---|
| `Routing/AppNameTransliteration.cs` (new) | Urdu-script app names matched against the **real catalog** by a general letter table (consonant skeleton; و = v or vowel; Urdu letter names spell acronyms, "وی ایل سی" → VLC). Whole name = whole alias, unique app only, else defer |
| `Routing/IntentRouter.Desire.cs` (new) | Desire/need ("I want to use X", "I need X", "let me use X", "mujhe X chahiye", "X istemal karna hai", "X mein kaam karna hai", "X ki zaroorat hai", Urdu script) → **only** reads and launches. A wish for a change anywhere in the sentence defers ("I want to delete my temp files", "downloads organize karna hai"). "get X open/up/going", "get me (into) X" |
| `IntentRouter.cs`, `IntentRouter.Language.cs`, `CommandNormalizer.cs` | "open it" after a launch in the same sentence; synonyms (remains/spare/gb, mere/kaunsi drives), fillers (thanks/shukriya/yo); Urdu words استعمال/چاہیے/ضرورت/اوپن/لانچ |

Still deferred: negation, conditions, schedules, past tense, third persons, questions, two alternatives, closing apps,
apps not installed, two apps that sound alike.

## Results (router level; Direct ⇒ 0 provider requests)
| Set | main 80adaba | This branch | Wrong actions |
|---|---|---|---|
| **Fresh final holdout** (106 + 51) | 55/106 + 49/51 (**2 wrong**: "I want to delete my temp files" → temp, "my downloads organize karna hai" → organize) | **104/106 + 51/51** (en 38/38, ru 25/26, ur 26/26, mix 15/16) | **0** |
| Final dev (69) | 26/69, 5 wrong | 69/69 | 0 |
| U11-A end-to-end holdout / Urdu probe / dev (spent) | 50/60, 13/14, 100/100 | 59/60, 14/14, 100/100 | 0 |
| U11-B dev / holdout (spent) | 227/227, 101/104 | 227/227, 101/104 | 0 |
| U11-C holdout (spent) | 93/103 | 93/103 | 0 |
| U11-D holdout / dev (spent) | 117/122, 108/108 | 117/122, 108/108 | 0 |
| Cross-check U11-A (spent) | 107/119 | 117/119 | 0 |
| Negative (65) | 65/65 deferred | 65/65 deferred (0 false routes) | 0 |
Every earlier set was also re-run with the larger catalog: 0 wrong actions. Holdout misses: "spotify pe gaane sunne hain",
"zara teams open karna" (safe model calls). Offline harness: **1740/1740**.

## Tests and mutation checks
`tests/VoxStride.Tests/Intelligence/Final/FinalRouterTests.cs` (holdout hash + 0 wrong; dev 100 %; earlier sets with the
larger catalog; wish-for-change probes; third person/question/past/negation probes; transliteration hits, non-apps and a
sound-alike pair). Mutations: transliteration uniqueness removed → caught (sound-alike test); sentence-level wish guard
removed → caught (dev wrong action); clause-level wish guard removed → survived (the sentence-level guard covers it).

## Known limits
- Transliteration is a skeleton match: an Urdu word whose consonants equal an installed app's alias would launch it (launch
  only, never a change); two matching apps defer. Real Windows Urdu STT output: owner verification.
- Holdout sets are all typed by VoxStride agents; the final one is spent.

## For the coordinator
- PROGRESS: "Final router: fresh sealed holdout 104/106 + 51/51 defers, 0 wrong actions (en 38/38, ru 25/26, ur 26/26,
  mix 15/16); main had 2 wrong actions on wishes for changes (fixed); negative 0/65 false routes; harness 1740/1740."
- Shared files: `RouterLanguageEval.Run` gained an optional catalog; `tools/FinalReport` lists `U12F-*` router lines.
