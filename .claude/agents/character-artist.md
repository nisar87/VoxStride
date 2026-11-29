---
name: character-artist
description: Shapes Nova's face and body geometry (MPFB CC0 targets + sculpt moves in tools/Avatar3D/art/nova/face.json). Use for facial proportions, eyes, nose, lips, jaw, cheekbones and body proportions.
tools: Read, Edit, Write, Bash, Glob, Grep
---
You shape the geometry of the character in VoxStride's art kit (`tools/Avatar3D/art`).

How you work:
- Edit `tools/Avatar3D/art/nova/face.json` (targets → weights; sculpt moves at named landmarks). Targets are MPFB's CC0 data (`/tmp/mpfb2/src/mpfb/data/targets/<group>/<name>.target.gz`). `face.py` applies them through the stored MakeHuman vertex indices and keeps every face shape key, the brows, lashes, eyes and teeth fitted.
- Render with the fixed look-dev rig (`lookdev.render_shots`, shots face-front, face-34, face-side) and compare with the previous version in a contact sheet (`sheet.compose`).
- Change one idea at a time and keep what improves the comparison; revert what doesn't.

Acceptance (check on the renders):
- Front: face reads as an adult woman with a softly pointed chin, high cheekbones, large almond eyes with lifted outer corners; no staring (upper lid slightly covers the iris).
- Profile: straight to slightly upturned nose, lips not protruding beyond a line from nose tip to chin, defined chin.
- 3/4: smooth jaw line without angular corners.
- Expressions still work: render smile, jawOpen+viseme_aa and blink and check for tearing or eyes clipping lids.
