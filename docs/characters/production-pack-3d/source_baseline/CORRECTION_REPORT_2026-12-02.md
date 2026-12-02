# VoxStride correction report: reliability and intelligence (2026-12-02)

Owner's practical test of 0.12.0 stopped at the microphone. Feature work was paused. Each reported issue below was
investigated from its root cause, fixed at the architectural level, and covered by regression tests that fail on the
old code where that could be shown. **No release was published.** Branch: `feature/correction-p1`.

Status words: **Fixed (fixtures)** = automated evidence with real code and simulated hardware/AI; **Awaiting owner** =
needs your microphone, network, AI keys or apps (OV-* items, checklist group 0).

---

## P1 — Microphone shows "Couldn't connect — click the mic to retry" and never reconnects

**What I could and could not reproduce.** Without your log file or a Gemini key I could not reproduce your exact
session. Folder access to your log was declined in this session. I found these defects by reading and testing the
lifecycle code. Six of the new tests fail on the old `LiveCompanion` (output kept in the commit message).

**Root causes found (all fixed):**
1. **One failed reconnect attempt ended the session.** After a drop, a single reconnect attempt that failed (a short
   network blip, wake from sleep) went straight to Error. `MaxReconnects` was only counted per drop, never per attempt.
2. **Expired session handles were reused.** The saved resume handle expires (sleep, long pause). It was sent again on
   every attempt, so every attempt failed the same way.
