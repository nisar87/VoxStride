# Premium five-character masters — intake report (2026-11-30)

Delivery: `VoxStride_Premium_Five_Character_Masters.zip` (Zara, Ayaan, Kai, Sage, Rehan). Status of all five: **received_candidate** — not approved, hashes not frozen. Nova's approved master (`95b57618…b851c`) and production-candidate branch are unchanged.

## 1. Master validation (master-only)

| Character | SHA-256 (matches delivery manifest) | `charkit check` | Notes |
|---|---|---|---|
| Zara | `9c5368ae…0de09` | OK | Bun reaches y=118; runtime crop raised so it is not cut |
| Ayaan | `f0ea9607…0730a` | OK | Clear lenses, eyes fully readable |
| Kai | `bf509871…0730a` | OK | |
| Sage | `8c3173f6…66857` | OK | |
| Rehan | `d351d5f7…8522` | CHECK | 5.2% of the figure in the outer 10% side margins (broad shoulders). Not a defect for idle; raised-hand poses must stay inside x≈900 |

Full hashes: `art/characters/<id>/master/SHA256SUMS.txt`. Alpha max is 254 in all five (as the delivery notes); the originals are stored unmodified. Provenance: `art/characters/<id>/master/<id>_provenance.md` (generation tool ChatGPT image generation; exact prompt and model not recorded by the owner — this licensing gap stays open until filled in).

## 2. Measured landmarks

Measured on 2× magnified grids per face, then refined numerically (pupil = darkest-pixel centroid in a small window; lips = redness profile; Rehan's lips by eye because the beard defeats the redness profile). Visual and numeric pupils agree within 2 px. Files: `art/characters/<id>/landmarks.json`; overlay check sheet in the review pack.

| | Nova (ref) | Zara | Ayaan | Kai | Sage | Rehan |
|---|---|---|---|---|---|---|
| Inter-pupil distance (px) | 104 | 107 | 101 | 102 | 106 | 108 |
| Eye line y | 530 | 468 | 487 | 471 | 462 | 362 |
| Eye-to-chin (px) | 170 | 172 | 179 | 166 | 180 | 195 (beard) |
| Runtime crop | 0,230,1024,1536 | 0,108,1024,1414 | 0,187,1024,1493 | 0,171,1024,1477 | 0,162,1024,1468 | 0,62,1024,1368 |

Head sizes are within ±4% of Nova, so every character uses Nova's 1024×1306 crop size, shifted vertically so the eye line lands where Nova's does. Result: same head size and eye height in the window for all six (Zara is 60 px lower in source pixels — about 29 px at 640-high — so her bun is not cut). No engine change was needed.

`shoulder_y` (chin + 120) and the hand boxes are estimates, marked as such in the landmark files; they only matter for body poses and will be re-measured from the body kit.

Profiles updated: `tools/AvatarArt/characters/<id>.json` — guides, runtime crop, every face edit rectangle computed from that character's own landmarks (not Nova's), `status: received_candidate`.

## 3. Previews built with the existing pipeline

`charkit batch` (no `--install`, nothing written to the app) on each master alone: build → fidelity → animation QA (ArtisticQa, female and male synthetic voices) → recordings (companion 640, enlarged 960, face close-up, magnified mouth, diagnostics) → review ZIP.

**Important — what these previews do and do not show.** With only the neutral master there is no mouth, blink or expression artwork, so the face does not visibly change while speaking: these are *presentation previews* (framing, idle motion, breathing, head movement, gestures timing, light/dark backgrounds), not speech previews. The ArtisticQa 8/8 passes confirm the animator's timing with these packages; they do **not** confirm visible lip-sync. No procedural mouths were substituted. Speech quality can only be judged after each character's N2 face kit arrives.

Six-character lineup (same height, eye line aligned) on light and dark backgrounds at 640 and 960: in the review pack.

## 4. Deviations from the older specifications

The new candidates take precedence if approved. Differences from `docs/characters/<id>_master_spec.md`:

| Character | Older spec | New candidate |
|---|---|---|
| Zara | coral-rose blouse with puffed shoulders, gold charm | rose-pink tailored jacket over a pink top, rose-pink crystal pendant; hair, freckles, rose headphones and V emblem match |
| Ayaan | teal knit cardigan with gold piping over a white tee | teal tailored tech jacket with silver piping, white collar; glasses (clear lenses) and headphones match; stubble very light |
| Kai | green hoodie with lime trim; mint-and-teal headphones | green hoodie with lime trim (matches); headphones are dark gunmetal with a teal glow ring |
| Sage | long straight silver hair; small silver earpiece on one ear; navy long coat | long **wavy** silver-white hair; **over-ear purple headphones** instead of the earpiece; navy coat with lavender piping; adds purple crystal earrings and pendant; appears about 35–45 (matches owner decision) |
| Rehan | burgundy kurta with gold trim; short full beard; champagne-gold headphones | burgundy band-collar tailored jacket with silver/cream trim and pocket square; **short stubble beard** rather than full; silver-and-burgundy headphones |

Shared change: every new master wears a tailored jacket (Kai excepted), giving the roster a more uniform "premium" look than the older, more varied outfits. All five carry a subtle V emblem on the headphones.

## 5. Owner decision requested (one decision for all five)

For each character: **Approve** / **Approve with changes** / **Reject**. On approval I will freeze the hashes, mark the master `approved` in the profile and tracker, and the asset requests below become final. Specific points to confirm:

1. Sage's over-ear headphones replace the single earpiece (affects the voice-character identity card and the older spec).
2. Rehan's short stubble instead of a short full beard.
3. Tailored jackets replace Zara's blouse, Ayaan's cardigan and Rehan's kurta.
4. Rehan's broad shoulders reach the side margins — acceptable, or regenerate slightly narrower?
5. Provenance: please add the exact prompt and model for each image (licensing record).

## 6. Asset requests

One file per character with exact pixel edit areas from that character's own landmarks: `docs/characters/premium_2026-11-30/<id>_asset_requests.md` (13 files each: 8 face edits, 5 body files). Tracker: `docs/characters/asset_tracker.csv` (84 rows; five masters `received_candidate`, all kit files `missing` with the request reference).

Order after approval (unchanged owner decision): finish Nova (corrected mouths, eyes_wide, concerned, body kit) → validate the full pipeline with Zara's kit → the other four.
