# External facial-geometry candidate: input requirements and integration (2026-12-03)

Purpose: bring a high-quality head made **outside** this environment (e.g. Microsoft TRELLIS.2 on the owner's GPU, or a
hand sculpt) onto VoxStride's existing rigged topology, keeping the skeleton, skin weights, UVs, all 67 face shapes
(ARKit 52 + 15 visemes), eye/brow/lash/teeth proxies, renderer and animation code unchanged.
Tool: `tools/Avatar3D/art/transfer.py` (uses `wrap.py` + `artkit.FaceEdit`). Status: **pipeline verified on a
synthetic fixture; no real candidate yet. Nova's artistic gate is NOT passed.**

## 1. Licence check first (owner decision — not legal advice)
- TRELLIS.2 code and weights: MIT (upstream README).
- TRELLIS.2 depends on **nvdiffrast**, whose licence (NVIDIA Source Code License, 1-Way Commercial, §3.3) allows use
  "non-commercially … for research or evaluation purposes only and not for any direct or indirect monetary gain". It
  does not mention generated outputs. VoxStride is a commercial product, so using TRELLIS.2 output in it is an open
  licence question → `BLOCKED_LICENSE` until the owner decides (e.g. legal advice, or written clarification).
- Evaluation (a test candidate to see whether the route can reach the quality gate) is the least risky first step.
  Keep every generated file out of release builds until this is resolved. The same check applies to any other tool.

## 2. What to generate (the input image)
TRELLIS.2 takes **one image** (`pipeline.run(image)`), so the image decides the face.
| Requirement | Why |
|---|---|
| Derived from the approved master (hash `95b57618…b851c`), same person, same age and proportions | identity; the derived image is a new reference and needs owner approval + provenance |
| Head and shoulders, **straight front view**, eyes level, looking into the camera | the fit/overlay is calibrated on a front view |
| **Neutral face**: lips closed and relaxed, no smile, eyes open normally, brows relaxed | the rig adds smile/visemes itself; a baked smile would stack with them |
| **No hair over the face, ears or skull**: hair tied back flat, or a smooth skull cap | generators fuse hair into the head; Nova's hair is built separately as cards |
| **No headphones, pendant or collar** touching head/neck | they are separate rigid parts in VoxStride |
| Soft, even, frontal light; no strong shadows, rim light, specular highlights or catchlights painted on skin | the colour is baked into the skin texture and relit by the app |
| Plain light-grey background (or transparent), ≥ 1024 px on the short side, PNG | clean silhouette |
| Optional second run: same person at ¾ view | only to compare depth; TRELLIS.2 does not merge views |

## 3. What to deliver (the candidate)
| Item | Requirement |
|---|---|
| File | **`.glb`** (preferred; TRELLIS.2's own export) or `.gltf`, `.obj`, `.ply`. One file; several meshes are joined. |
| Geometry | Whole head incl. ears and the neck down to the collarbone; face surface without holes; eyes may be closed painted surfaces (the rig keeps its own eyeballs/lids); mouth closed. Any triangle count up to ~1 M (only used as a target surface; the shipped mesh stays the rig's ~13k vertices). TRELLIS.2 example settings are fine: `decimation_target` 200k–1M, `remesh=True`. |
| Scale/position | Any (TRELLIS.2 fits a unit cube). Orientation: glTF Y-up; if the face does not look toward the viewer in the front render, give the turn in degrees (`rotate_z`). |
| Texture | Base colour ≥ 2048 px (TRELLIS.2 example: `texture_size=4096`), sRGB, opaque. Roughness/metallic are optional and not used for skin. |
| Records | the input image, tool + commit/version, model weights name, resolution (512³/1024³/1536³), seed, export settings, GPU model, date; the owner's licence decision from §1. Template: `templates/provenance.template.md`. |

## 4. Integration procedure (what I do with it)
1. `transfer.py prepare <candidate.glb> <out>` → calibrated orthographic front render `candidate-front.png` + camera.
2. Measure landmarks on that render (pupils, mouth corners, upper/lower lip, optional nose/chin/ears) → candidate JSON
   (`landmarks2d`; back-projected onto the surface by ray casting). Template: `tools/Avatar3D/art/nova/candidate.template.json`.
3. `transfer.py apply <rig.blend> <candidate.json> <out> --bake` → `transferred.blend`, `head_basecolor_from_candidate.png`
   (in the rig's own UVs), `transfer-report.json`.
4. Hard checks in the report (must all hold): vertex/face count, UV hash, skin-weight hash, bone hash identical; shape-key
   names identical and every shape delta changed by < 1e-6 m; surface distance p95 ≤ ~3 mm with landmarks picked on the
   front render (≤ 1 mm with exact 3D landmarks); higher means a picking or orientation error — fix before reviewing.
5. Same-camera review against the master (`fit.py` aligned overlay + `lookdev` front/¾/side), animated check
   (jawOpen, smile, blink, head turn), independent visual review, then **owner approval of the face** before D2 continues
   (eyes/brows/lashes materials, hair, outfit) and D3 export (`nova_export.py` → `to_vrm.py` → PoseDump → app).

## 5. Verification done (synthetic fixture, `tools/Avatar3D/art/tests/`)
Fixture: the rig with a clearly different face (6 MPFB CC0 targets), head cut, eyes closed by joining the eyeballs,
new topology (triangulate + decimate, 2,555 verts), new UVs + colour-grid texture, scaled ×0.55 and offset, GLB.
| Check | Result |
|---|---|
| Vertex/face count, UVs, skin weights, skeleton (hashes) | identical |
| 67 shape keys: names and per-shape deltas | identical (max change < 1e-6 m) |
| Surface distance to candidate (2,126 head verts outside eye/lip hold) | 3.44 → **0.33 mm** mean; p95 11.9 → **0.71 mm** |
| Same, landmarks picked as pixels on the `prepare` front render (the real-candidate route) | **1.49 mm** mean, p95 **3.2 mm**; invariants identical |
| Colour bake into rig UVs | works (25.8 % of the whole-body atlas = head/neck) |
| Animation after transfer | jawOpen + smile + blink + head-bone turn deform correctly (evidence `evidence/transfer_check.jpg`) |
Bugs found and fixed while testing: landmarks vs. mesh space mix-up in the eye-socket mask; candidate not moved into
rig space before baking (0 % bake coverage); a voxel remesh in the fixture dropped the open skull top (fixture only).

## 6. Known limits (honest)
- Eye and lip regions keep the rig's own lids and lips (generated heads have painted, closed eyes and no mouth
  interior), so the candidate's colour misaligns there (speckles in the evidence). For a real candidate these areas
  need an eye/lip texture pass (projection from the approved master or hand paint) — planned in D2, not done.
- Depth behind the face comes from the generator's guess; side/back views must be reviewed against the concept boards.
- A single-image generator cannot guarantee identity. If the first candidate is not clearly Nova, the next input is a
  hand sculpt or a licensed head, not repeated generations.
- Landmark picking on the front render is manual (≈ 10 points); a mistake shows directly in the report and overlay.
