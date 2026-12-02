# Premium Artistic 2.5D — consolidated character completion plan (owner direction 2026-12-03)

Primary character experience = **premium Artistic 2.5D** from the approved masters. 3D is paused
(`3D_RESUME_REQUIREMENTS.md`). Order: **Nova → Zara (reuse proof) → Sage → Rehan → Ayaan → Kai**.
No character is declared complete from automated tests alone: each needs a real Windows recording and the owner's approval.

## 1. What exists today (inspected at main `8404755`)
| Layer | Where | State |
|---|---|---|
| Layered 2.5D rig (painted layers as deformable meshes, named parameters) | `Core/Artistic/ArtisticRig.cs`, `.vxart` packages | implemented, shared by all characters |
| Face/motion driver (blink, saccades/gaze, visemes, smile/laugh, concern/surprise/confusion/thinking, tilt/turn, breathing, shoulders, springs) | `Core/Artistic/ArtisticFaceDriver.cs`, `ExpressionComposer.cs` | implemented; driven by the shared `CompanionMotion` / `NaturalMotion` (same states as 3D) |
| Renderer + frame gate | `Render3D/D3DArtisticRenderer.cs`, `ArtisticFrameGate.cs` | implemented (skips unchanged frames) |
| App integration, Studio, self-test, desktop recording | `Desktop/ArtisticCharacter.cs`, `CompanionSelfTest.Artistic.cs`, CI | implemented; CI records the real window |
| Kit build/QA tools | `tools/AvatarArt/` (`kit_build.py`, `kit_check.py`, `kit_qa.py`, `charkit.py batch … --install`) | implemented |
| Per-character data | `tools/AvatarArt/characters/<id>.json`, `art/characters/<id>/landmarks.json`, positioning guides | **all six present** → onboarding is configuration + art only |
| Nova package | `art/characters/nova/build/nova_review.vxart` (master + approved blink + 5 development mouths) | review build, **not shipped** |
| Mode labels | Artistic 2.5D currently shown as "preview, test art"; Classic is default | to change when Nova passes |

## 2. Capability matrix (code vs. what is visible with approved art)
| Requested capability | Code | Visible with approved art today | Blocked by |
|---|---|---|---|
| Natural blinking, eye movement | yes | Nova yes (approved blink); others no | eyes_closed for 5 characters |
| Accurate lip sync | yes (visemes A/E/O/FV/M/rest/smile) | Nova with development mouths | production mouths for all six |
| Smiling and laughter | yes | Nova (development smile_open) | smile_open production art |
| Concern, surprise, confusion, thoughtful | yes (brow/lid/mouth parameters) | partial: needs eyes_wide + concerned | eyes_wide, concerned |
| Smooth transitions | yes (springs, composer) | yes | — (verify in recordings) |
| Head tilt/turn within limits | yes | yes (mesh deformation of master) | quality limit set by hair_back layer |
| Breathing, shoulders | yes | partial: arms are painted on the torso | arms_removed (separate arm layers) |
| Wave, thumbs up, talk hand | yes (gesture poses) | **no** | wave, thumbs_up, talk_hand |
| Independent hair and accessory motion | hair springs yes; accessories **to verify** | **no** (hair is one layer with the face) | hair_back; pendant layer (new request) |
| Reactions to conversation/task/success/failure | yes (states from `CompanionMotion`: listening, thinking, working, speaking, celebrate, error) | yes, face-only | gesture art for full body language |
| Non-repetitive idle | NaturalMotion idle glances/blinks; **variety/no-repeat rules to verify** | yes | — (engineering, M1) |

## 3. Exact missing/defective assets per character
Pixel edit areas and per-file instructions: `OUTSTANDING_ARTWORK_REQUESTS.md` (Nova tables) and
`premium_2026-11-30/<id>_asset_requests.md` (measured on each master).
| Character | Master | Have | Missing / defective |
|---|---|---|---|
| Nova | approved `95b57618…` | eyes_closed (approved) | **defective (dev only):** mouth_A, O, E, FV, smile_open. **Missing:** eyes_wide, concerned, arms_removed, hair_back, wave, thumbs_up, talk_hand, **pendant_removed (new)** |
| Zara | approved `9c5368ae…` | — | all 13 + pendant/earring layer if any accessory should swing |
| Sage | approved `8c3173f6…` | — | all 13 (crystal earrings untouched in mouth edits; long hair_back) |
| Rehan | replacement requested | — | **new master first** (buttons, groomed beard, Nova framing), then 13 |
| Ayaan | candidate (glasses + jacket accepted, face style pending) | — | owner approval of master, then 13 |
| Kai | candidate (style pending) | — | owner approval of master, then 13 |

New request for accessory motion: `<id>_pendant_removed.png` — the exact master with only the pendant and its chain removed
and the top/skin behind reconstructed (edit area = pendant bounding box + 20 px). The pendant layer is then cut from the
master itself (no new pendant art). Headphones stay rigid with the head (correct physically).

## 4. Artwork batches (owner generates; each batch = master + edit regions + instructions + expected result)
| Batch | Contents | Expected outcome / acceptance |
|---|---|---|
| **A — Nova face finals** | mouth_A, mouth_O, mouth_E, mouth_FV, mouth_smile_open, eyes_wide, concerned | single 1024×1536 images, only the edit area changed; `kit_check.py` passes (alpha and outside-area pixels identical); owner accepts in recordings |
| **B — Nova body + layers** | arms_removed, hair_back, wave, thumbs_up, talk_hand, pendant_removed | arms and hair become separate moving layers; three gestures; pendant swings independently |
| **C — Zara (reuse proof)** | 13 files + pendant_removed if applicable | Zara runs with **zero** new animation code (only profile/landmarks/layers) |
| **D — Sage** | 13 files | as C |
| **E — Rehan master** | replacement master (spec in OUTSTANDING_ARTWORK_REQUESTS §3) | owner approves master → then 13 files |
| **F — Ayaan, Kai** | owner decision on masters → 13 files each | as C |
Delivery: one ZIP per batch → `python3 -I tools/AvatarArt/charkit.py batch <zip> --profile <id> --install`.

## 5. Milestones and verification (every milestone: implement → tests → real Windows recording → fix → perf + voice latency → CI → commit)
| Milestone | Work | Unblocked now? |
|---|---|---|
| **M1 Nova engineering** | audit idle variety (no identical idle beat twice in a row, randomised intervals), reaction mapping for success/failure/task states, accessory (pendant) layer support in rig format + spring, mouth transition timing vs. audio (lip-sync offset measured in the recording), labels | **yes** — code + CI recordings with the current review art |
| M2 Nova face finals | integrate Batch A, re-record, tune deformation parameters | after Batch A |
| M3 Nova body | integrate Batch B: separate arms, gestures, hair_back, pendant | after Batch B |
| M4 Nova acceptance | 2-hour soak, idle memory ≤ 180 MB, startup within gate, voice responsiveness unchanged, owner review of recordings → ship package, rename mode from "preview, test art" | after M2+M3 + owner |
| M5 Zara | Batch C, profile only, reuse report (diff shows no animation-code changes) | after Batch C + M4 |
| M6 Sage, Rehan, Ayaan, Kai | batches D–F, same process | after each batch |
| M7 Combined | switching between six characters, mode matrix, final report, CI test installer (no release unless asked) | last |

## 6. Rules kept
Approved masters are never modified (Nova `95b57618…b851c`). No procedural substitute art when quality cannot be reached —
request the asset instead. No per-character animation code. Microphone and desktop-intelligence corrections untouched.
No purchases, paid services, subagents or automatic releases.
