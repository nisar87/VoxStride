# 05 | Build once, reuse for every character

## 1. Architectural decision
Keep a single engine. The existing `CompanionMotion` + `NaturalMotion` produces the renderer-independent pose, emotion, gesture and speech intent. `AvatarAnimator` translates it to a rig pose; `AvatarPoser` evaluates bones, morphs, constraints, gaze and springs. `D3DAvatarRenderer` renders, `CinematicCharacter`/Studio and `CompanionWindow` display it. Do not make Nova-specific behavior classes or rebuild speech in each model. A generic, versioned manifest + model-specific calibration layer bridges semantic pose channels to different asset geometry.

```
Companion state / playback audio / verified tool result
   -> existing shared motion & lip-sync logic
   -> generic AvatarAnimator + validated per-model calibration
   -> existing AvatarPoser (bones, morphs, gaze, constraints, springs)
   -> one renderer, one companion UI / quality / fallback policy
   -> Nova / Zara / Ayaan / Kai / Sage / Rehan via data + assets
```

| Shared implementation | Per-character data/art |
|---|---|
| Model parsing, validation, lifecycle, cache | Model file, model hash, profile version, reference hash, production status |
| Motion timing, state semantics, celebration policy, blink/gaze smoothing | MotionStyle energy/tempo/talk-hands/head-tilt/gesture intensity within safe ranges |
| Normalized animation and IK, pose library, finger curl logic | Bind pose, bone axes, rest palms, limb dimensions, elbow poles, collision shapes, neutral hand targets |
| Viseme classification, smoothing and arbitration | Facial target names/weights, corrective maps, jaw/eyelid ranges, per-model gaze mode |
| Shader and material engine, render scheduling and quality presets | Mesh geometry, UV/texture, material roles, clothing/hair/eye geometry, optional scalar tuning |
| Transparent UI and accessibility, import and settings | Camera target/distance, gesture safe volume, recommended scale, portrait and palette |
| Provider conversation, task and permission state | Configured supported provider voice/style identifier, display personality, language preferences |
| Validation, benchmark scenarios, release/test pipeline | Per-character source scene, model license, hash, QA reports and decisions |

Reuse does not mean one identical head/body with color changes. Shared topology/base and skeleton conventions can reduce work, but each character requires intentionally distinct sculpt, expression behavior and wardrobe. Reuse the prior asset pipeline rather than new per-character Python copies. Parameterize the current `nova_build.py`/`to_vrm.py` where justified and retain reproducibility. Central build command should take `--profile <id or manifest>` and explicit output folder; document actual implemented CLI, not a fictitious existing command. Keep 2D `charkit` as a separate format and mode, reusing validation/provenance concepts. There is no requirement to generate 13 separate PNG poses to make a rigged 3D model speak; use mesh morphs/bones for 3D. Do not delete outstanding 2D requirements.

## 2. Versioned manifest proposal (not yet implemented)
See `templates/character_manifest.template.json`. It is a design template with null placeholders and status `candidate`, not a valid loadable model. Extend the existing model loader with an optional backward-compatible manifest when it becomes necessary. The actual `.vrm` contains standard bone/expression/physics information; manifest stores supplemental semantic mappings, normalization/calibration, framing, style and license/approval hashes. Avoid duplicating source of truth: derive standard node IDs and rig lengths from VRM; validate optional overrides against that data. Use model-relative, package-contained paths; reject path traversal, URIs, symlinks escaping asset root, unknown schema, unsupported required features, invalid/nonfinite numeric values, mismatched hash, absent files. No automatic install, download, scripts or arbitrary command in manifest. A character folder is untrusted input. Avoid new runtime network access. Optional profile fields default to existing behavior for legacy VRM imports, but production status requires explicit validation and required semantics.

