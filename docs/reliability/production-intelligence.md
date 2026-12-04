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

## Not done yet (honest list)
- No WINDOWS/LIVE/VOICE/OWNER-HARDWARE evidence for any item above.
- §6–§21 of the assignment (routing paraphrase sets, unfamiliar-app interaction, scoped authorization, recovery,
  acceptance harness of ~1,000 scenarios, diagnostics export, installer/upgrade verification) are not started in this pass.
