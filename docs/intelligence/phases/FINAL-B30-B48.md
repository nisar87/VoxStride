# Final: closing B30 (slide deck) and B48 (first-run setup)

Branch `feature/final-b30-b48` from main 80adaba. Offline harness **1810/1810** (Linux, Release, after merging main eb89b7b). Windows CI run
46680997618 (409ca45) green, all four jobs. Typed acceptance: positive cases fully verified **99/108 (91.7 %)**, up from
93/108; 9 partial remain (B27 human visual review, B35 isolated build runner, B47 appearance), 0 product failures, 0 false
success, 0 unauthorized effects.

## B30 slide deck: independent layout check (was "render BLOCKED")

Option (b) does not exist: the GitHub `ubuntu-24.04` and `windows-2025` runner image lists have no LibreOffice, Office or
other PPTX renderer, and installing one was not allowed. Option (a) was built:
`tests/VoxStride.Tests/Intelligence/Final/PptxLayoutChecker.cs`. It does not call `PptxWriter` or any product code. It reads
the zip, resolves each shape the way PowerPoint does (slide → layout → master placeholder by idx/type; body insets, autofit,
list styles, master title/body/other styles, default text style, group transforms), and measures text with its own
TrueType parser (head/hhea/hmtx/cmap 4) over the bundled DejaVu Sans. Its advances match Pillow's (M 1767, i 569 units).

Checks: every frame and picture is inside the slide; text frames don't overlap each other or a picture; no empty
slide placeholder; every run ≥ 18 pt after autofit scaling; word-wrapped text fits the frame height and no word is wider
than the frame. The measurements are pessimistic: DejaVu is wider than the Calibri the deck asks for, bold +12 %, lines
1.2 × size, and characters missing from the subset use the widest advance. **Not a pixel render:** colour, contrast and the
look of the theme are not judged.

B30 outcome `render-check` (always BLOCKED) → `layout-readable` (manifests updated). Result v01–v03: 3–4 slides, 6–8 text
frames, 24–40 pt, fullest frame 49 % of its height, 0 problems.

Tests: `PptxLayoutCheckerTests` (12: font metrics, normal deck, overflow, long title, unbreakable word, off-slide frame,
overlap, 10 pt run, 12 pt through the master style, empty placeholder, picture off-slide/over text, autofit scale).
Mutation checks on the product writer (restored): master body 24 → 12 pt fails B30 ×3; body frame moved over the title
fails B30 ×3.

Known limit (found by the checker): `PptxWriter` doesn't shrink or split long content. 14 long bullets overflow the box,
and the checker reports it. The B30 decks are short, so they fit.

## B48 first-run setup: the installed wizard driven through UI Automation (was "BLOCKED-ci")

- `tests/VoxStride.FirstRunUia`: a test-only console driver. It references no VoxStride project, is never published, and
  is skipped unless `GITHUB_ACTIONS=true`.
- `scripts/Test-FirstRun.ps1`: runs after `Test-Installer.ps1`, which ends with a verified clean uninstall. For each
  variant it checks the machine is clean, installs silently and confirms no driver file and no mention of it in the
  installed VoxStride assemblies. It then runs the driver, uninstalls, and checks that the app and data folders are gone.
- No product flag, hook or argument is used. The app starts exactly as a user starts it. The only change is
  `HTTPS_PROXY`/`HTTP_PROXY`, which point to the driver's local recording proxy.

Each variant runs the walkthrough below through the real UI. The provider matches the Core B48 case: v01 Claude, v02
Gemini, v03 OpenAI.

1. Step 1: Live-audio consent is off by default and left off. Microphone consent is on by default and turned off.
2. Step 2:
   - The "what is an API key" text is shown.
   - The provider is chosen and the guide shows 3 steps and 4 official links (`platform.claude.com`,
     `aistudio.google.com`, `platform.openai.com`). The links are not clicked.
   - The key help is expanded: storage in Credential Manager, costs and limits, failures, and the no-key fallback.
   - A **fake key** is assembled at run time (`vxs-fake-` + random; never committed, not shaped like any provider key) and
     typed into the password box.
   - **Save and test connection must fail honestly:**
     - v01 and v03: tunnel to the provider host only. Result "✖ The API key was rejected." with the copy-again fix and
       the official key URL.
     - v02: offline, the proxy refuses everything. Result "✖ Network error …" with "check the internet connection, VPN or
       firewall".
