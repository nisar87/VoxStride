# VoxStride — Character Production Benchmark (Nova, Artistic 2.5D)

Living record of the autonomous production run that began on 2026-11-30. Nova is the provisional benchmark: every later character uses the same profile, kit, check, build, QA and review steps, and is measured against Nova.

**Status labels:**
- **Completed and verified:** done, with evidence from a measurement or an independent review.
- **Implemented, awaiting visual verification:** built, but not yet seen by the owner.
- **Review candidate:** usable for review, not approved for shipping.
- **Partial**
- **Blocked:** the precise blocker is stated.
- **Not started**

## Owner decisions (2026-11-30, 17:47 PKT)

- Preserve the verified implementation. Engine work happens only if real production art exposes a significant defect.
- Nova's remaining face and body art and the five character masters are being prepared in parallel.
- **Review priority:** judge natural appearance at normal and moderately enlarged companion sizes. Magnified views are used only to locate a problem that is visible at those sizes, not to chase imperfections that show only at extreme magnification.
- **Provenance is kept for every batch**, even though those records are not image-processed. `charkit batch` stores the delivery's own records (.txt .md .json .pdf .csv .rtf .docx) and a `BATCH_MANIFEST.json`, with delivery and per-file SHA-256, date, check, fidelity and QA results, under `art/characters/<id>/provenance/<date>_<delivery>/`. Nova's three deliveries so far (N1 master, N2 blink, mouth batch 1) are on file.
- **Order of work:**
  1. When Nova's body kit arrives: full integration and verification.
  2. Validate the pipeline with Zara.
  3. Then the remaining characters.

## Owner decision (2026-11-30, 08:15 PKT)

- The current verified implementation is preserved.
- The mouth shapes are **accepted as temporary development assets, not final production artwork**.
- The owner will deliver improved face and body artwork in batches, made with the same localized compositing method as the closed-eye asset.
- **No further engine development** unless the new art exposes a genuine technical defect.
- When each batch arrives: run `kit_check`, then build, QA and independent review, then produce the complete animation recordings for the owner.
- Priority: complete Nova efficiently, without extending the character phase.

Branch: `feature/cinematic`. The production-candidate branch `production-candidate/nova-engine-2026-11-30` (`12e9dad`) is untouched. No release was made.

## Batch 1: owner mouth replacement (2026-11-30, `Nova_N2_Mouth_Replacement_Batch.zip`)

**Delivery check:** completed and verified.
- All five files are 1024 × 1536 RGBA with alpha identical to the master.
- 0 pixels changed outside x 450–582, y 606–700.
- No step at the edge of the area beyond the master's own.
- `kit_check`: all OK.
- The build recognises them as exact composites: no shift, no colour gain.

**Integration defects found and fixed.** These are art-pipeline changes in `kit_build.py`; the engine is unchanged.

| Defect | Cause | Fix | Result |
|---|---|---|---|
| Rendered mouths differed from the delivered art by up to 82/255 | A fixed oval mask blended the art with the master and dropped changes near the corners of the area | For exact composites, the layer is the artist's own changed pixels, grown 3 px with a soft edge | Render equals the art: max 3/255 in all five (at mouthOpen 1, jaw 0) |
| A second jaw line, a dark smear at the jaw and a crease above the lip at partial openings | The squash that closes a painted shape pulled the whole layer, including the chin the art had redrawn, toward the mouth centre | The squash compresses only the lower lip towards the closed-lip seam. The upper lip, philtrum and chin skin stay where they are. | Clean at 15–40 % opening, at companion size and magnified |
| The jaw line differed between shapes (art changes of 54–96/255 at y 680–699), so it would jump on every swap | Each generated tile carried its own chin | Below each column's lower lip (+5 px, 5 px fade), the face layer's chin always shows | Chin and jaw line identical in every shape (independent review confirms) |

