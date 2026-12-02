# Shared animation library — Quaternius Universal Animation Library [Standard]

| | |
|---|---|
| Original | Universal Animation Library [Standard], by Quaternius |
| Official page | https://quaternius.com/packs/universalanimationlibrary.html (not reachable from the build session) |
| Obtained from | GitHub mirror `MightyBubble/Ludots-Assets`, `animations/Quaternius-Universal-Animation-Library-Standard.zip` (Git LFS; real ZIP fetched via media.githubusercontent.com, not the pointer) |
| Archive size | 15,904,933 bytes (matches the expected size) |
| Archive SHA-256 | `cc73fc4e495b82958207316596317a3f40b9fa38065bde1027937452da537724` (matches the expected hash) |
| Licence | CC0 1.0 Universal — `License.txt` and `README.txt` inside the archive, "Models by @Quaternius" |
| Used file | `Unreal-Godot/UAL1_Standard.glb` (in place) + `UAL1_Standard_RM.glb` (root motion, only to measure walking pace) |

The archive is not committed (reproducible from the mirror + hash above). CC0 needs no attribution; VoxStride credits it
anyway (Assets/Credits/credits.json).

## Derived runtime file

`src/VoxStride.Desktop/Assets/Animations/ual_standard.vxanim.json.gz` (115,413 bytes,
SHA-256 `7a050830dd9b459dc660e83f98355b614012ba3e5691a805798dcc4767b1f347`), built with:

```
python3 -I tools/Avatar3D/anim/retarget_humanoid.py UAL1_Standard.glb UAL1_Standard_RM.glb \
  src/VoxStride.Desktop/Assets/Animations/ual_standard.vxanim.json.gz \
  Idle_Loop Idle_Talking_Loop Walk_Loop Walk_Formal_Loop Jog_Fwd_Loop Sitting_Enter Sitting_Idle_Loop \
  Sitting_Talking_Loop Sitting_Exit Dance_Loop Interact
```

43 clips are in the pack (locomotion, sitting, dance, talking idle, combat, swimming, driving…). Only the 11 a desktop
companion uses are converted. Not in the free pack: waving, greeting, thumbs-up, celebrating, thinking, listening,
concern, sleeping — these come from VoxStride's existing procedural gesture system (CompanionMotion → AvatarAnimator),
which runs on top of the clips (HumanoidMotionMixer).

Checked on Orion (Seed-san) with the preview renderer, which applies the same normalized-rotation maths as the app:
T-pose stays a T-pose, idle, talking idle, walk, dance, interact and sitting keep feet on the ground, no twisted shoulders
or broken fingers (front and three-quarter views). Walk pace: 1.08 hip heights/s (~1 m/s for an adult).

Second source suggested by the owner, `Kinemiq/free-game-animations`: not yet evaluated.
