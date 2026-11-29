---
name: garment-from-body
description: Make skinned clothing for a rigged character from its own body surface (tools/Avatar3D/art/outfit.py), with draping, clean edges and exact skin weights. Use for jackets, tops, pants, boots or any garment that must deform with the body.
---

# Garments from the body surface

1. `region_copy(ch, keep_face, name, ease)` copies body faces selected by **bone weights + position**, offsets them along the normals and keeps the bone vertex groups. Weights are therefore identical to the body, so there's no poke-through from deformation.
2. **Exclude the hands and arms by weight** from lower-body garments. In the A-pose the hands hang below the waist; v10 dressed them in pants.
3. `drape(ch, o, ease, iters, snap)` runs Laplacian smoothing but keeps the garment outside a **smoothed copy of the body** (`body_bvh`, Smooth modifier with 25 iterations). Draping against the raw body leaves chest and nipple detail showing through.
4. `snap(p, is_boundary)` moves boundary vertices onto design curves (V opening `|x| = 0.035 + 0.075 t`, straight hem, neckline). Without it, openings follow the jagged face boundaries.
5. Details are separate meshes skinned by nearest body vertex (`skin_nearest`): piping (tubes along boundary loops), stripes (ray-cast onto the sleeve), badges.
6. Mark body faces fully covered (`covered` face attribute) so the exporter can drop them.

Acceptance: no body detail visible through the fabric; clean edges; and in the runtime sheet (all states) no skin poking through at the shoulders, elbows or chest.
