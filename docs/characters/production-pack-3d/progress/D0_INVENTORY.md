# D0 — Inventory (2026-12-03, ~01:00 PKT)

Status: **done**. Evidence: `evidence/d0_baseline.jpg`.

## Repository and CI
- Main was `11d20e4` (0.12.2). Branch `feature/3d-pack-import` = `94387b9` (pack import only, one commit on top of main).
- CI run 46953021360 on `94387b9`: all 5 jobs green (Linux core + persistence, Windows build/tests/installer, secret scan,
  renderer prototypes, matched clean-start series vs d133566). Main fast-forwarded `11d20e4 → 94387b9`. No release.
- Approved Nova master `art/characters/nova/master/nova_master_neutral.png`: SHA-256
  `95b5761804c7f820369c1ca86a89b1629750c9234ebeeb9911f06b46fb5b851c` (unchanged, verified).
- Production-candidate branch `12e9dad` (Artistic 2.5D) is present in history; not touched.

## Environment (this session)
| Item | Value |
|---|---|
| CPU / RAM / disk | 2 vCPU, 7 GB RAM, ~30 GB free (Linux container) |
| GPU | **none** (no `nvidia-smi`, no adapter). GitHub-hosted runners: also no GPU. Owner PC GPU: unknown, not queried. |
| Blender | `bpy` 5.3.0 (headless, Cycles CPU) via `uv` — works. CI `character-build` pins `bpy` 5.0.1. |
| MPFB2 | `d9648f3257a0b9712281d466245f30d656250154` (same pin as CI). Only CC0 target data is read here; its code runs only in the isolated CI job. |
| .NET | not installed here; Desktop/Windows code builds only in CI. |
| Network | pypi + GitHub git: yes. huggingface.co, download.blender.org, makehumancommunity.org: **blocked here** (HTTP 000 via proxy). CI reaches MakeHuman (existing workflow). |

## What already exists (reuse, do not rebuild)
| Area | Where | State |
|---|---|---|
| Loader | `src/VoxStride.Core/Avatar/{Glb,AvatarModel}.cs` | VRM 1.0/glTF; `RequiredBones` includes legs and feet. |
| Motion | `AvatarAnimator`, `AvatarPoser`, `Live/CompanionMotion`, `Live/NaturalMotion` | Shared, data-driven; all states animate. |
| Renderer | `src/VoxStride.Render3D/D3DAvatarRenderer.cs` | D3D11, normal maps, key-light shadow map (1024), alpha modes, rim. |
| Rigged CC0 base | `.github/workflows/character-build.yml` → `base.blend` | 13,380 verts, 52 bones (Unreal-style names), ARKit 52 + 15 visemes shape keys, eyes/brows/lashes/teeth proxies. Fetched from run 46268333154 (`base.blend` SHA-256 `8ee3213b…dd6622`). |
| Art kit | `tools/Avatar3D/art/*` (`artkit.FaceEdit`, `hair`, `outfit`, `accessories`, `materials`, `lookdev`, `sheet`) | Works headless; 16-sample shots ≈ 10 s face / 60–120 s with hair. |
| Shipped 3D | `src/VoxStride.Desktop/Assets/Characters3D/nova.vrm` (5.96 MB) | Recoloured VRoid-style sample — negative example only. |

## Baseline (same cameras; `evidence/d0_baseline.jpg`)
- Row 2, art-kit Nova (`nova_build.py`, current `face.json`): helmet-like hair cap, small glassy eyes, plastic skin, generic face.
- Row 3, rigged MPFB Nova in VoxStride's own pose data (CI 46268333154): animation, smile and visemes work; art generic.
- Row 4, owner screenshot of the shipped sample VRM.
- Not done in D0: installed-Windows timing of the current 3D mode on the owner's PC (needs the owner; no PC settings are changed).

## Candidates for D1
A: rigged CC0 MPFB base + calibrated landmark fit to the master (new technique). B: TripoSR on CPU in CI (prop/head proxy
only). GPU-only tools (TRELLIS.2, UniRig) excluded: no GPU. Hunyuan3D-2.1 excluded: licence territory.
