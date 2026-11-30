# VoxStride: Artwork-Driven Character Production (living report)

Brief: `VoxStride_Artwork_Driven_Character_Production.md` (owner, 29 Nov 2026). Earlier reports are kept unchanged:
- `VoxStride_Cinematic_Intelligence_Edition.md`
- `VoxStride_Artistic_Excellence.md`

Status labels: **verified**, **implemented (unverified)**, **partial**, **blocked**, **not started**. No release has been made.

## Production plan (N gates): current status

Brief: `VoxStride_Nova_Production_Rescue_Plan.md` (owner, 29 Nov 2026). Architecture is frozen; the work is now production art, the facial rig and upper-body motion. The A-phase table below is kept as history.

| Gate | Status | Evidence |
|---|---|---|
| N0 Baseline | **verified** (CI run 46292394216: all artistic self-tests pass, `artistic-fixture-not-installed` passes) | The fixture moved to `tests/fixtures/artistic/nova-fixture.vxart` and is **not in the installer**. The app loads bundled (approved) packages, else development packages from `%LOCALAPPDATA%\VoxStride\Characters2D`. The installer test copies the fixture there for the self-test and checks that it was not installed. |
| N1 Master | **approved** (owner, 30 Nov 2026): `art/characters/nova/master/` (original bytes, SHA-256 and provenance), landmarks `art/characters/nova/landmarks.json`, profile with measured guides and `runtimeCrop` y 230–1536 (build-time; original untouched). A package built from the master alone reproduces it at rest (mean difference 0.2/255), and brows, concern, confusion, smile and head motion deform cleanly on her face. Previous status: blocked on the owner. | Exact request: `docs/VoxStride_Nova_Asset_Contract.md` (canvas 2:3, landmarks, prompts), guide `tools/AvatarArt/nova_guide_1024x1536.png` |
| N2 Face kit | **spec ready, waiting for the owner's edits**: `docs/VoxStride_Nova_Face_Kit_Spec.md` (exact edit areas in px, prompts). Pipeline tested on synthetic shapes. | `kit_check.py` validates deliveries. `kit_build.py` builds the package: master + edits → aligned (global phase correlation, then sub-pixel SSD search on the skin ring around each feature, which excludes the changed feature), colour-matched (median gain on that ring), soft-masked variant parts with opacity keys, and identical head/roll/breath/jaw warps on every part. `test_kit_pipeline.py` (synthetic kit with ±3 px shifts and a colour tint): neutral = master (mean 0.003/255); mouth "A" region error 4/255 against ground truth; all 9 variant parts present; contact sheet checked visually. Runtime interop: `tests/fixtures/artistic/kit-synthetic.vxart` loads in C#, is identical to the master at rest and shows each painted shape on its driver channel (unit test). Pending real art: iris/gaze layers (need the wide-eyes edit) and measured landmarks for the approved master. |
| N3 Face rig | **partial**: runtime driver implemented and unit-tested; needs N2 art | `ArtisticFaceDriver` (Core): mouth attack/release with silence gate, viseme weights `mouthA/E/O/F/M/SmileOpen` (sum ≤ 1), `jawOpen`, `blinkL/R`, held micro-saccades, `headRoll`, `browConcern`, `surprise`; 7 tests. Painted variants cross-fade through the existing v1 format (an explicit opacity-0 key at the default), so **no format change** was needed. Mouth shapes are drawn as a stack, so the driver outputs **stacking opacities** (oᵢ = wᵢ / (1 − Σ w above)); a 50/50 blend then shows no closed mouth underneath (tested). |
| N4 Body | **not started**: needs N3 art (arms, back hair). Hierarchy/per-part transforms are only added when that art shows they are needed. | — |
| N5 Desktop/Studio | **not started** (needs a production rig) | — |
| N6 Performance | **partial**: CI idle measurements per mode (below); no physical-PC or voice measurement yet | CI run 46274848968 |
| N7 Acceptance | **not started** | — |

Speech honesty: the mouth follows the audio that is actually playing (loudness and brightness classes). This is synchronised amplitude-driven movement with shape hints, **not phoneme-accurate lip sync**. It never reads the microphone and never delays audio.