Proposed folder structure (adopt actual current repo convention if different, avoid duplicate source roots):
```
art/characters/<id>/3d/source/     editable scene + source texture/license records
art/characters/<id>/3d/build/      generated review output, not committed by default
src/VoxStride.Desktop/Assets/Characters3D/<id>.vrm   only verified runtime asset
.../<id>.character.json           versioned runtime profile; candidate artifacts separate
.../docs/characters/3d/<id>/      model report, acceptance and review records
```
Use one asset registry keyed by validated id. Do not let a global imported custom model silently override every built-in character. Preserve backwards compatibility for user's custom imports (explicit custom slot or documented per-character choice); resolve actual selection/status before rendering. Lazy load only the selected mode/model. On switch, cancel or drain previous renderer work, dispose textures/buffers/staging/device refs, reset pose and springs, retain voice/session/task context. Test switching model while speaking, muted, performing task, asleep, disconnected. Never close a microphone or restart live provider simply because model changes. Status: `prototype`, `candidate`, `verified_windows`, `owner_approved` + explicit production policy; technical verification and visual acceptance are separate flags. Keep Automatic out of preview assets. Do not mark a downloaded manifest as trusted production solely via a status string; require locally validated trusted shipped catalog/approved hash. No silent changes to settings.

## 3. Semantic pose mapping
The existing animator uses VRM expressions and current `Viseme` values. Map current inputs with generic defaults and optional custom targets. Use playback clock, not network packet receipt or assistant text, as source of speaking/closure. Never add a paid speech API for animation.

| Existing motion input | Current snapshot behavior | Production semantic target / action |
|---|---|---|
| `Viseme.Rest`, `Viseme.M` | no specific mouth morph | true neutral/closed contact; use optional custom closure, protect closure from happy/other mouth overrides |
| `Viseme.A` | aa | open ah, jaw/lip blend by measured `MouthOpen` |
| `Viseme.E` | ee + ih | spread ee; preserve natural teeth contact or gap; optional teeth/sibilant corrective only if audio class supports |
| `Viseme.O` | oh | rounded oh; optionally interpolate ou for round/u only where existing acoustic evidence can distinguish, not invent precise phonemes |
| `Viseme.F` | ih | custom `visemeFV` mapped to upper teeth/lower lip contact, fallback ih only for legacy import and disclosed |
| `Viseme.Big`, `Laugh`, `Yawn`, `Smile`, `Sad` | aa/oh + mood preset | separate jaw/open smile, laugh and emotion correctives; avoid summed deformations and unnatural held-open rest |
| `CompanionPose.Lid`, measured blink | blink with closed amount | combined blink or independent left/right shapes, eyelid follows iris contour, no eye clipping; test during happy pose |
| `Look`, brow/cheek/mood, head tilt/nod | gaze, preset emotion and head/spine | normalized eyes/neck/head with bounded range; custom concern/confusion where needed; blend independent face regions |
| `ShoulderL/R`, `ElbowL/R`, `HandL/R` | two-bone arm IK + fixed finger curl axis | rest-normalized arm target, calibrated shoulder scaling/pole and wrist orientation, palm/finger axes, garment collision correction |
| `BodyY`, `BodyLean`, breathing | hips and spine offsets | subtle posture, avoid bouncing/moving feet unnaturally; cap per model dimensions |

`VoiceShape` is acoustic classification (`Unknown`, `Silence`, `Closed`, `Open`, `Mid`, `Spread`, `Round`, `Teeth`, `Soft`), not exact phoneme sequence. Existing `LipSync.FromShape` is central. Do not claim phoneme-perfect real Urdu/English lip-sync from synthetic accuracy; report what was tested. Explicitly clear speech shapes immediately on actual playback stop/interruption; all modes must agree with the real voice state. Use duration/time normalized filters, smooth morph interpolation (3D does not overlay two painted lips) with collision-aware clamps; no excessive smoothing adding speech lag. Maintain existing latency, measured interruption closure <=100 ms target where feasible, old 67 ms synthetic result was historical 2D. Validate actual rendered frame timing including UI/GPU. If renderer cannot present quickly, downgrade visual quality, not audio latency.

Emotion and semantic mouth/eye channels can conflict. Compose blink, emotion, gaze and speech per VRM override rules; reserve corrective for actual lips contacting and avoid over-additive shape sums; test all critical pairings. Use `AvatarPoser` existing expression processing, not a second independent facial animation clock. Model-specific bindings stored in profile (expression name references, weights in 0..1, finite range; no direct executable script or vertex-index hacks). If the file lacks required semantic shape, mark unsupported/production gate fail, rather than silently mapping every emotion to happy. Preserve standard preset behavior on legacy models. Use the official VRM rules for normalized pose, eye look-at and `VRMC_springBone`, with correct evaluation order and tested constraint/spring behavior.