**Verification on the new package:**
- `ArtisticQa`, both synthetic voices: **8/8 pass**.
  - Speech onset 0 ms.
  - Pauses: 0 open frames.
  - Interruption: mouth closed 67 ms after the cut. The frame log shows it fully closed two frames after the cut, with no reopening.
  - Shape accuracy 88.0 % / 97.1 %.
  - Flicker 0.24 / 0.31 per second.
  - 0 frames with a half-transparent mouth.
- Local harness: 577 passed.
- `charkit selftest` and the body-pipeline test: passed.

**Independent review (batch 1):**
- **At companion size:** "acceptable with minor art fixes".
- **Magnified:** "not acceptable as delivered". Integration is consistent: chin, no ghosting, interruption. The remaining points are in the art files:

| File | Visual problem |
|---|---|
| `nova_mouth_E.png` | The teeth read as a grid with dark seams between them (braces or grimace). At companion size it looks like gritted teeth. Needs a continuous upper row with soft gaps, and less tooth showing. |
| `nova_mouth_FV.png` | The upper teeth don't rest on a tucked lower lip, so it reads as a slightly open E. Needs the upper incisors on a rolled-in lower lip. |
| `nova_mouth_smile_open.png` | Black, aliased mouth corners and stair-stepped tooth tops. The corner shape differs from the master's smile. |
| `nova_mouth_A.png` | Aliased edge between the upper teeth and the cavity (worst at the viewer's left corner). The tongue is a flat slab. Lips slightly redder and glossier than the master. |
| `nova_mouth_O.png` | Lips much fuller and glossier than the master's (reads as a pout). Jagged inner edge of the opening. (**Correction, 16:30:** the dark diagonal mark to the viewer's left of O, first reported as an art defect, was a seam from my chin cut, not your art. It is fixed; see the next section.) |

| `nova_mouth_smile_open.png` (also A and O, less) | The jaw shadow at the viewer's right of the chin (x 560–580, y 684–695) is darker than the master's. At companion size it shows as a faint short line under the cheek when the shape is on. |

Optional: dedicated half-open art for A and O would read better than the squashed transition states.

### Batch 1 follow-up (2026-11-30, afternoon)

**Chin integration refined.** `kit_build.py` only; the engine is unchanged.
- The first chin cut followed each column's lower lip. That proved unreliable: Nova's skin just below the lip is as red as the lip. Beside the lips it also rose to the corners and pasted the master's cheek next to the painted lips, which caused the diagonal mark on O.
- The cut is now a flat line just below the lowest lower lip (mouth box bottom + 8 px, 6 px fade). Below the lips, the jaw sides also come from the master.
- The closing squash is limited to the lip width, so the jaw sides never move.
- Result: the render equals the art (max 3.5/255) for lips, teeth and cheeks in all five shapes. The chin and jaw line come from the master in every shape.

**Validation rules by asset type** (`kit_check.py`; per-file kind from the profile, overridable with `"kind"`; tests in `test_kit_check.py`):

| Kind | Applies to | Rules |
|---|---|---|
| face | N2: eyes, mouths, expressions | Transparency identical to the master everywhere. Every pixel outside the edit area unchanged (an "exact composite"). The area must change. |
| body-pose | wave, thumbs_up, talk_hand | Silhouette and colour may change inside the gesture area. Outside it, colour and transparency unchanged. The new outline must not touch the canvas edge (a cut-off hand) or be hazy. |
| body-layer | arms_removed | Inside the area, pixels may be repainted or become transparent, never added where the master is transparent. Outside unchanged. |
| separate-layer | hair_back | Not compared with the master. Must be non-empty and the same canvas, with clean edges. |

The current Nova kit passes. The tests cover every rule, and each of them rejects the bad case.

**Batch processing:** `charkit.py batch <zip|folder> --profile <id> [--install]` (`tools/AvatarArt/batch.py`), for any character, using only the existing pipeline.
1. Unpacks the delivery safely: only files named in the profile's kit are used.
2. Assembles the kit from the repo master (checksum verified) and the current kit, with the new files on top.
3. Runs the per-kind check, and stops on problems.
4. Uses the measured landmarks, or a DRAFT for a new character mapped from Nova's onto its profile guides.
5. Builds the package.
6. Verifies that each face edit renders exactly as delivered.
7. Runs `ArtisticQa` for both voices.
8. Records companion size (640), enlarged companion (960), face close-up, magnified mouth and both diagnostics, plus shape sheets at companion scale and magnified.
9. Writes the review zip and summary.
10. With `--install`, copies the files into `art/characters/<id>/` and rebuilds the review package. It never commits.

