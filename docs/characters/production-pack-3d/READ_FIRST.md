# VoxStride | Premium 3D Character Production Pack
**Revision 2.0 - 2026-12-03 | Owner-directed development supplement**

## The decision
Produce one truly premium, real-time, rigged **3D Nova**, using her approved artwork as the identity target. Validate a reusable asset-to-runtime pipeline with Zara. Only then build Ayaan, Kai, Sage and Rehan. Do not rewrite the voice, desktop intelligence, or renderer simply to make a new model. Preserve the current 2D modes. This instruction explicitly reopens the 3D scope previously deferred in the intelligence plan's U10 and the Dec 2 reliability correction phase; it does not supersede their safety, performance, or release controls.

## Read in this order
1. `contracts/01_MASTER_EXECUTION_CONTRACT.md` - priorities, dependency gates, working rules and final deliverables.
2. `reference/REFERENCE_INDEX.md` - exact identity sources and negative examples. Open the six original PNGs, the face sheet, and the relevant concept boards before touching any model.
3. `contracts/02_SOURCE_CODE_REUSE_MAP.md` - inspected source snapshot, reuse and targeted implementation gaps.
4. `contracts/03_RESEARCH_AND_PIPELINE_SELECTION.md` - fresh primary-source research, previous failures, practical resource and licence gates, new image-guided route.
5. `contracts/04_NOVA_PRODUCTION_WORKFLOW.md` - modelling, topology, hair, apparel, shading, rigging and export procedure.
6. `contracts/05_SHARED_RUNTIME_AND_CHARACTER_CONTRACT.md` and `templates/character_manifest.template.json` - data-driven retargeting and onboarding all other characters.
7. `contracts/06_ROSTER_ART_DIRECTION.md` - identity-specific targets, approval decisions and reference prompts. `reference/characters/` holds the actual art.
8. `contracts/07_ACCEPTANCE_AND_PERFORMANCE.md`, `qa/acceptance_matrix.csv`, `qa/character_asset_tracker.csv` - concrete gates, status and reproducibility.
9. `source_baseline/` - original records, not new work. Reconcile their historical statements with latest HEAD. `templates/` provides reporting and provenance formats.
10. `CLAUDE_START_HERE.md` - concise execution instructions. Import this pack into the repository only as appropriate; avoid duplicating existing art and docs. Keep large build outputs in local or CI artifacts, not normal Git history.

## Truthful starting status
- Inspected source: user-supplied `VoxStride-source-21f28a2.zip`, version 0.12.0 era, commit prefix `21f28a2`. This is not a clone of latest main.
- Latest correction reported by Claude: main `54628d4`, CI 46933201940 green, 2,000 offline tests, no release from the correction phase. The full corrected source was not supplied. Re-read current files and verify commit/CI before changing them.
- The old 3D Nova is a recoloured VRM sample. Do not use it as an artistic target or production model. The previous CPU-only modelling experiments did not meet visual quality. The D3D11 renderer and shared motion engine are real, usable infrastructure.
- Nova, Zara and Sage have approved **2D identity references** in the inspected status file. Ayaan and Kai remain style candidates. Rehan needs corrected framing and conventional buttons. No production-quality 3D model is delivered by this ZIP. All six 3D asset trackers start unverified.
- All six original PNG files in this package are unchanged bytes from the earlier premium master delivery. Face crops and contact sheets are reference derivatives only, not textures, geometry, or new approved artwork. Exact missing generation metadata remains missing; original provenance is included.
- No external code, weights, base meshes, proprietary assets, or paid services are bundled. The research identifies authoring options to evaluate, not preinstalled tools or guaranteed results.

## Integrity
`SHA256SUMS.txt` lists all files except itself. Run `python verify_pack.py` after extraction to check them. This validates the delivery, not the artistic quality or functionality of a model. Keep the approved Nova hash fixed: `95b5761804c7f820369c1ca86a89b1629750c9234ebeeb9911f06b46fb5b851c`.
