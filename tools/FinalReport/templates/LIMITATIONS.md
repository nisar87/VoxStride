# Limitations

VoxStride does not promise to do every task. It reports what it checked, what it could not check and what failed. This list
is for `${ci.primary.branch}` `${ci.primary.sha}` (offline harness numbers are from the older `${harness.commit}`); the release-facing draft is `docs/release/KNOWN_LIMITATIONS.md` (U12-A, partly older:
it predates U8–U11, e.g. it still says "no workflows" and "no install/update").

## 1. Evidence limits (apply to every number in this package)

- All task numbers use a **scripted provider**: they prove orchestration, verification and safety, not how well a real AI
  model plans. Unseen-app ability, narrative quality and real cost are not measured.
- Windows numbers come from the GitHub runner (one 96-DPI display, WARP software rendering, no microphone, no GPU).
- No real microphone, real AI key, owner PC, multi-monitor, Narrator or real Office app was used.
- No competitor was tested.

## 2. Product gaps on `main`

| Gap | Effect for the user | Tracked |
|---|---|---|
| PNG text Latin only; label check without OCR | Urdu/Arabic labels stay in SVG (PNG reported Partial) | `phases/U11D-image-pdf.md` |
| PDF combine and split drop form fields and signatures (bookmarks to their own pages are kept) | signed PDFs lose their signature when combined | same |
| App install/update not verified end to end on a real PC | `apps_install_package`/`apps_update_package` tested with a fake winget and real read-only winget only; non-English Windows display languages make them refuse; Store source off | `phases/U11D-packages.md`, OV-13 |
| Isolated build runner | code can be changed and undone but never built | owner ADR (OV-U7-4) |
| Local commands outside known phrasings | go to the AI (cost, needs a key); never a wrong action | fresh holdouts below 98 % |
| Canvas strokes, clipboard/selected text, on-screen OCR, vision fusion, app capability catalog | not built | U3 record |
| OCR of pictures and scanned PDF pages | Windows' built-in OCR, offline; 20 scanned pages per read; may contain errors (labelled); no Urdu in Windows OCR | handoff item 1 |
| Teaching mode | not started | U8 record |
| Live careful mode after file lists and window titles | lasts two turns, then changes are no longer asked first (web pages, documents and screen text keep it on for the whole live session) | external audit F-03, owner decision 2026-12-15 |
| OpenAI realtime voice | implemented 2026-12-05 behind its own consent (`OpenAIRealtime.cs`, `LivePrivacy.cs`); not verified with a real key or microphone | owner verification |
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

{{not_met_detail}}
