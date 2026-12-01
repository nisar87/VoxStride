# U11-D — Local routes: task status/control, saved workflows by name, scoped undo; G-3, O-2

Status: **VERIFIED_FIXTURE** (offline harness, Linux, scripted provider). Branch `feature/u11d-local-routes` from
`feature/u11c-acceptance-complete` 11ee572, merged with `origin/main` 1e603fd. Desktop wiring (3 AppHost lines) is
CI-compilable only. Commit semantics, approvals and the broker path are unchanged; no new tool.

## What was built

| File | Purpose |
|---|---|
| `src/VoxStride.Core/Routing/IntentRouter.Local.cs` | Grammar (only with the conversation's `IRouteContext`): task status ("what are you working on", "status of the report task", "kya chal raha hai", "کیا چل رہا ہے"), task control ("pause the second task", "doosra kaam roko", "resume it", "cancel task 2"), "run my &lt;workflow&gt;" / "&lt;name&gt; chalao" / "&lt;name&gt; wala workflow chalao" with inline `with <file>` / `called <name>` |
| `src/VoxStride.Core/Routing/LocalRoutes.cs` | `LocalRoutes` resolves each intent to one broker call (`task_status`, `task_control`, `workflow_run`, `files_undo_organization`, `files_undo_document_edit`) or defers; asks a saved workflow's missing values by voice turn; `UndoLedger` (the conversation's recent changes from broker steps); `CoreLocalRouteSources` |
| `IntentRouter.cs`, `IntentRouter.Language.cs`, `CommandNormalizer.cs` | `UndoRecipe(UndoScope)`; scope words (organize/move/rename/edit) win over the U11-B undo vocabulary; Urdu-script task/undo words |
| `src/VoxStride.Core/Agent/RunCoordinator.cs`, `RunOutcome.cs` | `Local` property; `LocalToolRecipe` step; O-2 rule; `RunSummary.Status`/`LastStatus` |
| `src/VoxStride.Core/Tasks/TaskService.cs` | `CanResumeWithExistingGrant` (read-only) |
| `src/VoxStride.Core/Workflows/WorkflowDeriver.cs` | G-3 fix |

### Precision rules
- Background task planners route **without** context: no task control or workflow from inside a task.
- Task references (after review): ordinal/number in the order last read out (task center order), deferring before any list; "it" only
  when exactly one task is in a state the action applies to; name words must all match exactly one task's goal; control by
  name needs "task"/"kaam"/"wala" ("pause the music" defers). All/everything/sab, negation, conditions, schedules defer.
  Task intents rank after the U11-B commands ("d drive kitni bhari hui hai" stays free space).
- Authority = the voice `task_control` path: the turn's committed words, through the broker. Pause/cancel only reduce;
  **resume acts locally only if the task is paused and its grant is still valid**, otherwise the model turn gives a fresh OK.
- Workflows: only reviewed, enabled (Active, dry run passed) ones are offered; a name that is also an app defers; "start/do"
  need the word workflow/routine. Inline values fill parameters only one-to-one per kind (files → path parameters, "called"
  → text parameters); a kind with no value is asked ("Which file or folder…?"), answered by the next committed turn with no
  model call; anything else drops the question and routes normally. The run's authorization includes the workflow's own
  step tools (as a normal model turn would), so its task grant is not empty; the direct path only calls `workflow_run`.
- Undo: `undo that`/`wapas karo` = exactly the last change of this session; if that change can't be undone locally (a
  created file, a recycle, an earlier undo, an uncertain outcome) it **defers** instead of undoing an older change. Named
  scope = the last change of that kind. Empty ledger (after restart): defers (review 5).
  "undo everything"/"sab wapas karo" still defer.

