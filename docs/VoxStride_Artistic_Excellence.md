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
| v12 | Fixes from review 1: front locks onto the shoulders, smaller and calmer lips, larger iris, alpha-tested hair, stronger glow, relaxed pose for full-body shots | Pendant, top and collar now read |
| v13–v14 | Denser strand atlas, deeper violet, nape-loop fix (locks leave the shell where the skull turns under) | Hair more solid; crown still "planks" |
| v15 | Resting smile baked into the neutral face (16 % smile, 12 % cheek) | Subtle warmth |
| v16 | Atlas fill fades in from the roots | Marginal → technique change |
| v17 | **Technique change:** a scalp layer of 1,400 short narrow cards on the same flow field, plus 560 long locks | Finer crown; not solved |

Evidence: `docs/images/artistic/face-v0-v2.png`, `hair-v3-v9.png`, `hair-guides-debug.png`, `outfit-v10.png`, `nova-v11-v14.png`, `nova-v16-v17.png`, `runtime-v14-states.png`, `runtime-v17-states.png`.

### Independent reviews (separate agent; it sees only images and references)

| Category | mh-3 baseline | v11 | v17 Blender | v17 in the app renderer |
|---|---|---|---|---|
| Facial quality | 4.0 | 3.0–3.4 | 3.5 | 2.0 |
| Originality (not a stock model) | 1.5 | 2.8–3.5 | 3.0 | 2.5 |
| Hair | 3.0 | 1.5–2.3 | 2.5 | 2.0 |
| Clothing & accessories | 2.0 | 3.0–3.5 | 4.0 | 3.5 |
| Materials & lighting | 3.5 | 2.0–3.8 | 4.0 | 2.0 |
| Expressions & body language | – | – | – | 3.0 |
| **Overall** | 2.5 | 2.0–3.0 | **3.2** | **2.2** |

The two v11 numbers are from two reviewers. **Reviewer verdict for v17:** not a flagship yet; roughly 30–35 % of the way to the reference quality and "2–3 major art passes away". The main problems, in order:
1. The head reads as a glossy *helmet*: the scalp cap, crown cards and headband together.
2. Hair construction: card ribbons on top, a nape seam, flyaway strands.
3. The face still reads as a symmetrical stock base: staring eyes, waxy skin, over-glossy lips.
4. The jacket is buried under the hair.
5. Real-time shading, posing (hands clipping the torso in some states) and readability of expressions at app scale.

Kept: the headphone cups with the V, the outfit language and palette, and the wavy lock direction.

## 4b. Renderer improvements (VoxStride.Render3D), verified on Windows CI

- **Colour bug fixed:** glTF colour factors are linear, but the renderer shades in display space, so untextured materials came out too dark and saturated (lips dark red, top navy). PBR materials now convert factors (gamma 2.2). MToon/VRoid materials are unchanged.
- **Stylised PBR-lite path** for plain glTF materials: GGX specular from the key light; a procedural lavender studio environment (sky, softbox band, violet side box) for reflections; Fresnel so pearl and gloss get a sheen, scaled by smoothness so skin stays matte; metals tint their reflections. One pass, no extra textures; transparency and premultiplied output unchanged.
- **Hair cards:** Kajiya-Kay highlight along the strand direction (derived from UV screen-space derivatives) for alpha-tested double-sided PBR materials.
- The local preview (`tools/Avatar3D/preview.py`) mirrors the shader for fast iteration. Unit test `ReadsPbrMaterialValuesForTheStylisedPbrPath`. The Windows CI self-test compiles and runs the D3D shader (all checks green, run 46263745041).
- Before/after in the app-style render: `docs/images/artistic/runtime-shader-before-after.png`.
- **Still missing in the renderer:** normal maps, a subsurface approximation for skin, shadows, bloom on emissives, and a background/rim setting per scene.

## 4c. Performance per mode (Windows CI runner, companion visible and idle for 30 s; **no GPU: Cinematic runs on WARP software rendering**)

