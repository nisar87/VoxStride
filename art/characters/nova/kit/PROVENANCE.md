# Nova face kit — provenance

Every file is the full 1024 × 1536 canvas. Outside its permitted edit area, each one is pixel-identical to the approved master (`../master/nova_master_neutral.png`, SHA-256 `95b57618…b851c`). Checksums are in `SHA256SUMS.txt`.

| File | Status | Origin |
|---|---|---|
| `nova_eyes_closed.png` | Owner-approved N2 asset | Supplied by the owner on 2026-11-30 (`Nova_N2_Blink_Candidate.zip`). Composited onto the master within x 415–504 and 530–618, y 506–555. Same licence and origin as the master: see `../master/nova_provenance.txt`. |
| `nova_mouth_A.png`, `nova_mouth_O.png`, `nova_mouth_E.png`, `nova_mouth_FV.png`, `nova_mouth_smile_open.png` | **Review candidates.** Not owner-approved. | Made on 2026-11-30 by `tools/AvatarArt/mouth_shapes.py`, which is deterministic and has no generative model, network or paid service. Nova's own lips from the master are warped open. Only the newly visible interior is painted procedurally: cavity, teeth and tongue. The result is composited inside the mouth area, x 450–582, y 606–700 (smile_open: x 440–592, y 600–700). Derived only from the master, so the master's licence applies. Regenerate with `python3 -I tools/AvatarArt/mouth_shapes.py art/characters/nova/master/nova_master_neutral.png art/characters/nova/landmarks.json <out>`; output bytes matched the committed files with numpy 2.5.3, OpenCV 5.0.0 and Pillow 12.3.0. |

An artist-made or owner-approved replacement for any mouth shape can be dropped in under the same file name. `kit_check.py` and `kit_build.py` treat it exactly the same way.
