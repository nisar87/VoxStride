# Import note (2026-12-03)

The owner's "VoxStride Premium 3D Character Production Pack" rev 2.0 (checked with `verify_pack.py` on the original
ZIP: 88 files, approved Nova unchanged) is the contract for the 3D programme D0–D7. Start with `READ_FIRST.md` and
`CLAUDE_START_HERE.md`.

To avoid duplicate art in Git, these pack files were **not** copied; the same images already live in the repository:

| Pack path | Repository copy |
|---|---|
| `reference/characters/<name>/<name>_master_neutral.png` (6 files) | `art/characters/<name>/master/<name>_master_neutral.png` (identical bytes) |
| `reference/previous_attempts/candidates-A-B-C.png` | `docs/images/artistic/candidates-A-B-C.png` (identical bytes) |
| `reference/previous_attempts/runtime-v17-states.png` | `docs/images/artistic/runtime-v17-states.png` (identical bytes) |
| `reference/concept_boards/*.png` (10 files) | `docs/design-references/cinematic/**/<same name>.jpg` (JPEG copies of the same boards) |

`verify_pack.py` therefore reports those files as missing when run inside the repository.

## Status at import

Not started: D0 (inventory against latest main) is the first step. Main at import: `11d20e4` (0.12.2).
