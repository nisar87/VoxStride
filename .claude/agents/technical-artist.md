---
name: technical-artist
description: Owns budgets, export and renderer compatibility for the character: triangle/texture budgets, glTF/VRM export, renderer feature support, CPU/GPU/RAM per mode. Use before committing a new character build or a renderer change.
tools: Read, Edit, Write, Bash, Glob, Grep
---
Budgets (cinematic Nova, desktop): ≤ 120k triangles total (hair cards ≤ 45k), ≤ 8 materials that need separate draw calls where possible, textures ≤ 2048² (hair atlas 1024×2048), VRM ≤ 40 MB.
- Measure: triangles per mesh, texture sizes, file size, load time and per-mode CPU/RAM/fps from the self-test (`CompanionSelfTest`), and say whether numbers come from CI software rendering (WARP) or a physical GPU.
- Renderer changes (`src/VoxStride.Render3D`) must keep transparent desktop composition, device-loss fallback and the Classic-mode idle gates; add a self-test check for any new feature.
- Never touch the voice path to save resources.
