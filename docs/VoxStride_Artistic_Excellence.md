# VoxStride: Artistic Excellence and AI Character Production

Living document for the owner's brief *"Artistic Excellence & Advanced AI Character Production"* (29 Nov 2026).
Status labels: **implemented / verified / partial / not started**, with evidence. No release has been made for this work.

## 1. Starting point and limitations

- **Baseline (preserved):** the automated CC0 MakeHuman Nova `mh-3` (`docs/images/cinematic/free-pipeline/mh3-*.png`, built by `.github/workflows/character-build.yml`).
- **Owner's verdict:** it looks like a generic MakeHuman model with purple hair. The independent reviewer agreed (originality 1.5/10).
- **Environment:**
  - Cloud Linux sandbox with 2 CPU cores and no GPU or desktop.
  - Network: GitHub and package registries only. makehumancommunity.org, blender.org downloads and Hugging Face are blocked here but reachable from GitHub Actions.
  - Blender 5.3 runs headless (`pip install bpy==5.3.0`, Python 3.13).

## 2. Skills and MCP research (cloned and inspected 29 Nov 2026)

| Lead | What it actually is (inspected) | Licence and maintenance | Verdict |
|---|---|---|---|
| **EL4CTEO/blender-skills** | 28 skills with about 11.7k lines of real `bpy` scripts and an in-Blender test suite. The useful ones for characters: hair grooming (hair curves plus game hair cards with a rendered strand atlas), clothing (garments from body regions, poke-through check), facial shape keys (ARKit 52, visemes, VRM notes), stylized NPR (toon, outlines), asset QA (z-fighting, normals, weights, review shots). Requires Blender 5.2+ and works headless or over MCP. | MIT; last commit 27 Nov 2026 | **Best of the leads.** I adopted its *techniques*: layered hair cards over a dense under-layer, the body-region garment method, a poke-through check and the QA checklist. I did **not** execute its code here: the sandbox's safety check blocked running third-party test code. If wanted, it can run in an isolated CI job with no secrets. |
| colinurbs/claude-modeling-skills | 5 skills (reference-modeling, game-asset, animation, VFX, UI). The core idea is *measured gates*: silhouette IoU against reference masks and proportion checks instead of visual hunches. Needs a running BlenderMCP. | MIT; Oct 2026 | **Idea adopted** (measured proportion and silhouette checks); scripts not used. |
| RobLe3/cc-blender-skill | One skill, `wireframe-to-3d` (OpenCV contours → Bézier curves → mesh) plus a 272 KB Markdown knowledge base. Needs the BlenderMCP add-on on port 9876. | MIT; Oct 2026 | Not useful for organic characters (it is hard-surface from line drawings). |
| scenario-labs/skills | Skill wrappers around **Scenario's paid cloud API** (Rodin, Sparc3D, image and video models). | MIT code; paid service | **Excluded:** a paid service would need the owner's authorisation and an API key. |
| ahujasid/mcp-for-blender (blender-mcp) | A GUI Blender add-on plus a socket server. It runs Python and takes viewport screenshots, with integrations for Poly Haven, Sketchfab and cloud generators (Hyper3D Rodin, Hunyuan3D, Tripo, Meshy). Telemetry is opt-in, but a minimal anonymous usage record is sent by default. | **GPL-3 from v2.4.0** (MIT up to 2.3.4); very active | Can't run here (it needs an interactive Blender). Headless `bpy` plus rendered review gives the same *execute → look* loop. Its cloud generators are paid or rate-limited. |
| Blender Lab MCP server (official) | Official Blender Lab add-on plus MCP server: Python API, docs, scene summaries, screenshots, code execution. Requires Blender 5.1+. Its page says it runs LLM-generated code without guards. | GPL-3 | Same as above: needs a desktop Blender. If the owner ever wants to watch modelling live, it could run on his PC with his consent; nothing was installed. |
| **Alternatives found** | CharMorph (character creator: GPL code; bases **Antonia CC-BY 3.0** (verified in its `license.txt`), Reom CC-BY, Vitruvian CC0, MB-Lab **AGPL**); **Blender Studio Human Base Meshes** (CC0, reachable from CI only); MPFB2/MakeHuman (CC0 data, in use) | see left | Antonia and the Human Base Meshes are candidates for the "alternative approach" variant. MB-Lab is excluded (its AGPL terms extend to the models it generates). |

**How this changed my capability.** The research showed that the decisive tool isn't an MCP connection. It's a closed loop of headless Blender, fixed renders, side-by-side comparison and independent critique. I built that loop (below). The procedural techniques I wrote or adopted made the visible difference: shell-combed hair cards, garments taken from the body surface, a procedural skin with makeup layers, and an original iris.

