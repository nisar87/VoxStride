# Known limitations (draft, from phase records and owner-verification list)

Sources: `docs/intelligence/PROGRESS.md` (known-limit tables), `phases/U02.md`–`U06.md`, `GAP_REGISTER.md`,
`OWNER_VERIFICATION.md`, and this slice's reviews. VoxStride does not guarantee it can perform every task; it reports
what it checked, what it could not check, and what failed.

## Not yet verified on a real PC (owner verification)

Everything below passes automated tests with synthetic fixtures and a scripted planner, but has not been confirmed on
the owner's PC with a real microphone, displays and AI provider: wake word, live conversation, barge-in and correction
while a task runs (OV-01); live provider behaviour and cost (OV-02); English/Urdu/mixed speech (OV-03, gap G-09);
multi-monitor and mixed DPI (OV-04, OV-U3-2); real GPU load per character mode (OV-05); character visual acceptance
(OV-06); install/upgrade/uninstall on the owner's PC with settings and keys preserved (OV-08); real apps, the browser
extension in the owner's browser, Office files opened in Office, real PDFs, real PC diagnostics (OV-U3-*, OV-U4-*,
OV-U5-*, OV-11, OV-12).

## Product limits

| Area | Limit | Source |
|---|---|---|
| Distribution | Installer and binaries are not code-signed; Windows shows an unknown-publisher warning; update checksums come from the same GitHub release (no independent publisher authentication) | `SIGNING_AND_DISTRIBUTION.md`, OV-10 |
| Upgrades | No rollback to the previous version (reinstall an older installer manually); upgrade from earlier releases is not tested automatically | `INSTALL_UPGRADE_REVIEW.md` #6, #9 |
| Privacy text | In-app privacy text does not describe live-mode audio streaming to Gemini Live | `PRIVACY_AND_DATA_FLOWS.md` P-1 |
| AI | Needs the user's own key (or local Ollama); provider prices and terms apply and vary; live conversation needs a Gemini or an OpenAI key | BYOK direction, master plan §10 |
| Live conversation | Careful mode stays on for the rest of a live session only after a web page, a document or screen text was read. After it reads a file list or window titles, it asks before changes for two more turns, then stops asking, although those names can still be in the conversation | External audit F-03, owner decision 2026-12-15; `LiveCompanion.cs` |
| Apps | No canvas drawing strokes, raw mouse moves, clipboard/selected text, on-screen OCR or vision-to-UI fusion; app capability catalog not built | U3 known limits |
| Web | JavaScript-only pages are not read by the private reader; no automated web search API; form submission refused when the page helper has no change detector (older extension) | U4 known limits |
| Apps (Store) | Microsoft Store apps are never installed by VoxStride. The Store **hand-off** (`apps_open_store`: opens the Store at a search; the user presses Get; no Store terms accepted, nothing bought) is **off by default** until checked on a real PC (master plan §10; Settings › Permissions; OV-STORE-1). winget details are read in winget's 10 UI languages; other Windows display languages refuse to install safely | handoff item 4 |
| Documents | No invoice extraction; PDF combine and split keep bookmarks to their own pages but drop form fields, signatures and bookmarks to web pages/other files; PDF reading is conservative. Text in pictures and scanned PDF pages is read with Windows' built-in OCR (offline): at most 20 scanned pages per read, the text may contain errors and is labelled as OCR text, and Windows OCR has no Urdu (it uses the Windows display languages that have OCR installed) | U5 known limits, B32, handoff item 1 |
| Software | App install/update through winget after approval (real installs not yet tried on the owner's PC, OV-13); MSIX/Store apps cannot be uninstalled through it; startup impact not rated | U6, G-10 |
| Tasks | Form fill/submit, downloads, mail/calendar hand-offs, file organisation/clean-up and memory stay conversation-only (not in background tasks); a conversation command waits at most 3 s for a busy desktop | U2/U4 known limits |
| Workflows | No learned/repeatable workflows or schedules yet | G-08 (U8) |
| Remote control | No phone or messaging remote control (out of scope) | G-14 |
| Characters | Nova face kit partly final (mouth shapes are development assets, body kit missing); Zara and Sage masters approved but no animation kits; Ayaan/Kai candidates; Rehan replacement requested; Cinematic Nova is a prototype model | `docs/characters/asset_tracker.csv` |
| Resources | Idle memory before setup sits at 179–181 MB against a 180 MB CI gate; Cinematic/Artistic modes use far more CPU and memory than Classic (see `SYSTEM_REQUIREMENTS.md`) | PROGRESS.md |
| Cost | Tool schema is large (115 tools; a smaller set is chosen per request), increasing tokens per AI request | PROGRESS.md (U9) |
| Platform | Windows 10 2004+ x64 only; no ARM64 build; Windows 10 itself not tested in CI | `SYSTEM_REQUIREMENTS.md` |
