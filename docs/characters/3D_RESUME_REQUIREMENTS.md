# 3D characters: paused (owner decision 2026-12-03) — state and requirements to resume

**Decision:** production-quality 3D modelling is postponed. Primary characters are premium Artistic 2.5D
(`ARTISTIC_25D_COMPLETION_PLAN.md`). All 3D code and tools are kept; no 3D modelling research continues now.

## What stays (working, kept, not deleted)
| Part | Where | State |
|---|---|---|
| Real-time renderer | `src/VoxStride.Render3D/D3DAvatarRenderer.cs` | D3D11, skinning, morphs, normal maps, shadow map, alpha modes |
| Loader / animation | `src/VoxStride.Core/Avatar/*`, `Live/CompanionMotion.cs`, `Live/NaturalMotion.cs` | VRM 1.0; shared with 2.5D motion |
| Cinematic mode | `CinematicCharacter.cs`, `CharacterModes` | **Experimental preview**, labelled; `ProductionReady3D` false for every character; Automatic never picks it |
| Rig build | `.github/workflows/character-build.yml`, `tools/Avatar3D/blender/*` | rigged CC0 MakeHuman base (52 bones, ARKit 52 + 15 visemes) |
| Art kit | `tools/Avatar3D/art/*` | `fit.py` (calibrated landmark fit), `transfer.py` (external head → rig), hair/outfit/materials/lookdev |
| Records | `docs/characters/production-pack-3d/` (pack + `progress/D0_INVENTORY.md`, `D1_DECISION.md`, `EXTERNAL_HEAD_INTAKE.md`) | D0 done, D1 route A: proportions only, face generic |

## Where it stopped
- Nova's 3D art gate **not passed**. Best D1 head: landmark error 0.031 IPD, clean deformation, but a generic stock face (self ~2/5).
- Shipped `Assets/Characters3D/nova.vrm` is still the recoloured sample (negative example).

## Requirements to resume (all needed)
1. **A genuinely premium head/face source**, one of: hand sculpt by a 3D artist; a licensed head with commercial rights;
   or an image-to-3D candidate (e.g. TRELLIS.2) **with the nvdiffrast licence question resolved** (research/evaluation-only
   licence; VoxStride is commercial). Input/output spec: `production-pack-3d/progress/EXTERNAL_HEAD_INTAKE.md`.
2. **Hardware for generation** (if image-to-3D): NVIDIA GPU ≥ 24 GB, outside this sandbox. Not needed for sculpt/licensed.
3. **Hair and wardrobe** made for real-time (hair cards/clumps, tailored jacket) — the procedural kit hit its ceiling.
4. Owner visual approval of the face before rig/export; then D3–D7 of the pack (rig check, app integration, soak, Zara reuse).
5. Budget/time agreed by the owner; no purchases without explicit authorisation.

Resume command for a new session: read this file, then `production-pack-3d/progress/EXTERNAL_HEAD_INTAKE.md`.
