# VoxStride character roster: production plan (Artistic 2.5D)

Prepared 2026-11-30. **Nova is the quality benchmark** (`docs/VoxStride_Character_Production_Benchmark.md`). Every other character uses her pipeline unchanged:
- the same `.vxart` format, the same tools in `tools/AvatarArt`, and the same runtime and animation engine;
- the same canvas, framing and companion window.

No separate animation implementation, and no recolouring of Nova.

## Roster

| Character | Tagline | Presentation | Hair | Outfit | Accessory | Profile | Master |
|---|---|---|---|---|---|---|---|
| Ayaan (`ayaan`) | calm and clever | man, late 20s to early 30s (proposed) | short, neat, cropped near-black hair with a soft dark-brown sheen | a fitted teal knit cardigan | classic over-ear headphones with brushed silver metal and dark cushions, resting on his head | Completed | **Not started — master pending** |
| Zara (`zara`) | cheerful and chatty | woman, mid 20s (proposed) | copper-auburn hair | a soft coral-to-rose blouse | rose-pink and pearl studio over-ear headphones | Completed | **Not started — master pending** |
| Kai (`kai`) | energetic gamer buddy | young man, early 20s (proposed) | bright orange, spiky, layered hair | a fitted green hoodie | mint-and-teal gaming studio headphones | Completed | **Not started — master pending** |
| Sage (`sage`) | gentle and thoughtful | elegant, mature adult woman, about 35–45 (owner decision) | long, straight, silky silver-white hair | a tailored deep-navy long coat | a single small silver earpiece on her viewer's-right ear instead of headphones | Completed | **Not started — master pending** |
| Rehan (`rehan`) | focused professional | man, early to mid 30s (proposed) | short, neatly cropped dark-brown to black hair | a tailored burgundy kurta | classic over-ear headphones with champagne-gold metal | Completed | **Not started — master pending** |

## Status labels

| Item | Status |
|---|---|
| Profiles (`tools/AvatarArt/characters/<id>.json`) | **Completed.** Validated with `kit_spec.load_profile`. Canvas, guides, crop and edit regions are copied from Nova as the shared framing. |
| Positioning guides (`art/characters/<id>/<id>_positioning_guide.png`) | **Completed** |
| Master specifications and prompts (`docs/characters/`) | **Completed.** Review candidates for the owner: *proposed* items need confirmation. |
| Visual references | **Completed.** Rendered from the app's own character art source (`tools/CharacterArt`, the generator of the shipped Classic and Premium XAML), plus palette swatches. Nothing traced or invented. |
| Masters (N1) | **Not started — master pending** (owner) |
| Face kits (N2), body kits (N3), integration, QA | **Not started**: they follow the master |

## Shared pipeline, per character

1. **Master (owner):** `docs/characters/<id>_prompts.md` §A, attaching Nova's master and the guide.
2. **Check:** `charkit check <folder> --profile <id>`. Identity and style review, then owner approval. The master is frozen with its SHA-256 and provenance.
3. **Measure:** landmarks go into `art/characters/<id>/landmarks.json`. The guides, `runtimeCrop` and N2 edit regions in the profile are updated to the measured values.
4. **Face kit (owner):** §C prompts, with localized compositing (§E), delivered in batches. Each batch goes through `charkit check`, then `charkit build`, `ArtisticQa` and `charkit qa` videos, then an independent review.
5. **Body kit (owner):** §D. Same checks.
6. **Recordings:** diagnostic, close-up and the real desktop window in CI. Then owner approval.
7. The character ships only after approval, at Nova's measured quality bar:
   - lip-sync checks 8/8;
   - no half-transparent mouth frames;
   - neutral render equal to the master;
   - performance within the CI limits.

## Owner workflow (parallel with Nova)

- Masters for all five can be generated now, in any order, because they are independent.
- Send each master as soon as it is ready. I check and report each one separately, so no character waits for another.
- Face kits start per character after that character's master is approved.

## Owner decisions (2026-11-30)

1. **Sage:** an elegant, mature adult appearance, about 35–45, keeping her distinctive silver-white hair.
2. **Brand mark:** a subtle VoxStride V emblem on every character's headphones or earpiece, where it fits aesthetically. It is small and tone-on-tone, as on Nova's headphones; never a logo badge.
3. **Ayaan:** keeps his glasses, with clear lenses that never obscure his eyes. Every face edit keeps the frames exactly unchanged.
4. **Quality:** all five match Nova's premium semi-realistic quality while keeping their own identities.

All five specs and prompt sets include these decisions.

## Lesson from Nova's mouth batch (2026-11-30)

Nova's AI-generated mouth shapes redrew the chin and jaw line slightly differently in each file. The build now always takes the chin from the master, so it can't jump between shapes. Mouth prompts for every character still ask for the chin and jaw line to stay unchanged.

## Delivering artwork: validation rules and batch processing (2026-11-30)

**Validation.** Every delivered file is checked by its type:

| Type | Files | Must hold |
|---|---|---|
| Face edit | eyes closed, five mouths, eyes wide, concerned | Same canvas. Transparency identical to the master. Every pixel outside the edit area unchanged (composite the edit onto the master, as with Nova). |
| Body pose | wave, thumbs-up, talk hand | The silhouette may change inside the gesture area (a raised arm). Nothing outside it may change. The hand must not be cut off by the canvas edge, and the new outline must be clean, not hazy. |
| Removal layer | arms removed | Inside the area: repaint (completed jacket) or make transparent. Never add pixels where the master is transparent. |
| Separate layer | hair behind the head | A clean cut-out on the same canvas. |

**Batch processing.** Send a zip of any files, named exactly as in the character's kit list (`<id>_mouth_A.png`, ...). One command does the rest:

```
python3 -I tools/AvatarArt/charkit.py batch <batch.zip> --profile <id> [--install]
```

It checks the files, builds the character and verifies that each face edit renders exactly as delivered. It then runs the lip-sync and animation QA, records companion-size, enlarged, close-up and diagnostic videos, and writes a review zip. A character's first batch should contain its master. Landmarks start as a draft mapped from Nova's and are confirmed on the real master.

**Final judgement** is made on recordings of the actual application, at normal and moderately enlarged companion sizes.
