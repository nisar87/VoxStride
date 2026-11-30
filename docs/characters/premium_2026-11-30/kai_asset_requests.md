# Kai — face and body asset requests (N2/N3)

Base image: `art/characters/kai/master/kai_master_neutral.png` (SHA-256 `bf50987100dbb427a142cdcd8e8c6ecad8ac5167b8c33cfd03b662eadbb0730a`), status **received_candidate**. Send these only after the owner approves this master; if the master changes, these coordinates must be re-measured.

## Rules for every file

- Same 1024×1536 transparent canvas, same framing and pixel positions as the master. Do not crop, rescale, recentre or re-render the whole image.
- Face edits (N2): edit the master itself (in-painting / localized edit), change pixels **only inside the stated rectangle**, keep the alpha channel identical and every pixel outside the rectangle identical (max difference 2/255). This is the same method as Nova's accepted eyes-closed file.
- Body poses (N3): the silhouette may change only inside the stated region; no cut-off or hazy outline; face, hair and headphones unchanged.
- Keep the identity exactly: bright orange spiky hair, blue eyes, green hoodie with lime trim, dark headphones with teal glow ring.
- Include a provenance record (tool, model, date, prompt, manual edits) in the delivery ZIP.

## Measured landmarks (pixels of the 1024×1536 master, viewer's left/right)

- Pupils: L [465.3, 471.8], R [567.6, 470.0]; eye boxes L [442, 465, 490, 482], R [542, 465, 590, 482]
- Brows: L [430, 442, 497, 455], R [535, 442, 605, 454]
- Mouth corners [[478, 574], [562, 572]]; closed lips [478, 567, 562, 591]; lip seam y 575; chin y 637
- Runtime crop [0, 171, 1024, 1477] (eye line aligned with Nova)

## Files (13)

| File | Stage | Edit area (pixels) | What to draw |
|---|---|---|---|
| kai_eyes_closed.png | N2 face | x 426–608, y 433–495 | both eyes gently closed, relaxed lids and lashes along the lower lid line; brows unchanged |
| kai_mouth_A.png | N2 face | x 460–580, y 551–637 | open 'ah': jaw dropped ~16 px, upper teeth edge visible, dark mouth interior, lip corners stay near x 478 / 562 |
| kai_mouth_O.png | N2 face | x 460–580, y 551–637 | rounded 'oh': lips pushed forward into an oval about 46 px wide, small dark opening |
| kai_mouth_E.png | N2 face | x 460–580, y 551–637 | spread 'ee': corners pulled slightly wider, teeth lightly visible, small opening |
| kai_mouth_FV.png | N2 face | x 460–580, y 551–637 | upper teeth resting on the lower lip |
| kai_mouth_smile_open.png | N2 face | x 450–590, y 547–637 | open happy smile, upper teeth visible, natural cheek lift inside the area |
| kai_eyes_wide.png | N2 face | x 422–610, y 424–498 | eyes slightly wider, brows raised (surprise) |
| kai_concerned.png | N2 face | x 422–610, y 426–595 | worried brows (inner ends up), soft closed mouth |
| kai_arms_removed.png | N3 body-layer | x 0–1024, y 768–1536 | torso with both arms removed and the hoodie completed underneath; nothing added outside the current silhouette |
| kai_hair_back.png | N3 separate layer | whole canvas | only the hair behind the head and shoulders, on transparency (Ayaan/Kai/Rehan: short hair — may be nearly empty; state so if nothing is behind) |
| kai_wave.png | N3 body-pose | x 512–1024, y 230–1536 | viewer's-right hand raised beside the head, waving, palm out; hand must not cover the face |
| kai_thumbs_up.png | N3 body-pose | x 512–1024, y 614–1536 | viewer's-right hand thumbs-up at chest height |
| kai_talk_hand.png | N3 body-pose | x 512–1024, y 691–1536 | viewer's-right hand open palm in front of the chest, explaining gesture |
