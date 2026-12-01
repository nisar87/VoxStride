# Limitations

VoxStride does not promise to do every task. It reports what it checked, what it could not check and what failed. This list
is for `main` `${harness.commit}`; the release-facing draft is `docs/release/KNOWN_LIMITATIONS.md` (U12-A, partly older:
it predates U8–U11, e.g. it still says "no workflows" and "74 tools").

## 1. Evidence limits (apply to every number in this package)

- All task numbers use a **scripted provider**: they prove orchestration, verification and safety, not how well a real AI
  model plans. Unseen-app ability, narrative quality and real cost are not measured.
- Windows numbers come from the GitHub runner (one 96-DPI display, WARP software rendering, no microphone, no GPU).
- No real microphone, real AI key, owner PC, multi-monitor, Narrator or real Office app was used.
- No competitor was tested.

## 2. Product gaps on `main`

| Gap | Effect for the user | Tracked |
|---|---|---|
| G-1 no labels in PNG pictures; diagrams SVG only | Maps/diagrams cannot be opened with labels in Paint (B16 v02/v03, B17 fail) | U11-D image branch pending |
| G-2 / G-10 no install/update of apps | "install X" cannot be done (B10 v02, B11 fail in Windows CI) | U11-D packages branch pending |
| B31 no PDF combine/split | blocked | U11-D image/PDF branch pending |
| Isolated build runner | code can be changed and undone but never built | owner ADR (OV-U7-4) |
| Local commands outside known phrasings | go to the AI (cost, needs a key); never a wrong action | fresh holdouts below 98 % |
| OCR, workbook charts, canvas strokes, clipboard/selected text, vision fusion, app capability catalog | not built | U3/U5 records |
| Teaching mode, OpenAI realtime voice | not started | U8/U9 records |
| JavaScript-only pages; automated web search | not read / no search API | U4 record |
| Background tasks cannot fill/submit forms, download, hand off mail/calendar, clean up, uninstall, open Settings, change memory/workflows, open files | these stay in the conversation (by design) | `CAPABILITY_INVENTORY.md` |
| A command waits at most 3 s for a desktop held by a task step | may answer "busy" | OV-U9-2 |
| Undo ledger is in memory | after a restart, "undo that" goes to the AI | U11-D limits |
| Characters | ${chars.approved} of ${chars.total} masters approved; kits incomplete; mouths are development assets | `CHARACTER_STATUS.md` |
| Distribution | unsigned installer; no automatic upgrade test from older releases; no rollback | U12-A, OV-10 |
| Platform | Windows 10 2004+ x64 only; no ARM64; Windows 10 not tested in CI | `SYSTEM_REQUIREMENTS.md` |
| Remote control from phone/messaging | out of scope | G-14 |

## 3. Section 8 gates not met or not measured

{{gate_open}}
