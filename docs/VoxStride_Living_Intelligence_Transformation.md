# VoxStride: Living Intelligence transformation

This document is the plan and the running record of the visual transformation the owner asked for on 29 November 2026: a premium, expressive companion character, a new interaction bar and captions, a redesigned Control Center and Companion Studio, and three themes. Each phase below is updated as it finishes, with evidence.

**Ground rules (from the brief and CLAUDE.md):**
- This is a visual and experience change. The conversation, tools, ToolBroker, approvals, security policies, settings and installer must not regress. Animation events can never authorize anything.
- Performance gates stay: idle CPU below 2% and idle working set below 180 MB (installed-app check on CI). Interruption still stops speech at once.
- No purchased assets, no new licence obligations. **No release is published without the owner's authorization**; verified work is committed to `main`.
- Evidence is labelled: **CI** (automated, Windows Server runner, software rendering, no GPU), **unit** (local test harness), or **owner's PC** (still needs a real test).

---

## Phase 1: audit, baselines, research

### What exists (audit of `main` at 822274e)
| Part | State |
|---|---|
| `CompanionWindow.xaml` (298 lines) | One transparent layered WPF window. The character is drawn from about 60 vector shapes in a 240×300 canvas: hoodie, neck, head with headphones, hair from character brushes, eyes (sclera, iris, pupil, highlight, scale-to-blink lids), brows, nose, cheeks, smile path and open-mouth ellipse, two-joint arms with round hands, thinking dots, and an effects layer. Below it: status pill, speech bubble with Yes/No, input bar (mic, text box, send, menu). |
| `CompanionWindow.xaml.cs` (590 lines) | A `DispatcherTimer` at 25 fps while active and about 7 fps at rest. Values are snapped so idle frames don't redraw. Lip sync comes from the real output level (`LiveCompanion.OutputLevel`), and the pupils follow the cursor. |
| `CompanionMotion.cs` (380 lines, Core) | Renderer-neutral logic: states, gestures (wave, nod, hop, shrug, celebrate, thumbs-up, giggle, yawn, stretch, glance, heart hands), moods from text, active-listening nods, talking hands, idle life, sleep, two-joint IK. Fully deterministic, with 21 unit tests. |
| `CompanionCharacters.cs` | Six characters. Each is a palette plus a hair choice plus a voice and personality on the same face. Ids: nova, ayaan, zara, kai, sage, rehan. |
| Picture avatar | Any PNG, JPG or GIF in a round frame with a glow; it breathes, leans and bounces. |
| `MainWindow.xaml` (376 lines) | A tabbed settings window with standard WPF controls. |
| Self-test | `--companion-selftest` renders states, gestures and characters, then drives a scripted live conversation through the real tools (13 checks). CI prints the pictures as base64. |

**Weaknesses against the brief.** It's one face for all six characters. The shapes are flat with no lighting model, the arms are tubes with round "hands", and the mouth is a curve or an ellipse with no visemes. There's no hair or secondary motion and no shoulders. The bar is plain and the settings are ordinary tabs.

### Baselines (CI run on 822274e, installed app, Windows Server 2025 runner, WARP software rendering)
| Measure | Value | Gate |
|---|---|---|
| Idle CPU (companion visible, 60 s) | 0.51% (earlier runs 0.46 to 0.89%) | below 2% |
| Idle working set | 163 MB | below 180 MB |
| Smoke startup | 176 ms to first ready signal | n/a |
| Acknowledgement latency p95 (smoke) | 8.5 ms | existing latency gates |
| Live barge-in | stops voice (self-test `barge-in-stops-voice`) | must stay |

GPU use and integrated vs. dedicated graphics **can't be measured on CI** (no GPU). These need the owner's PC (marked below).

**Working-set headroom is only about 17 MB.** Every new layer, bitmap cache and brush counts.

