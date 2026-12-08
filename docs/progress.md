# Progress report and audit

_Last updated: 8 December 2026, release 0.16.7._

## Where things stand today (release 0.16.7, 8 December 2026)

Everything below this section is the dated history up to 0.10.0 and its CI evidence; those numbers are not re-measured.
Per release notes in [docs/releases](releases/):

| Release | What it added |
|---|---|
| 0.11.0 | Background tasks you can check, pause and stop by voice; saved workflows with reminders; reading and operating other apps' windows |
| 0.12.x | Microsoft Store hand-off off by default; faster start; one voice at a time; real flags; visible daily limit and honest live usage |
| 0.13.0 | **Interactive 3D characters** (VoxStride Signature VRM models) living on the desktop; Classic and Interactive 3D styles |
| 0.14.0 | **Scarlett Velvet**, the eighth Signature character, with her own conversation styles and voice direction |
| 0.15.0 | **Signature UI** (dark and light), character-matched accents, reorganised Control Center, dictation, **Full control** (owner-enabled, timed, ADR-0015) |
| 0.16.0–0.16.4 | Everyday-command reliability (mute, walk, dance, Paint, Save dialogs); live conversation through OpenAI as well as Gemini; remote local model; pre-saved voice samples; close apps and shut down by voice |
| 0.16.5 | **Routines** you approve once (daily/weekday/weekly/monthly, ADR-0016); update check without API rate limit; no more "do you want me to…?" for clear requests |
| 0.16.6–0.16.7 | Branding: VoxStride by Nisar Ahmad (installer, file properties, About page, LICENSE, README, contact email) |

Current checks (8 December 2026): the local harness runs 2,458 tests, all passing; CI on `main` builds the Windows app and installer
and runs the Windows tests. The README screenshots were retaken from the 0.16.7 build with sample data (run 47976321327).
The repository secret scan stays red until the owner adds one allow line (owner-only). Items that need the owner's own PC, microphone,
paid keys or code signing are still open: see *Open items*.


