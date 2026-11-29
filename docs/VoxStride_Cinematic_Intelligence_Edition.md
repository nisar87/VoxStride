# VoxStride: Cinematic Intelligence Edition

Living implementation and verification report for the owner's brief of 29 November 2026 ("Cinematic Intelligence Edition": real 3D characters, exceptional motion, a luxury desktop interface and personalised companions). The previous report, `VoxStride_Living_Intelligence_Transformation.md`, is kept unchanged as history.

**Evidence labels.** **CI**: automated, installed build on the GitHub Windows Server runner (no GPU, so Direct3D runs on WARP, Microsoft's software rasteriser). **Local**: Linux sandbox (C# core tests; previews rendered through Mesa llvmpipe OpenGL). **Owner's PC**: still needs a real test on physical hardware. Nothing here claims a hardware result that wasn't measured.

**Branch.** The work is on `feature/cinematic` until the prototype gate holds on CI. It merges to `main` only when it is verified. **No release is published without the owner's authorisation.**

---

## Status at a glance

| Gate (brief §16) | Status | Evidence |
|---|---|---|
| True 3D (geometry, rig, face controls, rotation, runtime animation, materials, transparent desktop) | **Implemented and verified on CI (software WARP). GPU verification pending on the owner's PC** | CI run 46219826348: `cinematic-load`, `-states`, `-rotation`, `-alpha`, `-desktop`, `-companion`, `-release`, `classic-restored` all pass; images in `docs/images/cinematic/` |
| Art (professional Nova comparable to the references) | **Blocked: needs a professional character artist or an approved licensed base.** The prototype Nova is a recoloured licensed VRoid sample. | Phase 5 |
| Animation (blending, gestures, idle, audio lip sync, interruption) | **Partially implemented.** The shared CompanionMotion drives the 3D rig: arm IK, fingers, head, breathing, gaze, expressions and visemes from the played audio. Recorded frame sequences are still to do. | Phase 6 |
| Floating experience (3D in the transparent window) | **Implemented as an opt-in preview.** Appearance offers Classic, Cinematic 3D (preview) and Automatic (3D only on a real GPU); Classic stays the default. Any failure or device loss falls back to Classic and says why. | `cinematic-companion.png` (bar, captions and approval card around the 3D character) | Phase 9 |
| UI (design system, shell) | Not started in this edition. The 0.10.0 Control Center is the baseline. | Phases 10 to 12 |
| Personalisation (photo, model import) | **Partially implemented.** A validated VRM 1.0 importer exists in the core; the Studio UI is not built yet. Photo-to-3D: not implemented. | Phase 8 |
| Reliability (tests, safety) | All existing tests pass, plus 14 new avatar tests | Phase 14 |
| Performance (per mode) | Classic unchanged (0.10.0 gates). Cinematic measured on WARP only. | Phase 13 |

---

## Phase 1: audit and baseline

**Commit audited:** `49918b5` (release 0.10.0, "Living Intelligence"), CI runs 46212201411 and 46213256574.

**What exists (verified in code, not from the earlier report alone):**
- **Behaviour engine.** `CompanionMotion` (Core) is renderer-independent. It outputs a `CompanionPose` (body, head, brows, lids, gaze, smile, arms as 2D two-bone angles, finger shapes, viseme, mouth opening, hair sway, effects, gesture, mood). It covers states, gestures, moods and active-listening nods, and celebrates only verified successes. `LipSync` picks visemes from the audio actually being played (`WaveOutStream` reports the current 40 ms window). Barge-in stops playback (self-test `barge-in-stops-voice`).
- **Classic renderer.** `CharacterRig` (WPF, layered vector art compiled to BAML). There are six characters (nova, ayaan, zara, kai, sage, rehan) with ids, voices and personalities in `CompanionCharacters`, plus the user's own picture.
- **Floating window.** `CompanionWindow` (WPF `AllowsTransparency` layered window): capsule bar, waveform, captions, approvals, task cards.
- **Control Center.** Ten sections (Overview, Companion Studio, AI models and providers, Voice and conversation, Activity and history, Memory and personality, Integrations, Privacy and security, Appearance and performance, System and diagnostics). Themes: Aurora, Pearl, Obsidian, System.
- **Security model.** Unchanged and protected: ToolBroker pipeline, Live turn ownership, careful mode, spoken-yes rules (`CLAUDE.md`, ADR-0013).

**Baseline measurements (CI, installed app, idle 60 s with the Control Center visible, Windows Server 2025 runner, WARP):**

| Measure | Value |
|---|---|
| Idle CPU | 0.77% (run 46212201411); 1.01% (run 46213256574): this varies between runners |
| Idle working set | 177.2 MB; 176.1 MB (gate: below 180 MB) |
| Smoke startup to ready | about 311 ms |
| Tests | Local harness 514 passed; CI xUnit (Linux and Windows) and installer self-test green |

**Outstanding from the previous edition:** these still need the owner's PC: GPU and integrated graphics, high-DPI sharpness, real microphone and speakers with lip sync, and a long session's memory. The timing test L03 was made robust (it polls instead of using a fixed 700 ms wait).

## Phase 2: rendering prototypes

### Research (primary sources)
- **Helix Toolkit.** `HelixToolkit.Wpf.SharpDX` 3.1.2 (25 Nov 2025) is current. v2 is in maintenance mode, and v3 is still built on SharpDX, which upstream archived in 2019. It renders through D3DImage into WPF and supports skinning and morph-target animation (added in 2.18). Assimp import adds a native dependency. It has no VRM/MToon material support, so VRM expressions, springs and constraints would need re-implementing on top of it.
- **Vortice.Windows** 3.8.3 (MIT, March 2026) is maintained and targets .NET 8, 9 and 10. It covers Direct3D 11, DXGI, the D3DCompiler and DirectComposition.
- **DirectComposition.** `CreateSwapChainForComposition` with `DXGI_ALPHA_MODE_PREMULTIPLIED` is the documented way to get per-pixel alpha from Direct3D without a redirection bitmap (Kenny Kerr, MSDN Magazine, June 2014). Click-through still needs its own hit-testing, because DirectComposition doesn't hit-test on alpha the way layered windows do.
- **Assets.** The VRM 1.0 sample models in `vrm-c/vrm-specification` carry machine-readable licences. `VRM1_Constraint_Twist_Sample` (pixiv) allows modification, redistribution and corporate commercial use, and needs no credit. It has a full humanoid skeleton with fingers, 57 face shapes, spring bones, node constraints and MToon materials. `Seed-san` (VirtualCast) requires credit.

### Prototypes
| | Approach | What was built | Result |
|---|---|---|---|
| **A** (selected and integrated) | Direct3D 11 (Vortice) off-screen with 4× MSAA, read back as premultiplied BGRA into a `WriteableBitmap` in the existing transparent WPF companion window | `src/VoxStride.Render3D` (GPU skinning with up to 256 joints, CPU face shapes, MToon-style toon shading with rim light and outlines, emissive maps, WARP fallback, device-loss detection) plus `CinematicCharacter` | **Passes on CI.** 38,538 triangles, 172 nodes, 18 expressions, 22 spring chains. WARP (no GPU) at 360×450: median 34.9 ms, p95 46.8 ms per frame including read-back. Alpha: 53% transparent, 1,161 soft-edge pixels, 0 premultiplication errors. Composited over light and dark windows (screen capture). Release: +3 MB drift over 4 create/render/dispose cycles, 0 device references left. |
| **B** | Direct3D 11 into a DirectComposition swap chain (`CreateSwapChainForComposition`, premultiplied) in a native `WS_EX_NOREDIRECTIONBITMAP` window | `tools/Avatar3D/RendererProbe` (CI job `renderer-probes`) | **Works.** True per-pixel transparency from the GPU with no read-back (`probe-b-dcomp.png`). **Limitation:** transparent pixels still capture clicks (`WindowFromPoint` returns the window), so click-through needs our own `WM_NCHITTEST` with an alpha mask. It also needs a second window kept in sync with the WPF bar and captions. Kept as the path for high-resolution or 60 fps on strong GPUs. |
| **C** | HelixToolkit.Wpf.SharpDX 3.1.2 + Assimp, same model | Same probe | **Rejected for this use.** It loads mesh, skin and morph data (16 meshes, 13 skinned, 7 with morph targets) in 283 ms, but in a transparent WPF window the viewport background is **opaque** (`probe-c-helix-desktop.png`). Assimp ignores VRM, so the model stays in a T-pose with no humanoid, expressions, spring bones, constraints or MToon (`probe-c-helix-offscreen.png`). It is built on SharpDX 4.2, which upstream archived. |
| Reference | OpenGL preview (Python, moderngl on Mesa llvmpipe) of the same C# poses | `tools/Avatar3D` (`PoseDump` runs the real C# core; `sheet.py` renders it) | Works locally. Used for fast art and animation iteration. **It is not shipped and is not evidence of Windows behaviour.** |

**Why A first:** it needs no new window composition. The character stays inside the already-working transparent companion window with its bar, captions and approvals, so there are no airspace or z-order problems and nothing is lost if the 3D renderer fails. The cost is a GPU-to-CPU copy per frame, about 0.6 MB at 360×450, which the measurements must show is acceptable. B avoids that copy, but needs window synchronisation and its own hit-testing, so it stays a candidate for high-resolution modes.

### The renderer-independent 3D core (Core, unit-tested)
- `Glb` / `AvatarModel`: a validated VRM 1.0 loader. Imports are **untrusted**, so it checks:
  - size limits for files, JSON, nodes, vertices, triangles, morphs, joints, images, materials and springs;
  - every accessor and bufferView read against its buffer;
  - external URIs and web addresses (refused);
  - hierarchy loops;
  - image headers (refused above 4096 px);
  - that the humanoid rig is complete.

  VRM 0.x is refused with an explanation.
- `AvatarPoser` evaluates the rig:
  - normalised humanoid rotations (world axes at rest, the same convention as three-vrm), hips offset, and bone look-at with range maps;
  - `VRMC_node_constraint` (roll, aim, rotation);
  - `VRMC_springBone` (sub-stepped, with sphere and capsule colliders);
  - expressions with blink/mouth/look-at overrides and binary flags;
  - morph weights, joint matrices, and a CPU skinning reference.
- `AvatarAnimator` maps the existing `CompanionPose` onto the 3D rig:
  - 2D hand targets become 3D two-bone IK with natural elbow poles; hands never cross the midline and stay clear of clothing at rest;
  - articulated fingers for each hand shape (thumb-up, point, fist, open, relaxed);
  - head, neck and spine tilt, nod and lean, plus breathing and gaze;
  - expressions (happy, sad, surprised, relaxed, blink);
  - visemes (A→aa, E→ee/ih, O→oh, F→ih, M→closed, Laugh/Big→aa+happy, Yawn→oh) scaled by the real audio level.
- Tests (`AvatarTests.cs`, synthetic VRM files built in code, with no third-party art): 14 tests covering the loader, rejections, limits, skinning identity, normalised rotations, expressions and overrides, springs, every companion state and viseme.

## Phase 3: renderer architecture (decision)
- **Selected: A**, inside the existing transparent companion window. **Evidence:** it is the only candidate that passed the transparency, desktop-composite and release checks without extra window management, and every existing control, caption and approval stays in one WPF window. B is proven to work and is the documented upgrade path.
- **Logical state stays renderer-independent.** `CompanionMotion` (Core) produces `CompanionPose`. Classic applies it with `CharacterRig` (WPF vector). Cinematic maps it with `AvatarAnimator` to a 3D rig pose, then `AvatarPoser` evaluates it and `D3DAvatarRenderer` draws it. 3D coordinates never use the 2D drawing coordinates directly: hand targets are converted with the measured arm lengths and shoulder widths of each model.
- **Modes.** Classic (default), Cinematic 3D (preview) and Automatic (3D only when the adapter is not a software rasteriser).
  - Switching releases the renderer.
  - Failure, device loss or a missing model falls back to Classic with a visible reason (Appearance page).
  - The companion keeps its identity and conversation.
- **Frame pacing.** Every timer tick (25 fps) while something is happening, about 7 fps at rest, and nothing while hidden. The Classic idle gates are unchanged (CI: 0.87% CPU, 177.9 MB with Classic, the default). **To do:** measure Cinematic idle CPU on a real GPU. On WARP a frame costs about 23 to 35 ms, so Automatic never picks 3D without a GPU.

## Free art alternatives: investigation (owner request, 29 November 2026)

The owner asked me to exhaust free routes before any decision on buying assets or hiring an artist. Results, with what was actually run:

| Route | What I did | Result | Verdict |
|---|---|---|---|
| **Blender (Python) + MPFB2 + MakeHuman CC0 assets** | Blender 5.0.1 runs headless as a Python module here, and MPFB2 (a GPL authoring tool; its data is CC0) works with it. On GitHub Actions, `.github/workflows/character-build.yml` downloads the CC0 asset packs, builds a character from `tools/Avatar3D/blender/characters/nova.json`, converts it to VRM 1.0 (`to_vrm.py`) and validates and animates it with VoxStride's own loader and animator. | **Verified working end to end (29 Nov 2026).** The VRM has 52 humanoid bones, 68 face shapes (ARKit face units and visemes) and 17 VRM expressions; all ~40k triangles of body, eyes, brows, lashes, teeth, hair and clothes are skinned. Every companion state animates in VoxStride's runtime (`docs/images/cinematic/free-pipeline/mh1-runtime-states.png`; latest look `mh3-three-quarter.png`, `mh3-smile.png`: pearl blouse with flat colour shaded by AO, violet-tinted CC0 iris, violet hair), including blink, smile and lip-sync. Build bugs fixed along the way: MPFB masks applied backwards, proxies added before the rig (no skinning), multi-object edit mode deleting the shirt, hair not alpha-tested. **Honest look:** a believable semi-realistic young woman, but generic MakeHuman (flat skin shading, card hair, stock T-shirt); it doesn't have the stylised, cinematic appeal of the references. | **Best free route so far** for an adult, legally clean, fully expressive character. Art direction is still needed: face sculpt, a Nova outfit and headphones, stylised skin and hair shading. |
| Procedural hair and clothes in Blender (my own scripts) | `tools/Avatar3D/blender/nova_mh_spike.py`: hair cap with ribbon locks, an offset-shell jacket, headphones | Technically works but looks amateur: strip hair, shell clothes | Not good enough on its own. The CC0 hair and clothes packs are better. |
| VRoid Studio | Free desktop app (Windows/macOS) whose models can be used commercially. It can't run in this cloud sandbox or on CI (it's a GUI). | Produces polished anime-style VRM models, which VoxStride already imports | **Owner-run option:** build Nova in VoxStride Studio's style and import her with *Import a .vrm…*. Style is anime. |
| CC0 / permissive VRM samples (pixiv, VirtualCast) | Used for the prototype | Anime-style, simple outfits | Fine for development only |
| Commercially compatible free base meshes | MakeHuman CC0 (above). Many other "free" marketplace bases are CC-BY-NC or have no redistribution rights. | Only CC0/CC-BY MakeHuman content qualifies without legal risk | Use CC0 only |
| Image-to-3D (TripoSR (MIT), TRELLIS (MIT), InstantMesh (Apache-2.0); Hunyuan3D-2 has a restrictive licence) | Model weights come from Hugging Face, which this sandbox can't reach. They also need a GPU for practical speed. | Produce static, unrigged meshes with baked lighting and no facial rig | Not suitable for an animated face. Could help with props such as headphones or a pendant later. |
| Better shading for any base | The renderer already has toon shading with rim light, outlines, emissive and tints. A stylised PBR skin path is next. | n/a | Planned |