### Rendering technology research
| Option | Quality possible | Fits a transparent WPF window? | Assets | Licence or cost | Verdict |
|---|---|---|---|---|---|
| **Layered WPF vector (2.5D)**: many shaded layers, radial lighting, bitmap-cached static parts | High for a stylized character if the art is rich | Yes, native | Authored as SVG layers and converted to XAML at build time | None | **Chosen** |
| GPU 2D via Direct2D/Win2D in an HwndHost | High | **No**: WPF can't mix Direct3D pixels into per-pixel-transparent windows ("airspace") | Same art | None | Rejected: airspace |
| Rive (`rive-runtime`, MIT) | Excellent | Same airspace problem (renders with D3D11/12); would need a second composition window or GPU-to-CPU copies each frame | Needs `.riv` files authored in the Rive editor (a hosted design tool) | Runtime MIT | Rejected for now: authoring tool and airspace |
| Spine skeletal | Excellent | Same airspace problem | Spine editor | **Paid**: distributing Spine Runtimes needs a Spine Editor licence | Rejected: purchase needed |
| Live2D Cubism | Excellent for faces | Native SDK, airspace problem | Cubism Editor models | Free for individuals and small businesses (annual sales under 10 million yen); otherwise a publication licence | Rejected: authoring tool, airspace, future licence risk |
| WPF `Viewport3D` | Medium (no skinning or shaders) | Yes | Hand-built meshes | None | Rejected: quality ceiling below 2.5D vector |
| VRM/glTF in WebView2 + three.js | High | WebView2 can be transparent, but it is a full Chromium (typically 100 MB+ more memory) | VRM models (each has its own licence) | Model-dependent | Rejected: breaks the 180 MB gate |
| Game engine (Unity/Godot overlay) | High | Separate process window | Models | Engine terms | Rejected: weight not justified |

**Decision.** Stay in WPF and replace the art, not the engine:
1. Characters are designed as **layered SVG** (one group per moving part: hair back, body, shoulders, upper and lower arms, hands with finger poses, neck, head, face shading, eyes as several layers, lids, brows, mouth visemes, hair front with separate strands, headphones, accessories). The art is checked locally with `rsvg-convert` and converted to WPF drawing resources by a build-time tool, so the art can be refined without hand-editing XAML.
2. The **rig** (pivot points, layer names) is data, separate from the drawing, so `CompanionMotion` poses stay renderer-independent.
3. **Static layers are bitmap-cached** (`CacheMode=BitmapCache`) so rich gradients cost nothing per frame. Only the moving layers are re-composed.
4. Lighting is baked into the art (key light from the upper left, warm rim light, soft ambient occlusion), with a few live highlight layers (eye glints, headphone light) driven by state.

Sources: Spine Runtimes licence and Editor licence (esotericsoftware.com); Live2D SDK release licence (live2d.com); Rive runtime README and licence (github.com/rive-app/rive-runtime); WPF layered-window and airspace documentation (learn.microsoft.com).

---

## Phase 2: concepts and prototypes
Three directions were drawn as real layered artwork (SVG, rendered with `rsvg-convert`) using only features the WPF pipeline can reproduce: paths, linear and radial gradients with focal points, clipping, opacity and blur.

![Concepts](images/living/concepts.png)

| | A: Cinematic stylized | B: Futuristic digital human | C: Luxury AI mascot |
|---|---|---|---|
| Expressiveness | Large eyes with iris depth, lids, brows and lips: every emotion reads at 200 px | Small realistic eyes read poorly at desktop size; leans toward the uncanny | Light-line eyes and mouth: clear, but a limited range |
| Distinct characters | Faces, hair, clothes and accessories can all differ | Possible, but needs a much finer finish to avoid looking plain | Six robots would look like one product in six colours |
| Animation feasibility | Layers map onto the existing rig (head, eyes, lids, brows, mouth, arms) | Same rig, but needs subtle motion that is hard to make convincing | Easiest |
| Cost to render | About the same for all three (vector layers, static parts cached) | | |

**Chosen: A, cinematic stylized**, taking C's luminous accents (light trims, glows) for the effects. The prototype for the renderer is the app itself: the WPF vector pipeline renders this art through the companion self-test on CI. The other technologies were ruled out in Phase 1 (airspace, paid licence, or authoring tools that aren't available here), so no throwaway prototype was built for them.

## Phase 3: flagship Nova
**Done.** Commits bc217c0, d20c577.

