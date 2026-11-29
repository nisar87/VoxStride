---
name: hair-cards
description: Generate stylised long hair as real-time hair cards with tools/Avatar3D/art/hair.py (shell combing, flow fields, collision, waves, strand atlas). Use for designing or fixing a hairstyle for a VRM/real-time character.
---

# Hair cards that read as a hairstyle

## Method (hair.py)
1. **Roots** are area-weighted samples on scalp triangles above a designed hairline (`hairline(c)`).
2. **Comb on a shell:** each lock starts *on its own layer's shell* (`clearance` from the skin). It follows a **single continuous flow field** (lerp between "away from the part" at the front and "straight down" at the back), projected to the tangent plane, with each step snapped to the shell. Below ear level it falls (gravity + bias) with collision only.
3. **Collider:** the *subdivided* body plus garments (jacket/collar). Hair must fall over the jacket, not through it.
4. **Relax, then wave, then a light relax.** Relaxing after waving erases the waves; not relaxing leaves the kinks from shell snapping.
5. **Cards:** tapered ribbons lying on the surface they cover (`side = tangent × outward`), 36 samples per lock, plus an opaque **scalp cap** 2 mm out.
6. **Atlas:** procedural strand clumps per column, dense (inner layer) → wispy (outer), root-dark → tip-light gradient.
7. **Alpha test** (`alpha > 0.4`), the same as the runtime's MASK mode. Hashed or soft alpha looks like smoke.

## Debug before rendering cards
Render the lock paths as thin emissive curves coloured by class (fringe/temple/crown) from top, side and front (`/tmp/art/guides.py` pattern). Every hair bug so far was visible there:
- a bare crown because top roots were classed as temple locks (fix: temple roots need `z < eye + 5 cm`);
- radial card spikes because outer locks started on the scalp and jumped to their shell (fix: start on the shell);
- crossing locks because different regions used different flow fields (fix: one smooth field);
- locks hanging 15 cm in front of the chest (fix: forward bias ≤ 0.2).

## Acceptance
- No scalp visible from any shot; no card edges standing up; smooth waves.
- Fringe above the brows until it is past the outer eye corner; the eyes are never covered in the front view.
- In the front view the pendant/chest area stays readable; the mass tapers down the back.
- Triangles ≤ 45k (currently 520 locks × 35 segments × 2 ≈ 36k).
