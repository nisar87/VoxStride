# Ayaan — face and body asset requests (N2/N3)

Base image: `art/characters/ayaan/master/ayaan_master_neutral.png` (SHA-256 `f0ea96074e5d7638de44991be19a78ba4306cd441a6e296371a09026ce5eab89`), status **received_candidate**. Send these only after the owner approves this master; if the master changes, these coordinates must be re-measured.

## Rules for every file

- Same 1024×1536 transparent canvas, same framing and pixel positions as the master. Do not crop, rescale, recentre or re-render the whole image.
- Face edits (N2): edit the master itself (in-painting / localized edit), change pixels **only inside the stated rectangle**, keep the alpha channel identical and every pixel outside the rectangle identical (max difference 2/255). This is the same method as Nova's accepted eyes-closed file.
- Body poses (N3): the silhouette may change only inside the stated region; no cut-off or hazy outline; face, hair and headphones unchanged.
- Keep the identity exactly: near-black hair, clear-lens thin silver glasses (frames must stay pixel-identical in every face edit), teal tailored jacket, silver/teal headphones.
- Include a provenance record (tool, model, date, prompt, manual edits) in the delivery ZIP.

## Measured landmarks (pixels of the 1024×1536 master, viewer's left/right)

- Pupils: L [466.8, 487.6], R [567.5, 486.8]; eye boxes L [442, 481, 490, 499], R [542, 481, 592, 499]
- Brows: L [425, 459, 495, 469], R [540, 459, 600, 468]
- Mouth corners [[478, 591], [565, 590]]; closed lips [478, 584, 565, 609]; lip seam y 595; chin y 666
- Runtime crop [0, 187, 1024, 1493] (eye line aligned with Nova)

## Files (13)

| File | Stage | Edit area (pixels) | What to draw |
|---|---|---|---|
| ayaan_eyes_closed.png | N2 face | x 426–610, y 450–512 | both eyes gently closed, relaxed lids and lashes along the lower lid line; brows unchanged |
| ayaan_mouth_A.png | N2 face | x 460–583, y 568–666 | open 'ah': jaw dropped ~20 px, upper teeth edge visible, dark mouth interior, lip corners stay near x 478 / 565 |
| ayaan_mouth_O.png | N2 face | x 460–583, y 568–666 | rounded 'oh': lips pushed forward into an oval about 48 px wide, small dark opening |
| ayaan_mouth_E.png | N2 face | x 460–583, y 568–666 | spread 'ee': corners pulled slightly wider, teeth lightly visible, small opening |
| ayaan_mouth_FV.png | N2 face | x 460–583, y 568–666 | upper teeth resting on the lower lip |
| ayaan_mouth_smile_open.png | N2 face | x 450–593, y 564–666 | open happy smile, upper teeth visible, natural cheek lift inside the area |
| ayaan_eyes_wide.png | N2 face | x 422–612, y 441–515 | eyes slightly wider, brows raised (surprise) |
| ayaan_concerned.png | N2 face | x 422–612, y 443–613 | worried brows (inner ends up), soft closed mouth |
| ayaan_arms_removed.png | N3 body-layer | x 0–1024, y 768–1536 | torso with both arms removed and the jacket completed underneath; nothing added outside the current silhouette |
| ayaan_hair_back.png | N3 separate layer | whole canvas | only the hair behind the head and shoulders, on transparency (Ayaan/Kai/Rehan: short hair — may be nearly empty; state so if nothing is behind) |
| ayaan_wave.png | N3 body-pose | x 512–1024, y 230–1536 | viewer's-right hand raised beside the head, waving, palm out; hand must not cover the face |
| ayaan_thumbs_up.png | N3 body-pose | x 512–1024, y 614–1536 | viewer's-right hand thumbs-up at chest height |
| ayaan_talk_hand.png | N3 body-pose | x 512–1024, y 691–1536 | viewer's-right hand open palm in front of the chest, explaining gesture |

Note: the glasses lie inside the eye edit areas. Edits must keep the frames and lenses pixel-identical; only the eyes behind the lenses change.
