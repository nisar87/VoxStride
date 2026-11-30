# Nova face kit — provenance

Every file is the full 1024 × 1536 canvas. Outside its permitted edit area, each one is pixel-identical to the approved master (`../master/nova_master_neutral.png`, SHA-256 `95b57618…b851c`). Checksums are in `SHA256SUMS.txt`.

| File | Status | Origin |
|---|---|---|
| `nova_eyes_closed.png` | Owner-approved N2 asset | Supplied by the owner on 2026-11-30 (`Nova_N2_Blink_Candidate.zip`). Composited onto the master within x 415–504 and 530–618, y 506–555. Same licence and origin as the master: see `../master/nova_provenance.txt`. |
| `nova_mouth_A.png`, `nova_mouth_O.png`, `nova_mouth_E.png`, `nova_mouth_FV.png`, `nova_mouth_smile_open.png` | **Development assets.** Owner-supplied batch 2026-11-30, replacing the procedural candidates (which stay recoverable in git history, commit `b1b70e1`). Not yet final production art: see the per-file review in `docs/VoxStride_Character_Production_Benchmark.md`. | Owner's localized composites from one ChatGPT image-generation source sheet onto the checksum-verified master, inside x 450–582, y 606–700. Alpha and every pixel outside that area are unchanged (verified). Full owner record: `nova_provenance_owner.txt`. |

A further replacement for any mouth shape can be dropped in under the same file name. `kit_check.py` and `kit_build.py` treat it exactly the same way.
