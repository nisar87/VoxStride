# Production Intelligence & Execution Reliability — progress report

Assignment: `VoxStride_Production_Intelligence_Master_Prompt` (owner, 2026-12-04). This is the single consolidated
report for the milestone; it is updated as work proceeds. Evidence levels follow §19 of the assignment
(UNIT, FIXTURE, WINDOWS, LIVE, VOICE END-TO-END, OWNER HARDWARE). Nothing here is claimed above the level stated.

- Baseline: `main` 774ecef (v0.15.0), Windows CI 47245698407.
- Pass 1 candidate: `main` b8fbecf, CI 47260215055 green (Windows build, tests, installer, clean install/uninstall, first-run UIA); test installer = CI artifact `VoxStride-Setup-x64` (not a release).
- Environment of this pass: Linux sandbox (Core + tests through the local xUnit shim); WPF/Windows code compiles only
  in Windows CI. No real Windows desktop, no microphone, no live provider calls were available here, so nothing below
  is WINDOWS, LIVE, VOICE or OWNER HARDWARE verified yet.

## Failure register (owner-reported)

| # | Report | Traced root cause (from source) | Correction | Evidence | Status |
|---|---|---|---|---|---|
| 1 | Walk / dance unreliable | (a) Live instruction told the model "the app moves you by itself … never call a tool for it", but the app only moved on an **exact whole-utterance** match; any other wording ("walk", "start dancing", "let's dance") did nothing while the model said "okay" (false success). (b) There was **no walk command** at all. (c) No tool existed, so the model could not act. | `companion_control` tool (one implementation shared with local commands: `App.RunSelfAction` → `CompanionWindow.RunCharacterAction`); `DesktopBehaviour.WalkSomewhere`; wider local phrases with word forms ("dancing", "start walking"); instruction now says to call the tool and report its real result; Stationary/paused gives a specific reason. | UNIT/FIXTURE: `SelfControlTests` (parsing, negatives, tool result mapping, refusal reasons) | Fixed in code; WINDOWS/VOICE pending |
| 2 | "Mute yourself" impossible | `LiveCompanion.SetMicMuted` existed but was reachable only from the button/hotkey; no tool, no local phrase. | `companion_control mute_mic` + local "mute yourself / mic band karo / stop listening"; unmute stays on the button/shortcut (a muted mic can't hear "unmute"); typed `unmute_mic` works. | UNIT/FIXTURE: `SelfControlTests` | Fixed in code; WINDOWS/VOICE pending |
| 3 | Open MS Paint → generic technical error | Builtin entry was hard-wired to `System32\mspaint.exe`; on Windows 11 Paint is a packaged app, so `Process.Start` threw → "Windows could not start Paint". "Microsoft Paint" also didn't resolve. | `BuiltinApps`: targets tried in order (System32 → App Execution Alias → `shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App`); resolver strips vendor/"computer/PC" qualifiers before fuzzy matching (exact, unique alias only). | UNIT: `AppActivationTests` | Fixed in code; WINDOWS pending |
| 4 | Open computer settings did nothing | "computer settings" didn't resolve; and Settings/Calculator windows belong to `ApplicationFrameHost`, so the launch check never recognised them (reported "no window"), and an already-open Settings window was only accepted after 10 s. | Qualifier stripping; window identity accepts the frame host when the title is the app's; an existing single-instance window counts after 2.5 s. | UNIT: `AppActivationTests` | Fixed in code; WINDOWS pending |
| 5 | Change wallpaper didn't work | No wallpaper capability existed. | `desktop_set_wallpaper` / `desktop_get_wallpaper` via `IDesktopWallpaper` (documented COM interface); picture must be JPG/PNG/BMP inside allowed folders; read back to verify; previous kept for `restore`; never picks a picture for the user. | FIXTURE: `WallpaperTests` (fake service, including "Windows said OK but nothing changed" → not verified) | Fixed in code; WINDOWS pending |
| 6 | PDF/weather, Chrome vs Edge, NetMerge, mic reconnect (earlier reports) | Addressed in 0.13–0.14 (TaskRequirements, browser choice, discovery, mic lifecycle). | Not re-verified in this pass. | — | To re-verify (P0 continues) |

## Owner UI bugs (this request)

| Bug | Root cause | Fix |
|---|---|---|
| Home › "Show the companion" did nothing | It only called `Show()`, which does nothing visible when the companion is already shown. | Already shown → restore, pull back onto an existing screen, bring to front, 3D character walks home; label changes to "Bring the companion forward"; tooltip explains. |
| Home › Overview picture always the classic character (Sage) | `RefreshOverview` drew `CompanionCharacters.Get(Settings.CompanionCharacter)` (the 2D set) even in Interactive 3D mode. | Uses the active character: Signature/imported 3D portrait, the user's own picture, else the 2D character; name shows the full 3D name; refreshes when the window is activated. |

## Capability contract changes
- New: `companion_control` (core tool, always offered; LowReversible; mutating, so only with the user's own words in Live;
  conversation-only, never in background tasks; claims no desktop resource). Duplicate effects: `CompanionEffectGate`
  merges the same action from two routes within 4 s (local phrase + the model's call for the same words); repeats from
  the same route still run.
- New: `desktop_set_wallpaper` (LowReversible, verified by read-back) and `desktop_get_wallpaper` (read) in the `pc` family.
- Registered tools: 106 → 109.

## Pass 2 (v0.16.0)
- §18 acceptance harness (FIXTURE): `tests/acceptance/scenarios.jsonl` (declarative: id, set dev/heldout, category,
  language, utterance, expected effect, evidence level) run by `AcceptanceScenarioTests`. 84 scenarios (47 dev, 37
  held-out; English and Roman Urdu; launches, self-control, negatives, task requirements). Gates: dev 100 %, wrong
  target 0 in both sets. Held-out was written before the run; first run: 4 deferred + 1 wrong (requirements). Generic
  fixes, not phrase-specific: "want/need/give me" + count is an output request; an exact app alias containing "file"
  launches; "pull up/show me/go to" launch verbs; "mera/meri" qualifier. After: dev 47/47; held-out 36/37 handled
  locally, 1 deferred to the assistant ("come back here"), 0 wrong.
  Note: the held-out set was used once to find these defects, so it is no longer unseen; new held-out cases must be
  added for the next measurement.
- §17 diagnostics: the existing "Save diagnostics report" now scrubs user name/folders, e-mails and numbers (logs were
  only key-redacted) and has a reference (VS-xxxxxx). `SupportReport` + `SupportReportTests`.

## Pass 3
- §7 Store apps: `PackagedApps` filters shell:AppsFolder entries (AUMID ids, system entries hidden); WindowsAppCatalog
  reads them through Shell.Application (read-only) and launches `shell:AppsFolder\<AUMID>`; UWP windows matched by
  ApplicationFrameHost + title. `PackagedAppTests` (UNIT). WINDOWS pending.
- §14 recovery: `FailureKinds` classifies every tool error code in the source (the test scans all of them: none
  unclassified) into a kind with retry safety and a next step; the live tool response carries `failureKind`,
  `retrySafe` (never for permission, never for an effect with unknown outcome) and `nextStep`. `FailureKindTests`.
- Secret scan: red on history (fake key-like test literal in commit 7ad744d, confirmed with the pinned gitleaks). The
  owner approved an allowlist entry, but Claude is not permitted to change the scanner config; the owner adds it.

## Pass 4 — §4 capability contract audit (and the §5 gaps it found)
- `CapabilityContractTests` (UNIT, over every registered tool via `U9Catalog`, which is itself checked against AppHost):
  schemas well-formed (object, typed properties, `required` names exist, enums non-empty/unique) — all 109 clean;
  unique names and descriptions; risk tier matches "changes something" — clean; no outcome/error combination reports an
  unverified change as done (`ExecutionStatuses.Classify`, exhaustive); every mutating tool either verifies independently
  or is on a reviewed list of 21 tools whose Execute observes the result itself (a new unreviewed one fails the test);
  every name in the background-task exclusion list is a real tool (a renamed tool would otherwise slip into tasks).
- Companion menu ↔ conversation audit (source scan of the menu): every item is either reachable by conversation or
  listed as deliberately UI-only with the reason (Full control: owner decision; unmute by voice: a muted mic can't hear;
  hide: would hide its own controls; picture: needs a file picker). Findings fixed: **Bigger/Smaller** and
  **Settings/Companions** had no conversational route → `companion_control` `bigger`, `smaller`, `open_settings`
  (same code as the menu: `ApplyScale` with its limits, `ShowMain(Appearance)`; verified by the saved size / window
  visible; "already as big as I can be" at the limit). Status reported `activeTasks` as a constant 0 → real count.
  Character switching by conversation was added in pass 12.
- §5 stop: in the live companion only the Stop hotkey stopped speech and running work; a spoken "stop" waited for the
  model. Now a whole-utterance stop ("stop", "cancel", "be quiet", "ruko", "bas karo", "chup ho jao", Urdu script) runs
  the hotkey's `Hush()` locally at once; the words still reach the assistant. One test for all routes (`StopPhrases`,
  shared with classic mode); "stop the music", "bas stop pe utar do", "don't stop" are not stops. UNIT; WINDOWS/VOICE pending.
- Local: 2300 passed, 0 failed.

## Pass 5 — §9 outcome check for work done inside another app
- Gap: working through an app's own window (Paint: draw with `ui_drag`, Ctrl+S, type a name, choose PNG, Save) had no
  outcome check. Every UI step could "succeed" while the file went to another folder, kept Paint's default type or held
  an empty canvas, and the task ledger counted only files made by VoxStride's own tools (and knew no picture formats).
- New read-only `files_check_saved` (apps family; Read risk): file inside the allowed folders, written within N minutes,
  real type from its bytes (PNG/JPG/BMP/GIF/PDF/DOCX/XLSX/PPTX/text, never from the name), and for PNG (8-bit
  grey/RGB/palette/RGBA, all five scanline filters) and 24/32-bit BMP a real decode that rejects a single flat colour.
  Failure codes map to Verification/NotFound/Permission kinds with next steps. `TaskRequirements` knows png/jpg/bmp as
  requested outputs; the ledger counts a file only once this check confirms it (UI key presses alone deliver nothing).
- `SavedFileCheckTests` (UNIT, synthetic pictures): drawn vs blank for each filter/colour type, PNG named .jpg = wrong
  format, old file = not the new save, missing/empty/outside, Office/text sniffing, BMP, Roman Urdu requirement, wallpaper
  request is not an output, ledger needs the confirmed save. Local 2317/0. WINDOWS (real Paint) pending.

## Pass 6 — scoped multi-step approval inside one app
- Gap: drawing in Paint or working an unfamiliar app needs many clicks at a position (`ui_click`) and drags
  (`ui_drag`), and each asked separately, which made such work impractical.
- `AppStepGrants` (Core/Execution) + `ToolBroker.AppGrants`: on the first such question the user may explicitly choose
  "allow more in this app" (an unticked box on the approval card, or "yes to all" / "haan sab kar do" by voice or typing).
  Then up to 25 more clicks/drags in the SAME app (process) for the SAME request run without asking, for 10 minutes.
  Never covered: Send/Delete/Pay presses, typing that ends with Enter, screenshots, files, browser, any other app, any
  other request, anything after untrusted content was read (careful mode ends the grant), background tasks (task broker
  has none). A plain yes or Approve still covers one step. Each covered step is logged and shown ("Allowed by your earlier
  OK for mspaint"). The standing-rule path no longer fires for app scopes (only for reversible folder moves).
- `AppStepGrantTests` (UNIT through the real broker): plain yes = one step; limit; other app; other request; four kinds
  never covered; expiry; careful mode; no offer after untrusted; spoken "yes to all"/"haan sab" vs any "no". Local 2335/0.

## Pass 7 — one trace per command (§17)
- Gap: a command's path was spread over separate log lines (live turn, run, route, tool) joined only by internal run
  GUIDs, so "it said OK but nothing happened" could not be followed from the words to what was done.
- `CommandTraces` (Core/Diagnostics): one short id per command (`VX-3F9A1C`, from the command id) on every stage —
  heard (live voice / typed / classic), route (Direct + recipes, Cloud + provider, read-only, or the live model with or
  without user words), every broker step with its real status (Verified/Completed/Unverified/Failed + error code + ms;
  the broker is the one path every step takes, so nothing is missed), and the result + reply for classic/typed runs.
  Each stage is a `trace` log line; the last 50 commands go into the diagnostics report as `commands.txt` (scrubbed like
  the logs). Text follows the log's content setting. Memory bounded (kept ≥10 min, hard cap 500).
- `CommandTraceTests` (UNIT through the real broker). Live reply text is not in the trace yet (the tool outcomes are).

## Pass 8 — new held-out scenarios and categories (§18)
- 60 new held-out scenarios, written before the first run, in five new categories: files (10), browser (8), multi-step
  (11), security and recovery (25: stop phrases and their negatives, yes/no answers, "yes to all", "don't open paint"),
  memory (6); English, Roman Urdu and Urdu script. New check kinds: the capability families a request brings to the
  assistant (missing = deferred, never wrong), compound requests must not be half-done locally ("open paint and draw a
  house" must reach the assistant whole), stop, answer, allow-all.
- First run: 59/60 pass, 0 deferred, 1 wrong — "sure go ahead" was not a yes (the question stayed open; safe but a miss).
  Generic fix: natural unambiguous yeses added ("sure go ahead", "ok go ahead", "of course", "please do", "bilkul",
  "ہاں بالکل"…). Harness rule made explicit: an unanswered question is deferred; a yes heard as no, or anything heard as a
  yes that wasn't, is wrong. After: 144 scenarios; dev 47/47; held-out 96/97, 1 deferred ("come back here"), 0 wrong.
  These new held-out cases have now been seen once; the next measurement needs fresh ones.

## Pass 9 — responsiveness while work is running (§5/§14)
- `ResponsivenessTests` (FIXTURE: real companion, broker and approvals; fake transport and microphone), against a job that
  would run 30 s: **stop** (Stop hotkey, and since pass 4 a spoken whole-utterance stop) — the job sees cancellation in
  0–6 ms, the model is told "cancelled" in 10–220 ms, the voice stops, the conversation stays open; **mute** during a job —
  0.0–0.1 ms, nothing more is sent, the job itself carries on and its result still arrives; **stop during a yes/no
  question** — declined in ~10 ms, nothing done. Bounds in the tests are generous (1–2 s) so CI doesn't flake.
  Measured locally on Linux; WINDOWS/VOICE (real microphone and network) pending.

## Pass 10 — settings kept on upgrade (P7)
- Gap: settings loaded all-or-nothing; one value that no longer fitted (a removed choice, a changed type) made every
  setting fall back to its default on upgrade.
- `AppSettings.Parse`: a value that can't be read is dropped by name (logged) and everything else is kept; known upgrade
  steps (WindowsOnline speech, cinematic mode, old themes, removed Claude provider) still apply. The one WPF-dependent
  property moved to `AppSettings.Windows.cs`, so the settings format is compiled and tested on every platform.
- `SettingsUpgradeTests` (FIXTURE): a synthetic v0.15.0 settings file (all 90 settings of the v0.15.0 source, each changed
  from its default; generated from the tag) loads with every value kept; every v0.15 setting still exists; one bad value
  resets only itself (failed on the old loader); upgrade steps. The real installer upgrade on Windows is still CI's
  clean install/uninstall only (no 0.15 → 0.16 in-place install run yet).

## Pass 11 — provider setup status (P8)
- Gap: only "key present / not set" in the report and an error after a failed request; the assistant couldn't tell the
  user why it couldn't think, and a rejected key or the daily limit looked like "a technical issue".
- `ProviderHealth` records each real request's outcome (classic and task runs); `ProviderSetup` turns key saved (never the
  key), main/backup role, model, today's limit and the newest real outcome into one readiness value per provider and a
  plain summary with the next step ("OpenAI isn't usable right now, so Gemini (backup) takes over. The key was
  rejected…"; "The live voice conversation needs a Gemini key"). Shown in companion_control `status` (`aiSetup`, read off
  the UI thread) and the diagnostics report. `ProviderSetupTests` (UNIT). Live-connection outcomes are not recorded yet.

## Pass 12 — switching character by conversation; live outcomes in provider status
- `companion_control set_character` ("switch to Scarlett", "be Kai"): `CharacterNameMatch` maps the name as said to
  exactly one character of the current mode (full name, id, unique first name), lists what is available when none fits,
  and asks when several fit (never guesses). The app runs the same steps as the companion menu (Classic) or Studio's
  gallery (Interactive 3D): setting, the character's own voice, look, personality. The voice/personality restart waits
  until the conversation is idle (B47 policy), so the reply in progress is never cut. Verified when the new character is
  on screen; otherwise reported as "switching" (unverified). Every companion menu item is now reachable by conversation
  or deliberately UI-only. `CharacterSwitchTests` (UNIT).
- Live connection outcomes (key rejected, quota, network, service) now count for Gemini's provider status; microphone
  and speaker problems don't (they are the PC's, not the provider's).

## Pass 13 — drawing strokes on a captured window (§9, handoff item 1)
- Gap: Paint "draw a house" had only single clicks at a point and element-to-element drags; no way to draw a line or a
  shape, and nothing checked that a stroke left a mark.
- `ui_drag_path` (`DrawTools.cs`): one stroke through 2–64 points of a recent `ui_capture_window` image, straight lines
  between them. Refused before any input for unknown/old captures, points outside the image, strokes under 3 px, a moved
  or resized window, a covered point, a held key/button. Asks like `ui_click` (operation `ui.drag_path`, scoped to the app,
  so it is one of the `AppStepGrants` scopable kinds). Windows: `WindowsUiAutomation.DragPathAsync` moves in ≤6 px steps
  and stops at once if the user moves the mouse, presses a key or the window loses focus; the button is always released.
- Verified, not assumed: after the stroke the window is captured again (locally; never sent to the AI or saved) and the
  pixels along the path (3×3 around samples every 3 px) must have changed for ≥ 60 % of the path; otherwise Partial,
  "the window looks the same there … the drawing tool may not be selected". The fresh capture is returned as
  `nextCaptureId`, so further strokes don't need another screenshot question.
- `DragPathTests` (UNIT, synthetic Paint with a real pixel canvas): stroke drawn and confirmed; nothing drawn → Partial;
  bad/old/moved → refused with no input; careful mode asks for every stroke; draw a house in 4 strokes + Save click +
  `files_check_saved` confirms the PNG has a drawing. `TypedWindowsAcceptanceTests.Paint_typed_command_draws_a_house_and_saves_it_as_png`
  (WINDOWS CI, real mspaint): typed command → capture → 3 strokes each verified by re-capture → ctrl+s → Save As dialog →
  file name → Save → `files_check_saved`; the test independently decodes the PNG and counts drawn pixels.
- WINDOWS CI (run 47378127205, real mspaint): all 3 strokes drawn and verified by re-capture (100 %, 100 %, 94 % of each
  path changed); one approval card per stroke. The save then failed, which exposed a product gap: the window list only
  contained un-owned windows, so an app's own Save As / Open dialog (owned by its main window) was never listed, and
  "save it as PNG" could press ctrl+s but never see the dialog. Fixed: visible, titled standard dialogs (#32770) owned
  by an app are listed too (other owned popups stay hidden; Run-box and typing refusals unchanged).
- Next CI run (47379612302): the dialog was found and the file name typed, but `ui_invoke` on the dialog's Save button
  hung ("the app stopped responding") and nothing was saved; the product reported that honestly (no false success).
  The scripted plan now presses Enter in the file name box instead. Open item: find why UI Automation Invoke on a common
  Save dialog's button blocks (likely the synchronous Invoke while the dialog runs its own modal save), so `ui_invoke`
  can be used there too. Unrelated in the same run: `U11CMeasurementTests` enqueue p95 313 ms vs 250 ms target on the
  shared runner (passed in earlier runs today; threshold not changed).
- Next run (47382039876), with on-screen diagnostics: Enter reached the dialog, which answered "You can't save to
  'This PC'" while its File name box showed the full path. Root cause: `ui_set_value` sets text through UI Automation
  (WM_SETTEXT), which the common dialog doesn't notice (it listens for typing, CBN_EDITCHANGE), and the read-back
  wrongly confirmed "done". Fixed in the product: a text box in a standard dialog is cleared and then typed into.
  `DialogTextBoxTests` (UNIT).
- Run 47384543500: **real Paint drew the house and saved the PNG end to end**: `files_check_saved` "Confirmed:
  house-….png is saved as a PNG picture, 614×460, with something drawn in it"; the test's own decode counted 1654 drawn
  pixels. The run still wasn't reported as done, because ctrl+s and Enter can't be read back. New rule (`RunCoordinator`):
  an attempted-but-unconfirmed input step inside an app (keys, press, click, typing, drag/stroke) counts as confirmed only
  when a LATER `files_check_saved` confirmed the file and the whole assignment is finished; failed or unknown-outcome
  steps never. `SavedFileCoversInputStepsTests` (UNIT, through the AppHost-wired typed rig; the positive case fails
  without the rule). Same run: `UiElementIdTests.IdsFromAnOlderObservationNeverAliasNewControls` timed out waiting for
  its fixture (ran before the Paint test; its duration grew 6 → 10 → 28 → 37 s over today's runs): a pre-existing
  readiness flake on a busy runner, left for a separate root-cause pass.
- Run 47386949841 (a6a6176): `Paint_typed_command_draws_a_house_and_saves_it_as_png` **passes** on the real Windows
  desktop (strokes verified, PNG saved and confirmed, run reported done); `ThirdVideoInTopRowAcrossLayouts` passed in
  all 5 layouts on the last 4 runs. Windows job still red only because of the `UiElementIdTests` fixture-readiness flake
  (failed in the last 2 runs; the fixture shows no dialogs, so the dialog-listing change can't be involved).
- **Finding for the owner (decision needed):** in a conversation run the screenshot (and even `apps_list_windows`) is an
  untrusted read, so careful mode starts, and "allow more in this app" is refused in careful mode by design. So in the
  real product the grant never applies to capture → click/stroke work: every stroke of a drawing asks. Shown by
  `WithProductCarefulModeTheCaptureMakesEveryStrokeAsk`. Not changed, because it is a non-negotiable safety rule. Options:
  (a) keep asking every stroke; (b) let the user's explicit app grant cover coordinate steps in that same app even after
  reading that app's own window (still never after web pages/documents, never Send/Delete/Pay); (c) a "drawing mode"
  that asks once per drawing with the whole set of strokes shown on the card.

## Pass 14 — flaky Windows BrowserTests.ThirdVideoInTopRowAcrossLayouts (handoff item 2)
- Evidence: CI logs of the failing runs. 2026-11-30 (run 46517385995): `Timeout 30000ms exceeded … navigating to
  "http://127.0.0.1:56320/yt?cols=3&ad=0", waiting until "domcontentloaded"` while the tests around it ran at normal
  speed (not runner load). 2026-11-27 (run 45942288401): `HttpListenerException` on start (port in use), since handled.
- Root cause: the fixture web server picked a random port in 49200–60000, inside Windows' dynamic (ephemeral) port range,
  and HttpListener registers through http.sys as a wildcard, so a socket another process had bound to 127.0.0.1 on that
  port received the browser's connection and never answered. Second defect with the same symptom: an exception while
  writing one response ended the serve loop for the rest of the test.
- Fix (test infrastructure, no timeout changed): `FixtureSite` binds its own socket exclusively to 127.0.0.1 on a port
  the OS assigns, serves each connection separately with a 10 s per-connection limit, and contains each connection's
  errors. Checked locally (Linux): 50 concurrent requests answered, server keeps working after clients that disconnect
  mid-request, two sites never share a port. WINDOWS CI confirmation pending (flake rate was low, so one green run
  doesn't prove it; watch the next runs).

## Pass 15 — live replies in the per-command trace (§17, handoff item 3)
- Gap: live-mode traces stopped at the tools: what the companion actually said was only in a separate log line, and a
  turn where the model answered without calling any tool ("Opening Paint now." and nothing happened) had no trace at all.
- Now the reply is added to the trace of the turn it answers (heard → route → tool … → reply), marked "(interrupted by
  the user)" when cut off, and the log line carries the trace id. A reply to the user's words with no tool call starts
  its own trace with route "answered without calling a tool". Replies to context alone (screen updates, chat, no user
  words) are not commands and get no trace. Text follows the log content setting, as before.
- `LiveCompanionTests` (UNIT): tool then reply in order; answer without a tool is traced; context-only reply isn't;
  interrupted reply is marked.

## Pass 16 — one different method after "the action itself failed" (§14, handoff item 4)
- Gap: after an ActionFailed error the assistant was only told to try a different method; nothing stopped it repeating
  the identical call once more, or trying endless variations; classic (non-live) runs didn't get the failure kind and
  next step at all.
- `TaskLedger` (shared by classic and live runs): after the action itself failed, the identical call is refused at once;
  one materially different method may follow; when that fails too, the tools that failed are not tried again in that
  assignment and the next step says "stop and tell the user what was tried and the specific errors". Other kinds keep
  their rules (a stale screen may still be retried once after looking again). Classic runs now get `failureKind`,
  `retrySafe` and `nextStep` like live mode. `ActionFailedRecoveryTests` (UNIT).
- **Bug found by the Windows Paint run:** "save it as PNG to 'C:\…\Documents\…\house.png'" was read as a request for
  2 pictures, because "Documents" in the folder path matched the plural-deliverable words, so the run reported "still
  missing 2 more PNG pictures". Root cause fixed: a path counts only by its file name (URLs untouched).
  `RequirementsIgnorePathWordsTests` (UNIT).

## Pass 17 — Save-dialog press hang and the first-UI-test readiness flake (handoff items 1–2)
- **Save button hang (root cause):** `ui_invoke` used UI Automation's InvokePattern, which for a Win32 push button sends
  BM_CLICK synchronously: the call waits for the dialog's whole OK handler (the save itself, an overwrite question).
  In Paint's Save As it never returned (run 47379612302: "app stopped responding", nothing saved). Now a push button
  that sits directly in a standard #32770 dialog is pressed by posting the dialog the same WM_COMMAND/BN_CLICKED a real
  click sends (only when the button is visible and enabled; disabled → `element_disabled`), and the press is verified
  by the dialog closing; a dialog that stays open is reported unverified, never retried. Other controls keep Invoke.
  The real-Paint acceptance test presses Save through `ui_invoke` again (it pressed Enter as a workaround).
- **UiElementIdTests readiness (cause):** `dotnet test VoxStride.sln` ran all test projects at once on a 4-core runner,
  and inside the Windows project the non-Desktop classes (real winget, PDF OCR, a Notepad launch) ran alongside the
  first Desktop test. Readiness time grew with the suite (6 → 10 → 28 → 37 s, failed at 30 s). CI now runs the test
  projects one after another, and the Windows project runs one test class at a time (`xunit.runner.json`). The
  timeout is unchanged; on failure it now reports the stalled stage (window not listed / observation timed out /
  controls missing), the slowest observation and the fixture's CPU time and responsiveness. The same contention fits
  the one-off U11C enqueue p95 failure (313 ms, threshold unchanged).
- WINDOWS evidence (CI run 47394771127, b808f63): all green except the history secret scan. UiElementIdTests passed in
  6 s; the real-Paint run passed with Save pressed through `ui_invoke` (PNG 614x460 confirmed by the product and by an
  independent decode); enqueue p95 25.6 ms (was 313 ms). The Release workflow runs its tests the same way.

## Pass 18 — live conversation through OpenAI Realtime (owner request 2026-12-05)
- Owner: "build it for OpenAI as well, just like Gemini, but never change the Gemini." Live mode only had a Gemini Live
  connection; with only an OpenAI key it said "Add a Gemini key to talk".
- New `OpenAIRealtimeTransport` (src/VoxStride.Providers/OpenAIRealtime.cs) implements the same `ILiveTransport`, so the
  companion's rules are shared unchanged: authorization from the user's own words, careful mode, approvals, Full
  control, dictation, memory, persona, lip sync and usage limits. `GeminiLive.cs` is untouched.
- Protocol (OpenAI Realtime GA, WebSocket, key in the Authorization header): PCM 24 kHz both ways (the 16 kHz microphone
  is converted 2:3, seamless across chunks), server VAD with Gemini's timing (700 ms silence, 200 ms lead-in), user and
  reply transcription, tools as functions, outputs + response.create, images as data URLs. Models tried in order
  gpt-realtime-2.1 → gpt-realtime-2 → gpt-realtime (the working one is remembered); transcription gpt-transcribe →
  gpt-4o-mini-transcribe → whisper-1. A key/quota/network failure stops at once, as for Gemini.
- Key difference handled in the transport: OpenAI transcribes the user's speech after they stop (Gemini streams it
  during speech). The companion authorizes tools only from the user's words, so function calls and the reply's end are
  held until that transcription arrives (max 4 s; a failed transcription releases them). Audio is never held. Usage is
  reported as a running total per turn, like Gemini. Talking over a reply stops playback and truncates the unplayed part
  (OpenAI requires that on WebSockets). Sessions end at 60 min: a go-away at 55 min reconnects.
- Choice: Voice & conversation › "Talk through": Automatic (Gemini whenever its key is saved — the previous behaviour),
  Gemini Live, or OpenAI Realtime. Separate OpenAI live-audio consent (agreeing for Google never covers OpenAI), its own
  indicator text and consent question; usage recorded as "OpenAILive" and counted in the same daily limit. Without
  built-in web search, the OpenAI instructions point web lookups at VoxStride's browser tools (Gemini text unchanged).
- `OpenAIRealtimeTests` (UNIT, 12): message shapes, parsing, resampler, words-before-tool-call ordering, interruption,
  cancelled replies, usage totals, service choice, consent separation, unchanged Gemini instructions. Full core suite
  2416/2416 locally. WINDOWS: build pending CI. LIVE: not tested against the real OpenAI service (needs the owner's
  paid API use); the owner's first test is the real check.

## Not done yet (honest list)
- No WINDOWS/LIVE/VOICE/OWNER-HARDWARE evidence for any item above, except where CI (WINDOWS) is named; pass 13's real-Paint run is WINDOWS CI only, not on the owner's PC (Windows 11 Paint may differ).
- Open (next): the owner decision on "allow more in this app" after a
  screenshot (pass 13); real Paint on the owner's Windows 11 PC (CI uses the server's Paint).
- Not started: recovery categories beyond existing ones, learned-workflow measurements, packaged-app discovery beyond builtins, the
  remaining ~900 scenarios, LIVE/VOICE evaluation (needs your API credits authorized), an in-place 0.15→0.16 installer run on Windows, provider comparison, competitor benchmark.