| Mode | CPU (avg, % of all cores) | Working set | Private |
|---|---|---|---|
| Classic | 0.34 % | 136 MB | 53 MB |
| Premium illustrated | 0.52 % | 139 MB | 55 MB |
| Cinematic 3D (current shipped sample model, WARP) | 8.6 % | 219 MB | 130 MB |

- **Cinematic frame time** (360×450, WARP): median 45 ms, p95 56 ms.
- **Repeated create/render/dispose:** memory drift 2 MB over 4 cycles; 0 device references left.
- **Classic gates still met:** idle CPU 1.1 %, working set 175.6 MB.
- These are software-rendering numbers. A physical GPU will be far cheaper for Cinematic and is **not measured yet** (owner's PC checklist).
- The new art Nova (172k triangles, 13 MB) is **not** in the app yet and has no in-app measurement. It is over the 120k-triangle budget and needs optimisation first.

**Voice protection.** No voice, provider, wake-word or conversation code was changed in this work. Character rendering runs on the UI thread's render timer only, as before.

## 4d. Second pass (owner request of 29 Nov, 18:00): helmet, hair, face, engine

- **Helmet diagnosis** (`helmet-diagnosis.png`): I rendered with the headband, scalp cap and hair switched off one at a time. The cause was the crown *cards*: uniform shells combed in one direction. Neither the cap nor the band was to blame.
- **Technique change (hair):** the uniform shell layers were replaced by **clump grooming** (`hair.build_clumps`):
  - Poisson-spaced clump roots with lift at the part;
  - three crossed cards per clump, so the hair has volume from every angle;
  - coherent S-waves (phase tied to position, so neighbouring clumps wave together);
  - staggered exit heights (no seam at the nape);
  - an under-layer behind the ears, and a short side-swept fringe that ends above the eye.
  - A design rule (`keep_face_clear`) keeps every hair layer out of the face area below the brows.
- **Engine (VoxStride.Render3D), verified on Windows CI run 46266946848:**
  - **Key-light shadow maps** (PCF; hair cards cast shadows through their alpha). Size is set by the quality preset: Economy off, Balanced 1024, High 2048.
  - **Shading roles** in glTF `extras.voxstride.shading`:
    - skin: wrap lighting plus a warm subsurface tint at the light/shadow boundary;
    - eye: a sharp moving glint;
    - hair: Kajiya-Kay strand highlight.
  - **Normal maps** (tangent frame from derivatives) and a **hemisphere ambient**.
  - **Bug fixed:** plain glTF materials had *no diffuse shading at all* (their shade colour defaulted to white). They now get a lit/shadow ramp (`engine-shading-ramp.png`, left before, right after).
  - MToon/VRoid materials are unchanged.
  - **Cost on CI software rendering** (WARP, no GPU) with 1024 shadows: frame time median 116 ms (45 ms before). Automatic picks Economy, with shadows off, on PCs without a GPU. The real GPU cost is unmeasured.
  - **Per-mode idle:**

    | Mode | CPU | Working set |
    |---|---|---|
    | Classic | 0.51 % | 135 MB |
    | Premium | 0.61 % | 134 MB |
    | Cinematic (WARP) | 10.5 % | 225 MB |

## 4e. Controlled comparison: three Nova candidates on different free bases

The same outfit, hair system, materials, look-dev and rig are used for all three; only the head base differs. The **head-wrap tool** (`wrap.py`) fits the rigged MakeHuman head onto another sculpted head:
1. similarity alignment;
2. thin-plate-spline warp through 12 landmarks;
3. projection onto the target's skin;
4. smoothing and a neck falloff.

Because the wrap goes through `FaceEdit`, **all 67 face shapes, the eyes, brows, lashes and teeth follow**. All three candidates export to VRM and pass VoxStride's loader and animator (22 state frames each, 0 warnings, ~160k triangles).

| Candidate | Base and licence | How |
|---|---|---|
| **A** | MakeHuman/MPFB (CC0) | Nova face design (~40 CC0 targets + sculpt) |
| **B** | CharMorph **Antonia** (CC-BY 3.0, Olaf Delgado-Friedrichs et al.; attribution required) | Full wrap (landmark error 3–11 mm), light Nova styling |
| **C** | **Blender Studio Human Base Meshes v1.4.1**, stylised female (CC0; downloaded on CI, sha256 811f43ac…) | 35 % wrap plus the Nova face. A 60 % wrap read childlike and was rejected. Mouth landmarks were picked on grid renders (image-guided). |

Raw bases compared: `bases-raw.png`. The Blender Studio *realistic* female body had no separate eyes, and its stylised head is a cartoon child, so they weren't used directly.

**Independent review** (`candidates-A-B-C.png`; separate agent, images only):

| | Model (offline render) overall | Engine (app shading) overall |
|---|---|---|
| A | **3.8** | **2.3** |
| B | 2.8 | 1.8 |
| C | 3.2 | 2.2 |

- **Decision: keep A, drop B and C.**
  - B: heavy jaw, plus a remaining band of hair across the neck (a known bug).
  - C: reads as a generic VRM preset.
  - Conclusion: changing the base mesh did **not** improve the result. The face design and the hair matter more than the base.
- **Model vs engine gap (reviewer, candidate A):** about **65 % model** (no brow/cheek structure, blank expression, card-built hair, placeholder clothing) and **35 % engine** (flat skin, sticker eyes, card hair without coverage antialiasing, few readable shadows at app scale).
- The reviewer missed some details that exist: the collar, piping, V badge and Kajiya-Kay highlight are there but don't *read*, which is itself a finding.
- **Next (ranked by the reviewer):**
  1. [model] Hair with tapered layered clumps and a swept fringe built as a sculpted mass, not stacked cards.
  2. [engine] Hair alpha-to-coverage and root-to-tip gradient.
  3. [model] Face structure (brow ridge, cheekbones, cupid's bow, lidded almond eyes, a warm resting expression).
  4. [engine] Skin AO, softer blush and lip edges.
  5. [engine] Eye parallax and lash cards.
  6. [model] Tailored jacket silhouette.

## 5. Commercial licensing record (this work)

- MakeHuman/MPFB **data** (base mesh, targets, eyes, brows, lashes, teeth, ARKit and viseme packs): CC0, as stated in each asset (e.g. "explicitly released as CC0 in September 2020"). MPFB2 **code** (GPL-3) runs only in the CI build job; it isn't shipped or linked.
- Everything else on Nova (hair, outfit, accessories, iris, skin shading, look-dev) is **original VoxStride code and output**, with no third-party assets.
- Candidate C base: Blender Studio Human Base Meshes, CC0 (blender.org demo files). Candidate B base: Antonia, CC-BY 3.0 (credit Olaf Delgado-Friedrichs and contributors if it were ever shipped; it was dropped). MB-Lab bases (AGPL) were excluded.
- Nothing was purchased and no paid service was used.

## 6. Remaining limitations (honest)

- Nova is **not yet at flagship quality**. The latest independent score is in §4.
- **Runtime export: implemented** (`nova_export.py`). It bakes the skin to a texture, drops covered body faces and the cornea, applies garment modifiers, converts to VRM and validates with VoxStride's loader and animator (22 state frames, no warnings). It is not yet the shipped model: the art Nova has **not** passed review and is over budget.
- The app-style render is clearly weaker than the Blender render: no normal maps, SSS, shadows or bloom (§4b).
- Hands clip into the torso in some states with this body (working, speaking, asking): the animator's hand targets need tuning for these proportions.
- **Next art passes** (from the reviews):
  1. Remove the helmet look: a matte crown, a thinner headband close to the skull, and no glossy cap.
  2. Hair: S-wave clumps behind the shoulders, no nape seam, cull flyaways.
  3. Face: asymmetry, iris and lash work, skin roughness variation.
  4. Outfit: pull the hair behind the shoulders so the jacket and collar read; silver trousers with stripes and sneakers.
  5. Runtime: wrap-lit skin, rim and bloom, then hand-collision tuning and closer framing.
