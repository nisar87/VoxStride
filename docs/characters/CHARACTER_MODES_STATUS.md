> **Update, release 0.16.7 (8 December 2026): the text below is the 2 December 2026 snapshot and is superseded for 3D.** Eight
> owner-supplied VoxStride Signature 3D characters (VRM 1.0) now ship in the installer (Interactive 3D, since 0.13.0; Scarlett
> Velvet since 0.14.0). See `docs/final/CHARACTER_STATUS.md` and `art/characters3d/*/PROVENANCE.md`.

# Character modes: what each one shows (owner correction phase, 2026-12-02, priority 6)

> **2026-12-03 owner decision:** production 3D is paused (`3D_RESUME_REQUIREMENTS.md`); premium Artistic 2.5D from the
> approved masters is the primary character experience (`ARTISTIC_25D_COMPLETION_PLAN.md`). Cinematic 3D stays an
> experimental preview and is never chosen automatically.

The owner saw the Cinematic 3D character and found it far below the approved character designs. The cause is
recorded in `docs/licenses/cinematic-assets.md`: the 3D Nova (`src/VoxStride.Desktop/Assets/Characters3D/nova.vrm`)
is a **prototype pipeline asset**. It is pixiv's public `VRM1_Constraint_Twist_Sample` figure (anime-style VRoid base),
recoloured with Nova's violet hair, a pearl outfit and headphones by `tools/Avatar3D/make_nova.py`. It was built to
prove the real-time 3D renderer (skeleton, skinning, face shapes, springs, materials). It was never the approved Nova
and does not resemble her face, proportions, hair, clothing or rendering.

## The four categories

| Category | What it is | Where it appears | Status |
|---|---|---|---|
| **Approved artwork** | Owner-approved 2D masters: Nova (SHA `95b57618…b851c`, never modified), Zara, Sage | Classic and Premium illustrated modes, the Studio | Approved. Still missing production expression/mouth/body art (`OUTSTANDING_ARTWORK_REQUESTS.md`) |
| **Incomplete character production** | Ayaan and Kai (candidates), Rehan (replacement requested); Nova's mouths are development assets | Classic/Premium with the current art | Waiting for owner-supplied artwork |
| **Experimental Cinematic 3D** | The prototype 3D Nova above; Nova only | Only when the user picks "Cinematic 3D (experimental preview, not the final design)" | **Experimental.** Labelled as such in the mode list, the Appearance status and the companion's status text |
| **Experimental Artistic 2.5D** | The 2.5D animation system running on temporary test art made from the references | Only when the user picks "Artistic 2.5D (preview, test art)" | Experimental (test art, not the approved Nova artwork) |
| **Production-quality characters** | none in 3D yet | — | No 3D character has passed the visual-quality gate |

## What changed in this correction (no new 3D work)

- **Automatic** no longer switches to the 3D character on a capable graphics card. It shows Classic until a 3D model
  is marked production quality (`CharacterModes.ProductionReady3D`, false for every character today).
- The mode labels say plainly what is experimental and what is test art. Whenever the 3D character is on screen, the
  Appearance page and the status text say it is an experimental preview, not the finished design.
- The approved artwork and its files are unchanged. Classic stays the default.

## What a cinematic-quality Nova would still need (not started; needs the owner's decision)

1. **A real 3D model of the approved Nova**, made from her approved master and character sheet (front, side, back,
   close-ups): face and proportions, the violet hair as a proper hair mesh (cards or strands), the pearl jacket and
   top, the silver headphones and pendant. This is character-artist work (a commissioned artist, or a licensed
   base re-sculpted to the design). The procedural kit in `tools/Avatar3D/art` cannot reach the approved quality by
   itself.
2. **Rig and face shapes** for that model: the VRM humanoid skeleton, skin weights, ARKit-52/viseme blend shapes for
   speech and expressions, spring bones for hair and accessories.
3. **Materials and lighting** matched to the approved art (skin, eyes, hair sheen, pearl and silver finishes) in
   VoxStride's real-time renderer, plus soft shadows and anti-aliasing at the companion's size.
4. **Performance budgets** checked on the owner's PC: triangles, textures, GPU and CPU time per frame, idle memory
   (the 180 MB limit).
5. **An independent visual review** against the approved master with the fixed rubric (lookdev-review), and the
   owner's own sign-off, before `ProductionReady3D` is turned on for that character.

Until then, the 3D mode stays an experimental preview.
