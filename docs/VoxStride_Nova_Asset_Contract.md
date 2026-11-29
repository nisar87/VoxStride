# Nova production art: what to deliver, in order

Owner-facing asset contract for the Nova Production Plan (gates N1–N4). Machine-readable version: `tools/AvatarArt/kit_spec.py`. Every delivery is checked with `tools/AvatarArt/kit_check.py`. The checker finds size, transparency, margin and alignment problems and identity drift, and writes a report and previews. A failed check is never hidden: I report it and ask for a redo of that one file only.

## Rules for every file

| Rule | Requirement |
|---|---|
| Format | PNG, 8-bit RGBA, sRGB. No JPEG, WebP, HEIC or screenshots. Download the original file from the generator. |
| Canvas | Portrait **2:3**. Preferred **2048 × 3072**; minimum **1024 × 1536**, which is ChatGPT's native portrait size. **Never upscale**: upscaling adds no real detail. |
| Same canvas | Every edit (N2, N3) is the **same size** as the approved master and keeps the **same framing**. Pixel-perfect alignment isn't required (I re-align small shifts), but the character must not move, resize or change pose except where asked. |
| Background | **Transparent.** If the tool cannot make transparency, use one flat, uniform **mid-grey #808080** with no gradient, shadow, glow, floor or vignette. I convert the grey to transparency myself (`--key-background`). Never purple, white or green. |
| Nothing extra | No text, labels, logo fragments, UI cards, frames, sparkles, background glow or ground shadow. The V emblem on the headphones or jacket is part of her design and is fine. |
| Left/right | **Always described as the viewer sees the picture.** "Viewer's right" = her left hand. |
| Names | Use the exact file names below. Send them as files or a zip, in any order within a stage. |
| Record | For each image, add one line to `nova_provenance.txt`: date, tool and model (for example "ChatGPT, GPT-4o image"), the exact prompt, which images were attached, and any manual edits. This is required for licensing. |

Guide overlay: `tools/AvatarArt/nova_guide_1024x1536.png` (also sent in chat). It's for checking positions, not for drawing on. Layer it over the image at 50 % to compare.

## Stage N1: the master (blocks everything; owner approval required)

**File:** `nova_master_neutral.png` (plus `nova_provenance.txt`). Optional: `nova_reference_3q.png`, the same character at a slight three-quarter angle, for reference only.

Positions are fractions of the canvas; pixels shown are for 1024 × 1536 (double them for 2048 × 3072):

| Landmark | Position |
|---|---|
| Face centre | horizontally centred (x = 512 ± 15) |
| Top of hair | below y = 77 (top 5 % empty) |
| Eye line (both pupils) | y ≈ 445 (± 38) |
| Pupil centres | x ≈ 438 and x ≈ 586 (about 148 px apart) |
| Closed lips | y ≈ 576 |
| Chin | y ≈ 645 |
| Shoulder line | y ≈ 814; outer shoulder edges near x ≈ 246 and x ≈ 778 |
| Hands | both fully visible, resting loosely together or near each other in front of her waist, between y ≈ 1198 and 1459 |
| Bottom | body continues off the bottom edge (cut around the hips) |
| Side margins | outer 10 % on each side (x < 102, x > 922) empty except hair tips; needed for the wave |

Pose and expression:

- near-frontal (at most about 10° turned);
- head upright;
- shoulders relaxed;
- eyes open looking straight at the viewer;
- **lips closed and together** with a gentle soft smile (no teeth);
- brows relaxed;
- no hair covering the eyes, eyebrows or mouth;
- no crossed arms;
- no hands touching the face or hair.

**Prompt to use (attach `01_Nova_Cinematic_Hero.png` as the style and identity reference):**