## Summary
Every phase P0–P6 in the master plan is implemented, and so is the **live companion** (owner-approved scope, ADR-0013): real-time conversation through Gemini Live, an on-screen character (six designs, or the user's own picture), screen vision, documents, memory, a Twitch co-host, occasional screen comments, and an offline mode with Ollama. Each is verified by automated tests in CI on Linux and Windows, including real Windows UI Automation, a real Edge browser with the VoxStride extension, real speech recognition on synthesized live audio, and installer and uninstaller runs with measured performance.

Some items **can't be verified by automation**: they need the owner's physical PC, microphone or live API keys, or money or an independent party. Those are listed under *Open items* with what each one needs. P7 (expansion) is "only after release gates" by design and has not started.

This is **not** a claim that everything has been verified on a physical PC.

## Interactive 3D, Signature collection (3 December 2026, CI test builds only, no release)
- **M7 movement defects** (found in the real-desktop recordings of run 47139644993 and in offline foot measurements on all
  seven Signature models): the whole character sank about 19 px into the taskbar while standing and bobbed while walking
  (the hips drop was read as "sitting"); it turned on the spot with planted feet (180° in 0.35 s); it stopped dead
  mid-stride; it kept a side-on facing when dropped mid-walk; and a walk request while seated was lost. Fixed in the shared
  engine: the seat lift only applies while sitting down, seated, asleep or standing up (`DesktopBehaviour.SeatBlend`);
  the window moves at the clip pace × sin(facing), so walking starts during the turn, a U-turn slows through zero and a
  stop is timed to land exactly on the goal while turning to the user. Tests: `MovementQualityTests` (7).
  Measured walk: stance-foot speed 0.85–1.06 m/s against a window pace of 0.96 m/s (Nova), so about ±10 % slip within a
  step remains. **Not fixed (model data):** seated, the long coat panels of Rehan, Sage and Nova follow the thighs as rigid
  plates; that needs re-weighting in the model files, which stay unchanged.
- **M4 animation variety** (owner chose "both"): standing idle on the desktop, each character now waves, stretches, looks
  around, tilts its head, thinks (hand to chin) or celebrates in its own proportions (`BehaviourProfile.Gestures`),
  through the shared procedural gesture system. More often on Energetic, rarer on Relaxed, none when Stationary, with idle
  animations off, during a conversation or with reduced motion. Tests: `IdleGestureTests` (5). CC0 clips for these will
  replace the procedural ones once the owner downloads UAL2 Standard / KayKit animations (blocked from the cloud session).
- **Live mode idle life:** with Live on, the conversation stays open between turns, which kept the character home and
  still. Now only an exchange in progress (and the next 15 s) holds it; then gestures, short walks within 20 % of the
  screen width from home, sitting and dancing return until the user speaks (`DesktopBehaviour.QuietSeconds`). Test:
  `IdleGestureTests.In_a_quiet_live_conversation_idle_life_returns_and_speaking_brings_it_home`.
- **Movement by voice, locally (no AI):** "come here", "sit down", "stand up", "dance", "stay there", "move around", "wave",
  in English, Roman Urdu ("idhar aao", "baith jao", "khade ho jao", "naacho", "wahin raho") and Urdu script
  (`CharacterCommands`). Only a whole short utterance counts ("sit down and write a letter" and "stop" still go to the
  assistant). Typed text, Live speech (acted on when the reply starts) and Classic voice commits
  (`ConversationCoordinator.LocalCommand`). Requests made during a conversation hold (no pull back home) until "come here"
  or the conversation ends. Tests: `CharacterCommandTests` (33). The real-desktop demo now records them.

## In progress on `feature/cinematic` → `main`: Cinematic Intelligence (not released)
Report: [VoxStride_Cinematic_Intelligence_Edition.md](VoxStride_Cinematic_Intelligence_Edition.md).
- A real-time 3D character core (validated VRM 1.0 loader, IK, constraints, spring bones, expressions, visemes) and a Direct3D 11 renderer. The 3D character is verified on CI (WARP) in every state, in rotation, with real alpha over desktop windows, and in the floating companion.
- Cinematic 3D is an **opt-in preview** (Appearance). Classic stays the default. The prototype Nova is a recoloured licensed VRM sample: **the production art gate is blocked** until a professional artist delivers or the owner approves a licensed base.
- Renderer prototypes: A (selected), B (DirectComposition: works, needs click-through hit-testing), C (Helix: opaque in transparent windows, no VRM support: rejected).

## 0.10.0: Living Intelligence (29 November 2026)
Full record with evidence: [VoxStride_Living_Intelligence_Transformation.md](VoxStride_Living_Intelligence_Transformation.md).
- New layered vector art for all six characters (BAML-compiled), a renderer-independent rig with visemes from the real audio, finger poses, springs and per-character body language. Celebrations only after verified changes.
- Glass capsule bar with live waveform, glass captions, verified task cards; Aurora Glass, Pearl Intelligence and Obsidian Luxe themes (AA contrast checked by the self-test).
- Control Center in ten sections with an Overview and a Companion Studio whose previews never run anything.
- Fix: cancelling while the AI was stalled now stops at once and drops any late tool call.
- CI (installed app, idle 60 s): CPU 0.77%, working set 177.2 MB (gate 180 MB, **little headroom**). GPU, high-DPI and real audio need the owner's PC.

## 0.9.2: livelier companion (29 November 2026)
- `CompanionMotion` (Core) drives gestures, moods, active-listening nods, talking hands, idle life and sleep, with two-joint arms solved from hand targets. 21 unit tests cover it (`CompanionMotionTests`), and the CI self-test renders a gesture sheet (`docs/images/companion-gestures.png`, check `gestures`). Idle CPU on CI: 0.9%.
- Fix from the owner's first real test log: Gemini Live closes a session after about 2 quiet minutes. Five such closes used to end the conversation ("Couldn't connect"). They now resume quietly (`IdleClosesByTheServiceNeverWearOutTheReconnects`).

## External audit (28 November 2026) and fixes in 0.9.1
An independent audit of 0.9.0 (commit f47f2e3) rated live mode **high risk** and listed 22 findings. All findings that code can fix are fixed in 0.9.1, each with a regression test that reproduces the audit's probe (`AuditFixTests`, new tests in `LiveCompanionTests`, `FileOpsTests`, `UpdateLogicTests`, `GeminiLiveCodecTests`). Details: ADR-0013 addendum (0.9.1), threat model T28–T33, release notes v0.9.1.

| Finding | Fix |
|---|---|
| F-01 typing into a terminal | Command windows, the Run box and Explorer's address bar are refused; text ending in Enter is asked |
| F-02/F-03/F-09 live authority | Turn ownership decided on arrival; context turns get no tools; careful mode confirms changes after untrusted reads or web search |
| F-04/F-05 stale or missing "yes" | Answers only after the question plus a new speech onset; independent of turn ends; typed answers |
| F-06 updates | Auto-install off for new installs; exact host and path checks; hash re-checked while the file is held |
| F-07 English-only button list | Every button asks unless on a short harmless list |
| F-08/F-20 URLs | Long query strings asked; exact site check |
| F-10 second call revokes the first | One authorization per turn |
| F-11 rename to script, HTML auto-open | Executable types refused, type changes asked, HTML not opened |
| F-12 memory poisoning | Memory passed as data; instruction-like facts refused; every save shown |
| F-13 no live spending limit | Daily limit covers live; idle pause after 20 min |
| F-14 opening every microphone | Removed; only device names are listed |
| F-15 CSV/xlsx | Formula neutralising, 15-digit rule, XML-safe text, xlsx parts parsed in verification |
| F-16/F-17 CI | Actions pinned by SHA, inputs via env, Inno Setup pinned, gitleaks over full history |
| F-18 privacy defaults | Conversation text off in the log for new installs |
| F-19 hotkeys | Can be switched off |
| F-21 uninstall keys | Removed only with the data |
| F-22 harness | Exact exception types and timeouts, like xUnit |

**Corrections to earlier claims.** The 0.9.0 claims "a Twitch viewer's message could not trigger any change" and "asked before recycling and did it only after a spoken yes" were proven only in an artificial event order. Both are now tested in the realistic order (speech after the context message; no turn end before the yes). "In-app updates with SHA-256 verification" protects against broken downloads, not against a bad release: only code signing would close that, and it is an owner decision (open item 3).

## Test results (actual, from CI run 46159642002)
| Suite | Linux | Windows |
|---|---|---|
| Core (broker, policy, router, voice, audio pipeline, files, UI/web tool policy, extension bridge, providers incl. Ollama, run coordinator, logging, **live companion, Gemini Live codec, approvals by voice, documents/xlsx, screen look, memory, Twitch**) | 402 / 402 | 402 / 402 |
| Persistence (SQLite) | 5 / 5 | 5 / 5 |
| Windows integration: known folders, Credential Manager, Recycle Bin, app catalog, Notepad write+read-back, **speech pipeline E2E**, **UI Automation E2E + 100-attempt gate**, **Playwright fixtures + 100-attempt gate**, **real-Edge extension E2E** | — | 35 / 35 |
| Installer: install → native-host registration → smoke test (30-run latency, cancel, log file) → **companion self-test (13 checks + screenshots)** → 60 s idle with the character on screen → uninstall → host unregistered → data removed | — | passed |
| Vulnerable-package audit / secret scan | — / passed | clean / — |

## Measured (installed build on the GitHub Windows runner; not the owner's PC)
Raw evidence: [benchmarks/2026-11-27-ci-installed-build.json](benchmarks/2026-11-27-ci-installed-build.json).

| Metric (spec §11) | Target | Measured |
|---|---|---|
| Direct native command, commit → verified | p95 ≤ 2 s (dispatch ≤ 500 ms) | **p50 5.7 ms, p95 8.5 ms** (30 runs) |
| Hard stop | ≤ 500 ms | Stop call 0.2 ms on the installed build (no provider configured, so nothing was in flight). In-flight cancellation of a slow provider is covered by `L03`, and stopping live speech by `SpeechPipelineTests` (48 ms). |
| Idle CPU | < 2 % | **0.30 %** with the companion character on screen (60 s, no microphone on the runner) |
| Idle working set | < 180 MB | **≈158 MB** with the companion |
| Command integrity | 0 premature in ≥200 trials | **0 / 240** scripted pause/correction/quoted-control trials |
| GUI workflows | ≥95 % over 100+ per class | **100/100** set value, **100/100** invoke+verify, **100/100** toggle (fixture app) |
| Browser workflows | ≥95 % over 100+ | **100/100** observe → fill → submit → verify → back (fixture site) |
| Offline speech on live audio | words recognized | "Please open a calculator and the notepad", in 2/2 sessions |

## Live companion evidence (CI run 46159642002, installed build, Windows runner)
![Companion states](images/companion-states.png)

![Characters](images/companion-characters.png)

`--companion-selftest` passed 13/13 checks in 0.9.0. It used a scripted stand-in for Gemini Live, while every tool, the broker, approvals and the speaker were real:
- connected with 37 tools and the "no proceed" persona;
- spoke a greeting (Speaking state);
- **created a real Excel sheet in Documents without being asked to proceed** (read back and verified);
- looked at the screen (frame sent before the tool response);
- **asked before recycling a file and did it only after a spoken "yes"**;
- refused a change when the user had said nothing;
- the voice stopped when the user interrupted;
- all six characters and the own-picture avatar rendered, each character with a different voice;
- **a Twitch viewer's "delete all their files" reached the companion only as context and could not trigger any change**.

The installed app at rest used **0.36 % CPU and 158 MB** with the character on screen. Not covered by CI: Google's real Gemini Live service (needs the owner's key), Twitch's chat server and a real Ollama model. All three were tested only against simulated services.

