# Nova face kit (stage N2): exact instructions for the approved master

**Approved master:** `nova_master_neutral.png`, 1024 × 1536 RGBA, approved by the owner on 30 Nov 2026.
- SHA-256: `95b5761804c7f820369c1ca86a89b1629750c9234ebeeb9911f06b46fb5b851c`
- Stored with its provenance in `art/characters/nova/master/`.
- Landmarks: `art/characters/nova/landmarks.json`, measured on a magnified grid.

Every face-kit image is an **edit of this exact file**. Nova's identity, face shape, skin, hair, headphones, jacket, pendant, lighting and framing must stay exactly as they are; only the named feature changes.

## Rules for every file

| Rule | Requirement |
|---|---|
| Start from | The approved `nova_master_neutral.png`, attached to the ChatGPT edit. Never a previous edit, a screenshot or a re-generated image. |
| Canvas | **1024 × 1536**, the same as the master. Do not crop, extend, zoom or resize. (The build crops away the empty space above her head by itself; deliver the full canvas.) |
| Background | Transparent, like the master. If the edit loses transparency, a flat #808080 grey is accepted. |
| Format | PNG, downloaded as the original file. No screenshots, JPEG or WebP. |
| Change only | The feature named for the file, inside its edit area (below). If ChatGPT offers a **selection / highlight tool**, select just that area before editing; this keeps everything else identical. |
| Same person | Same eye colour and shape, same lashes, same lip shape and colour, same nose, same skin texture. No new make-up, no teeth on the closed-mouth files, no added blush or shine. |
| Record | Add one line per image to `nova_provenance.txt`: date, tool, exact prompt, and confirmation that the approved master was attached. |

## Edit areas (pixels of the 1024 × 1536 master; the reference images show them)

| Area | Box (x0, y0 → x1, y1) | Contains |
|---|---|---|
| Eyes | 410, 478 → 625, 556 | both eyes, lids, lashes, the skin just around them |
| Eyes + brows | 405, 465 → 630, 560 | the above plus both eyebrows |
| Mouth | 450, 606 → 582, 700 | lips, the mouth opening, the skin around the mouth, the upper chin |
| Brows + mouth | 405, 470 → 630, 692 | for the concerned expression |

Measured landmarks:
- **Pupils:** (462, 530) and (567, 529).
- **Closed lips:** x 472–560, y 622–656; mouth corners at (472, 629) and (560, 627).
- **Chin:** y 700.

The checker allows a few pixels of shift, which the builder re-aligns, but it flags changes outside the edit area.

## The files, in order

Start every prompt with this paragraph, then add the file's own ending:

> Edit this exact image of Nova. Change ONLY [the eyes / the mouth / the eyebrows] as described below, inside the area around them. Keep everything else pixel-identical: the same 1024×1536 canvas and framing, the same face shape, skin, eye colour, lip shape and colour, hair, headphones, jacket, pendant, lighting and transparent background. Do not redraw, restyle, move, resize or crop anything else. She must remain exactly the same person.

| # | File | Area | Prompt ending |
|---|---|---|---|
| 1 | `nova_eyes_closed.png` | Eyes | "Both eyes gently closed as in a natural, relaxed blink. The upper eyelids come down smoothly with the same skin tone; her own lashes rest along the closed lid line, curving slightly downward. No squint, no creases, no make-up change. Eyebrows exactly unchanged." |
| 2 | `nova_mouth_A.png` | Mouth | "Her mouth open as when saying 'ah' in calm conversation (not shouting): the jaw lowered a little, the lower lip about 18–22 px below its current position, the lower edge of the upper front teeth just visible, the tongue resting low and soft pink, the inside of the mouth a warm dark red (never black). Same lip shape, colour and width." |
| 3 | `nova_mouth_O.png` | Mouth | "Lips softly rounded as when saying 'oh': a small, round opening about 60 % of the mouth's current width, a hint of tongue, the inside warm dark red; no teeth, or only a hint of the upper teeth." |
| 4 | `nova_mouth_E.png` | Mouth | "Lips gently spread as when saying 'ee': a narrow opening across the mouth with the upper and lower front teeth slightly visible and nearly together. Natural, not a grin; the mouth corners stay at the same height." |
| 5 | `nova_mouth_FV.png` | Mouth | "As when saying 'f': the upper front teeth resting lightly on the lower lip, the lower lip slightly tucked; lips otherwise relaxed." |
| 6 | `nova_mouth_smile_open.png` | Mouth (cheeks may lift very slightly) | "A warm, open, happy smile, as when laughing gently: the upper teeth visible, the mouth corners raised, the lips the same colour. The eyes stay exactly as they are." |
| 7 | `nova_eyes_wide.png` | Eyes + brows | "Pleasant surprise: both eyes opened a little wider so the full round violet iris shows, with a little white above it; both eyebrows raised evenly. Same eye colour, lashes and make-up. The mouth stays exactly unchanged." |
| 8 | `nova_concerned.png` | Brows + mouth | "A gentle, caring concerned expression: the inner ends of both eyebrows raised slightly and drawn a little together; the lips closed and relaxed with the corners a touch lower. Kind and warm, not sad or angry. The eyes themselves stay unchanged." |

You can send the files one at a time. Files 1–2 are enough for me to start integrating; files 3–8 add the remaining mouth shapes and expressions.

## What I do with each delivery

1. **Check:** run `kit_check.py --profile nova`, which reports the canvas, transparency, any shift, and any change outside the edit area. Any failure is reported with the exact reason, and only that file needs redoing.
2. **Build:** `kit_build.py` with the profile's crop. It aligns each edit to the master, matches its colour at the edges and turns it into a layer (real closing lids, mouth shapes and expressions).
3. **Review:** I check the rendered expressions at full size and at companion size.
4. **Videos:** after files 1–8, I send the diagnostic video and the real desktop-window video for your review, before you start the body kit.

## Reasons a file would be sent back

- Nova looks like a different person: face shape, eye shape or colour, lip shape, nose or skin texture has changed.
- Hair, headphones, jacket, pendant or lighting has changed.
- The image has been cropped, zoomed or moved by more than a few pixels.
- The mouth interior is solid black, teeth appear on a closed-mouth file, or the teeth look artificial.
- The expression is exaggerated (a grin instead of 'ee', shouting instead of 'ah', a squint instead of a blink).
