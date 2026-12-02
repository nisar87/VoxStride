# Rehan — face and body asset requests (N2/N3)

Base image: `art/characters/rehan/master/rehan_master_neutral.png` (SHA-256 `d351d5f79a019bab8245670dc1713b41ac4600d9e3499fa0c1ec1194fba58522`), status **received_candidate**. Send these only after the owner approves this master; if the master changes, these coordinates must be re-measured.

## Rules for every file

- Same 1024×1536 transparent canvas, same framing and pixel positions as the master. Do not crop, rescale, recentre or re-render the whole image.
- Face edits (N2): edit the master itself (in-painting / localized edit), change pixels **only inside the stated rectangle**, keep the alpha channel identical and every pixel outside the rectangle identical (max difference 2/255). This is the same method as Nova's accepted eyes-closed file.
- Body poses (N3): the silhouette may change only inside the stated region; no cut-off or hazy outline; face, hair and headphones unchanged.
- Keep the identity exactly: dark wavy hair, short stubble beard, burgundy band-collar jacket with silver trim and pocket square, burgundy/silver headphones.
- Include a provenance record (tool, model, date, prompt, manual edits) in the delivery ZIP.

## Measured landmarks (pixels of the 1024×1536 master, viewer's left/right)

- Pupils: L [464.4, 363.1], R [572.4, 361.4]; eye boxes L [440, 355, 492, 375], R [545, 355, 597, 375]
- Brows: L [425, 330, 497, 345], R [537, 327, 612, 342]
- Mouth corners [[474, 476], [569, 474]]; closed lips [474, 466, 569, 496]; lip seam y 479; chin y 557
- Runtime crop [0, 62, 1024, 1368] (eye line aligned with Nova)

## Files (13)

| File | Stage | Edit area (pixels) | What to draw |
|---|---|---|---|
| rehan_eyes_closed.png | N2 face | x 424–615, y 318–388 | both eyes gently closed, relaxed lids and lashes along the lower lid line; brows unchanged |
| rehan_mouth_A.png | N2 face | x 456–587, y 450–557 | open 'ah': jaw dropped ~21 px, upper teeth edge visible, dark mouth interior, lip corners stay near x 474 / 569 |
| rehan_mouth_O.png | N2 face | x 456–587, y 450–557 | rounded 'oh': lips pushed forward into an oval about 52 px wide, small dark opening |
| rehan_mouth_E.png | N2 face | x 456–587, y 450–557 | spread 'ee': corners pulled slightly wider, teeth lightly visible, small opening |
| rehan_mouth_FV.png | N2 face | x 456–587, y 450–557 | upper teeth resting on the lower lip |
| rehan_mouth_smile_open.png | N2 face | x 446–597, y 446–557 | open happy smile, upper teeth visible, natural cheek lift inside the area |
| rehan_eyes_wide.png | N2 face | x 420–617, y 309–391 | eyes slightly wider, brows raised (surprise) |
| rehan_concerned.png | N2 face | x 420–617, y 311–500 | worried brows (inner ends up), soft closed mouth |
| rehan_arms_removed.png | N3 body-layer | x 0–1024, y 768–1536 | torso with both arms removed and the jacket completed underneath; nothing added outside the current silhouette |
| rehan_hair_back.png | N3 separate layer | whole canvas | only the hair behind the head and shoulders, on transparency (Ayaan/Kai/Rehan: short hair — may be nearly empty; state so if nothing is behind) |
| rehan_wave.png | N3 body-pose | x 512–1024, y 230–1536 | viewer's-right hand raised beside the head, waving, palm out; hand must not cover the face |
| rehan_thumbs_up.png | N3 body-pose | x 512–1024, y 614–1536 | viewer's-right hand thumbs-up at chest height |
| rehan_talk_hand.png | N3 body-pose | x 512–1024, y 691–1536 | viewer's-right hand open palm in front of the chest, explaining gesture |

Note: Rehan's broad shoulders put 5.2% of the figure in the outer 10% side margins. Keep raised hands inside x 900 so gestures are not cut by the window edge.