## 3. What was built: VoxStride art kit (`tools/Avatar3D/art/`, all original code)

| Module | Technique |
|---|---|
| `artkit.py` | Opens the rigged CC0 base (from CI). `FaceEdit` changes the rest shape and applies the same delta to **all 67 face shape keys**. Brows and lashes follow the surface (bound by barycentric coordinates); eyes and teeth move rigidly with their surroundings. MPFB's CC0 targets are applied through the stored MakeHuman vertex indices. |
| `face.py` + `nova/face.json` | Nova's face as data: ~40 CC0 targets plus landmark sculpt moves (eye scale, lifted outer corners, lids). |
| `materials.py` | Original procedural iris texture (violet gradient, radial fibres, limbal ring, catchlights) and a refractive cornea. Procedural skin: subsurface scattering, sheen, micro-bump, and ellipsoid masks for blush, eyeshadow, liner and nose warmth. Rose lips. |
| `hair.py` | Original hairstyle generator. Roots are sampled above a designed hairline. Locks are **combed along an offset shell** over a smooth (subdivided) head following one continuous flow field (side part, fringe kept above the brows until past the eye, face-framing temple locks). Below ear level they fall with gravity and body and jacket collision. Paths are smoothed, then waved; tapered cards and an opaque scalp cap are added; the strand atlas is drawn procedurally. |
| `outfit.py` | Garments **from body regions** (same vertices, so skin weights are copied exactly). They are draped against a *smoothed* body so fabric bridges hollows, and edges are snapped to design curves (V opening, hem, neckline). Stand-up collar, violet piping, sleeve stripes, glowing V shoulder badge, violet scoop top, silver pants, boots. Body faces under clothes are marked `covered` for removal at export. |
| `accessories.py` | Headphones: cups placed on the hair over the ears, cushion, glowing ring, V emblem, and a band swept along the **measured outline of the hair**. Crystal pendant on a chain resting on the chest. |
| `lookdev.py`, `sheet.py` | Fixed cameras framed on the eyes, fixed calibrated lights (a 0.8 grey must not clip), a relaxed pose for full-body shots, and labelled contact sheets. |
| `nova_build.py` | One reproducible build: face → materials → outfit → hair → accessories → renders. |

Agents (`.claude/agents/`): creative-director, character-artist, hair-clothing-artist, material-lighting-artist, rigging-animation, technical-artist, visual-reviewer.
Skills (`.claude/skills/`): nova-art-pipeline, hair-cards, garment-from-body, lookdev-review. Each records the commands, the failure modes found and the acceptance checks.

## 4. Iterations (Blender look-dev renders; same rig for every version)

| Version | Change | Result and remaining weakness |
|---|---|---|
| v0 | CC0 base, stock materials | Chalky skin, black eyes, faceted silhouette |
| v1–v2 | Face design (targets + sculpt), own eyes and skin | Heart-shaped face, upturned nose, violet eyes. Staring eyes and overexposed lighting found and fixed (exposure −1.3). |
| v3–v9 | Hair generator, 7 iterations | From random spikes → controlled shell combing → one continuous flow field → smooth waves with volume. Guide-path debug views found the root causes (misclassified temple locks, radial card spikes, flow crossing). |
| v10 | Outfit from the body | Body-tight → draped against a smoothed body; clean V opening, collar, piping |
| v11 | Headphones, pendant, full assembly | **Independent review:** originality up (1.5 → 3.5); execution down (smoky translucent hair, small ringed irises, glossy oversized lips, grey skin). Overall 2.0, not yet a flagship. |
| v12 | Fixes from the review | *in progress* |

## 5. Commercial licensing record (this work)

- MakeHuman/MPFB **data** (base mesh, targets, eyes, brows, lashes, teeth, ARKit and viseme packs): CC0, as stated in each asset (e.g. "explicitly released as CC0 in September 2020"). MPFB2 **code** (GPL-3) runs only in the CI build job; it isn't shipped or linked.
- Everything else on Nova (hair, outfit, accessories, iris, skin shading, look-dev) is **original VoxStride code and output**, with no third-party assets.
- Nothing was purchased and no paid service was used.

## 6. Remaining limitations (honest)

- Nova is **not yet at flagship quality**. The latest independent score is in §4.
- The runtime export of the new art (VRM: baked skin texture, hair alpha-test, double-sided cards, emissive) and its render inside VoxStride are **not started** for the new pieces.
- Animation and performance verification of the new build: **not started**.
