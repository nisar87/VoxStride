# Zara — face and body asset requests (N2/N3)

Base image: `art/characters/zara/master/zara_master_neutral.png` (SHA-256 `9c5368aeed82b94857213f959a8a417dc725bb378be97ade25e5b5c6e570de09`), status **received_candidate**. Send these only after the owner approves this master; if the master changes, these coordinates must be re-measured.

## Rules for every file

- Same 1024×1536 transparent canvas, same framing and pixel positions as the master. Do not crop, rescale, recentre or re-render the whole image.
- Face edits (N2): edit the master itself (in-painting / localized edit), change pixels **only inside the stated rectangle**, keep the alpha channel identical and every pixel outside the rectangle identical (max difference 2/255). This is the same method as Nova's accepted eyes-closed file.
- Body poses (N3): the silhouette may change only inside the stated region; no cut-off or hazy outline; face, hair and headphones unchanged.
- Keep the identity exactly: copper-auburn bun, freckles, green eyes, rose-pink tailored jacket, rose-gold headphones.
- Include a provenance record (tool, model, date, prompt, manual edits) in the delivery ZIP.

## Measured landmarks (pixels of the 1024×1536 master, viewer's left/right)

- Pupils: L [463.1, 469.8], R [570.4, 466.5]; eye boxes L [440, 460, 487, 480], R [547, 459, 595, 480]
- Brows: L [435, 435, 497, 447], R [540, 430, 605, 442]
- Mouth corners [[475, 574], [566, 571]]; closed lips [475, 568, 566, 597]; lip seam y 578; chin y 640
- Runtime crop [0, 88, 1024, 1394] (raised 80 px from the eye-aligned position to keep the bun whole)

## Files (13)

| File | Stage | Edit area (pixels) | What to draw |
|---|---|---|---|
| zara_eyes_closed.png | N2 face | x 424–613, y 421–493 | both eyes gently closed, relaxed lids and lashes along the lower lid line; brows unchanged |
| zara_mouth_A.png | N2 face | x 457–584, y 552–640 | open 'ah': jaw dropped ~15 px, upper teeth edge visible, dark mouth interior, lip corners stay near x 475 / 566 |
| zara_mouth_O.png | N2 face | x 457–584, y 552–640 | rounded 'oh': lips pushed forward into an oval about 50 px wide, small dark opening |
| zara_mouth_E.png | N2 face | x 457–584, y 552–640 | spread 'ee': corners pulled slightly wider, teeth lightly visible, small opening |
| zara_mouth_FV.png | N2 face | x 457–584, y 552–640 | upper teeth resting on the lower lip |
| zara_mouth_smile_open.png | N2 face | x 447–594, y 548–640 | open happy smile, upper teeth visible, natural cheek lift inside the area |
| zara_eyes_wide.png | N2 face | x 420–615, y 412–496 | eyes slightly wider, brows raised (surprise) |
| zara_concerned.png | N2 face | x 420–615, y 414–601 | worried brows (inner ends up), soft closed mouth |
| zara_arms_removed.png | N3 body-layer | x 0–1024, y 768–1536 | torso with both arms removed and the jacket completed underneath; nothing added outside the current silhouette |
| zara_hair_back.png | N3 separate layer | whole canvas | only the hair behind the head and shoulders, on transparency |
| zara_wave.png | N3 body-pose | x 512–1024, y 230–1536 | viewer's-right hand raised beside the head, waving, palm out; hand must not cover the face |
| zara_thumbs_up.png | N3 body-pose | x 512–1024, y 614–1536 | viewer's-right hand thumbs-up at chest height |
| zara_talk_hand.png | N3 body-pose | x 512–1024, y 691–1536 | viewer's-right hand open palm in front of the chest, explaining gesture |