3. **The quiet resume had no retry.** The service closes a muted, silent session after about two minutes ("client
   inactivity"). The quiet resume used the old handle; if that failed, the session went to Error at once. This matches
   "I muted, and later the mic wouldn't come back".
4. **Error kept everything open.** The Error state kept the microphone lease, the loops and the socket.
5. **A microphone that couldn't open left "Listening" on screen** over a dead mic, with the session to Google open.
6. **Every cause looked the same.** The transport reported only the last model's error (often "model not found"),
   hiding a rejected key or a used-up quota. After a rejected key it still tried the other models (up to 15 s each).
7. **Silent failures in the UI.** Clicks during a start were ignored. Reasons a start could not happen (usage limit,
   microphone off in Privacy, speaker missing) went only to the main window, which is usually closed. Receive-loop
   errors other than `WebSocketException` never reported a close, so a dead connection could stay "Listening".
8. *(found in the sweep)* After sleep or unlock, the companion restarted **unmuted** even if you had muted it, and text
   typed while reconnecting was silently lost.

**Correction:**
- `LiveCompanion`: attempts and giving up are separate (`TryConnectAsync`, `EnterErrorAsync`). Each drop gets up to
  5 attempts with back-off (0.4 s, 0.8 s, …). A failed resume clears the handle and the next attempt starts a fresh
  session. A rejected key, used-up quota or missing model stops at once (no wasted calls). Error releases the mic,
  loops, socket, running tools and any pending question.
- `LiveFailure`/`LiveFailures`: the cause is classified as key, quota, model, network, service, expired session,
  microphone, speaker or keeps-dropping. The character shows a plain reason ("Gemini rejected the key — check it in
  Reasoning providers", "No connection to Google — click the mic to retry"). The detail is redacted (keys masked),
  at most 160 characters, and never contains conversation text.
- `MicButtonPolicy`: one decision for every state. Off or Error means start/retry (the failed companion is replaced).
  Listening, Speaking or Reconnecting means mute/unmute (you can always cut the mic). During a start the button
  answers "Still connecting…". A deliberate mute survives automatic restarts; a click means "talk".
- Diagnostics: one log line per mic press (state, cause, starting, mic leases, mute) and one per failed attempt (resume
  yes/no, time, cause). No keys, no conversation text.
- The voice engine's audio path, turn handling and latency are unchanged.

**Files:** `src/VoxStride.Core/Live/LiveCompanion.cs`, `src/VoxStride.Contracts/LiveFailure.cs`,
`src/VoxStride.Providers/GeminiLive.cs`, `src/VoxStride.Core/Ux/MicButtonPolicy.cs`,
`src/VoxStride.Desktop/App.Companion.cs`, `src/VoxStride.Desktop/CompanionWindow.xaml.cs`.

**Tests:** `LiveConnectionLifecycleTests` (start failure, retry by click, restart of the same companion, 50 mute
toggles, one failed reconnect retried, expired handle after an idle close, rejected key during reconnect, endless
drops end in Error with the mic released, unopenable mic, stop while reconnecting, dead connection after sleep),
`LiveFailureTests`, `MicButtonPolicyTests`, `MuteAcrossRestartTests`, `TypedTextWhileDisconnectedTests`.

**Status:** Fixed (fixtures). **Awaiting owner: OV-MIC-1.** If it still fails on your PC, the new log lines will show
the exact cause.

---

## P2 — "Separate PDF files per city" produced one DOCX, then a second DOCX with the same information

**Root causes:**
1. **PDF creation did not exist.** `files_create_document` offered xlsx, csv, txt, md, html, docx and pptx, but no pdf.
   The AI substituted Word without saying so.
2. **Nothing checked the assignment as a whole.** Each tool call's own success was the only check. So the run ended
   after one file, the wrong format counted as done, and identical content in two files went unnoticed.

**Correction:**
- `PdfWriter`: a dependency-free PDF writer (A4, standard Helvetica fonts, headings, bullets, tables, automatic pages).
  Each PDF is verified by reading it back with VoxStride's own PDF reader (header, structure and every line of text in
  order). Honest limit: PDF text is Latin-script only (English, Roman Urdu, European languages). Urdu script and emoji
  are refused with the reason, never dropped and never switched to another format.
- `TaskRequirements` + `TaskLedger` (also P5): read the format, number of files, items, folder and browser from the
  user's words, check every step against them, and send the progress back to the AI in each tool result ("done",
  "stillMissing", "problems", "finished"). It catches a wrong format, missing items, two files with the same content,
  a wrong folder and unverified files. An unfinished assignment is reported to the user ("Only partly done: made
  Lahore weather.pdf. Still missing the PDF for Karachi, …") and never as success.
- The instructions to the AI (live and classic) say: exact format, one tool call per file, each with its own content.
- Applies to PDF, Word, Excel, PowerPoint, CSV and text alike, and to files made by other tools (combined/split PDFs).

**Files:** `src/VoxStride.Core/Documents/PdfWriter.cs`, `src/VoxStride.Core/Tools/DocumentTools.cs`,
`src/VoxStride.Core/Agent/TaskRequirements.cs`, `LiveCompanion.cs`, `RunCoordinator.cs`.

**Tests:** `PdfWriterTests`, `TaskRequirementsTests` (including your exact sentence and the DOCX-then-duplicate
sequence), `MultiDeliverableTests` (three real PDFs through the live companion, each read back with its own city
and no other city's name).

**Status:** Fixed (fixtures). Rendered sample checked visually. **Awaiting owner: OV-DOC-1** (real AI and web search).

---

## P3 — Asked for Chrome, VoxStride kept using Edge

**Root cause:** the automation window was created with channel `msedge` (`AppHost`), and no browser tool had a
browser parameter. Asking for Chrome could only ever run in Edge, or in whatever browser the extension happens to be.

**Correction:**
- The page-opening tools (`browser_open_url`, `browser_search`, `browser_youtube_play`, `browser_chatgpt_draft`) take
  an optional `browser`. VoxStride's window switches to it: Chrome and Edge by channel, Brave, Vivaldi and Opera from
  their installed program. Each browser gets its own VoxStride profile, and your normal Chrome profile is never used.
- **No silent fallback.** A browser that is missing or can't be automated (Firefox) is reported ("Google Chrome isn't
  installed on this PC. I did NOT use another browser.") and the AI is told to ask you.
- Every result records the browser that actually ran, and verification fails if it isn't the one asked for.
- The browser you named holds for the whole assignment: filled in when the AI forgets it, refused when the AI names
  another one. Later steps stay in that browser.
- `AppSettings.PreferredBrowser` sets the start-up browser (default Edge).

**Files:** `src/VoxStride.Core/Tools/BrowserChoice.cs`, `BrowserTools.cs`, `WebTools.cs`,
`src/VoxStride.Browser/PlaywrightBrowserController.cs`, `TaskRequirements.cs`, `AppHost.cs`, `AppSettings.cs`.

**Tests:** `BrowserChoiceTests` (Chrome used for the actual work, missing browser reported with nothing opened in
Edge, choice kept for later steps, extension bypassed, a browser that didn't really switch fails verification,
whole-assignment enforcement).

**Status:** Fixed (fixtures; the Playwright code compiles in CI). **Awaiting owner: OV-BROWSER-1** (real Chrome).
Limit: the extension doesn't report which browser it runs in, so a named browser always uses VoxStride's own window.

---

## P4 — NetMerge on the desktop could not be found or opened

**Root causes:**
1. The app catalogue read only Start-menu shortcuts and the registry's App Paths. **Desktop shortcuts (yours, the
   Public one and a OneDrive Desktop), portable programs and apps listed only in Windows' installed-programs list were
   invisible.**
2. Names matched only exactly or by "name + space". "net merge", other word orders and misheard letters failed.
3. Nothing connected what the AI saw on screen (it read the icon) to a launch, and a folder you named couldn't be
   searched.

**Correction:**
- `AppResolver`: after the old rules, it matches the same letters without spaces ("net merge" = "NetMerge"), all
  words in any order, and close spellings (one letter for short names, two for long ones). It resolves only when
  exactly one app is that close and marks the result as approximate; ties are asked. The quick local router never
  launches an approximate match.
- `AppDiscovery` + `WindowsAppCatalog.Find`: when the quick catalogue misses, it also searches the Desktop folders,
  installed programs (Windows' uninstall list) and a folder you name ("it's in D:\Tools"). This runs on demand (not
  at start-up, so the start-up gate is unaffected) and is cached for 10 minutes.
- Security: the launch policy (no shells, scripts, installers) applies to every hit. A program file that no installer
  registered (portable) opens only after you approve the exact file. Windows' own checks still apply.
- `apps_launch` takes `folder`. "Not found" says where it looked. The AI is told to read the name under a desktop
  icon and launch by that name. Opening is verified (the window is alive).

**Files:** `src/VoxStride.Core/Tools/AppDiscovery.cs`, `AppTools.cs`, `src/VoxStride.Windows/AppCatalog.cs`,
`IntentRouter.cs`, `IntentRouter.Desire.cs`, instructions in `LiveCompanion.cs` and `RunCoordinator.cs`.

**Tests:** `AppResolverTests` (unfamiliar names, spaces, hyphens, word order, close spelling, ties, blocked names,
old rules unchanged), `AppDiscoveryTests` (desktop shortcut found, document shortcut, shell and uninstaller skipped,
portable program needs approval, desktop shortcut opens and is verified, not-found message).

**Status:** Fixed (fixtures). **Awaiting owner: OV-APP-1.** Not yet covered: Store (packaged) apps that have no
Start-menu or Desktop shortcut, and clicking a desktop icon by its picture alone (it needs the name under it).

---

## P5 — General coordination: requirements, outcomes, repeats

**Root cause (shared by P2–P4):** the execution chain verified individual tool calls but had no model of the
assignment. Requirements the user stated (format, count, items, browser, folder) lived only in the AI's context,
could be lost, and were never checked at the end.

**Correction:** `TaskRequirements`/`TaskLedger` in both the live companion and classic runs: requirements are read
generally from the user's words; every step is checked; progress goes back to the AI inside the same turn; the end
of a turn reports anything unfinished. Task verdicts: **Verified, Partial, Unverified, Failed, Blocked, Cancelled**
(plus In progress). **No repeated identical actions:** a create-type step that already succeeded is not done again,
and the same failing call is not tried a third time. **No extra AI rounds** are added (no extra cost).

**Tests:** `TaskRequirementsTests`, `RepeatedActionTests`, `MultiDeliverableTests`, plus the full existing suite
(workflows, typed acceptance cases).

**Limit:** requirement reading uses general patterns (formats, numbers, lists, browsers, folders in English and
Roman Urdu). An unusual phrasing yields no requirement, and then the AI's own judgement applies, as before.

---

## P6 — Cinematic 3D far below the approved designs

**Root cause:** the 3D "Nova" is a **prototype pipeline asset**: pixiv's public VRM sample figure, recoloured to test
the renderer (`docs/licenses/cinematic-assets.md`). It is not the approved Nova. "Automatic" showed it on any capable
graphics card, as if it were the character.

**Correction:** Automatic shows Classic until a 3D model is marked production quality (none is). The labels say
"experimental preview, not the final design" and "test art". The Appearance status and the 3D status say the same.
The approved artwork is untouched. `docs/characters/CHARACTER_MODES_STATUS.md` separates approved artwork,
incomplete production, experimental 3D/2.5D and production quality, and lists what a cinematic-quality Nova needs
(a real model from the approved design, rig and face shapes, materials, budgets, independent review). No 3D work
was started.

**Tests:** `CharacterModesTests`. **Awaiting owner: OV-3D-1.**

---

## P7 — Independent sweep

Found and fixed: a deliberate mute lost on automatic restart; typed text silently dropped while disconnected; quick
router launching approximate app matches (prevented); folder and count requirements wrongly read from requests
about existing files (scoped to creating); input file names mistaken for the output format.
Checked and left as is: "open this file with <app>" is limited to viewer apps by policy, so the wider search isn't
needed there.

---

## Verification

- **Offline test suite:** 2000 / 2000 passed (was 1891). 109 new tests.
- **Old code check:** 6 of 11 lifecycle tests fail on the old `LiveCompanion` (P1). The P2/P3/P4 tests exercise
  capabilities that didn't exist (pdf format, browser parameter, desktop search), so they can't run on the old code.
- **CI:** see "Final commit and CI" below.
- **Performance:** see below. The new code adds no start-up work: the wider app search runs only after a miss, the PDF
  writer only when a PDF is made, and requirement reading is a few small pattern checks per request.
- **Windows end-to-end:** the CI Windows job runs the Windows integration tests and builds the installer. Real
  microphone, Gemini, Chrome and your apps: awaiting owner (checklist group 0, microphone first).

## Final commit and CI

- **Code:** last code commit `8a70fbf` on `feature/correction-p1`. CI run **46927407726**: all 5 jobs green (Windows
  build + all tests + installer, Linux core + persistence tests, renderer prototypes, secret scan over all history,
  matched start-up series). The Windows job was re-run once: its first attempt failed one latency measurement
  (enqueue p95 797 ms on that runner; the same test locally: old code p95 12–19 ms, new code 16–22 ms, so not a
  regression). It passed on the re-run.
- Later commits change documents only (this report, the handoff, the re-rendered report package). Their CI run is
  listed in the handoff and in the message to the owner.
- No release was published.

## Performance (CI run 46927407726, same Windows runner, 24 cold starts each, baseline d133566)

| Measure | Baseline | This build | Change | Gate (§8) |
|---|---|---|---|---|
| Start-up p50 | 179.1 ms | 144.8 ms | −19.2 % | — |
| Start-up p95 | 237.8 ms | 190.6 ms | −19.8 % | ≤ +10 % ✔ |
| App catalogue at start-up (median) | 124.4 ms | 84.0 ms | faster | — |
| Direct commands, per-run p95 (median of runs) | 12.0 ms | 11.9 ms | same | — |
| Direct commands, p95 of the per-run p95s | 45.4 ms | 51.9 ms | +14.3 % | noisy tail: the same figure on unchanged main code was +144.7 % (run 46903432131) and −77.6 % (run 46911024191) |
| Idle, first run (60 s) | 177.6 MB (d133566) | 153.6 MB working set, CPU 0.2 % | lower | < 180 MB, CPU < 2 % ✔ |
| Idle after setup (60 s) | — | 139.9 MB working set, CPU 0.89 % | — | < 180 MB, CPU < 2 % ✔ |
| Idle by character mode (classic / premium) | — | 125 MB / 129.7 MB, CPU 0.4 % / 0.42 % | — | ✔ |
| Idle, cinematic / artistic (experimental, opt-in) | — | 232 MB / 259 MB, CPU 8.3 % / 2.3 % | as before (U11 numbers) | not the default; Automatic no longer picks 3D |
| Voice responsiveness | — | — | audio path unchanged; `U9LiveGoldenPathTests` turn-latency tests pass | real voice: OV-MIC-1 |

## Test build for the owner

The installer built by CI run 46927407726 is the artifact **`VoxStride-Setup-x64`** (94 MB, kept until 2027-01-01):
GitHub › nisar87/VoxStride › Actions › run 46927407726 › Artifacts (sign in to GitHub to download). It is a test build:
it is not published as a release and the in-app update button won't offer it.

## Remaining limitations

- Live voice reliability on your PC is unverified until OV-MIC-1. If anything still fails, the log now names the cause.
- PDF: Latin-script text only. Urdu script needs Word (docx) for now; an embedded-font PDF is possible later.
- Browsers: Firefox can't be automated. The extension's browser is unknown, so a named browser uses VoxStride's window.
- Apps: Store apps with no shortcut aren't found yet. Icon-only recognition needs the label under the icon.
- 3D: no production-quality character (needs your decision on how to commission it).
