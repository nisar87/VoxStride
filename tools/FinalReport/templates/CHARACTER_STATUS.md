# Character status

Sources read at render time: `tools/AvatarArt/characters/*.json` (profiles, owner decisions, approved hashes), the master
files under `art/characters/<id>/master/` (SHA-256 computed now), provenance files, and `docs/characters/asset_tracker.csv`.
No artwork was generated, changed or claimed final for this package.

## Nova master (preserved)

{{nova_master}}

## Interactive 3D: VoxStride Signature characters (current, release 0.16.7)

Eight owner-supplied VRM 1.0 characters ship in the installer and are chosen under Appearance (Interactive 3D): Nova Celestia,
Ayaan Vector, Kai Scout, Zara Kitty, Sage Oracle, Rehan Regent, Vela Prism (Signature collection 4.0, 3 December 2026) and
Scarlett Velvet (add-on 1.0, 4 December 2026, release 0.14.0). Files, SHA-256 checksums, triangle counts and licence terms are in
`art/characters3d/<name>/PROVENANCE.md` and `art/characters3d/signature/VOXSTRIDE_SIGNATURE_CHARACTER_TERMS.txt`. They are used
unchanged; they supersede the earlier prototype 3D Nova and the paused 3D effort described in
`docs/characters/CHARACTER_MODES_STATUS.md`. The illustrated characters below are the separate 2D/vector set.

## Roster

{{characters_table}}

## Asset tracker

{{asset_tracker}}

## Production gates C0–C7 (= N0–N7)

| Gate | Status | Note |
|---|---|---|
| C0 N0 Baseline | verified (CI) | fixture not shipped; artistic self-tests pass in CI ${ci.primary.run} |
| C1 N1 Masters | in progress | Nova, Zara, Sage approved; Ayaan, Kai candidates; Rehan replacement requested |
| C2 N2 Face kit | in progress | Nova closed eyes approved; Nova mouths are development assets needing correction; others not started |
| C3 N3 Face rig | implemented, unverified on final art | driver and lip sync unit-tested; synthetic accuracy in MEASUREMENTS.md |
| C4 N4 Body | blocked | body-kit art missing |
| C5 N5 Desktop/Studio | not started | needs a production rig |
| C6 N6 Performance | CI only | per-mode numbers in PERFORMANCE_REPORT.md; GPU on a real PC = OV-05 |
| C7 N7 Acceptance | not started | owner visual review (OV-06) |

## Provenance files on record

{{provenance_files}}

Licensing: all six masters are AI-generated; five have no recoverable prompt/model record (finding L-2 in
`docs/release/THIRD_PARTY_NOTICES.md`). Rights are an owner decision (checklist section J).