- Nova is drawn as layered vector art (`tools/CharacterArt`): an SVG per character, built from a shared rig (240 x 300 drawing, head pivot, two-bone arms, named layers) and converted to XAML by `svgxaml.py`. The XAML is compiled into the app as BAML, so nothing is parsed at run time.
- Face: separate open, happy (curved) and closed eyes with lids and irises; tiltable brows; blush; 11 mouth shapes (rest, smile, big, sad, A, E, O, M, F, laugh, yawn). Hands: relaxed, open, thumbs-up, pointing and fist, so a thumbs-up has a real thumb.
- Hair, fringe and side locks are separate layers that sway on a spring; headphones carry LEDs that pulse with the state colour.
- Previews: `python3 tools/CharacterArt/build.py --preview` renders every character and expression locally (rsvg-convert). **CI** renders the real app in every state (`companion-states.png`, `companion-gestures.png`).

## Phase 4: renderer integration and animation layers
**Done.** Commits bc217c0, d20c577, 9c07989.

- `CharacterRig` (Desktop) loads a character and applies a `CompanionPose`. The pose is renderer-independent: it is computed in Core by `CompanionMotion` and unit-tested without WPF.
- Layers: base state pose, gestures on top (greeting wave, thinking hand-to-chin, thumbs-up, clap, shrug, laugh, bow, sorry), mood from the words being spoken, active-listening nods while the user talks, breathing, blinking and gaze. Arms use two-bone IK; hands and hair use critically-damped springs, sub-stepped so a slow frame can't make them fly.
- Lip sync comes from the real audio: `LipSync.Analyse` measures loudness and brightness per 40 ms of the voice being played, `WaveOutStream` reports the window playing now, and `LipSync.Choose` picks the mouth shape. When the user interrupts, the audio stops and the mouth closes with it (self-test `barge-in-stops-voice`).
- Celebrations happen only after a change that was independently verified (`ToolFinished(ok && verified)`); failures get a sorry, unverified results a neutral nod. They vary (cheer, clap, thumbs-up, little dance, sparkle) and never repeat back to back.
- **Unit:** `CompanionMotionTests`, `LipSyncTests`, `MotionStyleTests`. **CI:** gesture sheet in the real app.
- Memory: runtime XAML parsing cost 173.6 MB idle; compiled BAML brought it to 169.5 MB (**CI**).

## Phase 5: other characters and picture mode
**Done.** Commit 9c07989.

- Ayaan, Zara, Kai, Sage and Rehan are redrawn with their own faces, hair (crop, bun, spiky, long, wavy), clothes (cardigan, blouse, hoodie, coat, kurta), accessories (glasses, earpiece, classic or studio headphones), stubble, beard and freckles. Ids, voices and personalities are unchanged.
- Each has its own body language (`MotionStyle`): energy, tempo, how much they talk with their hands, head tilt, their own celebration, idle habit and smile.
- "Your own picture" mode is kept and still animates (breathing, bob, squash while talking).
- **CI:** `companion-characters.png` shows all six plus the picture avatar; self-test `characters` checks six distinct voices.

## Phase 6: floating bar, captions and task cards
**Done.** Commits dded9c7, 43f0d31, 2e71b2d.

- Glass capsule bar: a mic orb with vector icons (mic, muted, send, more), a ring that follows the user's voice, a live waveform from the real audio levels, the text box and a sheen. The bar fades slightly when idle.
- Captions: glass bubble with the speaker's name and dot, sliding in; approval questions keep their two buttons ("Yes, go ahead" / "No").
- Task cards: icon, title, status and details from the tool's real result. A card says "Done" only for verified changes, "Done, not verified" otherwise, and shows the failure message on errors. There is no fake progress bar.
- **CI:** `companion-themes.png` includes the unverified and failed cards. Every approval self-test still passes (spoken yes, careful mode, context-only turns).

## Phase 7: Control Center
**Done.** Commits f890e4e, b567de9, fa568db, 2d43875, 03962ce.