Nova batch 1, end to end: 6 min 49 s. Five files checked, render equals the art, 8/8 QA for both voices, all recordings produced. The real-window recording comes from CI after the push.

**CI on batch 1** (run 46349357638, green; merged to `main` at `d22d96f`):
- Tests: 577 core, 5 persistence and 35 Windows integration, all passed.
- Idle per mode, 30 s each, WARP, no GPU:

| Mode | CPU | Working set | Private |
|---|---|---|---|
| Classic | 0.47 % | 129.8 MB | 46.3 MB |
| Premium | 0.43 % | 140.3 MB | 58.2 MB |
| Artistic, with Nova's real art | 3.31 % | 261.6 MB | 181.9 MB |
| Cinematic | 9.86 % | 238.0 MB | 148.7 MB |

- Default idle: 1.01 % CPU, 177.6 MB working set (limit 180 MB, unchanged).
- Startup: 291 ms.
- Artistic CPU was 2.17 % in the previous run. Single CI samples vary between runs.
- Real-window recording: the installed app speaking with the batch-1 mouths, 54.9 s.

**Status:**
- **Batch 1 mouths:** integrated and verified as development assets. **Not final production art** until the five file fixes above are made.
- **Integration and engine:** completed and verified.

## 1. Initial state (start of run, `main` = `c8ef6fa`)

- **Master:** `nova_master_neutral.png`, approved, unchanged. SHA-256 `95b57618…b851c`. Measured landmarks; runtime crop `[0, 230, 1024, 1536]`.
- **Face kit:** blink only (`nova_eyes_closed.png`, owner-supplied, integrated, verified).
- **Painted assets missing:** none of the 5 mouth shapes, eyes_wide or concerned.
- **Body kit (N3):** nothing.
- **Engine:** the full 2.5D runtime and QA tooling, 576 tests passing.
- **Environment:**
  - 2 CPUs, 7 GB RAM, no GPU.
  - Model hosts unreachable: huggingface.co, hf-mirror.com, civitai.com, download.pytorch.org (all no connection), and LaMa releases on GitHub (403).
  - PyPI is reachable.
  - The only image-generation service connected here (Figma) consumes paid credits, so it is excluded by the brief.

## 2. Requirements: completed and remaining

| Requirement | Status | Evidence |
|---|---|---|
| Mouth shapes A, O, E, FV, smile_open | **Owner batch 1 integrated and verified as development assets.** Five per-file art fixes listed above before final | §4, §7 |
| eyes_wide, concerned (painted) | **Blocked** (painted). Geometry covers them: **Implemented, awaiting visual verification** | §4 |
| Body kit: arms_removed, hair_back, wave, thumbs_up, talk_hand | **Blocked** | §4, §13 |
| Lip sync on the production art across speech conditions | **Completed and verified** on synthetic speech. Real voice **not started** (owner PC) | §8, §10 |
| No ghosting of mouth shapes | **Completed and verified**, engine fix plus regression test | §5 |
| Diagnostic, close-up and real-window desktop videos on the production art | **Completed** | §8, §9 |
| Independent visual review | **Completed**: 3 rounds on the mouths | §7 |
| Performance on production art | **Completed and verified** in CI. Owner PC **not started** | §9 |
| Licence and provenance of every asset and tool | **Completed** | §11 |
| Second-character pipeline validation | **Blocked** (no second master art). Scaffolding verified | §12 |
| Remaining characters (Ayaan, Zara, Kai, Sage, Rehan) | **Not started**, same blocker | §13 |

## 3. Approaches investigated for producing art without paid services