### Art-independent work done while the master is being made (30 Nov 2026)

Each item is implemented and unit-tested. Live voice behaviour on the owner PC is **not yet verified**.

| Area | What exists | Evidence |
|---|---|---|
| **Lip sync from the actual audio** | `SpeechShapes` (Core) works on each 40 ms window of the audio *as it is queued*. It measures voicing (pitch autocorrelation), the first two formants (peaks of an LPC spectral envelope), spectral tilt and frication. From these it picks a mouth class: Open, Mid, Spread, Round, Closed (m/b/p and nasal murmur), Teeth (sibilants), Soft (f/th/h) or Silence. `WaveOutStream` stores the classes with each chunk and reads them **40 ms ahead** of the playback position (mouths lead the sound), so playback is never delayed. It uses no model, network or API, and all character modes use it. Honest limit: it classifies sounds; it does not recognise phonemes or words. | Unit tests: Hillenbrand vowels for male and female synthetic voices, fricatives, closures, silence, quiet vowels, CPU budget (< 15 ms per second of speech), old API unchanged. QA on labelled synthetic speech: **89.7 %** (female) and **98.3 %** (male) of frames in the right mouth class. Real-voice accuracy still has to be checked by recording on the owner PC. |
| **Mouth stability** | The driver applies an attack/release envelope with a silence gate. A new mouth shape must be held for 100 ms before another replaces it (coarticulation). Painted shapes are combined with stacking opacities. | QA: the mouth opens in the same frame as the sound (0 ms median, with the 40 ms lead). No frame more than 250 ms into a pause has the mouth open. Painted shapes shown for under 70 ms: 0.96 and 0.84 per second (limit 1.0). The same checks run in CI (`AnimationQualityTests`). |
| **Natural motion** | `NaturalMotion` (Core), used by the 2.5D driver: <br>• blinks at irregular (log-normal) intervals that depend on the state, with double blinks, a fast-close/slow-open lid, blinks during saccades, and none while surprised; <br>• gaze looks away while thinking and when starting to speak, glances while idle, and micro-saccades; <br>• the head drifts at several frequencies (no loop), follows the eyes, and gives speech-beat nods; <br>• breathing varies per cycle, with a breath in speaking pauses; <br>• critically damped springs smooth emotion changes. | 7 tests. Blink interval coefficient of variation > 0.3 and realistic rates. Speaking blinks more than attentive listening. Blinks last 150–450 ms. The head signal never repeats within 3–40 s. Breathing runs at 11–18 breaths a minute, and every breath differs. |
| **Gesture intelligence** | `GesturePolicy`: <br>• priorities: verified task results > emotional reactions and greetings > acknowledgements > idle habits; <br>• per-gesture cooldowns; <br>• entering Error, AwaitingYes, Hearing or Off stops gestures that no longer fit. <br>For the 2.5D body, the driver exposes CompanionMotion's solved arm angles, hair sway, lean and painted hand shapes (with a hold time, so no flicker), so the body kit reuses the existing gesture timing. | 5 tests. QA script: no gesture breaks the state rules. |
| **Idle performance** | `ArtisticFrameGate` skips frames whose geometry and opacity change is below 0.35 display px / 1 %. The window switches to smooth ticks just before a blink or glance and rests in between. | Simulated idle minute: 80 % of frames skipped and every blink frame drawn. CI run 46308117224, 60 s idle, technical fixture: **Artistic 0.94 % CPU** (earlier runs: 2.5 % and 4.18 %); Classic 0.36 %, Premium 0.4 %, Cinematic 8.52 % in the same run. Single CI samples are noisy, and the owner PC is still to be measured (N6). |
| **Reusable character pipeline** | Profiles live in `tools/AvatarArt/characters/<id>.json`: canvas, guides, staged kit and variant mapping. `charkit.py` provides `new-profile`, `guide`, `check`, `build`, `qa` and `selftest` for every character; Nova is simply the first profile. | Synthetic end-to-end pipeline test passes through the profile. A new test profile was created and its guide drawn. |
| **Animation QA** | Three tools: <br>• `tools/ArtisticQa` (C#, runs the app's real motion code) turns a scripted conversation plus a WAV into per-frame channels and metrics with pass/fail checks (speech onset, silence closure, flicker, shape accuracy, blink rate, gestures vs state, head smoothness, frames drawn/skipped); <br>• `qa_speech.py` produces labelled synthetic speech and a demo script; <br>• `kit_qa.py` renders a QA run to an MP4 with audio, with labels and channel bars, plus a contact sheet. | Demo on the synthetic kit: all 7 checks pass for both voices. When the production art arrives, the same commands produce the face-motion clip for owner review. For the real-voice check, a local recording of the app's own audio on the owner PC can be replayed through `ArtisticQa` (kept private, never committed). |

### Owner review of the QA video (30 Nov 2026): placeholder or engine?

| Observation | Cause | Fix |
|---|---|---|
| Blurred or ghosted mouth shapes | **Engine.** A painted shape was faded in proportionally to how open the mouth was (a half-transparent open mouth over the closed lips), and two shapes overlapped while easing. | One opaque shape at a time, with a 50 ms swap and show/hide hysteresis. How open it is now comes from geometry (`mouthOpen` squashes the painted opening). CI asserts that no more than 2 mouths are ever drawn and that ≤ 12 % of speech frames contain a half-visible mouth. |
| Translucent half-closed eyes | **Rig design.** The closed-eye art was cross-faded over the open eye. | The closed-eye art sits in a finely meshed face layer under the open eyes, and the open-eye layer's lid descends evenly onto the lash line. It disappears only in the last 15 % of the closure. Pipeline test: open eyes 0.17/255 and closed eyes 1.0/255 from ground truth. Remaining: during the 2 closing frames the iris squashes rather than being covered. A separate upper-lash layer needs the real art's lash line. |
| Head, breathing and shoulders barely visible | **Both.** The engine amplitudes were too small. The placeholder has no hair, shoulders or arms as separate layers. | Head turn, nod and tilt about 1.6× larger; natural drift and speech beats about 2×; breathing lifts the shoulders. Head targets are eased before the springs, so movement has no sudden accelerations (QA: largest change of speed 0.016 per frame). Hair, shoulders and arms need the body kit. |
| Emotions too similar | **Both.** The synthetic rig had no smile or brow geometry, and the driver averaged both brows. | The driver adds per-side brows and a confusion channel. The kit builder adds smile, brow raise and frown, per-side brows, concern, surprise (brows plus wider lids) and confusion (one brow up, mouth pulled) as face geometry. Painted expressions take over only at the end of a change. |
| Gestures only in the diagnostic panel | **Placeholder.** It has no arm art. | The diagnostic video draws the solved arms (the exact angles and hand shapes the body art will follow), so gesture timing can be judged now. |
| "< 1 mouth-shape change per second" | **Wording.** | That metric counts *flashes*: a painted mouth shape that replaces a different shape and is itself replaced within 70 ms. Normal syllable movement, several openings and closings per second, is intended and not counted. Now 0.24 per second. |

**Interruptions:** once the voice stops, the mouth closes 2.5× faster (167 ms after a barge-in, was 233 ms).

**Real-window recording:** `VoxStride.exe --companion-demo --script s.json --out dir` drives the real companion window on a fixed clock, using the same handlers and audio analysis as live (no provider, mic, speaker or saved settings). CI records the full scenario from the *installed* app with the test fixture: 1,373 frames, 55 s. `tools/AvatarArt/demo_encode.py` produces the desktop video with soundtrack, which CI prints into its log because artifact storage is not reachable from the review environment.

### Pre-art engine round (30 Nov 2026, second review): measured vs. subjective

**Measured.** These are automated and repeatable; they run in CI unless marked.

| Item | Result |
|---|---|
| Lip-sync method comparison on labelled synthetic speech, % of 40 ms windows in the right mouth class (`LipSyncComparisonTests`) | Normal, female: old 60, **new 90** <br>Normal, male: old 59, **new 93** <br>Rapid ×1.8, female: old 63, **new 87** <br>Rapid ×1.8, male: old 63, **new 91** <br>Laughter: old 43, **new 86** <br>Long pauses: old 80, **new 94** <br>5-vowel set, high pitch: old 56, **new 86** <br>"Old" is loudness plus zero-crossing brightness; "new" is speech-sound classification. A fix found here: breathy "h" in laughter was read as a sibilant; sibilants now need a rising spectral tilt (measured: h ≈ 12 dB, s ≈ 22 dB; threshold 17 dB). |
| Audio-visual sync in all 7 conditions (`AudioVisualSyncTests`) | The mouth opens ≤ 70 ms after each sound begins. It is open in at most 1 % of pause frames. It is half-visible in ≤ 15 % of speech frames, and never more than 2 mouths overlap. There is ≤ 1 shape flash per second. |
| Interruption mid-word | The mouth is closed ≤ 250 ms after the cut (CI). The QA scenario measures **67 ms**, previously 167 ms: speech shapes now close at once on barge-in or error, instead of following the smoothed level. |
| Full QA scenario, female and male voices (`tools/ArtisticQa`, not in CI) | All 8 checks pass. Shape accuracy is 88.0 % (female) and 97.1 % (male). The largest change of head speed is within limits: two kinks were found and fixed, from expression targets switching abruptly and from a hard clamp where layers add up. |
| Captions (`CaptionPolicy` plus a real-window self-test check) | Answered questions disappear at once. A reply stays while spoken, then for a read time (3–10 s by length), and goes when the user starts talking. Error notices go on recovery. Off clears everything. |
| Coordinated expressions (`ExpressionComposer`) | Every emotion moves ≥ 3 of eyes / brows / mouth / head / body. Every pair of emotions differs by ≥ 0.2 somewhere. Switching emotions is smooth, and reduced motion keeps the face but calms the body. |
| Gestures | Each play varies speed and size by ±15 %. At most 3 expressive gestures in 20 s; verified results and nods are exempt. The same idle habit never plays twice running. |
| Independent body parts | The 2D skeleton reproduces CompanionMotion's solved hand position exactly (≤ 0.05 px) for wave, talk, type, ask and rest. Synthetic body kit: rest = master; wave overlap with its drawing 0.87, thumbs-up 0.91. The C# runtime raises the right hand > 400 px on the hello wave while the left arm stays still. |

**Not measured yet: needs real recordings or the production art**
- *Multiple languages.* The synthetic conditions vary vowel inventory, pitch, tempo, laughter and pauses, but synthetic speech is not a language. Validation needs short recordings of the app's own voice in each language (for example English and Urdu), replayed locally through `tools/ArtisticQa` and kept private. Without labels, that run measures onset, pause closure, flicker and interruption, but not shape accuracy.
- *Whether it looks natural.* This is a subjective review of the rendered videos with the production art.
- *Real hair, shoulders, arms and hands.* The engine and pipeline support them (bones, calibration, back-hair layer, pendant); quality depends on the body kit.

### Idle resources per mode (Windows CI, WARP, no GPU, 60 s idle, companion visible, technical fixture)

| Mode | CPU | Working set | Private |
|---|---|---|---|
| Classic | 0.16 % | 130.2 MB | 47.1 MB |
| Premium | 0.23 % | 135.6 MB | 53.6 MB |
| Artistic 2.5D (fixture) | 2.5 % | 192.7 MB | 106.3 MB |
| Cinematic 3D | 5.52 % | 234.9 MB | 146.4 MB |

These are CI software-rendering numbers, not owner-PC results. They vary between runs: the next run (46292394216) measured Classic 0.34 %, Premium 0.59 %, Artistic 4.18 % and Cinematic 10.73 %. The order is stable, but single CI samples are noisy; repeated paired trials on the owner PC are part of N6.

## Status (A phases, history)

| Phase | Status | Evidence |
|---|---|---|
| A0 Baseline and resources | **verified** | Baseline commit `1899620` on `main`; CI green (CI + Character build). Resource inventory below. |
| A1 Master artwork | **blocked on the owner**: no approved master; no free image generator (see A1) | Asset request below |
| A2 Layers | **partial**: technical fixture only (layers cut and hidden regions painted from the reference hero crop). See-through / Qwen-Image-Layered **blocked** (GPU). | `docs/images/artwork-driven/fixture-poses.png` |
| A3 Runtime technique | **verified on CI (software rendering)**: option 2 (textured-mesh path beside the existing D3D renderer) | Unit tests (517 pass); Windows CI run 46272639513: `artistic-load`, `artistic-alpha`, `artistic-companion`, `artistic-release` pass. My state count in `artistic-states` was wrong (8, not 9); fixed and re-run. |
| A4 Full Nova + live integration | **partial**: face channels (blink, gaze, speech, smile, brows, small head turn, breathing) from the existing CompanionPose. Body/arm gestures need layered arms (asset request). | Self-test `artistic-*` |
| A5 Performance/accessibility | **partial**: CI software numbers only | Below |
| B Image-to-3D | **blocked**: TripoSR/TRELLIS.2/SkinTokens need an NVIDIA GPU (≥6/24/14 GB); none is free here or on CI | Below |
| A6/A7 | **not started**: waiting for owner approval of Nova | — |

## A0: Baseline and resources (29 Nov 2026)

- **Modes:** `classic`, `premium` (illustrated), `cinematic` (3D), `auto`, and the new `artistic` (Artistic 2.5D preview, opt-in). Saved settings are unchanged; unknown values fall back to Classic.
- **Baseline performance** (Windows CI, no GPU, run 46266946848):

  | Mode | CPU | Working set | Frame time |
  |---|---|---|---|
  | Classic | 0.51 % | 135 MB | – |
  | Premium | 0.61 % | 134 MB | – |
  | Cinematic (WARP software rendering) | 10.5 % | 225 MB | median 116 ms with 1024 shadows |

  Voice timing can't be measured on CI (no microphone or provider keys): **unavailable, not passed**.
- **Resources:**
  - this workspace: 2 CPUs, 7 GB RAM, no GPU; network limited to GitHub and package registries;
  - GitHub Actions: Linux/Windows CPU runners (no GPU), which can reach blender.org and Hugging Face.
- **Inspected leads** (cloned 29 Nov 2026):

  | Repository | Licence | Requirement / verdict |
  |---|---|---|
  | See-through | Apache-2.0 | 12–16 GB VRAM by default, about 8 GB with NF4 quantisation; weights on Hugging Face; free hosted demo needs an HF account and allows 1–2 runs a day |
  | Qwen-Image-Layered | Apache-2.0 | GPU diffusion model |
  | Inochi2D | BSD-2 | D language, OpenGL; C binding last updated Jul 2023 |
  | TripoSR | MIT | about 6 GB VRAM |

## A1: Master artwork

- **Image generation available to me:** the connected Figma tool can generate images, but each call spends Figma AI credits on the owner's plan (a paid service). **Not used without explicit owner permission.** No free generator is available in this environment.
- **Reference target:** `01_Character_Design/01_Nova_Cinematic_Hero.png`, the left hero portrait: adult, warm smile, violet wavy hair, silver/violet headphones with V, pearl/silver jacket with violet panels and V shoulder emblem, crystal pendant. This was used **only** to make a labelled technical fixture.

### Assets requested from the owner

Superseded by the staged contract `docs/VoxStride_Nova_Asset_Contract.md` (N1 master → N2 face kit → N3 body kit), with exact sizes, positions, transparency and prompts.

## A3: Runtime (implemented)

- **Package `.vxart`** (zip): `manifest.json` (schema 1), `atlas.png`, `licenses.json`.
  - Parts are textured triangle meshes in canvas pixels, with a draw order and an optional mask part (stencil).
  - Parameters have ranges and defaults. Keys per part and parameter carry per-vertex offsets and opacity. Interpolation is linear; the default value is an implicit zero key; offsets add across parameters and opacities multiply.
- **`VoxStride.Core.Artistic.ArtisticRig`** validates untrusted packages:
  - limits on size, entries, parts, vertices, indices and keys;
  - safe file names; no paths or URLs; the atlas must be a PNG inside the package;
  - finite numbers, index ranges, UV range, offsets matching the vertex counts;
  - masks may not chain.
- **`ArtisticPose`** evaluates without allocating per frame. Unit tests cover interpolation, clamping, opacity and nine malicious or broken package cases.
- **`VoxStride.Render3D.D3DArtisticRenderer`** is a separate small renderer, not a new architecture:
  - the same device creation and WARP fallback as the 3D renderer;
  - the atlas is premultiplied at upload (no dark or white halos);
  - orthographic textured meshes drawn back to front; masks via stencil;
  - MSAA, and premultiplied BGRA readback into the **existing transparent companion window**;
  - no lighting or shadows, because the shading is in the artwork.
- **`ArtisticCharacter` + `CompanionWindow`:**
  - The new opt-in mode **Artistic 2.5D (preview)** in Appearance maps the existing `CompanionPose` (blink, gaze/mouse follow, lip-sync viseme class and level, smile, brows, head nod/tilt → small yaw/pitch, breathing) to rig parameters with smoothing.
  - It runs at 30 fps while active and 15 fps at idle.
  - **No new events, no audio work, no AI calls.**
  - On any failure or device loss it falls back to Classic and shows the reason.
- **Honesty:** VoxStride's lip sync is audio-energy driven with viseme *classes*, not phoneme timing; the rig uses it as such.

## A2: Technical fixture (not production art)

`tools/AvatarArt/nova_fixture.py` builds the technical fixture (now kept test-only at `tests/fixtures/artistic/nova-fixture.vxart`) from a crop of the hero image:
- **Measured landmarks:** eyes, irises, brows and lips.
- **Hidden regions painted locally:** sclera colour sampled from her own eye whites, skin under the brows by inpainting, and a painted mouth interior.
- **Upper-lid bands:** original pixels from the crease to the lash line, so they're identical at rest and stretch down to the lower lid for a blink.
- **Irises** move inside their eye-white mask.
- **Lower lip and jaw** move down to show the interior; the lip corners move for the smile.
- **Head turn and pitch** use a depth-weighted warp field shared by all layers, so features stay aligned.

**Results** (preview renderer, which mirrors the runtime rules):
- **Neutral fidelity:** mean absolute difference **0.1/255** (p99 1/255) against the source crop. No seams and no duplicate features at rest (gate G2 check on the fixture).
- **Motion:** `fixture-poses.png`, `nova-fixture-motion.gif`.
  - Blink, gaze and brows look natural because they reuse painted pixels.
  - **The mouth interior and the head turn are the weakest parts.** They need painted layers (asset request), not inpainting.
- The fixture keeps the reference board's background and a logo fragment. It is a rectangle, not a cut-out: **not shippable**, labelled in the app and in its provenance.

## A5: Performance (CI, software rendering)

Windows CI, **WARP software rendering, no GPU**, fixture with 10 parts, 4,544 triangles and a 2048² atlas:
- Frame time at 360×450 with MSAA 4×: **median 9.8 ms, p95 10.7 ms**. For comparison, the Cinematic 3D median was 116 ms with shadows.
- In the real companion window, the last frame took 5.4 ms.
- Memory over 4 create/render/dispose cycles: 171 / 164 / 163 / 160 MB private (no growth).
- Pacing: 30 fps while active and 15 fps at idle.
- Physical-GPU and voice-latency measurements are **not done** (owner PC checklist). The mode adds no audio or network work.

## Track B

- **Blocked:** no free NVIDIA GPU. TripoSR needs about 6 GB, TRELLIS.2 at least 24 GB and SkinTokens at least 14 GB.
- **Smallest manual step:** the owner runs TripoSR (MIT) locally or in its free demo on a clean full-body neutral Nova image and sends the GLB.
- The existing true-3D path (Cinematic) is preserved unchanged.

## Licences (this phase)

`docs/licenses/artwork-driven-assets.md`.

## Evidence

- `artistic-companion.png`: **real app screenshots** (CI self-test) of the floating companion in Artistic mode: listening, hearing, thinking, speaking with caption, asking (approval card), muted.
- `artistic-states.png`: real renderer frames driven by CompanionMotion.
- `fixture-poses.png`, `motion-sheet.png`, `nova-fixture-motion.gif`: preview renderer (offline, same rules).

`docs/images/artwork-driven/`.
