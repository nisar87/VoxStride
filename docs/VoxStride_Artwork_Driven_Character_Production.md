# VoxStride: Artwork-Driven Character Production (living report)

Brief: `VoxStride_Artwork_Driven_Character_Production.md` (owner, 29 Nov 2026). Earlier reports are kept unchanged:
- `VoxStride_Cinematic_Intelligence_Edition.md`
- `VoxStride_Artistic_Excellence.md`

Status labels: **verified**, **implemented (unverified)**, **partial**, **blocked**, **not started**. No release has been made.

## Status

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

### Exact assets requested from the owner (Track A)

All PNG, sRGB, **transparent background**, the same character, same lighting. Any free generator or artist tool the owner already uses is fine; please note which one (for licence records).

1. **`nova_master_neutral.png`** (2048×2048 or larger):
   - Nova from the waist up, facing the viewer or a slight 3/4 turn (≤15°);
   - eyes open looking at the viewer, mouth closed with a gentle smile;
   - arms relaxed at her sides with both hands inside the canvas;
   - no text, UI or background;
   - hair must not cover the eyes or mouth.
2. **Layers of that exact image** (ideal: a PSD, or separate PNGs on the same 2048 canvas, each in place). The hidden areas behind them must be painted complete:
   - **back hair** (everything behind the head and shoulders);
   - **body + jacket + pendant**, with the neck complete under the hair;
   - **left arm, right arm** (upper arm + forearm + hand each), with the jacket complete under the arms;
   - **face base**, with skin painted *under* the eyes, brows and mouth: **no eyes, no brows, no lips on this layer**;
   - **left and right eye whites; left and right irises** (whole circles, including the parts normally hidden by the lids);
   - **left and right upper eyelid + lashes; left and right lower lid line;**
   - **left and right eyebrows;**
   - **mouth: closed lips; plus a mouth interior** (teeth, tongue, dark inside) that is visible when the lips part;
   - **front hair / fringe / side locks**;
   - **headphones** (cups and band, separately from the hair).
3. **`nova_mouth_reference.png`:** the same mouth as closed, slightly open, open "A", round "O", wide "E", and smile, all at the same scale.
4. **`nova_gesture_reference.png`:** the right hand as an open palm (wave), thumbs-up and relaxed; the left hand relaxed. Same scale as the master.
5. **`nova_expression_reference.png`** (optional; it helps the rig): neutral, smile, laugh, surprise, blink, sleep.

**Quickest route if the owner has a GPU PC or an HF account:** run See-through (free demo or local) on `nova_master_neutral.png` and send the PSD. I'll check every layer and repair what's missing.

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

`tools/AvatarArt/nova_fixture.py` builds `Assets/Characters2D/nova.vxart` from a crop of the hero image:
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