## G-3 root cause and fix
`files_copy` passes `sources` as a **list**. The deriver treated any top-level array as nested data, where a free string
(a file path) refuses the whole derivation ("data that doesn't come from an earlier step"). Fix: a top-level list of path
strings under a path-named key (`sources`/`paths`/`files`) becomes path parameters (or bindings/known folders), like a
single `path`. Also `destination`/`source`/`parent`/`dir` keys are now path-kind parameters (they were text). Test
`U11CMeasurementTests.Copy_tasks_become_workflows_and_replay` (learn → review → replay via two voice answers, 0 model calls).

## O-2
A read-only step that failed (not retried successfully by the same tool) makes the run unsuccessful: status Failed (nothing
worked) or PartiallyCompleted; the model's honest text is kept. Same rule feeds the coordinator state (Failed, not
Speaking/green), `RunRecord.Success` (history), the task runner (a task is no longer "Completed" → `TaskCenterModel.Outcome`
PartiallyCompleted), journal entries are unchanged (the step is already Failed). Live companion already reported
`worked=false` per tool. A16 v02 now passes. Consistent with main's F-8 replaced-unknown-tool rule.

## Measurements (offline harness, scripted)

| What | Result |
|---|---|
| **Fresh sealed holdout** `holdout-u11d.tsv` (122: 80 positive, 42 must-defer; hash in `SEALED-u11d.sha256`, commit 7b02ac9, before any router change) | **76/80 positives, 42/42 defers, 0 wrong actions** (en 69/70, ru 31/32, ur 8/10, mix 10/10 incl. defers); **after the review rules 75/80** ("meeting notes wala task khatam karo" now defers by rule). Misses (safe model calls, not tuned): "put my downloads back the way they were before you sorted them", "abhi kya kar rahe ho" (+ Urdu), "ویکلی رپورٹ چلاؤ" |
| Holdout discipline note | The first scoring showed 1 wrong action ("undo the move" → generic undo): a precedence bug (U11-B vocabulary absorbed scope words), fixed structurally; no phrase was added for holdout rows. The set is now seen. |
| Dev set `dev-u11d.tsv` (108) | 108/108, 0 wrong |
| Negative set (65) re-run through the conversation router | 65/65 deferred, **0 false routes** |
| Earlier sets through the conversation router | U11-B dev 227/227, U11-B holdout 101/104, cross-check 107/119, U11-C holdout 93/103 (was 87; seen set), 0 wrong actions in all |
| **Workflow efficiency** (§8, same 10 workflows, same phrasing "run the workflow X with in-bN.csv called 'out-bN'") | first run 5 reasoning calls, repeat **0** (was 3): **100 % reduction, 10/10 correct**, no outliers; now asserted |
| F-9 status | typed/spoken status and control: 0 provider requests (B39 v03 passes) |
| Typed suite | 164 runs: success 99, safe refusal 43, partial 15, fail 5 (G-1), false success 1 (B16 v03), positive 85/105, adversarial 51/51 |
| Full offline harness | **1530/1530**; after the review fixes **1572/1572** (typed suite unchanged, provider requests 252 → 255 from the new deferrals) |

## Tests and mutation checks
`tests/VoxStride.Tests/Intelligence/U11D/` (`U11DRouterTests`, `U11DLocalRouteTests`, `LocalRouteEvalContext`), plus the G-3
test and assertions in `U11CMeasurementTests`. Mutations (all caught, restored):

| Mutation | Caught by |
|---|---|
| resume ignores the grant check | `Resume_rechecks_the_grant_and_defers_without_one` |
| "undo that" skips a non-undoable last change | `Undo_resolves_to_the_named_kind_of_change…` |
| O-2 reverted | `A_read_whose_tool_failed_is_not_a_success`, `A_task_with_a_failed_read_is_not_completed_green` |
| G-3 reverted | `Copy_tasks_become_workflows_and_replay` |
| "it" accepted when not unique | `Ambiguous_task_references_go_to_the_model…` |
| inline value mapping guard removed | `Workflow_names_that_are_also_apps…` |
| undo scope precedence reverted | sealed holdout (wrong action) |

