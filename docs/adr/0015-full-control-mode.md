# ADR-0015: Full control (admin) mode — no approval prompts for a chosen time, with the core guards kept

- Status: accepted (2026-12-04, owner decision)
- Context: the owner wants VoxStride to act like a trusted assistant with admin rights for a while: "turn on full
  control" and then no approval prompts, while still being safe against text on screens, web pages and documents.
- Decision:
  - **Turning on:** only by the owner, by voice ("turn on full control [for 2 hours]") or in Settings › Privacy &
    Security, and always after a warning dialog that needs an explicit Yes. Duration 5 minutes to 8 hours (default 30
    minutes). It is never saved: every start is off.
  - **Turning off:** at the chosen time, when the app closes, by voice ("turn off full control"), by clicking the
    on-character badge, or in Settings.
  - **While on:** approval requests are answered automatically (`LiveApproval` + `FullControl.MayAutoApprove`), for
    Classic and Live runs. A badge on the character shows it and the time it ends.
  - **Kept even in Full control:**
    - Only the user's own words authorize. A run without user words still gets read-only tools only. A question
      raised after untrusted content was read (careful mode: `ApprovalRequest.AfterUntrusted`,
      `*.confirm_after_untrusted`) is still asked. Since 2026-12-15 careful mode raises such a question only for the
      kinds of change in `CarefulPolicy` (ADR-0013, addendum of that date).
    - Money: payments, purchases, orders, transfers, checkouts and subscriptions still need a spoken "yes" or a click.
    - Deletion goes to the Recycle Bin; permanent deletion is still asked.
    - Every OS effect still goes through `ToolBroker` (validation, journal, verification). Background tasks (no user
      words of their own) still ask.
  - **Full control log:** every auto-approved question and every change made while on, with the triggering words and
    the result, in the app (Settings › Privacy & Security) and in `%LocalAppData%\VoxStride\full-control-log.jsonl`.
- Consequences: fewer interruptions for the owner during long sessions; the guards that stop prompt injection and money
  loss are unchanged. Tests: `FullControlTests`.