| Approach | Result |
|---|---|
| Local diffusion or inpainting (SD inpainting, LaMa, similar) | **Not possible here.** Weights are hosted on Hugging Face, Civitai or GitHub releases, which are all unreachable. There is no GPU, and CPU diffusion at 1024×1536 would be impractical even with weights. |
| Figma image generation | **Excluded**: consumes paid credits. |
| Purchase or commission | **Excluded** by the brief. |
| Warp the character's own lips plus a procedurally painted interior (`tools/AvatarArt/mouth_shapes.py`) | **Used for the mouths.** It keeps Nova's own pixels, colours and texture, and only paints the cavity, teeth and tongue. It is deterministic, reproducible and free. Its ceiling (from two independent reviews) is below a skilled artist's paint-over: see §7. |
| The same warp method for eyes_wide and concerned | **Not used.** The engine already produces these expressions geometrically from the master (browRaise, surprise, browConcern, confusion). A warped "painted" version would add nothing the geometry lacks. |
| Classical inpainting (OpenCV Telea or Navier-Stokes, PatchMatch-style) for `arms_removed` and `hair_back` | **Rejected.** Both need large invented regions: the jacket torso behind both forearms and hands, and hair behind the head. Classical inpainting fills these with smears and repeated texture. That is exactly the "inferior artificial-looking artwork" the brief forbids. |
| Hand-drawn gesture hands (wave, thumbs up, talk hand) by procedural drawing | **Rejected.** Anatomically correct hands matching the master's rendered style cannot be painted procedurally at acceptable quality. |

## 4. Assets produced and unavailable

| Asset | Status | Notes |
|---|---|---|
| `nova_master_neutral.png` | **Completed and verified** (owner-approved) | Bytes unchanged. Checksum verified. |
| `nova_eyes_closed.png` | **Completed and verified** (owner-approved) | Now committed under `art/characters/nova/kit/`, with provenance. |
| `nova_mouth_A`, `_O`, `_E`, `_FV`, `_smile_open` | **Review candidate** | Made by `mouth_shapes.py` (round 3). `kit_check` OK. Pixel-identical to the master outside the permitted mouth area. Committed with `PROVENANCE.md` and `SHA256SUMS.txt`. |
| `nova_eyes_wide`, `nova_concerned` | **Blocked** (painted versions) | Covered by engine geometry. A painted version needs an artist or a model; §3 gives the reason. |
| `nova_arms_removed`, `nova_hair_back` | **Blocked** | Needs content that is not in the master (occluded torso, back hair). There is no generative model or artist. |
| `nova_wave`, `nova_thumbs_up`, `nova_talk_hand` | **Blocked** | Needs new hand and arm art. Same blocker. |
| `art/characters/nova/build/nova_review.vxart` | **Review candidate** | The package built from the kit. Used by CI for the self-test, measurements and desktop recording. Never installed. |

## 5. Defects found and corrected

| Defect | Found by | Fix | Verified by |
|---|---|---|---|
| Round 1 mouths: an inked dark contour inside the lips, a flat ruled teeth band, black corner wedges, softer than the master, a weak E | Independent review 1 | Soft occlusion instead of contour lines. Individual tapered teeth with rounded edges, shaded under the lip. The opening fades into the lip-crease colour at the corners. Crispness restored after resampling. More spread on E. | Review 2 |
| Comparison sheet missing four shapes (a partial rerun overwrote it) | Review 1 | The sheet is only written for a complete set. | Review 2 confirmed all 6 panels |
| **Two lip outlines visible for 1–2 frames per shape change.** Painted shapes dissolved into each other over 50 ms. | Review 1 (production art). Measured: 89 of 1,647 QA frames had a half-transparent mouth. | **Engine:** `ArtisticFaceDriver.ShapeFade` 50 → 20 ms, which is under one frame at 30 fps. The opening itself stays continuous through `mouthOpen`/`jawOpen`. New test `Painted_mouth_shapes_never_show_two_outlines_at_30_fps`, proven to fail on the old value. | QA: 0 of 1,647 frames, both voices. Review 2: no dissolve ghosting. |
| E and FV too close to the closed mouth | Review 2 | E shows more teeth, with spread and a slight corner lift. FV tucks the lower lip under the upper teeth. | Review 3: E improved; FV still not readable (**open**). |
| Open frames crisper than closed frames | Review 2 | Sharpening reduced from 0.30 to 0.12. | Review 3: now slightly softer when open (**open**, minor). |
| Narrower O tried: pulled the smile lines into visible bumps | My inspection | Reverted to the round-2 O. | Sheet |