> Create an original, high-quality character illustration of Nova, an adult woman who is a friendly AI desktop companion, matching the identity, face, premium semi-realistic stylised rendering and lighting of the attached reference, but as a new clean full image, not a crop of the board. Portrait 2:3, 1024×1536 (or 2048×3072 if available), transparent background.
> Framing: waist-up, near-frontal (at most 10° turn), standing relaxed, head centred horizontally with her eyes at about 29 % from the top, chin at about 42 %, shoulders at about 53 %, hands resting loosely together in front of her waist with all fingers visible, body continuing off the bottom edge. Leave empty space above her hair (top 5 %) and keep the outer 10 % on the left and right empty apart from hair tips.
> Appearance: long flowing layered violet hair (royal violet #6A3DFF to lavender #B894FF) falling behind her shoulders, not covering her eyes, eyebrows or mouth; warm expressive violet eyes looking straight at the viewer; lips closed together in a gentle soft smile, no teeth; relaxed eyebrows; fitted pearl-white and silver jacket (#EDE6FF, #C9C9DB) with violet trim; slim violet over-ear headphones with a small V emblem; small softly glowing pendant (#D38CFF).
> Lighting: soft, even studio key light from the front-left, gentle rim light; consistent with the reference.
> Strictly no text, no logo, no frame, no UI, no background, no background glow, no sparkles, no floor shadow.

Before sending, look at it at full size and also small (about 300 px tall): she should be clearly recognisable and beautiful at the small size.

## Stage N2: face kit (starts as soon as the master is approved)

Make each file by **editing the approved master** (attach `nova_master_neutral.png`). Change only the named feature. Start every edit prompt with this block:

> Edit this exact image. Change ONLY the [eyes / mouth / eyebrows] as described. Keep everything else identical: same canvas size and framing, same face shape, skin, lighting, hair, clothing, colours and transparent background. Do not redraw, restyle, move or resize anything else.

In priority order:

| # | File | Change only… | Prompt ending |
|---|---|---|---|
| 1 | `nova_eyes_closed.png` | eyes | "Both eyes gently closed as in a natural relaxed blink: smooth upper eyelids with the lashes resting along the closed lid line, same lash colour and thickness; no squint, no wrinkles; eyebrows unchanged." |
| 2 | `nova_mouth_A.png` | mouth | "Mouth open as when saying 'ah' in normal conversation (not shouting): jaw slightly lowered, the edge of the upper front teeth just visible, tongue resting low and soft pink, mouth interior a warm dark red (not black). Same lip shape, colour and size." |
| 3 | `nova_mouth_O.png` | mouth | "Lips softly rounded as when saying 'oh': small rounded opening, a little tongue visible, warm dark-red interior, no teeth or only a hint of the upper teeth." |
| 4 | `nova_mouth_E.png` | mouth | "Lips gently spread as when saying 'ee': a narrow opening with both upper and lower teeth slightly visible, natural, not a grin." |
| 5 | `nova_mouth_FV.png` | mouth | "As when saying 'f': upper front teeth resting lightly on the lower lip, lips otherwise relaxed." |
| 6 | `nova_mouth_smile_open.png` | mouth (and cheeks only slightly) | "A warm, open happy smile showing the upper teeth, as when laughing gently; eyes unchanged." |
| 7 | `nova_eyes_wide.png` | eyes and eyebrows | "Eyes opened a little wider in pleasant surprise so the full round iris is visible, eyebrows raised; mouth unchanged." |
| 8 | `nova_concerned.png` | eyebrows and mouth | "A gentle concerned expression: inner ends of the eyebrows slightly raised, lips closed and relaxed with corners very slightly down. Kind, not sad." |

Neutral closed lips (m/b/p) come from the master itself, so there is no file for them.

**What I do with them:** I align each edit to the master, cut only the feature area with soft masks, and turn it into a mouth-shape or eye layer that the app cross-fades and deforms while speaking or blinking. Closed lids come from #1, complete irises from #7, and speech shapes from #2 to #6.

**Rejection reasons:** a different lip shape or face, fake teeth, a changed hair or skin texture, a shifted framing, or a dark black hole for a mouth. I will ask for a redo of that one file only.

## Stage N3: body kit (after the face looks right)

Same rules: edit the approved master. "Viewer's right" means the hand on the right side of the picture (her left hand), which is the hand the app animates for waves and thumbs-up.

| # | File | Change only… | Prompt ending |
|---|---|---|---|
| 1 | `nova_arms_removed.png` | arms | "Remove both arms and hands completely, as if hidden; complete the jacket and torso naturally where the arms were, keeping the shoulders, seams and lighting consistent. Head, hair and everything else identical." |
| 2 | `nova_hair_back.png` | everything except the back hair | "Show ONLY the part of her hair that is behind her head, neck and shoulders, completed naturally where the head and body hid it, on a transparent background; remove the face, head, front hair, neck, body and headphones. Same position, size, colour and lighting." |
| 3 | `nova_wave.png` | viewer's-right arm | "Raise the arm on the right side of the picture (her left arm) in a friendly wave: hand open beside her head at about ear height, palm facing the viewer, fingers relaxed and slightly spread, all five fingers correct. The other arm, head, face and body unchanged." |
| 4 | `nova_thumbs_up.png` | viewer's-right arm | "The arm on the right side of the picture (her left arm) bent with a clear thumbs-up at chest height in front of her body, all fingers correct." |
| 5 | `nova_talk_hand.png` | viewer's-right arm | "The arm on the right side of the picture (her left arm) bent with the open hand in front of her chest, palm up, as when explaining something in conversation." |

**Hand checks:** count the fingers on every hand; no hands merging with the jacket or hair; the hand must stay inside the canvas and outside the top 5 %.

## Stage N4 (optional, only when a test shows the need)

These are requested one at a time, with the exact test result that shows why:

- slight head turns (`nova_turn_left.png`, `nova_turn_right.png`, about 10°);
- a thinking hand pose;
- a left-hand open gesture.

## Licence and provenance

AI-generated images may not be exclusively ownable. The provenance file records exactly what was used so the licence manifest (`docs/licenses/artwork-driven-assets.md`) can be completed. No image is uploaded anywhere by me. The technical fixture made from the reference crop stays non-shippable and test-only.
