# Visual reference guide

**Start with actual artwork, not text.** Open `premium_roster_comparison.jpg` and `face_identity_comparison.jpg`, then inspect each full original at 100% on light and dark. These sheets are derived from the original files, not newly generated characters. `master_inventory.json` records full checksums, dimensions, alpha bounds, source status and face crop coordinates. Use these as identity targets in Blender and when comparing app screenshots; do not use the cropped sheet as a billboard or a texture atlas.

- `characters/nova/nova_master_neutral.png`: exact approved N1 master. Original provenance retains the candidate-time wording; later approval is recorded by the source status and hash. Do not modify it.
- `characters/zara` and `characters/sage`: approved 2D masters in the inspected source status.
- `characters/ayaan` and `characters/kai`: retained 2D identity candidates; compare rendering style with Nova, do not mark approved silently.
- `characters/rehan`: existing identity candidate, not production reference for framing; redo frame/proportions and closure before final asset acceptance. Preserve existing face direction and color family unless owner directs otherwise.
- Each folder also includes its original provenance and 2D profile/landmark snapshots, plus the earlier specific asset request when applicable. These 2D positions are reference measurements, **not** 3D skeleton coordinates. They may need remeasurement after a master is replaced.

## Existing concept art (original image bytes)
`concept_boards/01_Nova_Cinematic_Hero.png` - mood, identity and original premium styling.
`concept_boards/03_Nova_3D_Turnaround_and_Materials.png` - original intent for multiple angles and surface finish. Not an accurate, aligned orthographic scan; review conflict with final approved neutral PNG in favor of approved PNG.
`concept_boards/02_Male_Character_Direction.png` - general quality target for male model; not the identity of Ayaan, Kai or Rehan.
`concept_boards/11_Premium_Illustrated_Style_Detail.png` - stylized treatment, not target mesh topology.
`concept_boards/04_Expressions_Gestures_and_Key_Poses.png`, `12_Facial_Expressions_Detail.png`, `13_Hand_Gestures_Detail.png`, `14_Character_States_Detail.png` - expression/pose intentions, never crop them as animation art.
`concept_boards/07_Material_and_Component_Study.png` - product material direction.
`concept_boards/17_Transparent_Desktop_Concept_Detail.png` - transparent desktop integration intent, not a runtime screenshot.

`CURRENT_3D_NEGATIVE_EXAMPLE.webp` is the user's actual screenshot of the generic sample avatar. This is what must be exceeded, not reproduced. `previous_attempts/` has prior experimental comparison sheets; they demonstrate known artistic ceilings, not approved assets. The screenshot also showed microphone reconnection failure; refer to the later correction report, don't diagnose from the picture.

All content here is supplied project artwork and documentation. No external copyrighted character art was added. Where exact image model versions or prompts were absent from the old provenance, the gap is retained. Any new generated model/texture needs its own provenance and commercial permission check.