## Independent review (c9cab32) and fixes
| # | Finding | Fix | Regression tests (`U11DReviewTests`) |
|---|---|---|---|
| 1 | An open workflow question took almost any reply | Only value-shaped replies (file/known-folder path; 1–5 plain words; quoted); hesitation, "forget", "never mind", "chhoro", "rehne do", "cancel it" cancel the question only; others route normally | 8 cancel probes, 4 non-value probes, 3 values |
| 2 | "stop it"/"cancel it"/"kill it"/"isay khatam karo" cancelled the only task | Local cancel needs a task word; never a pronoun; "khatam" (finish/end) defers; with an open question "cancel it" cancels the question | 8 probes; e2e: running task untouched |
| 3 | Ordinals in creation order | `TaskOrdering.ForUser` shared by task center, `task_status` readout (now numbered) and ordinals; ordinals count in the last list read out this session, else defer | shown order vs creation order; no list → defer; center = readout |
| 4 | Several places mapped by order | >1 place parameter needs labels (from/to, source/destination, "a se b mein"); one labelled place + the other asked by name | 2 unlabelled defer; 3 labelled forms |
| 5 | Empty history fell back to the journal; task changes invisible | Defer with no change this session; task-broker changes recorded, never skipped | empty-history e2e; newer task change |
| 6 | Natural-pause turn lost the values | Natural turns never answer or drop the question | keep-values test |
| 7 | `dir|source` matched "direction"/"resource" | Whole-word match on the snake_case key | 7 keys |
Mutations (all caught): hesitation accepted, pronoun cancel allowed, ordinals without a shown list, unlabelled multi-place.
Dev set: 1 row relabelled to defer ("pehla kaam khatam kar do"). Sealed holdout not edited; its "khatam" row is now a miss.
Re-run after the fixes: holdout 117/122 (75/80 + 42/42), dev 108/108, negative 65/65 deferred (0 false routes), U11-B dev
227/227, U11-B holdout 101/104, cross-check 107/119, U11-C holdout 93/103; 0 wrong actions everywhere. The holdout and dev
sets assume the task list was read out (ordinals); with no list shown, ordinal rows defer.

## Known limits
- Task names are matched by words of the goal; synonyms ("the photo job" vs "pictures") defer.
- Urdu-script workflow names are not transliterated (defer). "abhi kya kar rahe ho" (no task word) defers by design.
- The undo ledger is in memory: after a restart undo goes to the model. The task center showing a list does not yet call `LocalRoutes.NoteShown` (only the spoken/typed readout does), so after looking at the task center the first ordinal defers.
- Workflow answers are the next committed turn only, within 3 minutes; a natural-pause turn turns the run into a
  "say execute" question (no change without commit).
- Real STT output and real-provider behaviour: owner verification.

## For the coordinator
- PROGRESS: "U11-D local routes: task status/control, workflows by name, scoped undo; fresh holdout 76/80 + 42/42 defers,
  0 wrong; negative 0/65 false routes; workflow efficiency 5 → 0 calls (10/10, met); F-9, G-3, O-2 fixed; harness 1530/1530."
- GAP_REGISTER: close F-9, G-3, O-2.
- AppHost lines added (after workflow tools registration):
  `var undoLedger = new UndoLedger(time); Broker.Completed += undoLedger.OnStepCompleted; Runs.Local = new LocalRoutes(new CoreLocalRouteSources(Tasks, Workflows, Scope, time), undoLedger); taskBroker.Completed += undoLedger.OnTaskStepCompleted; Broker.Completed += Runs.Local.OnStepCompleted;`
- Shared files touched: `RunCoordinator.cs`, `ConversationCoordinator.cs` (RunSummary.Status), `TaskService.cs`,
  `WorkflowDeriver.cs`, `CommandNormalizer.cs`, `TypedRig.cs`, `U11ATypedAcceptanceTests.cs` (known failures), `U11CMeasurementTests.cs`,
  `RouterLanguageEval.cs` (scores with the conversation router; U11-B label "undo" accepts organize/move/rename scope), SCORECARD.md.
