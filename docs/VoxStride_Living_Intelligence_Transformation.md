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
_Not started._

## Phase 4: renderer integration and animation layers
_Not started._

## Phase 5: other characters and picture mode
_Not started._

## Phase 6: floating bar, captions and task cards
_Not started._

## Phase 7: Control Center
_Not started._

## Phase 8: Companion Studio and settings
_Not started._

## Phase 9: themes, accessibility and motion
_Not started._

## Phase 10: optimization and regression
_Not started._

## Phase 11: documentation and screenshots
_Not started._
