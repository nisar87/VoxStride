# ADR-0016: Routines — approve once, then automatic

Status: accepted (owner decision 2026-12-08: "approve once, then automatic").

## Context
Owner: "if I say, clean temporary files every day at 7 PM, it should go in tasks, ask me the time if I don't say it, and do it."
Until now reminders only announced; background tasks could not clean temporary files (manifest + per-run approval, excluded by
`NeverInTasks`).

## Decision
- A routine is created only from the user's own words in a conversation turn (`routine_manage`, never from a task, a web page, a file
  or a tool result). Creating it asks for one yes (spoken or click) on a summary of exactly what runs, when, and in which time zone.
- Stored in `routines.json`: the user's words with their hash (re-checked on every run), the schedule in the user's time zone, and for
  "task" routines the tools approved at that moment (never growing).
- A due routine runs through the same `ToolBroker` pipeline as everything else, with its own authority and approval source
  (`RoutineApprovals`). That source answers **only** the operation the user approved (`files.cleanup_temp_permanent` for the
  temp cleanup). Any other question, and any step after untrusted content was read, goes to the user and is declined if nobody
  answers. No user is present: no new approvals are invented.
- Everything background tasks can never use (closing apps, power, installers, form filling and submitting, downloads, memory, the
  routine tool itself) is never available to routine runs; permanent deletion is possible only as the approved temp cleanup. Silence, timeouts, reconnects and restarts never create or run anything on their own; a restart only
  runs a missed routine once, within 24 hours.
- Exception to "permanent deletion is always asked": the temp cleanup deletes without asking each time, because the user's one
  approval named exactly that action, folder rules and schedule. Everything else about deletion is unchanged.

## Consequences
Pause/resume/delete are conversation commands (and appear in the routine list). A Tasks-window list for routines is a follow-up.
