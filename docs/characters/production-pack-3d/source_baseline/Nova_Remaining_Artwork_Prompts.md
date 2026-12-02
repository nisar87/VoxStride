# Nova — remaining artwork requests, use approved master only

Use `references/nova/nova_master_neutral.png` as the exact attached source. Its bytes are frozen; do not regenerate it or derive a new master from the face crop. Current blink is already approved. Preserve full 1024 x 1536 RGBA canvas and use the measured landmarks/profile. The image generator's output is a candidate; exact compositing and independent QA remain mandatory. These prompts complement the existing Nova Face Kit Spec and override any request to redraw the chin or preserve original alpha for raised-arm silhouettes. One output file per prompt. Include provenance. The corrected dark diagonal mark on O was an integration bug, not an artwork defect.

## Shared face prompt

Edit this exact image of Nova, keeping her face, violet hair and eyes, silver headphones, pendant, pearl jacket, lighting, pose, size, position, canvas, transparency and all unrelated pixels unchanged. Change only the named feature inside its measured edit mask. Preserve the original chin, jaw line and skin below the lower lip exactly. Do not alter the face identity, create extra lip outlines, change cosmetics or redraw her whole face. Do not crop, upscale, add labels, or create a reference sheet. Generate a single image in the same 1024 x 1536 framing. Composite only the approved changed region onto the exact master afterwards; the final alpha must be identical.

| File | Append to shared prompt |
|---|---|
| `nova_mouth_A.png` | Calm conversational ah. Lower lip slightly lowered, opening modest, upper incisors' lower edge naturally visible, tongue softly shaded and low, warm dark-red cavity, no black outline. Smooth tooth-cavity edge and dimensional tongue. Same lip width/material; no jaw repaint. |
| `nova_mouth_O.png` | Soft rounded oh, roughly 60 percent of neutral width, subtle forward rounding, narrowed corners without trailing old lip lines. Match master's natural thinness, color and restrained gloss; no thicker cosmetic lips. Preserve surrounding cheeks and chin; slight tongue/upper teeth only if appropriate. |
| `nova_mouth_E.png` | Narrow spread ee; upper/lower front teeth nearly together, relaxed corners slightly wider, natural subtle separation with soft shading, no dark tooth grid, braces or gritted grimace. |
| `nova_mouth_FV.png` | Genuine labiodental f/v: upper incisors touch the inward-tucked lower lip, lower teeth fully hidden, mouth relaxed, clear distinct upper-teeth/lip contact. Not a slightly open ee. |
| `nova_mouth_smile_open.png` | Warm open smile and gentle laugh, raised corners, natural upper teeth with curved soft edges, small cheek lift within approved region; no black jagged corners, stair-step teeth, changed jaw shadow or exaggerated grin. Eyes unchanged. |
| `nova_eyes_wide.png` | Pleasant surprise: lids open slightly wider, round irises and subtle white above, brows raised evenly; same lashes/eye colors and unchanged mouth. |
| `nova_concerned.png` | Kind concern: inner brows gently raised and drawn together, closed lips with subtly lowered corners; eyes and outer face unchanged, no angry or sad caricature. |

## Shared body prompt

Edit this exact approved master, not a prior generated pose. Same canvas, framing, head, face, expression, outfit, material, lighting and pose except for the specifically named part. Keep all other features unchanged. Transparent background. The final composite may change transparency inside the measured gesture region only when the new silhouette requires it. Preserve all other pixels. No background/labels, no extra hands/fingers, no cropping. Follow per-kind rules in the master contract, not the face-only alpha rule.

| File | Append to shared prompt |
|---|---|
| `nova_arms_removed.png` | Remove both arms and hands; reconstruct naturally the hidden pearl jacket and top, violet seams and chest/waist behind the arms. Keep shoulder attachment, pendant and all unaffected torso/head/hair. No added opaque pixels outside the original silhouette. |
| `nova_hair_back.png` | Show ONLY the rear violet hair behind head, neck and shoulders; reconstruct hidden rear strands coherently at original placement, scale, color and lighting. Remove front hair, head, face, neck, accessories and body entirely. Clean separate transparent same-canvas layer. |
| `nova_wave.png` | Raise viewer-right arm (Nova's left) with palm outward near ear height; anatomically correct five fingers, naturally spread. Preserve other arm, body, face, headset and hair, and keep raised hand fully inside canvas. Match original sleeve, cuff and shoulder. |
| `nova_thumbs_up.png` | Bend viewer-right arm at elbow, natural thumbs-up near chest with fingers curled and correct occlusion; correct wrist, sleeve, cuff; other arm/face/body unchanged. |
| `nova_talk_hand.png` | Bend viewer-right arm and raise open palm upward in front of chest as a relaxed explanatory gesture; anatomically plausible fingers, shoulder, elbow and wrist; no occlusion mistakes; other arm/face/body unchanged. |

Review at actual companion scale and reasonable enlargement. Use the prior marked QA sheets for diagnosis only. Do not overwrite existing accepted master/blink. Provide the batch ZIP, file names and provenance; process using existing `charkit batch` pipeline and installed Windows recordings. If the generator cannot preserve quality, reject the candidate, report the missing file and continue independent work.