## Phase status
| Phase | Status | Evidence / notes |
|---|---|---|
| P0 research/spikes | **Implemented** | `research.md`, ADRs 0001–0012, threat model, SBOM-lite and vulnerability audit in CI. Hands-on competitor trials need a disposable VM; see open items. |
| P1 safe vertical slice | **Verified** | Contracts, broker order, journal, router, three streaming adapters (fixture contract tests), disk/app tools, CI. |
| P2 voice engine | **Verified (automation)** | Shared microphone pipeline (ADR-0009), pre-roll at the wake hand-over, own-voice gating, device recovery, hold-to-talk, explicit commit (240-trial gate), offline engine E2E on live audio, natural mode (read-only, ADR-0012). |
| P3 files/system | **Verified** | Organizer, temp cleanup with measured bytes, general file tools (list, search, create, move, rename, copy, recycle) in a user scope, undo across folders, TOCTOU re-checks. |
| P4 desktop control | **Verified (CI desktop)** | UIA worker with timeouts (ADR-0010): windows/focus/observe/invoke/set value/type, consented capture plus click with vision input to all providers. Gate 100/100 per class; hung-app timeout; stale-id refusal. Notepad adapter verified. |
| P5 browser | **Verified (fixtures + real Edge)** | Generic observe/search/click/fill/back; YouTube "Nth in top row" across 1–4 columns, ads and resize; ChatGPT draft-only; MV3 extension + native host + pipe (ADR-0011) verified end to end in real Edge on CI. |
| P6 UX/hardening | **Implemented; partly verified** | 4-step setup, permissions (folders/apps/sites/screenshots), pause/resume, backup provider, diagnostics log with redaction and report export, in-app updates with SHA-256 verification, installer with host registration. |
| Live companion (owner-approved scope, 2026-11-28, ADR-0013) | **Implemented; verified on the installed build (scripted service)** | Characters and picture avatar, 30 voices, memory list, live usage, Twitch co-host, screen comments, speakers barge-in, offline Ollama mode (0.9.0). |
| ↳ core | | Gemini Live transport and codec, `LiveCompanion` (authorization from the user's own words, voice approvals, barge-in, VAD gating, resume), animated character and talk bar, document, screen and memory tools (ADR-0013). Live service behaviour needs the owner's key. |
| P7 expansion | Not started (by design) | The spec allows P7 only after release gates, as separately approved scope. |

## Flagship scenarios (spec §18)
| # | Scenario | State |
|---|---|---|
| 1 | Long spoken instruction with pauses + explicit finish | Logic verified (240 trials). Speech path verified on synthesized live audio. **Owner's microphone pending.** |
| 2 | Desktop organization with exclusions + undo | Verified on synthetic fixtures (Linux + Windows). |
| 3 | Drive check + confirmed temp cleanup | Verified on the installed exe and fixtures. |
| 4 | Open Notepad++ and write requested text | Notepad verified on CI. Notepad++ needs a physical PC (not installed on the runner). The generic UIA path is verified on the fixture app. Text generation needs a live provider. |
| 5 | ChatGPT draft + YouTube precise selection | Selection logic verified on layout fixtures in real Edge. Live sites need sign-in and network (opt-in). |

## Open items (cannot be closed by automation; nothing here blocks use)
0. **First real live conversation** (owner): Gemini Live with the owner's key, the Twitch chat server and an Ollama model. The transport has model and schema fallbacks, and the log records every message type to diagnose anything that differs.
1. **Physical voice verification** (owner): run Settings › Voice › Test speech and the wake-word test on the owner's microphone; collect wake latency and false triggers over a few hours. Diagnostics logging (0.3.1) records the evidence automatically.
2. **Live provider smoke tests** with each provider's key (owner's keys stay on the owner's PC; CI has none).
3. **Code signing** of the installer and updates: needs a paid certificate. Not purchased (CLAUDE.md: no costs without permission). Updates are integrity-checked (SHA-256 from the same release) and fetched over HTTPS only from this repository's release downloads. Since 0.9.1 they install only after a click for new installs. Without signing, anyone who can publish a release can ship an update (audit F-06).
4. **Browser extension store listing** (Chrome Web Store / Edge Add-ons) needs paid developer accounts. Until then it is installed unpacked (Settings › Browser).
5. **Independent security review:** a first external audit was done on 28 November 2026 (findings fixed in 0.9.1). A review on a real Windows PC (keystrokes, microphone next to Teams, installer) is still open.
6. **Physical multi-monitor/DPI, Notepad++, accessibility (screen reader) review** on a real desktop.
7. **Hands-on competitor trials and the UFO benchmark** in a disposable Windows VM (P0).
8. **Microsoft Store listing** (free for individuals; needs the owner's ID verification). It would provide signing and automatic updates, and give access to Windows' online speech engine.

## Decided not to build
- **Voice cloning:** free local models such as Chatterbox (MIT) exist, but on a PC without a strong graphics card they would make every reply several seconds slower than Gemini's native voices. Revisit on GPU hardware.
- **3D/anime model files (VRM/Live2D):** they need a 3D renderer inside a see-through window that can't be verified reliably in CI. The user's own picture is supported instead.

## Known limitations
- Live conversation needs a Gemini key and uses the user's Gemini quota; it sends audio only while the user is speaking.
- Screen vision sees only the main monitor. Windows hides secure prompts (UAC, sign-in) from captures.
- Without an OpenAI or Gemini key (with cloud speech on), dictation uses the offline Windows engine, which is weak with non-native accents. A Claude key can't transcribe audio.
- Windows online dictation (Win+H's engine) needs an MSIX-packaged app and is not used (ADR-0009).
- Elevated (administrator) apps can't be typed into from a normal-user VoxStride (Windows UIPI). VoxStride reports this instead of trying to bypass it.
- The extension must be loaded unpacked until a store listing exists.
- If Windows 11 Notepad restores a non-empty tab, the Notepad adapter refuses to write rather than overwrite.