## 4. Retargeting and collision calibration
- Verify `AvatarAnimator` assumptions about T-pose palm directions, axes and handedness using actual rest matrices; derive measured shoulder/limb lengths, joint orientations, elbow pole vectors and local hand axes for each model. Do not hardcode Nova measurements for others. Keep VRM normalized rotation as semantic interface, then adapt to model-local bind basis. Use stable inverse/forward kinematics and clamp to reach, finite angles and natural limits. Handle near-zero distances, mirror left/right, avoid flip near singularity. Correct wrist orientation so palm faces out when waving and thumb-up is readable. Test fingers with open, point, fist, thumb and relaxed at both arms.
- Use actual head/neck/body collider geometry and hair/garment envelopes. Adjust IK targets using minimal correction to avoid torso, face, headphones and hair; preserve intended pose, report blocked gesture if geometry prevents it. Avoid body clipping and artificial elbows. Validate all swept motion, not just rest/endpoint. For different sleeve thickness, torso width, beard or long hair, provide data-driven collision offsets and rest targets. Do not create special cases `if id == ...` in engine. Keep original clips/gesture logic and update central behavior only for general defects.
- Secondary motion: VRM springs/colliders, clamped simulation delta, reset on sleep/visibility pause/device recreation, damped natural settling. Simulate coarse clumps/pendant, not expensive physics on every hair strand or fabric. Use per-model chain and collision tuning. Tests check no NaN, blowup, penetration, excessive sway or discontinuity after switch, 2-hour idle/task cycles and rapid state changes.

## 5. Camera and materials
Use `CinematicCharacter.ViewFor`/`QualityFor` extension, deriving defaults from model dimensions and camera safe volume. Avoid fixed head offset/distance for all figures: compute head/hair top, hip and wrist/raised-hand envelope, project at selected viewport and verify no clipping. Match apparent eye scale/line across family, not stretching a narrower or taller model. Preserve Studio pan/rotate/zoom. Each model gets material roles (skin, eye, hair, fabric, metal, accent, optional beard/glasses) mapped to existing shader extras/explicit names. Name-based tinting in source can stay for legacy import but production material roles prevent accidental tinting of skin/teeth or changing identity. Original asset textures unchanged by user tints, reset restores original. Keep high-quality approved palette, user personalization optional. Transparent composition, alpha/click-through and caption/confirmation bar must remain correct on different backgrounds, DPI, monitor changes, resize and fallback.

## 6. Performance and async design
No speculative engine replacement. First benchmark current D3D11 offscreen+readback, CPU morph, GPU skinning and UI update. For a candidate model, separately measure loader/decode, pose, morph upload, shadow pass, draw, readback and WPF copy, as well as UI dispatcher responsiveness. Optimize unchanged morph caching, avoid full-body morph arrays when only head deforms, reuse GPU buffers, reduce alpha overdraw, shadow resolution and update frequency, and use active/idle/hidden frame pacing. Use the actual playback clock and interpolate pose timestamps if frames skipped; a blink must not vanish entirely. If readback stalls exceed budget, try bounded latest-frame scheduling on render owner thread (no unbounded queue, no blocking UI/audio); single device context owner, clean handoff and device-loss handling. Consider existing `RenderTo` DirectComposition prototype only after evidence shows readback bottleneck on target GPU and solve transparent hit testing, window sync, topmost/focus and approval controls. Do not resurrect failed Helix architecture without new decisive evidence.

## 7. Reuse proof (Zara and future seventh character)
After Nova is artistically acceptable, load Zara with only asset+manifest/profile and shared generic pipeline. Run all same tests and visual scenes, then compare source diffs: list shared runtime files changed, their rationale and whether every change benefits all characters. A true reuse pass means no duplicated C# renderer, provider, state machine, animation class or ID-specific behavior branch; no new schema branch just for Zara. If a new capability is needed, add generic code and regression cases for both. Track authoring steps reused (rig/shape mapping, materials, exporter, camera, pose tests, evidence and QA tools) vs original character art created, not misleading code-line percentage alone. Verify two different manifests from same runtime and one synthetic onboarding fixture (new id; no code modification required). Provide a simple `add a character` guide with actual commands, validation results, asset licenses, configuration examples and rollback. No automatic production approval from manifest alone. Repeat for Ayaan/Kai/Sage/Rehan after identity decisions.
