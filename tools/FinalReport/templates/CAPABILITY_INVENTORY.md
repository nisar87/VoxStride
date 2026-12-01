# Capability inventory

Generated from code: `tools/CapabilityInventory` constructs every `ITool` in `VoxStride.Core` (and every bundled SDK
capability through the real `CapabilityHost`) and reads each tool's own `ToolDefinition`; the policy columns are computed by
calling the product's policy code (`TaskRunner.NeverInTasks`, `TaskRunner.UsesElementIds`, `DesktopResources.ClaimsFor`,
`ToolSelector.FamilyOf`, `LiveApproval.AutoInLive`). Registered in `AppHost`: **${inv.registered}** tools
(${inv.mutating} change something, ${inv.readOnly} read only; ${inv.neverInTasks} conversation-only).
Data: `docs/final/data/inventory.json`.

## Column rules

- **Allowed in background tasks:** `no` = `TaskRunner.NeverInTasks`; element tools only with per-attempt isolation.
- **Live mode:** derived from the broker and `LiveApproval`: Moderate/High changes always ask; `files_move`/`files_rename`
  (undoable manifest moves) are auto-approved when the user asked in their own words, except in careful mode; LowReversible
  tools ask only when their own validation requests approval (source scan for `NeedsApproval`). After untrusted content was
  read, every change is confirmed first (careful mode). With no user words, only read-only tools run.
- **Desktop claims:** `DesktopResources.ClaimsFor(tool, {}, mutates)`; argument-dependent claims (windows, opened apps)
  are added at run time.
- **Verification method:** `VerifyAsync` override = independent read-back; otherwise the tool checks inline or the broker
  reports the change as Unverified/Partial (S-07 invariant).
- **Evidence level:** `verified_windows` = referenced by a Windows integration test or the installed-app self-test;
  `verified_fixture` = referenced by cross-platform tests. It is test coverage, not owner verification.

## Summary

{{inventory_summary}}

## All tools

{{inventory_table}}

## Not provided (by design)

No arbitrary shell, PowerShell, registry write, process killing, unrestricted HTTP or script execution tool (CLAUDE.md;
structural tests in U6/U7). Package install/update only through winget with an exact id, pinned version and approval, never in background tasks. No phone/messaging remote control (G-14).