## 6. Acceptance checklist (Nova, Artistic 2.5D)

| # | Category | Status |
|---|---|---|
| 1 | Identity preserved (eyes, hair, jacket, headphones, pendant, proportions) | **Completed and verified.** Neutral render vs master: mean 0.215, p99 1.8, max 3.5 out of 255. |
| 2 | Master untouched | **Completed and verified.** SHA-256 matches. |
| 3 | Blink | **Completed and verified** (previous round). Baseline kept. |
| 4 | Speech mouth shapes | **Review candidate** |
| 5 | Lip-sync timing (onset, pauses, interruption) | **Completed and verified** (synthetic): onset 0 ms median; pauses 0 of 109 frames open; mouth closed 67 ms after a cut. |
| 6 | Lip-sync shape accuracy | **Completed and verified** (synthetic labels): 88.0 % female, 97.1 % male. |
| 7 | No ghosting | **Completed and verified:** 0 frames with a half-transparent mouth. |
| 8 | No flicker | **Completed and verified:** 0.24 and 0.31 short shape runs per second (limit 1). |
| 9 | Natural idle (blinks, gaze, breathing) | **Completed and verified:** 20.8 blinks a minute in the QA run. |
| 10 | Expressions (smile, concern, surprise, confusion) | **Implemented, awaiting visual verification.** Geometry only; painted variants are blocked. |
| 11 | Head motion smoothness | **Completed and verified:** largest change of head speed per frame 0.012 (limit 0.02). |
| 12 | Gestures fit the state | **Completed and verified** (logic): 8 gestures, none against the state rules. Visible arms are **Blocked** (body kit). |
| 13 | Arms, hands and hair as separate moving parts | **Blocked** (body kit) |
| 14 | Voice not blocked or delayed | **Completed and verified:** animation only reads analysed audio 40 ms ahead; no provider, network or model calls; voice code is unchanged in this run. |
| 15 | Performance within limits | **Completed and verified** in CI (WARP): Artistic 2.17 % CPU and 270 MB working set; all CI limits pass. The owner-PC GPU measurement is **Not started**. |
| 16 | Real-voice lip sync | **Not started.** Needs a local recording on the owner PC, kept private. |
| 17 | Licensing and provenance | **Completed** (§11) |

## 7. Visual reviews (independent: the reviewer saw only images and a rubric, never the method)

**Review 1** (round-1 mouths; the sheet was broken, so A, O, E and FV were judged from animation frames):
- Verdict: **not acceptable**.
- Main points:
  - inked inner outline;
  - flat teeth band;
  - corner wedges;
  - cross-fade double contours;
  - pops;
  - softness.

**Review 2** (round-2 mouths, complete sheet, new videos). Verdict: **acceptable as review candidate, clearly below production**. Scores (identity / anatomy / polish / readability):

| Shape | Scores |
|---|---|
| A | 4 / 2 / 2 / 4 |
| O | 3 / 2 / 2 / 2 |
| E | 4 / 3 / 3 / 2 |
| FV | 4 / 1 / 3 / 1 |
| smile_open | 4 / 3 / 3 / 3 |

Identity and the closed state are solid. The remaining points:
- The teeth read as one bar.
- The opening has a harder edge than the master's lips.
- O isn't pushed forward.
- The jaw and chin don't drop.
- Shape changes are cuts, with no in-betweens.

**Review 3** (round-3 mouths, a fresh reviewer). Verdict: **acceptable as review candidate, not production**.

