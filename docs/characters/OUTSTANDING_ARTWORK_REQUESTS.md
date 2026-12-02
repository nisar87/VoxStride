# Outstanding artwork requests (all characters)

Status as of 2026-11-30, after the owner's character decisions. Everything here is requested from the owner: it cannot be generated to the required quality in this environment, and no procedural substitute will be presented as production art.

**Provenance rule:** every delivery includes a provenance record. If the generator, model version, exact prompt or generation ID is not available, write "not available" — never reconstruct or guess it. VoxStride records exactly what is supplied.

**Pixel areas** are in the full 1024×1536 master canvas (viewer's left/right). Face edits change pixels only inside their area and keep the alpha channel identical; body edits may change the silhouette only inside their area. Each delivery is processed with `charkit batch` (check → build → fidelity → 8/8 animation QA per voice → recordings); a file that fails is rejected with the exact reason.

## 1. Nova (approved master `95b57618…b851c`, never modified)

Accepted so far: master, eyes closed. The five speech mouths installed now are development assets (owner decision) and are requested again as production art.

### Face edits — shared instruction

Edit this exact image of Nova, keeping her face, violet hair and eyes, silver headphones, pendant, pearl jacket, lighting, pose, size, position, canvas, transparency and all unrelated pixels unchanged. Change only the named feature inside its measured edit mask. Preserve the original chin, jaw line and skin below the lower lip exactly. Do not alter the face identity, create extra lip outlines, change cosmetics or redraw her whole face. Do not crop, upscale, add labels, or create a reference sheet. Generate a single image in the same 1024 x 1536 framing. Composite only the approved changed region onto the exact master afterwards; the final alpha must be identical.

| File | Edit area (pixels) | Instruction |
|---|---|---|
| `nova_mouth_A.png` | x 450–582, y 606–700 | Calm conversational ah. Lower lip slightly lowered, opening modest, upper incisors' lower edge naturally visible, tongue softly shaded and low, warm dark-red cavity, no black outline. Smooth tooth-cavity edge and dimensional tongue. Same lip width/material; no jaw repaint. |
| `nova_mouth_O.png` | x 450–582, y 606–700 | Soft rounded oh, roughly 60 percent of neutral width, subtle forward rounding, narrowed corners without trailing old lip lines. Match master's natural thinness, color and restrained gloss; no thicker cosmetic lips. Preserve surrounding cheeks and chin; slight tongue/upper teeth only if appropriate. |
| `nova_mouth_E.png` | x 450–582, y 606–700 | Narrow spread ee; upper/lower front teeth nearly together, relaxed corners slightly wider, natural subtle separation with soft shading, no dark tooth grid, braces or gritted grimace. |
| `nova_mouth_FV.png` | x 450–582, y 606–700 | Genuine labiodental f/v: upper incisors touch the inward-tucked lower lip, lower teeth fully hidden, mouth relaxed, clear distinct upper-teeth/lip contact. Not a slightly open ee. |
| `nova_mouth_smile_open.png` | x 440–592, y 600–700 | Warm open smile and gentle laugh, raised corners, natural upper teeth with curved soft edges, small cheek lift within approved region; no black jagged corners, stair-step teeth, changed jaw shadow or exaggerated grin. Eyes unchanged. |
| `nova_eyes_wide.png` | x 405–630, y 465–560 | Pleasant surprise: lids open slightly wider, round irises and subtle white above, brows raised evenly; same lashes/eye colors and unchanged mouth. |
| `nova_concerned.png` | x 405–630, y 470–692 | Kind concern: inner brows gently raised and drawn together, closed lips with subtly lowered corners; eyes and outer face unchanged, no angry or sad caricature. |

### Body kit — shared instruction

Edit this exact approved master, not a prior generated pose. Same canvas, framing, head, face, expression, outfit, material, lighting and pose except for the specifically named part. Keep all other features unchanged. Transparent background. The final composite may change transparency inside the measured gesture region only when the new silhouette requires it. Preserve all other pixels. No background/labels, no extra hands/fingers, no cropping. Follow per-kind rules in the master contract, not the face-only alpha rule.

| File | Edit area (pixels) | Instruction |
|---|---|---|
| `nova_arms_removed.png` | x 0–1024, y 768–1536 | Remove both arms and hands; reconstruct naturally the hidden pearl jacket and top, violet seams and chest/waist behind the arms. Keep shoulder attachment, pendant and all unaffected torso/head/hair. No added opaque pixels outside the original silhouette. |
| `nova_hair_back.png` | whole canvas | Show ONLY the rear violet hair behind head, neck and shoulders; reconstruct hidden rear strands coherently at original placement, scale, color and lighting. Remove front hair, head, face, neck, accessories and body entirely. Clean separate transparent same-canvas layer. |
| `nova_wave.png` | x 512–1024, y 230–1536 | Raise viewer-right arm (Nova's left) with palm outward near ear height; anatomically correct five fingers, naturally spread. Preserve other arm, body, face, headset and hair, and keep raised hand fully inside canvas. Match original sleeve, cuff and shoulder. |
| `nova_thumbs_up.png` | x 512–1024, y 614–1536 | Bend viewer-right arm at elbow, natural thumbs-up near chest with fingers curled and correct occlusion; correct wrist, sleeve, cuff; other arm/face/body unchanged. |
| `nova_talk_hand.png` | x 512–1024, y 691–1536 | Bend viewer-right arm and raise open palm upward in front of chest as a relaxed explanatory gesture; anatomically plausible fingers, shoulder, elbow and wrist; no occlusion mistakes; other arm/face/body unchanged. |
| `nova_pendant_removed.png` | x 440–605, y 750–920 | (added 2026-12-03, for independent pendant motion) Remove ONLY the amethyst pendant and its silver chain; reconstruct the bare neck and collarbone skin and the top's neckline behind them with the master's exact skin tone, light and texture. Jacket, collar, zip, hair and everything outside the area unchanged; alpha identical. The pendant layer is cut from the master itself afterwards. |

## 2. Zara and Sage (approved masters)

Thirteen files each: eyes_closed, mouth_A, mouth_O, mouth_E, mouth_FV, mouth_smile_open, eyes_wide, concerned, arms_removed, hair_back, wave, thumbs_up, talk_hand. Use the same shared face and body instructions as Nova (substituting the character's own name, colours, hair and outfit), the per-file instructions in the Nova tables, and the exact pixel areas measured on each character's own master:

- Zara: `docs/characters/premium_2026-11-30/zara_asset_requests.md` (master `9c5368ae…0de09`). Keep the rose-pink headphones and V emblem unchanged; the tall bun must stay inside the canvas in raised-arm poses.
- Sage: `docs/characters/premium_2026-11-30/sage_asset_requests.md` (master `8c3173f6…66857`). The purple crystal earrings lie beside the mouth area and must stay unchanged in every mouth edit; hair_back is a substantial layer (long wavy silver-white hair).

Suggested order (owner decision of 2026-11-30 kept): Nova first, then Zara as the pipeline validation character, then Sage.

## 3. Rehan — replacement master (required before any Rehan kit)

Generate a new neutral master for Rehan. Keep: his face and identity, dark wavy hair, a **short, groomed beard**, burgundy tailored clothing with cream collar and silver trim, burgundy/silver over-ear headphones with the subtle V emblem. Change:

- **Fastening:** elegant conventional buttons (a single neat column of round buttons, or a concealed placket). No frog fasteners, toggles or any vertical bar with crossbars that could read as a cross.
- **Framing and proportions identical to Nova's master:** 1024×1536 transparent canvas, waist-up, same camera distance and pose (hands clasped in front). Eye line y ≈ 530, inter-pupil distance ≈ 104 px, chin y ≈ 700, shoulders y ≈ 820, shoulder width ≈ 555 px (about x 235–790), hands at y ≈ 1340–1500. Nothing but hair in the outer 10 % side margins (x < 102 or x > 922).
- **Style:** Nova's premium semi-realistic rendering and lighting.
- Deliver as `rehan_master_neutral.png` with a provenance record ("not available" where unknown).

## 4. Ayaan and Kai — on hold

Their masters remain candidates. No face or body kit is requested until the owner approves the final masters (comparison sheets with Nova at 640 and 960 px, light and dark, are supplied for that decision). If a master is regenerated, its landmarks are re-measured and its 13-file request is reissued from the new measurements.
