# D1 — Pipeline viability: decision record (2026-12-03, ~01:15 PKT)

Status: **route A trial complete (initial + 2 corrective iterations + 1 bug fix); gate = owner visual review.**
Evidence: `evidence/d1_progression.jpg`, `evidence/lookdev_nova_d1_v4.jpg`, `evidence/nova_fit_v4_report.json`.
Review grade: **self-review only** (not independent).

## Route chosen: A — calibrated landmark fit on the rigged CC0 base
New, reusable tool `tools/Avatar3D/art/fit.py` (character-independent; the character supplies `fit2d.json`):
1. 2D landmarks of the approved master, measured on a 3× magnified grid → `tools/Avatar3D/art/nova/fit2d.json`
   (pupils, canthi, lids, brows, nose tip/alar, mouth corners, lips, chin, jaw outline at 3 heights). Normalised by
   inter-pupil distance (IPD), mirrored to a symmetric face.
2. The same landmarks are found on the 3D base from geometry (eye mesh, lid ring, brow proxy, lips material, midline,
   front silhouette without ears).
3. A smoothed Gaussian RBF (σ 35 mm, regularisation 0.2, anchors on crown, skull back and neck) moves the head in the
   front plane only, through `artkit.FaceEdit`, so all 67 shape keys (ARKit 52 + visemes), brows, lashes, eyes and
   teeth stay in step. Depth is a design choice, not measured. Brows are fitted as their own proxy (affine per side).
4. An orthographic camera calibrated to the master's pupil pixels gives an exact overlay for review.
`artkit.FaceEdit` gained `eye_scale=False` (default unchanged) so a fit cannot shrink the eyeballs.

## Results (same cameras, clay + eyes)
| Version | Change | Mean landmark error (IPD) | Folds (faces > 60°) | Visual verdict |
|---|---|---|---|---|
| base | none | 0.144 | 0 | generic MakeHuman face |
| v1 | exact RBF, separate lid pass | 0.062 | 28 (worst 177°) | eye region crumpled — rejected |
| v2 | smoothed RBF (iteration 1) | 0.042 | 1 | squint, temple dent — rejected |
| v3 | brows as proxy, lids in solve, no temple point (iteration 2) | 0.039 | 0 | eyes shut — rejected |
| v4 | bug fix: eyeballs kept at size; lids excluded (detector unreliable) | **0.031** (0.006 without lids) | 0 (worst 20°) | best: jaw, chin, mouth, nose on target |

v3's eyes shut because each pass rescaled the eyeballs from an already-shrunk lid ring (×0.81 cumulative). The lid
metric improved while the picture got worse, so the lid detector is not trusted and lids are excluded from the score.

## Honest assessment
- Measured proportions now match the master closely, with clean deformation. This is a real, reusable improvement
  for Zara and the others (same tool, new `fit2d.json`).
- **It is not Nova yet.** In clay, v4 still reads as a generic stock face: eyes too small and too narrow, brows sank
  into the skin, no lid crease/lash mass, lips thin. Identity in the master comes mostly from eyes, brows, lips,
  skin and hair — areas the fit cannot create. Estimated identity score (self, rubric 1–5): ~2. Gate needs ≥ 4.
- Route A budget (initial + 2 significant iterations) is used. Contract 03 §3.2: stop the route here and ask.

## Route B — not run
TripoSR weights are on Hugging Face (blocked here); a CPU run in CI is possible but would give a static, fused,
front-guessed mesh — at best a depth guide, not a face. Not started without owner agreement. TRELLIS.2/UniRig need an
NVIDIA GPU (24 GB / 8 GB): `BLOCKED_ENVIRONMENT` unless the owner has one. Hunyuan3D-2.1: `BLOCKED_LICENSE` (territory).

## What would unblock a premium face (owner decision)
1. **Owner-run free Blender sculpt session** on the v4 head (eyes/lids, brows, lips, cheeks) with the calibrated overlay
   camera — topology and all 67 shapes are kept by `FaceEdit`-compatible delta import. I prepare the file and steps.
2. **Owner GPU check**: if his PC has an NVIDIA GPU with ≥ 24 GB, a single local TRELLIS.2 head proxy (MIT) could guide
   depth; ≥ 8 GB allows UniRig. Not required for 1.
3. **Separately supplied licensed 3D head/sculpt** (front/¾/side/back views + licence), fitted onto this rig.
4. Continue route A one more bounded step on the eye area only (MPFB eye-size/shape targets + lid crease), accepting
   that the ceiling is likely "clean generic", not premium.

D2 (full Nova art) does not start until one of these is chosen.

## Owner decision (2026-12-03 ~01:50 PKT)
D0/D1 kept and merged (main `0ba193f`). Nova's artistic gate is **not** passed. No more procedural eye fixes or iterations of
the generic face. Next input: an **externally generated** high-quality head (owner evaluating GPUs and TRELLIS.2) transferred
onto this rig. Requirements and verified transfer pipeline: `EXTERNAL_HEAD_INTAKE.md`. Other characters wait for a premium Nova.