**Conclusion so far.** The free CC0 MakeHuman/MPFB pipeline can produce a *legally clean*, fully rigged and expressive adult character, built automatically on CI. Matching the painterly, stylised references still needs art direction work that I'll keep iterating (face targets, materials, hair and a Nova jacket). The owner's alternative is an anime-style Nova made by hand in VRoid Studio and imported. **The professional-art requirement stays open,** as the owner decided.

## Premium illustrated mode
**Implemented (preview).** `tools/CharacterArt/premium.py` generates richer vector art on the same rig and layer ids, so CompanionMotion and CharacterRig drive it unchanged:
- adult proportions;
- layered irises with radial detail and catchlights;
- lashes (for the characters drawn with them);
- glossy two-tone lips with 11 visemes;
- soft cel shading and lavender rim light;
- layered side-swept hair;
- for Nova: a pearl jacket with violet piping, a high collar and a glowing pendant.

All six characters get the Premium face. Nova also has her own hair, outfit and headphones; the others keep their own hair and outfits. Choose it in Appearance → Character style. CI evidence: `premium-characters.png` (self-test). **Honest assessment:** clearly richer than Classic, but still well below the painterly reference `11_Premium_Illustrated_Style_Detail`.

## Companion Studio, personalisation and import
- **3D preview** in the Studio with real-time rendering. Drag to turn, wheel to zoom; it uses the same demo motions as the 2D stage and is released whenever the Studio isn't showing.
- **Create your companion (3D):** hair, eye and outfit colours from swatches, applied as material tints in the renderer. **Colours from a photo** decodes the picture on the PC, offers its six main colours (k-means), and stores only the colours you pick. The photo is never stored or uploaded. **Not implemented:** building a 3D likeness from a photo (stated in the UI).
- **Import a .vrm:** validated with the hardened loader (sizes, accessor bounds, no external URIs, complete rig). A report shows triangles, bones, expressions, lip-sync support and the licence fields (author, redistribution, modification, commercial use). The user confirms they have the right to use it. It is stored in `%LOCALAPPDATA%\VoxStride\Characters3D`, and *Remove it* deletes it. VRM 0.x is refused with export advice.