- Ten sections with icons: Overview, Companion Studio, AI models and providers, Voice and conversation, Activity and history, Memory and personality, Integrations, Privacy and security, Appearance and performance, System and diagnostics. All existing settings and controls were kept (same names and handlers) and moved into the matching section.
- Overview: a portrait of the chosen character, what it is doing, which AI does tasks, which microphone is in use, and Start talking / Show the companion / Companion Studio buttons, above the existing command box and activity.
- The Control Center is now built the first time it is opened, so a companion-only session doesn't carry it in memory. The Overview portrait is a still bitmap, not a live vector tree.
- **CI:** `control-center.png` renders every section; self-test `control-center`.

## Phase 8: Companion Studio and settings
**Done.** Same commits as phase 7.

- A large animated stage, a gallery of all six characters (hover wakes them up), and demo buttons: greeting, speaking, listening, thinking, working, celebrate, laugh, thank you, sleep and "hear the voice". **Demos only animate; nothing runs on the PC.** The stage drives a private `CompanionMotion` with a synthetic voice level; no microphone, AI or tool is touched.
- The stage timer runs only while the Studio is open and visible; leaving the page or hiding the window stops it and frees the preview art.
- Voice, personality, size and idle opacity are set here. Saving re-applies the look to the floating companion at once.

## Phase 9: themes, accessibility and motion
**Done.** Commits dded9c7, 2e71b2d, fa568db.

- Aurora Glass (default), Pearl Intelligence (light), Obsidian Luxe (dark gold) and Follow Windows. The theme is chosen on Appearance with live swatches and applies immediately to the companion and the Control Center. The Windows theme is only read, never changed.
- Contrast: buttons use a solid accent chosen for at least 4.5:1 with their text. **CI** self-test `contrast`: Aurora button 5.2 / text 8.8, Pearl 5.3 / 6.3, Obsidian 9.4 / 7.8.
- Accessibility: gallery and theme cards have screen-reader names; keyboard navigation is the standard WPF one. Reduced motion turns off idle gestures and floating effects; an intensity slider scales all motion.

## Phase 10: optimization and regression
**In progress.** Measured on **CI** (installed app, idle 60 s, Control Center visible):

| Commit | Idle CPU | Idle working set |
|---|---|---|
| 822274e (baseline) | 0.51% | 163 MB |
| d20c577 (BAML art) | n/a | 169.5 MB |
| 2e71b2d (themes, single theme load) | 1.02% | 168.3 MB |
| b567de9 (Control Center + Studio) | 1.09% | 175.6 MB |
| 2d43875 | 1.07% | 176.5 MB |
| 03962ce (lazy Control Center, still Overview portrait) | 0.91% | 176.4 MB |

The working set is under the gate but with only about 3.5 MB of headroom. Most of the growth since the baseline is the art and the larger Control Center; further savings would mean dropping effects or pages, which I left for the owner to weigh.

Fixes along the way: a sleeping effect counted as "animating" (idle CPU 3.6% before the fix); a double Fluent theme load (179.8 MB before the fix); an unstable hair spring at slow frames.

Regression found and fixed: cancelling a run while the AI was stalled kept the wait loop spinning and publishing until the AI answered, and a late tool call could still run. A cancel now stops waiting at once (commit ffaaafe, test `L03_SlowProviderShowsWaitingStatusAndCancelPreventsLateActions`).

**Needs the owner's PC:** GPU use, integrated graphics, high-DPI sharpness, real microphone and speakers with lip sync, and a long session's memory.

## Phase 11: documentation and screenshots
**Done.** Screenshots in `docs/images/living/` come from the installed app on CI (`scripts/Test-Installer.ps1` prints them): `companion-states.png`, `companion-gestures.png`, `companion-characters.png`, `companion-themes.png`, `control-center.png` (every section) and `control-center-themes.png`. README and `progress.md` point here.

Also adjusted from the screenshots: resting arms now hang almost straight (bent elbows read as hands on hips).

### What still needs the owner's PC
- How it looks and feels at your screen's scaling, on your graphics card, with your microphone and speakers (lip sync timing, waveform).
- GPU and memory over a long session.
- Whether the three themes, the Studio and the new layout feel right. Nothing is released until you say so.

## Released
Released as 0.10.0 with the owner's authorization on 29 November 2026.
