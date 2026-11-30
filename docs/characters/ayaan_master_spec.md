# Ayaan — master artwork specification (stage N1)

**Status:**
- Profile: Completed.
- Master: **Not started — master pending.**

Profile: `tools/AvatarArt/characters/ayaan.json`. Quality benchmark: Nova's approved master, `art/characters/nova/master/nova_master_neutral.png` (SHA-256 `95b57618…b851c`). Ayaan must look like a member of the same family: same rendering style, lighting, camera distance, pose and finish. The face, colours and clothes are Ayaan's own.

## Owner decisions (2026-11-30)

- Premium semi-realistic quality equal to Nova's master (rendering, lighting, detail), with Ayaan's own identity.
- A subtle tone-on-tone VoxStride V emblem on the headphones (outer side of each ear cup).
- Keeps his glasses: thin frames, clear untinted lenses, no strong reflections over the irises, eyes fully readable. Every face edit keeps the frames exactly unchanged.


## Who Ayaan is (from the app's existing design)

| | |
|---|---|
| Tagline | calm and clever |
| Personality | calm, clever and patient; explains things simply and likes to plan things step by step |
| Voice | Achird (Gemini) |
| Presentation | man, late 20s to early 30s (proposed) |
| Skin | warm light-to-medium skin with golden undertones (#F6D4B6 / #E2B08C / #B47A58) |
| Face | a strong, well-defined face with a defined jaw (src: face 'strong') |
| Hair | short, neat, cropped near-black hair with a soft dark-brown sheen (#4A423E → #0C0A09), tidy, slightly textured on top |
| Brows | thick, straight, dark brows (#1E1A18) |
| Eyes | warm brown eyes (#9A6A3E / #5A3A1E) |
| Extras | modern rectangular glasses with thin brushed-silver frames and clear, untinted lenses that never obscure his eyes; light, even stubble along the jaw and upper lip |
| Outfit | a fitted teal knit cardigan (#38BFAE / #1C857A / #0E4A44) with thin warm-gold piping (#FFD98A) on the front edges and cuffs, over a crisp white V-neck collar or T-shirt |
| Accessory | classic over-ear headphones with brushed silver metal and dark cushions, resting on his head, with a small, subtle, tone-on-tone VoxStride "V" emblem on the outer side of each ear cup (as on Nova's headphones; understated, not a logo badge) (src: 'classic') |
| Resting expression | a calm, attentive, faintly warm closed-mouth smile |
| Body language (engine, unchanged) | Energy 0.8, tempo 0.85, talk hands 0.7, head tilt 2, celebrates with a thumbs-up, idle habit: nod |

**Where these details come from:**
- `src/VoxStride.Desktop/CompanionCharacters.cs`: id, voice, personality, motion.
- `tools/CharacterArt/characters.py`: colours, hair, outfit, accessory, extras.
- The rendered Classic and Premium art in `references/`.

Items marked *proposed* are not in the existing design. The owner should confirm or change them before generating the master. The existing vector art defines **who** Ayaan is (colours, hair, outfit, accessories). It does **not** define the rendering style: that comes from Nova's master.

## Palette (extracted from the app's character art source)

| Part | Colour |
|---|---|
| Skin | `#E2B08C` |
| Hair | `#221E1C` |
| Iris | `#9A6A3E` |
| Cardigan | `#38BFAE` |
| Cardigan shade | `#1C857A` |
| Gold accent | `#FFD98A` |
| Metal | `#A9B0CA` |

## Canvas and file

| Rule | Requirement |
|---|---|
| File | `ayaan_master_neutral.png`, PNG, 8-bit RGBA, sRGB, downloaded as the original file. No JPEG, WebP or screenshots. |
| Canvas | **1024 × 1536** portrait, the same as Nova. Never upscale. |
| Background | Transparent. If the tool cannot do transparency: one flat #808080 grey (`kit_check --key-background` converts it). |
| Nothing extra | No text, logos, props, frames, glow, sparkles, floor or shadow. The only mark is the subtle V emblem on the headphones (see Accessory). |
| Left/right | Always as the viewer sees the picture. |
| Record | Add one line to `ayaan_provenance.txt`: date, tool and model, generation ID, exact prompt, attached images, manual edits. This is required for licensing. |

## Positioning (guide: `ayaan_positioning_guide.png`; same lines as Nova so every character fills the companion window the same way)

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
- A calm, attentive, faintly warm closed-mouth smile. **Lips closed and together, no teeth.** Eyes open, looking at the viewer.
- Both hands fully visible, resting loosely together in front of the waist, all fingers correct.
- Hair must not cover the eyes, brows or mouth, because the face kit edits those areas. Glasses must not cover the eyebrows, and the lenses must be clear and untinted, with no strong reflections or glare over the irises: his eyes must be fully readable for the blink and expression edits.

## Acceptance (what I run when the master arrives)

1. **Checker:** `python3 -I tools/AvatarArt/charkit.py check <folder> --profile ayaan` checks the canvas, transparency and each landmark within tolerance of the guide.
2. **Identity review:** against this page and the references. Same-family style review against Nova's master, done independently.
3. **Owner approval.** After that, the master's bytes are frozen and its SHA-256 is recorded (as for Nova). Then the landmarks are measured into `art/characters/ayaan/landmarks.json`, and the profile's guides, crop and N2 edit regions are updated to those measurements.

## What follows (same pipeline as Nova; no new engine)

- **N2 face kit (8 files):**
  - eyes_closed;
  - mouth A, O, E, FV and smile_open;
  - eyes_wide;
  - concerned.
- **N3 body kit (5 files):** arms_removed, hair_back, wave, thumbs_up, talk_hand.

Prompts are in `ayaan_prompts.md`. Every N2 and N3 file is made with the **localized compositing method** that worked for Nova's blink and mouths:
1. Generate the change.
2. Composite only the changed feature onto the approved master, inside the edit area.
3. Keep every other pixel and the alpha channel identical.

The edit areas are set from this character's measured landmarks once the master is approved. Until then the profile holds Nova's areas as placeholders only.