## Design system and settings
- Glossy cards with a top highlight per theme (`Vx.CardGloss`, `Vx.CardEdge`), switch-style toggles with focus rings for every checkbox in the Control Center, and accent sliders.
- **Searchable settings:** a search box above the navigation. Typing "microphone", "theme" or "key" lists matching sections and jumps to them (keyboard: Down, Enter, Esc).
- **High contrast theme.** Built at runtime from the Windows system colours (solid surfaces, no glass or gradients). It is used automatically whenever Windows high contrast is on, and follows it if it's switched while VoxStride runs (read-only; VoxStride never changes the setting). It can also be chosen by hand. The self-test checks its text contrast with the others.
- **3D quality presets.** Automatic (Balanced on a GPU, Economy in software), Economy (no AA, 0.75× resolution, 20 fps), Balanced (4× AA, 30 fps) and High (4× AA, 1.25× resolution, 60 fps while active). Changing the preset recreates the renderer.

## Phase 5: flagship Nova (artistic gate)
**Not passed.** The prototype Nova (`Assets/Characters3D/nova.vrm`, built reproducibly by `tools/Avatar3D/make_nova.py` from the licensed pixiv sample) has:
- violet hair and eyes;
- a pearl and lavender top;
- real headphones (geometry with an emissive violet ring);
- deeper toon shading.

