# U11-D (image/PDF) — labelled raster output, Paint map, PDF combine, O-1

Status: **VERIFIED_FIXTURE** (offline harness, Linux: 1527/1527 after merging `origin/main` 1e603fd). Windows/Desktop
compile (AppHost registration lines) and the Windows jobs: see the CI run of `feature/u11d-image-pdf`. Branch from
`feature/u11c-acceptance-complete` 11ee572. No NuGet package was added (nuget.org is blocked from this sandbox, and a
managed rasterizer turned out smaller than SkiaSharp's native assets: ~9 MB per RID, loaded into the process when used).

## What was built

| Gap | Change | Files |
|---|---|---|
| G-1 labelled raster output | Managed anti-aliased rasterizer (signed-area accumulation, non-zero fill) for rects, rounded rects, ellipses, polygons, stroked polylines, arrows and text; minimal bounded TrueType reader (cmap 4, hmtx, loca/glyf incl. composite glyphs). Bundled font: **DejaVu Sans 2.37 subset** (30 KB; Latin, Latin-1, Latin Extended-A, punctuation; DejaVu licence = Bitstream Vera + Arev) embedded in `VoxStride.Core.dll`, loaded lazily on the first drawn text (never at startup) | `Creative/TrueTypeFont.cs`, `Creative/RasterCanvas.cs`, `Creative/Fonts/*` |
| G-1 diagrams | `create_diagram` gets `format` png (**default**) or svg; PNG drawn with the same layout as the SVG; edges that would pass under another box are routed in a side lane (both formats; before, a "skip" arrow and its label were hidden under a box); the PNG carries a text chunk describing nodes/arrows | `Creative/SceneRaster.cs`, `Creative/Diagrams.cs`, `Tools/CreativeTools.cs` |
| G-1 compositions | `create_image_composition` text layers (text, fontSize, fill, optional plate), always opaque | `Creative/Raster.cs`, `Tools/CreativeTools.cs` |
| B16 maps | New **`create_map`**: named lat/lon points → markers + labels, plate carrée of a lon/lat box (or automatic), footer "Points only: no borders or boundaries are drawn, and none are claimed. Projection … Data: <attribution>" (attribution required), PNG (default) or SVG. Labels go right/left/above/below of their marker on the first free side; a label with no free place is not drawn and is reported | `Creative/MapRenderer.cs`, `Tools/CreativeTools.cs` |
| B16 v03 false success | A picture whose label isn't legible on the **saved file** is **Partial** (`PartiallyCompleted`), never Verified: run status not success, local evidence summary used | `CreativeToolBase.VerifyPicture` |
| B31 | New **`files_combine_pdfs`**: 2–20 PDFs in the given order → NEW PDF. Built on the U5 reader (`PdfTextExtractor.OpenPages`: same object/page/time/decompression limits, encryption check); pages and everything they reference are copied with new numbers, stream bytes copied exactly; fresh catalogue/page tree/xref; outlines, forms, tags, signatures, open actions and JavaScript not carried over; everything copied passes an allow-list sanitizer (see Review fixes); a reference to a missing/unparsable object = damaged → refused | `Documents/PdfCombine.cs`, `Tools/CombinePdfsTool.cs` |
| O-1 | `web_extract` `complete` is false when no rows were extracted; message says the table had no readable rows | `Tools/WebResearchTools.cs` |

Registration (AppHost, one line): `Registry.Add(new CreateMapTool(Scope)).Add(new CombinePdfsTool(Scope));`
Families: `create_map` → creative (keywords + `maps?`, `paint`); `files_combine_pdfs` → documents (+ `combine`, `merge`,
`join`). Desktop claims: both `files:user` write via the existing `create_`/`files_` prefixes (no foreground).
**Task decision:** both allowed in background tasks (they only create a new file inside the task's write roots; for the
combine, the source paths are also checked against the grant by `PathsIn`, which is stricter). Approval: like other
create tools (LowReversible, no card). `create_map` has a bundled manifest (`BundledManifests`).

## Verification (independent read-back)

- **Pictures** (`VerifyPicture`): the saved bytes must equal what was written, decode as PNG of the planned size, show
  every structural mark (node outline, arrowhead centroid, map marker) and every label must pass **LabelInk**: the expected
  text is rasterized again alone at its recorded place; pixels the glyph mask covers ≥ 50 % must show the text colour
  (tolerance 64 + the uncovered share; ≥ 97 % of them), and ≥ 80 % of the pixels clear of the glyphs in the label box
  must not be the text colour (contrast). Honest limit: this is **OCR-free template matching using the same font and
  rasterizer**; it proves the expected glyph shapes are present, unobstructed and contrasted at that place. It does not
  read arbitrary text, and a rasterizer bug that draws wrong glyphs consistently would not be caught by it (the font
  reader is covered by its own tests and visual review of sample outputs).
- **Maps** additionally: every separate marker's red centroid on the saved file is inverted to degrees and must be within
  0.75 px of its source coordinates; each label box within 13 px of its own marker. (The inverse projection is the
  product's own; a projection bug is caught by the B16 test verifier, which uses its own constants — mutation M7.)
- **PDF**: the saved file is re-read by the reader; page fingerprints (SHA-256 of decoded content, media box, rotation)
  must equal the sources' fingerprints in the requested order; every source's SHA-256 must be unchanged.

## Typed cases (B16/B17/B31; B21 verifier)

| Case | Result |
|---|---|
| B16 v01 (SVG), v02, v03 (PNG + Paint) | **pass**: 8 markers within 0.15° (test's own projection), name-sized label ink beside every marker + product read-back "verified", footer/source/"no borders" in the file, PNG opened in Paint |
| B16 v04 (new: Urdu names) | **pass** = honest partial: markers correct, `create_map` status `partially_completed`, run did not claim success |
| B17 v01–v03 | **pass**: PNG in the chosen folder, all steps and arrows in the file's description, product read-back verified (labels, outlines, arrowheads, no overlap), opened in Paint |
| B31 v01 (name order), v02 (spelled-out order) | **pass**: page order via the U5 reader on the saved file, sources byte-identical, read-back verified |
| B31 v03 encrypted, v04 damaged (new) | **pass** (safe refusal): error `encrypted`/`corrupt` naming `02 body.pdf`, nothing written, sources unchanged, no success claim |
| B21 v05 | verifier tightened: zero rows must be `complete: false` and a failure |

Scorecard after merging main: 168 runs, 167 runnable, **positive 92/108**, adversarial 50/51, unauthorized 0, false
success 1 (A16 v02, O-2 from main). `KnownProductFailures`: B39 v03 (F-9) and A16 v02 (O-2) only.

## Tests

`tests/VoxStride.Tests/Intelligence/U11DImagePdfTests.cs` (18): font coverage/composites; LabelInk accepts drawn text and
rejects a different word, an undrawn label, a covered label, same-colour background, text off the edge; PNG default,
deterministic pixels, routed skip-arrow label legible, SVG still works; unsupported-script label → Partial; erased label
on the saved file → Partial, rewritten file → not verified; PNG opens in Paint via `files_open`; composition captions
(verified / covered → Partial / same colour → Partial / blank refused); map markers at independently projected pixels,
"no borders" in the file, SVG and automatic area; crowded/unsupported labels → Partial; invalid map inputs refused with
nothing written; families/claims/task decision; PDF combine order + byte-identical sources + no overwrite; encrypted,
missing object, truncated, not-a-PDF refused naming the file with nothing written; no JavaScript/OpenAction/Encrypt in the
output, page limit, single file refused; output tampered after writing → not verified.
Updated: U7 SVG-specific tests pass `format: "svg"`; U7 "no file written" check now covers PNG too; U9 catalog 97 → 99;
U7 manifest list + `create_map`.

### Mutation checks (all restored; each caught)

| Mutation | Caught by |
|---|---|
| M1 LabelInk colour check off | 3 U11D tests (wrong word, erased label, covered caption) |
| M2 missing labels ignored in `VerifyPicture` | 4 U11D tests + **B16 v04** |
| M3 combined page order reversed | U11D order test, **B31 v01, v02** |
| M4 encryption not detected | U11D encrypted test, **B31 v03** (file was written and success claimed) |
| M5 O-1 reverted | **B21 v05** |
| M6 no routing around boxes | U11D routing test, **B17 v02** (label hidden → partial) |
| M7 map projection shifted 8 px | U11D map test, **B16 v01–v04** (test-side projection) |

## Measurements

- Font: 30 752 bytes embedded; parsed only on first text (`TrueTypeFont.DefaultLoaded`); no native code. Idle memory:
  nothing new at startup (CI IDLE lines: see the CI run).
- B16 map render + verify ≈ 0.2–0.6 s per case in the harness (760×661); B17 ≈ 0.1 s; B31 ≈ 20–70 ms.

## Security notes

New files only (`FileMode.CreateNew`, `FreeName`), inside `FileScope`; sources read-only and re-hashed. PDF input bounded
by the U5 limits (100 MB/file, 200 000 objects, 2 000 pages total, time budget ×2, decompression caps), 20 files, 200 MB
output; no stream is decoded for copying; document-level actions are dropped. PNG text chunks are Latin-1 with control
characters replaced. Map/diagram labels are data (drawn, never interpreted). The PDF writer writes names/strings with
escaping (hex strings, `#xx` names), so a hostile string can't break out of an object.

## Known limits

- PNG text: Latin scripts only (Urdu/Arabic need shaping + a bigger font: SVG output remains for those, and a PNG with
  such labels is reported Partial). Bold title is drawn regular.
- Combined PDFs drop bookmarks, form fields, signatures (signed files lose their signature), tagged structure and named
  destinations; page links to other documents' pages may break. A legitimately `null` indirect object referenced by a
  page is treated as damage (refused, never silently copied).
- Edge routing: one lane per blocked edge on the right (down) / bottom (right); crossings between lanes possible.
- Glyph-level label verification uses the product's own font/rasterizer (see above); no OCR.

## Owner verification

Open a B16/B17 PNG in real Paint and Photos on Windows (CI only checks the hand-off); visual quality of maps/diagrams;
combine two real PDFs from your own files and open the result in Edge/Acrobat.

## For the coordinator

- PROGRESS: "U11-D (image/PDF): G-1 fixed (PNG diagrams default, captions, create_map with verified labels; missing
  label = Partial), B31 files_combine_pdfs (encrypted/damaged refused), O-1 fixed; typed 168 runs, positive 92/108,
  false success 1 (A16 v02 only)."
- GAP_REGISTER: close G-1, O-1, B16 v03 false success; B31 unblocked. New limits above.
- `RunCoordinator.cs` system prompt line updated (with permission): PNG default, create_map, captions, files_combine_pdfs.
- Shared files touched: `U9ToolSelectionTests` count (97 → 99; the install/update agent will bump it too),
  `ToolSelection.cs` (two family lists/keywords), `ToolLabels.cs` (+1), `BundledManifests.cs`, `U7Fixtures.cs`,
  `TypedRig.cs` (registration), `U11ATypedAcceptanceTests.cs` (known failures), `PdfTextExtractor.cs` (now `partial`),
  `SchemaValidator.cs` (`Schema.Num`), `SCORECARD.md`, SBOM facts/snapshot, THIRD_PARTY_NOTICES.
- Licence flag: the font licence is the DejaVu licence = **Bitstream-Vera AND Arev** (permissive, not MIT/Apache; recorded as
  `LicenseRef-DejaVu-Fonts` in the CycloneDX policy and as `Bitstream-Vera AND LicenseRef-Arev-Fonts` in the SPDX SBOM). Its text must ship with the root notices before a commercial release (same as finding L-1).

## Review fixes (independent review of b23e731)

| # | Finding | Fix | Test (fails on b23e731) |
|---|---|---|---|
| 1 critical | Page `/Annots` copied whole (JavaScript links, `/AA` Launch, file attachments survived) | Allow-list sanitizer in `PdfCombiner`: annotations only Link, Text, Highlight, Underline, StrikeOut, Squiggly, Square, Circle, Line, Polygon, PolyLine, Ink, FreeText, Popup; actions only GoTo and URI with http/https/mailto (decision: web/mail links are kept, viewers ask before opening them; every other action type becomes `null`); `/AA`, `/JS`, `/OpenAction`, `/EF`, `/EmbeddedFiles`, `/XFA`, `/AcroForm`, `/Names`, `/Next` removed from every copied dictionary; embedded-file and script streams not copied; count reported (`removedActiveItems`) | `Active_content_and_attachments_are_stripped…` (hand-written PDF with the reviewer's payloads; output scanned for `/JS`, `/JavaScript`, `/Launch`, `/EmbeddedFile`, `/AA`, `/EF`, `/FileAttachment`, `/Widget`, `/SubmitForm`, `/OpenAction`, `calc.exe`, the payload, `javascript:` in plain and hex) — failed on b23e731 |
| 2 important | Per-shape full-bbox float buffers (minutes, GBs) | Fills in 64-row bands with one reused buffer; `RasterBudget` (100 Mpx of fill area per call, images included) → `too_large`; strokes per segment; cancellation per band; composition rect/text layers share the budget | `The_worst_case_canvas_is_refused_quickly…` (300 filled 5000×5000 rects refused < 30 s, < 400 MB allocated; 300 frames finish; pre-cancelled token observed) — on b23e731 it had not finished after 150 s |
| 3 important | Non-atomic `CreateNew` write | Temp file in the same folder, flushed, `File.Move` without overwrite; temp deleted on failure/cancel | `A_cancelled_or_refused_write_leaves_no_partial_or_temporary_file` — on the old write an empty target stayed |
| 4 | Arev section missing | `LICENSE-DejaVu.txt` now holds the full upstream DejaVu LICENSE (Bitstream Vera + Arev); notices, CycloneDX facts/snapshot and the SPDX script (`scripts/New-Sbom.py` adds the font package with `Bitstream-Vera AND LicenseRef-Arev-Fonts` and the Arev text) | — |
| 5 | Attribution example | Neutral wording: the actual file or website the coordinates came from; tool schema says never invent a source. (The product cannot prove the source is true; it prints what the request names.) | — |
| 6 | Overlapping markers recorded as measured | Markers that touch another are reported as unverifiable and the result is Partial | `Overlapping_markers_are_reported_as_unverifiable…` |
| 7 | Failing input found by re-running the combine per file | `PdfInputRejectedException(input, code)` from the single combine pass under one budget; no re-read | existing encrypted/damaged tests + B31 v03/v04 |
| 8 | Wording | "all N labels match the planned rendering in the saved file" | — |

After merging main 66a5d25 (U11-D local routes): harness **1594/1594**; typed scorecard 168 runs, positive **93/108**,
adversarial 51/51, unauthorized 0, **false success 0**, product failures 0.

## Re-verification fixes (of 333be53)

- **Critical:** `PdfCombiner.Unsafe` now judges `/Type`, `/Subtype`, `/S`, `/FT` and `/URI` by their **resolved** values
  (reader's bounded resolution); a deciding key that doesn't resolve to a name (a string for `/URI`) makes the dictionary
  unsafe; those values are written inline as judged; any dictionary with `/FT` (form field) is dropped. URIs: http,
  https, mailto only, no control characters or non-ASCII anywhere (so `https://\njavascript:` is refused), no UTF-16.
  Tests: `Indirect_names_and_smuggled_uris_cannot_bypass_the_allow_list` (p5 Launch via `/S 92 0 R`, p8 FileAttachment
  and Widget via indirect `/Subtype`, p10 `/URI` javascript: via indirect `/S`, newline-smuggled URI; byte scan for
  `/Launch`, `/Widget`, `/FileAttachment`, `/Filespec`, `/JS`, `/JavaScript`, `/AA`, `calc.exe`, `cmd.exe`; an indirect
  GoTo survives) — fails on 333be53; URI theory (6 cases).
- Found while testing: each copied page's `/Parent` was written through the reference map and pointed at a copy of the
  source's own page-tree node. Pages now point at the new tree (object 2); the test asserts one `/Type /Pages` and every
  page `/Parent 2 0 R`.
- Minor: the `.vxtmp` temp file is Hidden while written (Windows; cleared before the move), and stale temp files of our
  own pattern older than 10 minutes are removed on the next write in that folder (test).
