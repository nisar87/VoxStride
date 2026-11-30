# Sage — face and body asset requests (N2/N3)

Base image: `art/characters/sage/master/sage_master_neutral.png` (SHA-256 `8c3173f6228e9d635294e0f8d30fe9cd78bf92ae4eff2108ea90a5ebc2966857`), status **received_candidate**. Send these only after the owner approves this master; if the master changes, these coordinates must be re-measured.

## Rules for every file

- Same 1024×1536 transparent canvas, same framing and pixel positions as the master. Do not crop, rescale, recentre or re-render the whole image.
- Face edits (N2): edit the master itself (in-painting / localized edit), change pixels **only inside the stated rectangle**, keep the alpha channel identical and every pixel outside the rectangle identical (max difference 2/255). This is the same method as Nova's accepted eyes-closed file.
- Body poses (N3): the silhouette may change only inside the stated region; no cut-off or hazy outline; face, hair and headphones unchanged.
- Keep the identity exactly: long wavy silver-white hair, violet eyes, purple diamond earrings and pendant, navy coat with lavender piping, purple over-ear headphones.
- Include a provenance record (tool, model, date, prompt, manual edits) in the delivery ZIP.

## Measured landmarks (pixels of the 1024×1536 master, viewer's left/right)

- Pupils: L [467.2, 463.3], R [573.5, 461.7]; eye boxes L [440, 455, 495, 476], R [550, 454, 605, 476]
- Brows: L [437, 427, 502, 442], R [542, 420, 610, 437]
- Mouth corners [[483, 575], [569, 571]]; closed lips [483, 566, 569, 594]; lip seam y 577; chin y 642
- Runtime crop [0, 162, 1024, 1468] (eye line aligned with Nova)

## Files (13)

| File | Stage | Edit area (pixels) | What to draw |
|---|---|---|---|
| sage_eyes_closed.png | N2 face | x 424–623, y 411–489 | both eyes gently closed, relaxed lids and lashes along the lower lid line; brows unchanged |
| sage_mouth_A.png | N2 face | x 465–587, y 550–642 | open 'ah': jaw dropped ~17 px, upper teeth edge visible, dark mouth interior, lip corners stay near x 483 / 569 |
| sage_mouth_O.png | N2 face | x 465–587, y 550–642 | rounded 'oh': lips pushed forward into an oval about 47 px wide, small dark opening |
| sage_mouth_E.png | N2 face | x 465–587, y 550–642 | spread 'ee': corners pulled slightly wider, teeth lightly visible, small opening |
| sage_mouth_FV.png | N2 face | x 465–587, y 550–642 | upper teeth resting on the lower lip |
| sage_mouth_smile_open.png | N2 face | x 455–597, y 546–642 | open happy smile, upper teeth visible, natural cheek lift inside the area |
| sage_eyes_wide.png | N2 face | x 420–625, y 402–492 | eyes slightly wider, brows raised (surprise) |
| sage_concerned.png | N2 face | x 420–625, y 404–598 | worried brows (inner ends up), soft closed mouth |
| sage_arms_removed.png | N3 body-layer | x 0–1024, y 768–1536 | torso with both arms removed and the jacket completed underneath; nothing added outside the current silhouette |
| sage_hair_back.png | N3 separate layer | whole canvas | only the hair behind the head and shoulders, on transparency |
| sage_wave.png | N3 body-pose | x 512–1024, y 230–1536 | viewer's-right hand raised beside the head, waving, palm out; hand must not cover the face |
| sage_thumbs_up.png | N3 body-pose | x 512–1024, y 614–1536 | viewer's-right hand thumbs-up at chest height |
| sage_talk_hand.png | N3 body-pose | x 512–1024, y 691–1536 | viewer's-right hand open palm in front of the chest, explaining gesture |

Note: the earrings (around x 405–425 and 615–635, y 560–600) lie next to the mouth area — they must stay unchanged in every mouth edit.