| Shape | Scores |
|---|---|
| A | 4 / 3 / 3 / 4 |
| O | 3 / 2 / 2 / 4 |
| E | 4 / 3 / 3 / 3 |
| FV | 4 / 2 / 2 / 2 |
| smile_open | 4 / 3 / 3 / 3 |

What the reviewer reported:
- **Improved:** A and E. O now reads as "oh".
- **No visible patch edges** and no flicker.
- **Remaining:**
  - On O, the master's corner creases still run past the narrowed opening, so it shows a second pair of corners.
  - The teeth are still a flat strip.
  - FV still doesn't read as F/V.
  - smile_open is too close to E.
  - The open lips are slightly softer than the closed ones.
  - Width pops on E→O and O→closed cuts.

Iteration stopped here. Each remaining point needs anatomy that the master does not contain:
- skin painted over the corner creases;
- rolled-in lip tissue;
- separated teeth with gums;
- a cheek bulge.

Further warping cannot add these.

**Assessment.** This method has a ceiling. Teeth, lip roll (O, FV) and jaw drop need new anatomy that is not in the master. An artist's paint-over, or a local inpainting model if one becomes reachable, of the same five files would replace these candidates with no code change: same file names, same `kit_check`, same build.

On cuts versus in-betweens: one painted shape at a time is the deliberate design after the owner's earlier ghosting review. Real in-betweens would need more painted frames, for example half-open variants, which is an art request rather than an engine one.

## 8. Test results

- Local harness: **577 passed, 0 failed** (576 before, plus the new ghosting test).
- `charkit selftest` (synthetic pipeline): PASSED.
- `kit_check`: master, blink and the 5 mouths OK; 7 assets missing (blocked, see §4).
- `ArtisticQa` on `nova_review.vxart`: **8/8 checks pass** for the female and male synthetic voices. These cover:
  - rapid speech;
  - pauses;
  - laughter;
  - interruption and resumption;
  - quiet and loud segments (scenario from `qa_speech.py`).
- `LipSyncComparisonTests` across 7 conditions: new method 86–94 %, old 43–80 %.
- Videos (synthetic voice, local renders; not committed, because CLAUDE.md rules out committing audio):
  - female and male diagnostic, with channel bars;
  - clean full-figure;
  - face close-up.
- CI run 46341935811 (Windows, xUnit, installer, desktop recording): **green**; see §9.

## 9. Performance

The four measurement kinds are kept separate:

| Measurement | Status |
|---|---|
| (a) CI, Windows with WARP software rendering | Done (§9.1) |
| (b) Synthetic QA in Linux tools | Done: frame-gate and drawn/skipped counts in `metrics.json` |
| (c) Real-window desktop recording | Done in CI (§9.1) |
| (d) Physical GPU on the owner PC | **Not started** |

Package cost: 18,738 triangles, one 2048² atlas, 2.7 MB file.

### 9.1 CI on production art (run 46341935811, green)

This is the first CI run in which the companion self-test, the idle measurement and `--companion-demo` used `nova_review.vxart`; the evidence records `characterPackage: nova_review.vxart`. Conditions: Windows runner, no GPU (WARP software rendering), no microphone; 30 s idle per mode, companion visible.

| Mode | CPU avg | Working set | Private |
|---|---|---|---|
| Classic | 0.34 % | 130.3 MB | 47.4 MB |
| Premium | 0.40 % | 142.8 MB | 61.6 MB |
| **Artistic 2.5D, Nova production art** | **2.17 %** | **270.1 MB** | **189.1 MB** |
| Cinematic 3D | 6.32 % | 228.5 MB | 139.1 MB |

The earlier fixture-based run measured Artistic at 2.5 % CPU, 192.7 MB working set and 106.3 MB private, so the real art costs about +80 MB of memory. That comes from the 2048² atlas and its CPU-side copies plus 18.7 k triangles; the CPU cost is no higher. Default idle (no companion window): 0.68 % CPU, 177.6 MB working set, within the unchanged 180 MB limit.

