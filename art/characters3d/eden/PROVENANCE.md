# Eden — provenance and licence

VoxStride display name **Eden**. The character is **VTubeMe Kai** (titled "MetaPerson Avatar" in the file) **by VTubeMe**,
not a VoxStride creation; VoxStride does not own it and does not hold it exclusively.

| | |
|---|---|
| Original | VTubeMe Kai — https://vtubeme.com/free-vrm-avatars/kai (listed by the owner's research; the page is not reachable from the build session) |
| Supplied by | the owner, downloaded himself and placed in his `VoxStride3D` folder as `model (1).vrm` (2026-12-03) |
| File | `source/VTubeMe-Kai.vrm`, 5,490,756 bytes, unchanged |
| SHA-256 | `430ac6e7303c5f9779071c4bb31dcd673fa11bb90c44f1f8f6521088eefb6d3d` |
| Licence | CC BY 4.0 — https://creativecommons.org/licenses/by/4.0/ (model meta `licenseName: CC_BY`) |
| Required credit | "VTubeMe Kai" (MetaPerson Avatar) by VTubeMe — CC BY 4.0 — https://vtubeme.com/free-vrm-avatars/kai |

## Embedded VRM 0.x meta (unchanged in the file)

title "MetaPerson Avatar", author "VTubeMe", licenseName CC_BY, commercialUssageName Allow, allowedUserName Everyone,
exporter vrm-converter-0.1.0. No reference or contact fields.

## Contents and conversion

- VRM 0.x: 20,856 triangles, 54 humanoid bones, blend-shape groups a/i/u/e/o, blink (+ left/right), joy, angry, sorrow,
  fun, look up/down/left/right, neutral. Self-contained (no external URIs). No scripts (glTF/VRM carry none).
- **No spring bones**: hair and clothes have no secondary motion (a model limitation, not supported motion).
- Loaded through VoxStride's shared importer (Vrm0Converter → VRM 1.0 runtime form → normal validation); the file itself
  is never modified. Checked with VoxStride's own loader and poser (PoseDump) and the preview renderer.
- Which file is which: Rowan (16,867 triangles) and Mira (23,039) match the triangle counts in the owner's brief; Aria and
  Eden were assigned by appearance (female / male) — the owner should confirm.
- MetaPerson avatars are made with Avatar SDK technology; the file declares VTubeMe as author and CC BY. Third-party rights
  in textures or the base mesh are not independently verified beyond that.
