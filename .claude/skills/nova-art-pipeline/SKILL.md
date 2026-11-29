---
name: nova-art-pipeline
description: Build, render and compare VoxStride's Nova character with the project's own headless-Blender art kit (tools/Avatar3D/art). Use when changing Nova's face, hair, outfit, accessories or materials, or when producing before/after evidence.
---

# Nova art pipeline

## Setup (once per sandbox)
```bash
uv venv -p 3.13 /tmp/bl53 && VIRTUAL_ENV=/tmp/bl53 uv pip install bpy==5.3.0 pillow numpy
git clone -q https://github.com/makehumancommunity/mpfb2 /tmp/mpfb2   # CC0 target data only (the code is never run here)
```
The rigged CC0 base comes from CI (MPFB runs only in the isolated `character-build` job). The job prints `out-base/base.blend` as base64 between `BEGIN-FILE base.blend` / `END-FILE` lines:
```bash
gh run view <run-id> --log > ci.log   # then decode the B64: lines into /tmp/art/base.blend
```

## Build and render
```bash
cd /tmp/art && SAMPLES=16 /tmp/bl53/bin/python <repo>/tools/Avatar3D/art/nova_build.py -- /tmp/art/base.blend /tmp/art v13 face-front face-34 bust-front back-34 body-front
python3 -c "import sys; sys.path.insert(0,'<repo>/tools/Avatar3D/art'); import sheet; sheet.compose([...], '/tmp/art/cmp.png')"
```
- Budget about 10 s per face shot and 60–120 s per shot with hair (2 CPUs, 16 samples). Run long builds in the background and poll the log.
- **Never name a script `inspect.py`**: it shadows the stdlib module and bpy aborts with a glog error.

## Rules learnt the hard way
- Save and reload the `.blend` between stages that create temporary curve objects. Freed curve or bevel data crashed Blender on the next depsgraph evaluation twice (segfault with no traceback; use `faulthandler`).
- After the skin stage, the MakeHuman material names are gone. Use `mesh['slot_names']` / `Character.material_verts('ears')`.
- `ShaderNodeMix` has several sockets named A/B. Wire them by identifier (`A_Color`, `B_Color`, `Result_Color`), or colour layers silently do nothing.
- Calibrate exposure before judging colour: a 0.8 grey must not render pure white (`lookdev.py` uses AgX at −1.3 EV).
- Edit geometry through `FaceEdit` only. It applies the same delta to every shape key and refits brows, lashes, eyes and teeth.

## Acceptance for an iteration
1. A contact sheet of the previous and new version with identical shots.
2. An independent review with the `visual-reviewer` agent (images only, fixed rubric); scores recorded in `docs/VoxStride_Artistic_Excellence.md`.
3. Then the runtime check: export → `to_vrm.py` → `PoseDump` → `sheet.py`. The app render must not lose what the Blender render shows.
