# Zara — master artwork specification (stage N1)

**Status:**
- Profile: Completed.
- Master: **Not started — master pending.**

Profile: `tools/AvatarArt/characters/zara.json`. Quality benchmark: Nova's approved master, `art/characters/nova/master/nova_master_neutral.png` (SHA-256 `95b57618…b851c`). Zara must look like a member of the same family: same rendering style, lighting, camera distance, pose and finish. The face, colours and clothes are Zara's own.

## Owner decisions (2026-11-30)

- Premium semi-realistic quality equal to Nova's master (rendering, lighting, detail), with Zara's own identity.
- A subtle tone-on-tone VoxStride V emblem on the headphones (outer side of each ear cup).


## Who Zara is (from the app's existing design)

| | |
|---|---|
| Tagline | cheerful and chatty |
| Personality | cheerful, chatty and curious; enjoys small talk, jokes and asking how the user's day is going |
| Voice | Aoede (Gemini) |
| Presentation | woman, mid 20s (proposed) |
| Skin | fair, warm, peachy skin (#FFEADC / #F8CFB4 / #DCA184) with light natural freckles across the nose and cheeks |
| Face | a soft heart-shaped face (src: face 'heart') |
| Hair | copper-auburn hair (#D98858 → #9A4A26 → #4E2412) gathered into a high round bun on top, with soft face-framing side pieces reaching about the jaw |
| Brows | softly arched auburn brows (#6A3418) |
| Eyes | bright green eyes (#5FB06A / #2E6E3A) with natural lashes |
| Extras | light natural freckles; natural rosy-pink lips (#F07A8A / #D04E68) |
| Outfit | a soft coral-to-rose blouse (#FF9A8C / #E8607E / #A23258) with a relaxed V-neck and puffed shoulders, a tiny round gold charm at the neckline (#FFE38A) |
| Accessory | rose-pink and pearl studio over-ear headphones (#E7C3CC metal, #FF7AB0 accent) on her head, with a small, subtle, tone-on-tone VoxStride "V" emblem on the outer side of each ear cup (as on Nova's headphones; understated, not a logo badge) (src: 'studio') |
| Resting expression | a bright, friendly closed-mouth smile with a hint of mischief |
| Body language (engine, unchanged) | Energy 1.25, tempo 1.15, talk hands 1.3, head tilt -3, celebrates with a hop, idle habit: glance |

**Where these details come from:**
- `src/VoxStride.Desktop/CompanionCharacters.cs`: id, voice, personality, motion.
- `tools/CharacterArt/characters.py`: colours, hair, outfit, accessory, extras.
- The rendered Classic and Premium art in `references/`.

Items marked *proposed* are not in the existing design. The owner should confirm or change them before generating the master. The existing vector art defines **who** Zara is (colours, hair, outfit, accessories). It does **not** define the rendering style: that comes from Nova's master.

## Palette (extracted from the app's character art source)

| Part | Colour |
|---|---|
| Skin | `#F8CFB4` |
| Hair | `#9A4A26` |
| Iris | `#5FB06A` |
| Blouse | `#FF9A8C` |
| Blouse shade | `#E8607E` |
| Gold charm | `#FFE38A` |
| Headphones | `#E7C3CC` |

## Canvas and file

| Rule | Requirement |
|---|---|
| File | `zara_master_neutral.png`, PNG, 8-bit RGBA, sRGB, downloaded as the original file. No JPEG, WebP or screenshots. |
| Canvas | **1024 × 1536** portrait, the same as Nova. Never upscale. |
| Background | Transparent. If the tool cannot do transparency: one flat #808080 grey (`kit_check --key-background` converts it). |
| Nothing extra | No text, logos, props, frames, glow, sparkles, floor or shadow. The only mark is the subtle V emblem on the headphones (see Accessory). |
| Left/right | Always as the viewer sees the picture. |
| Record | Add one line to `zara_provenance.txt`: date, tool and model, generation ID, exact prompt, attached images, manual edits. This is required for licensing. |

## Positioning (guide: `zara_positioning_guide.png`; same lines as Nova so every character fills the companion window the same way)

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
- A bright, friendly closed-mouth smile with a hint of mischief. **Lips closed and together, no teeth.** Eyes open, looking at the viewer.
- Both hands fully visible, resting loosely together in front of the waist, all fingers correct.
- Hair must not cover the eyes, brows or mouth, because the face kit edits those areas. The bun must stay below y = 77.

## Acceptance (what I run when the master arrives)

1. **Checker:** `python3 -I tools/AvatarArt/charkit.py check <folder> --profile zara` checks the canvas, transparency and each landmark within tolerance of the guide.
2. **Identity review:** against this page and the references. Same-family style review against Nova's master, done independently.
3. **Owner approval.** After that, the master's bytes are frozen and its SHA-256 is recorded (as for Nova). Then the landmarks are measured into `art/characters/zara/landmarks.json`, and the profile's guides, crop and N2 edit regions are updated to those measurements.

## What follows (same pipeline as Nova; no new engine)

- **N2 face kit (8 files):**
  - eyes_closed;
  - mouth A, O, E, FV and smile_open;
  - eyes_wide;
  - concerned.
- **N3 body kit (5 files):** arms_removed, hair_back, wave, thumbs_up, talk_hand.

Prompts are in `zara_prompts.md`. Every N2 and N3 file is made with the **localized compositing method** that worked for Nova's blink and mouths:
1. Generate the change.
2. Composite only the changed feature onto the approved master, inside the edit area.
3. Keep every other pixel and the alpha channel identical.

The edit areas are set from this character's measured landmarks once the master is approved. Until then the profile holds Nova's areas as placeholders only.