3. Step 3: The permission tutorial ("asks first", "approval") and the folder and option choices are shown. Start at
   sign-in is off.
4. Step 4: The local demo "How much space is left on C?" answers with no key and no provider request.
5. Finish, then these checks:
   - `settings.json` persisted: FirstRunCompleted, MicrophoneConsent false, LiveAudioConsentVersion 0,
     LiveAudioConsentAsked, ActiveProvider null (a failed test activates nothing), no Run value.
   - The key is in Credential Manager (`VoxStride/provider/<p>`).
   - The Control Center diagnostics view and the diagnostics report, saved through the real Save dialog, don't contain
     the key.
   - No file under `%LOCALAPPDATA%\VoxStride` contains the key or any 12-character piece of it (UTF-8/UTF-16).
   - The proxy saw the key in clear text 0 times. Tunnels went only to the provider host; other requests (the update
     check to api.github.com) were refused.
   - 0 direct (non-proxy) connections were seen. The TCP table is sampled every 25 ms, about 3 600 samples.
   - The fake credential is deleted afterwards.

Evidence: `tests/fixtures/intelligence/evidence/b48-firstrun-ci.json`. It is rebuilt by `scripts/ingest_b48_evidence.py`
from the `B48-UI` lines of the CI log, because the artifact store can't be reached from the sandbox. The Core outcome
`clean-install-ui-walkthrough` re-checks every one of the 18 required predicates per variant, not only the verdict.
Mutation check: one predicate flipped makes that variant fail.

**BLOCKED-owner (not part of the pass):**
- a successful connection test with a real key (provider becomes active)
- a real AI request after setup
- a walkthrough by a person who doesn't know what an API key is

These are owner checklist item "setup guide / add a key".

### Product bug found and fixed by the walkthrough

The first CI run failed `local-fallback-works-without-a-key`. If the user declines microphone consent, setup mutes the
conversation, and `ConversationCoordinator` then ignored **every typed command** as "Busy — finish or cancel the current
task first". The setup demo hung on "Working…", and typed commands in the Control Center would not run for that user.

Fix (`ConversationCoordinator`): mute is about the microphone, and a typed command is an explicit commit.
- Typed commands now run while muted.
- Nothing starts listening: hotkey and wake are still ignored, also during the run.
- The state returns to Muted after the run and after a screen unlock.
- A running task still makes new typed input wait.

Tests:
- `Typed_command_runs_while_the_microphone_is_muted_and_the_mute_stays`. Mutation-checked twice: reverting the fix fails
  it, and removing the return to Muted fails it. The extra `_muted` guard on Activate is defence in depth; no test fails
  without it, because `_runActive` already blocks.
- `Typed_command_while_muted_still_waits_for_a_running_task`.

## Security notes
- No new product tool, no AppHost change, no product network or test hook.
- The driver and its proxy run only on the disposable CI runner.
- The fake key never appears in the repository, the CI log or the evidence. The driver prints only its length.
- Sending the fake key to the provider's own API host (v01/v03) is the product's normal key check. It costs nothing (401).

## For the coordinator
- PROGRESS: "Final B30/B48: B30 pass ×3 (independent PPTX layout checker; no renderer on runners, not a pixel render);
  B48 pass ×3 (installed wizard via UIA on clean CI installs, run 46680997618; real-key path + person walkthrough
  BLOCKED-owner); fix: typed commands while muted; positive 99/108 (91.7 %), familiar multi-step gate met (scripted)."
- GAP_REGISTER: `PptxWriter` has no overflow handling (long content overflows; flagged by the checker).
- Shared files touched: `ConversationCoordinator.cs` (fix), `CoordinatorTests.cs`, `TypedCatalog.Create.cs` (B30),
  `TypedCatalog.Conversation.cs` (B48), B30 manifests, `VoxStride.sln` (+FirstRunUia), `ci.yml` (+1 step),
  `docs/final/data/{gates,phases,harness}.json` + results, rendered `docs/final/*.md`, `SCORECARD.md`.
