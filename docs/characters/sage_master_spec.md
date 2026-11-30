# Sage — master artwork specification (stage N1)

**Status:**
- Profile: Completed.
- Master: **Not started — master pending.**

Profile: `tools/AvatarArt/characters/sage.json`. Quality benchmark: Nova's approved master, `art/characters/nova/master/nova_master_neutral.png` (SHA-256 `95b57618…b851c`). Sage must look like a member of the same family: same rendering style, lighting, camera distance, pose and finish. The face, colours and clothes are Sage's own.

## Owner decisions (2026-11-30)

- Premium semi-realistic quality equal to Nova's master (rendering, lighting, detail), with Sage's own identity.
- A subtle tone-on-tone VoxStride V emblem on the earpiece.
- Elegant, mature adult appearance, about 35–45 years old; the silver-white hair is her signature.


## Who Sage is (from the app's existing design)

| | |
|---|---|
| Tagline | gentle and thoughtful |
| Personality | gentle, thoughtful and kind; speaks softly, listens well and helps the user think things through |
| Voice | Vindemiatrix (Gemini) |
| Presentation | elegant, mature adult woman, about 35–45 (owner decision); the silver-white hair is her signature |
| Skin | very fair, porcelain skin with cool-pink undertones (#FFF1E8 / #F7D9C8 / #D9AE98) |
| Face | a gentle oval face (src: face 'oval') |
| Hair | long, straight, silky silver-white hair (#FFFFFF → #CDD1E0 → #7E8399) falling past the shoulders, parted slightly off-centre, with a soft cool sheen |
| Brows | soft, light silver-lilac brows (#9A9CB4) |
| Eyes | soft lavender-periwinkle eyes (#9A86D8 / #5A4AA0), calmer and bluer than Nova's vivid violet |
| Extras | natural soft lashes; soft rose-mauve lips (#D88A98) |
| Outfit | a tailored deep-navy long coat (#56669E / #2E3A6A / #161D3A) with a high soft collar and thin pale-blue/lavender piping (#8FD3FF / #D2C2FF), over a dark navy top |
| Accessory | a single small silver earpiece on her viewer's-right ear instead of headphones, with a small, subtle, tone-on-tone VoxStride "V" emblem on the earpiece (as on Nova's headphones; understated, not a logo badge) (src: 'earpiece') |
| Resting expression | a serene, kind, closed-mouth half-smile |
| Body language (engine, unchanged) | Energy 0.7, tempo 0.75, talk hands 0.6, head tilt 3, celebrates with a satisfied nod, idle habit: glance |

**Where these details come from:**
- `src/VoxStride.Desktop/CompanionCharacters.cs`: id, voice, personality, motion.
- `tools/CharacterArt/characters.py`: colours, hair, outfit, accessory, extras.
- The rendered Classic and Premium art in `references/`.

Items marked *proposed* are not in the existing design. The owner should confirm or change them before generating the master. The existing vector art defines **who** Sage is (colours, hair, outfit, accessories). It does **not** define the rendering style: that comes from Nova's master.

## Palette (extracted from the app's character art source)

| Part | Colour |
|---|---|
| Skin | `#F7D9C8` |
| Hair | `#CDD1E0` |
| Iris | `#9A86D8` |
| Coat | `#56669E` |
| Coat shade | `#2E3A6A` |
| Piping | `#8FD3FF` |
| Lavender accent | `#D2C2FF` |

## Canvas and file

| Rule | Requirement |
|---|---|
| File | `sage_master_neutral.png`, PNG, 8-bit RGBA, sRGB, downloaded as the original file. No JPEG, WebP or screenshots. |
| Canvas | **1024 × 1536** portrait, the same as Nova. Never upscale. |
| Background | Transparent. If the tool cannot do transparency: one flat #808080 grey (`kit_check --key-background` converts it). |
| Nothing extra | No text, logos, props, frames, glow, sparkles, floor or shadow. The only mark is the subtle V emblem on the earpiece (see Accessory). |
| Left/right | Always as the viewer sees the picture. |
| Record | Add one line to `sage_provenance.txt`: date, tool and model, generation ID, exact prompt, attached images, manual edits. This is required for licensing. |

## Positioning (guide: `sage_positioning_guide.png`; same lines as Nova so every character fills the companion window the same way)

| Landmark | Position on the 1024 × 1536 canvas (same as Nova) |
|---|---|
| Face centre | horizontally centred (x = 512 ± 15) |
| Top of hair | below y = 77 (top 5 % empty; a bun or spikes must also stay below it) |
| Eye line (both pupils) | y ≈ 530 (± 38) |
| Pupil centres | x ≈ 462 and x ≈ 567 (about 105 px apart) |
| Closed lips | y ≈ 637 |
| Chin | y ≈ 700 |
| Shoulder line | y ≈ 820; outer shoulder edges near x ≈ 235 and x ≈ 790 |
| Hands | both fully visible, resting loosely together in front of the waist, between y ≈ 1340 and 1500 |
| Bottom | body continues off the bottom edge (cut around the hips) |
| Side margins | outer 10 % on each side (x < 102, x > 922) empty except hair tips (needed for the wave) |

## Pose and expression

- Standing straight, centred, facing the viewer, head level, shoulders level and relaxed.
- A serene, kind, closed-mouth half-smile. **Lips closed and together, no teeth.** Eyes open, looking at the viewer.
- Both hands fully visible, resting loosely together in front of the waist, all fingers correct.
- Hair must not cover the eyes, brows or mouth, because the face kit edits those areas.

## Acceptance (what I run when the master arrives)

1. **Checker:** `python3 -I tools/AvatarArt/charkit.py check <folder> --profile sage` checks the canvas, transparency and each landmark within tolerance of the guide.
2. **Identity review:** against this page and the references. Same-family style review against Nova's master, done independently.
3. **Owner approval.** After that, the master's bytes are frozen and its SHA-256 is recorded (as for Nova). Then the landmarks are measured into `art/characters/sage/landmarks.json`, and the profile's guides, crop and N2 edit regions are updated to those measurements.

## What follows (same pipeline as Nova; no new engine)

- **N2 face kit (8 files):**
  - eyes_closed;
  - mouth A, O, E, FV and smile_open;
  - eyes_wide;
  - concerned.
- **N3 body kit (5 files):** arms_removed, hair_back, wave, thumbs_up, talk_hand.

Prompts are in `sage_prompts.md`. Every N2 and N3 file is made with the **localized compositing method** that worked for Nova's blink and mouths:
1. Generate the change.
2. Composite only the changed feature onto the approved master, inside the edit area.
3. Keep every other pixel and the alpha channel identical.

The edit areas are set from this character's measured landmarks once the master is approved. Until then the profile holds Nova's areas as placeholders only.