- **Not weakened:** no performance limit was changed.
- **Follow-up (not done):** releasing the CPU copy of the atlas after upload is the likely memory saving. It is a candidate optimisation, to make only if the owner PC measurement shows that memory matters.

**Real-window desktop recording:** the installed app, driven by `--companion-demo`, recorded 1,373 frames over about 55 s at 480×640 with audio. Of these, 688 frames were drawn and 649 skipped by the frame gate, with a barge-in cut at 27.2 s. I decoded the video from the CI log and inspected sampled frames: Nova's production art speaks, blinks and shows captions in the real window. The physical-GPU and owner-PC measurements are still **Not started**.

## 10. Voice regression

- No voice, provider, wake-word, playback, interruption, approval or task code was changed in this run.
- The only runtime change is `ShapeFade`, an animation constant.
- Lip sync is driven from the analysis already done when audio is queued. There are no extra AI calls, and the processing is local.
- Interruption: mouth closed 67 ms after a cut (QA); the limit of 250 ms is asserted in CI.
- Real-voice regression on the owner PC: **Not started.**

## 11. Licensing and provenance

| Item | Licence / provenance |
|---|---|
| Nova master | Owner-generated (ChatGPT image generation). Owner-approved for VoxStride. See `art/characters/nova/master/nova_provenance.txt`. |
| Blink asset | Owner-supplied composite of the master; same origin. |
| Mouth candidates | Derived only from the master by project code (`mouth_shapes.py`, project licence). No third-party content. |
| `nova_review.vxart` | Built from the above by project code. |
| Tools | numpy (BSD), OpenCV (Apache-2.0), Pillow (MIT-CMU/HPND), moderngl (MIT), ffmpeg (LGPL/GPL build, dev-only, not shipped). |
| Models | None used. |
| Paid services | None. Figma generation was not used. |

## 12. Second-character pipeline validation

**Status: Blocked** on art. No master exists for Ayaan, Zara, Kai, Sage or Rehan. The only existing art is Premium-mode vector XAML in a different style. Producing a master needs image generation, which here is paid or unreachable, or the owner.

What is verified for reuse:
- Every tool is profile-driven (`characters/<id>.json`): `kit_check`, `kit_build`, `mouth_shapes`, `make_guide` and the QA tools.
- `charkit.py` now has a `mouths` command.
- The synthetic profile exercises the whole build path in `test_kit_pipeline.py` and `test_body_pipeline.py`.

The per-character procedure, with no new animation code and no recolouring of Nova:
1. Run `charkit new-profile <id>`.
2. Run `charkit guide`.
3. The owner delivers the master.
4. Run `charkit check`.
5. Measure the landmarks.
6. Run `charkit mouths`, which gives review candidates.
7. Make the blink edit.
8. Run `charkit build`.
9. Run `ArtisticQa` and `charkit qa`.
10. Get an independent review.

## 13. Progress on the remaining characters and blockers

| Item | Blocker | Unblocked by |
|---|---|---|
| Painted eyes_wide and concerned | Needs new eye and brow anatomy; no generative model or artist | The owner delivers the edits (spec: `docs/VoxStride_Nova_Face_Kit_Spec.md`), or a reachable local inpainting model |
| Body kit N3 (5 files) | Large occluded or new regions: torso behind the arms, back hair, three hand poses | Same |
| Production-grade mouths | Ceiling of the warp method (§7) | An artist paint-over of the 5 candidate files, same contract |
| Ayaan, Zara, Kai, Sage, Rehan | No master art | Owner masters, one per character, under the Nova asset contract |
| Real-voice and physical-GPU measurement | Needs the owner PC | Owner runs the documented local commands (§8 and the earlier report) |

## 14. Next steps

1. Wait for the owner's art batches. For each one: `kit_check`, build, `ArtisticQa`, independent review, and the full recordings (close-up, diagnostic, clean, real-window CI). Change the engine only for a genuine defect the art exposes.
2. Merge to `main` after CI is green (no release).
3. When body or eye art arrives: `kit_check` → build → QA → review, using the same pipeline.
4. Owner-PC session for the real-voice and GPU numbers.
