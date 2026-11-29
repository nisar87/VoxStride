---
name: lookdev-review
description: Fair visual comparison and independent critique of character renders (fixed cameras/lights, contact sheets, reviewer protocol and rubric). Use after every substantive art change and before claiming any improvement.
---

# Look-dev and review

- Shots (`lookdev.SHOTS`): face-front, face-34, face-side, bust-front, bust-34, back-34, body-front, body-34. Cameras orbit a pivot behind the eyes, so geometry changes don't move the framing.
- Lights: warm key from front-left, light fill, two lavender rims, a top light; AgX −1.3 EV. Change them only on purpose and say so, because comparisons across a lighting change are not fair.
- Full-body shots use `relaxed_pose` (arms down); the rest pose stays the A-pose.
- Sheets: `sheet.compose([(label, [(caption, path), ...]), ...], out)`, with identical shots per row.

## Independent review protocol
Spawn the `visual-reviewer` agent (or a general agent with its prompt) with **only** the image paths and the reference paths. Never pass your own assessment. Rubric (0–10, one decimal): facial quality, originality (stock-model look?), hair, clothing and accessories, materials and lighting, expressions, overall cinematic appeal. Also ask for the eight most damaging problems with concrete corrections, three things to keep, and a blunt pass/fail. Record the scores per version in `docs/VoxStride_Artistic_Excellence.md`.

Treat the reviewer as a critic, not ground truth: check each claim against the image. Example: v11's review said there was no collar or pendant when they existed but were hidden, which is itself a finding (not readable).
