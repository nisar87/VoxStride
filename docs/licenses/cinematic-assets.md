# Cinematic mode: asset provenance and licences

| Asset | Source | Licence (as embedded in the file and published by the author) | Modifications | Redistribution |
|---|---|---|---|---|
| `src/VoxStride.Desktop/Assets/Characters3D/nova.vrm` (prototype Cinematic Nova) | Base: `VRM1_Constraint_Twist_Sample.vrm` v1.0.1, © 2022 pixiv Inc., from https://github.com/vrm-c/vrm-specification/tree/master/samples/VRM1_Constraint_Twist_Sample | VRM Public License 1.0 (https://vrm.dev/licenses/1.0/). File meta: `allowRedistribution: true`, `modification: allowModificationRedistribution`, `commercialUsage: corporation`, `creditNotation: unnecessary`, `avatarPermission: everyone`, `allowAntisocialOrHateUsage: false` | Built by `tools/Avatar3D/make_nova.py`: violet hair and irises, pearl/lavender top, obsidian-violet shorts, deeper toon shade colours, plum outlines, lavender hair highlight; studio headphones added as real rigid geometry under the head bone; textures down-sized (max 1024 px); meta name/authors/version updated (licence fields kept). | Allowed by the licence (modified redistribution permitted). Credited here anyway. |

**Status:** this is a *prototype* asset that proves the real-time 3D pipeline (skeleton, skinning, face shapes, springs, constraints, materials). It is **not** the production-quality Nova the brief asks for: the base is an anime-style VRoid figure in a T-shirt and shorts, and the face, wardrobe and proportions are not Nova's design. A professional character artist (or an approved, licensed base) is needed for the production gate; see the artist brief in `docs/VoxStride_Cinematic_Intelligence_Edition.md`.

Reproduce: `python3 tools/Avatar3D/make_nova.py <path to VRM1_Constraint_Twist_Sample.vrm> src/VoxStride.Desktop/Assets/Characters3D/nova.vrm` (Python 3, numpy, Pillow).

No private photos or real-person likenesses are in the repository.
