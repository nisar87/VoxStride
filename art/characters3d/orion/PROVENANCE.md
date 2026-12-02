# Orion — provenance and licence

VoxStride display name **Orion**. The character is **Seed-san by VirtualCast, Inc.**, not a VoxStride creation; VoxStride
does not own it and does not hold it exclusively.

| | |
|---|---|
| Original | Seed-san (VRM 1.0 sample model), VirtualCast, Inc. |
| Source | https://github.com/vrm-c/vrm-specification/blob/master/samples/Seed-san/vrm/Seed-san.vrm |
| Source commit | `94e82dd346fa6cf0337c4421728640e5252dd38e` (2026-10-02), the last commit touching the file at download time |
| Downloaded | 2026-12-03 from raw.githubusercontent.com (no account, no access restriction) |
| File | `source/Seed-san.vrm`, 10,917,800 bytes |
| SHA-256 | `624d0d554bc205bbdc33e22a68a2c3c20edebb3e573011ead8878a65e5329b23` |
| Preview | `source/source_preview.png` = `samples/Seed-san/screenshot/screenshot.png` from the same commit |
| Licence | VRM Public License 1.0 — https://vrm.dev/licenses/1.0/ (named in the sample's README and in the model's meta) |

## Embedded VRM 1.0 meta (read from the file, unchanged)

| Field | Value | Meaning for VoxStride |
|---|---|---|
| name / version | Seed-san / 1 | |
| authors / copyrightInformation | VirtualCast, Inc. | |
| avatarPermission | everyone | anyone may use it as an avatar |
| commercialUsage | corporation | commercial use, including by companies, is allowed |
| allowRedistribution | true | the file may be redistributed (e.g. in the installer) |
| modification | allowModificationRedistribution | modified versions may be made and redistributed |
| creditNotation | **required** | the credit below must be shown in the app |
| allowExcessivelyViolent/Sexual/AntisocialOrHate/PoliticalOrReligiousUsage | true | no content restrictions apply |

**Required credit:** "Seed-san" © VirtualCast, Inc. — VRM Public License 1.0 (https://vrm.dev/licenses/1.0/).

## Contents check

- Self-contained: no external image or buffer URIs; 15 embedded images, all textures of the model itself.
- Extensions: VRMC_vrm 1.0, VRMC_springBone, VRMC_node_constraint, VRMC_materials_mtoon, KHR_materials_unlit,
  KHR_texture_transform (identity), KHR_materials_emissive_strength. No scripts (glTF/VRM carry none).
- 45,058 triangles, 147 nodes, 51 humanoid bones, 18 preset expressions (5 vowels, blink + winks, 5 emotions, look
  directions). Emotions also switch the backpack face screen (`robo_face`) by texture transform binds.
- No third-party assets are declared in the file or the sample README. Not independently verified beyond that.

## Status (2026-12-03)

- Loads and animates with VoxStride's own VRM 1.0 loader, poser and animator unchanged (PoseDump, Linux).
- Texture transform and material colour binds are now applied centrally (AvatarPoser.MaterialStates → renderer), so the
  emotion face screens show; before, the loader warned they were ignored.
- **Not bundled yet:** it ships only after the in-app Character Credits and Licences section shows the credit above.
- Visual acceptance pending (owner): reads as a young boy with a large robotic backpack arm rather than an adult male.
