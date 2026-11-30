# Premium five-character masters — intake report (2026-11-30)

Delivery: `VoxStride_Premium_Five_Character_Masters.zip` (Zara, Ayaan, Kai, Sage, Rehan). Status of all five: **received_candidate** — not approved, hashes not frozen. Nova's approved master (`95b57618…b851c`) and production-candidate branch are unchanged.

## 1. Master validation (master-only)

| Character | SHA-256 (matches delivery manifest) | `charkit check` | Notes |
|---|---|---|---|
| Zara | `9c5368ae…0de09` | OK | Bun reaches y=118; runtime crop raised 80 px so it keeps ~30 px of headroom |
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
| Runtime crop | 0,230,1024,1536 | 0,88,1024,1394 | 0,187,1024,1493 | 0,171,1024,1477 | 0,162,1024,1468 | 0,62,1024,1368 |

Head sizes are within ±4% of Nova, so every character uses Nova's 1024×1306 crop size, shifted vertically so the eye line lands where Nova's does. Result: same head size and eye height in the window for all six, except Zara, whose eye line sits 80 source px lower (about 39 px in a 640-high window) so her tall bun is not cut. No engine change was needed.

Overlay legend addition: the red boxes on the hand area of the thumbnails are the *estimated* hand positions (`hands_box_estimate`).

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

## 5. Independent visual review (separate reviewer, rubric 1–5)

| | Quality parity with Nova | Family consistency | Desktop presentation | Renderer fidelity | Landmarks | Verdict |
|---|---|---|---|---|---|---|
| Zara | 4 | 5 | 3 → fixed (crop raised) | 5 | 5 | ready for approval |
| Ayaan | 3 | 4 | 5 | 5 | 4 | ready **if** the photoreal face is accepted |
| Kai | 3 | 4 | 5 | 5 | 4 | ready **if** the photoreal face is accepted |
| Sage | 4 | 5 | 4 | 5 | 5 | ready for approval |
| Rehan | 3 | 2 | 2 | 4 | 5 | **needs regeneration** |

Findings:
- **Rehan framing (blocker):** his figure is drawn larger and higher than the others. With his eyes at the family's height his hands are almost entirely below the window, and his shoulders reach the side margins. No crop inside the 1024×1536 canvas can keep both the eye line and the hands, so this needs a regenerated master, not a workaround (request below).
- **Face style drift (should fix, owner decision):** Ayaan, Kai and Rehan have near-photographic faces (pores, realistic proportions), while Nova, Zara and Sage are stylised semi-realistic (larger luminous eyes, simplified skin). Side by side they read as two art sets.
- Minor: Zara's headphone V emblem is pink-on-pink and hard to read; Kai's chin sits right against the hood collar (mouth art must not touch it); Ayaan's glasses lie inside the eye edit area (blink and expression art must keep the frames and lenses exact); recordings at 640 are slightly softer than the masters (expected downscale).
- Renderer: frames 16 s apart show only the intended idle sway; no seams, tearing or colour shift.

## 6. Owner decision requested (one decision for all five)

For each character: **Approve** / **Approve with changes** / **Reject**. On approval I will freeze the hashes, mark the master `approved` in the profile and tracker, and the asset requests below become final. Specific points to confirm:

1. **Face style for the male characters:** accept Ayaan's and Kai's photoreal faces, or regenerate them with Nova-level stylisation (recommended for family consistency).
2. **Rehan:** regenerate (recommended) with Nova's framing; and decide whether to keep the band-collar sherwani as his identity piece. Note: the vertical frog-button closure reads as a cross at companion size; consider a different closure.
3. Sage's over-ear headphones replace the single earpiece (affects the older spec and identity card).
4. Rehan's short stubble instead of a short full beard.
5. Tailored jackets replace Zara's blouse and Ayaan's cardigan; Kai keeps a hoodie (a smaller departure).
6. Zara's tall bun: accept her eye line slightly lower than the others (current solution), or regenerate with the figure a little lower.
7. Provenance: please add the exact prompt and model for each image (licensing record).

### Regeneration request for Rehan (if chosen)

Keep his identity (face, hair, beard choice, burgundy outfit with cream collar and silver trim, burgundy/silver headphones with the V emblem). Change only the framing to match Nova's master exactly:
- 1024×1536 transparent canvas, same camera distance and pose as Nova.
- Eye line at y ≈ 530 (Nova: 530; currently 362); inter-pupil distance ≈ 104 px (currently 108, fine).
- Chin at y ≈ 700, shoulders at y ≈ 820, shoulder width ≈ 555 px (x ≈ 235–790; currently wider), both hands clasped in front at y ≈ 1340–1500 like Nova.
- Nothing within the outer 10 % side margins (x < 102 or x > 922) except hair.
- If stylisation is chosen (decision 1), match Nova's semi-realistic face rendering.

## 7. Asset requests

One file per character with exact pixel edit areas from that character's own landmarks: `docs/characters/premium_2026-11-30/<id>_asset_requests.md` (13 files each: 8 face edits, 5 body files). Ayaan's, Kai's and Rehan's requests apply only to the approved versions of their masters; if a master is regenerated its landmarks are re-measured and the request reissued. Tracker: `docs/characters/asset_tracker.csv` (84 rows; five masters `received_candidate`, all kit files `missing` with the request reference).

Order after approval (unchanged owner decision): finish Nova (corrected mouths, eyes_wide, concerned, body kit) → validate the full pipeline with Zara's kit → the other four.