It proves the pipeline end to end. Compared with `01_Nova_Cinematic_Hero` and `03_Nova_3D_Turnaround_and_Materials`, it is **materially below the reference**:
- its anime/VRoid face proportions aren't Nova's;
- it wears a T-shirt and shorts, not her silver-violet jacket;
- it lacks layered painterly hair and a pendant;
- it has no film-quality skin or eye shading.

I can't produce professional character art in this environment. Per brief §5, the production gate stays **blocked** pending:
- (a) a professional artist working from the brief below, or
- (b) the owner approving a licensed commercial base (a purchase needs the owner's explicit approval).

### Artist-ready brief: production Nova (3D)
- **Format.** VRM 1.0 (glTF 2.0 binary), Y-up, +Z forward, metres, humanoid bones including all finger bones, T-pose bind.
- **Face shapes.** At least the VRM presets: aa, ih, ou, ee, oh, blink, blinkLeft, blinkRight, happy, angry, sad, relaxed, surprised, lookUp, lookDown, lookLeft, lookRight. Also requested: smile asymmetry, brow raise and furrow, cheek raise, jaw open.
- **Budget.** At most 60k triangles, at most 1 skin per mesh group with no more than 256 joints, at most 12 materials, and textures of 2048 px or less (1024 px preferred). Hair should use spring-bone chains with colliders.
- **Design.** Follow `01_Nova_Cinematic_Hero` and `03_Nova_3D_Turnaround_and_Materials`:
  - a stylised adult with warm expressive violet eyes;
  - long layered violet hair;
  - a silver-pearl jacket with violet piping and a high collar over a violet top;
  - a diamond pendant;
  - over-ear headphones with a glowing ring;
  - professional, friendly and mature; no exaggerated proportions.
- **Licence.** The work must be original, with redistribution rights granted to the project. No likeness of a real person.
- **Validation.** It must load in `AvatarModel.Load` with no warnings and pass `CinematicSelfTestAsync` on CI.

## Requirements and reference traceability

| Reference | Expected traits | Deliverable / file | Status and evidence |
|---|---|---|---|
| 01_Nova_Cinematic_Hero | Expressive eyes, refined hair, headset and materials | `nova.vrm` (prototype), `D3DAvatarRenderer` shading | Prototype only; art gate blocked |
| 03_Nova_3D_Turnaround_and_Materials | 3D silhouette from all sides | `cinematic-turnaround.png` (CI) | Real rotation proven; art below the reference |
| 02_Male_Character_Direction | Distinct male direction | n/a | Not started: needs production art |
| 11_Premium_Illustrated_Style_Detail | Premium illustrated (2.5D) mode | n/a | Not started |
| 04_Expressions_Gestures_and_Key_Poses, 12, 13, 14 | Facial acting, articulated hands, state poses | `AvatarAnimator`, `cinematic-states.png` | Implemented on the shared motion engine; quality limited by the prototype face |
| 15_Voice_Interaction_Bar_Detail, 16, 17 | Glass capsule, cards, transparent desktop | 0.10.0 capsule; `cinematic-desktop.png`, `cinematic-companion.png` | 3D character on the real desktop and in the real companion with bar, caption and approval card (CI). Capsule redesign not started. |
| 08, 18, 19, 20, 05, 06, 07, 09, 10 | Control Center, Studio, design system, themes | 0.10.0 baseline | Not started in this edition |

## Licence and provenance manifest
See `docs/licenses/cinematic-assets.md` and `THIRD-PARTY-NOTICES.md` (Vortice: MIT; VRM sample: VRM Public License 1.0, modified redistribution allowed). The reference pack is stored as down-sized JPEGs in `docs/design-references/cinematic/` (concept art, not runtime evidence).

## Physical-PC checklist (Cinematic preview)
1. Appearance → Character style → **Cinematic 3D (preview)** → Save. Nova should appear in 3D in the floating companion. The Appearance page then shows the graphics adapter and the frame time.
2. Talk to her: the mouth should follow the voice, and stop at once when you interrupt. Wave and thumbs-up should look natural. A celebration should only follow a checked result.
3. Drag her over light and dark windows. Look at the edges, and check whether clicking a transparent area reaches the window behind.
4. Watch Task Manager for VoxStride's CPU, memory and GPU at rest and while talking, for at least 10 minutes. Note your graphics card.
5. Sleep and wake the PC, lock and unlock it, and change display scaling: she should come back or fall back to Classic with a reason, never freeze.
6. Switch back to Classic: memory should drop back within about 100 MB.
