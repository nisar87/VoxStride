# Third-party notices and licence audit (U12 slice A draft)

Status: **draft for the owner's licence review; not legal advice.** Generated evidence: `docs/release/sbom.json`
(CycloneDX 1.5, `python3 -I tools/Sbom/make_sbom.py`). The shipped file list comes from the Inno Setup compile log
of CI run 46516794316 (job 142194461619, commit `96b2e39`, 2026-11-30), saved as
`tools/Sbom/evidence/shipped-files-ci-46516794316.txt` (632 files); every one of them is explained by a component below
(generator reports 0 unexplained files).

How this was audited, and its limits:
- NuGet is blocked in this sandbox, so `dotnet list package --include-transitive` could not run here. Direct packages
  come from `Directory.Packages.props` and the csproj graph; transitive packages and versions come from the last
  machine-resolved SBOM (`VoxStride-0.10.0.spdx.json`, release v0.10.0) and from the DLL names in the CI payload.
  Packages added after v0.10.0 (the Vortice renderer) have **unresolved transitive versions** (marked below).
  CI can supply resolved versions: `make_sbom.py --dotnet-list TestResults/dependencies.json`.
- Licences were taken from package metadata already recorded in the repository, and for `Microsoft.Playwright` from
  its nuget.org page (checked 2026-12-01). Fetching the nuget.org pages for Vortice/SharpGen was not permitted in this
  session, so those rows rely on the repository's earlier record.

## 1. Shipped in the installer

| Component | Version | Licence | Evidence | Notice obligation / status |
|---|---|---|---|---|
| .NET runtime + Windows Desktop runtime (self-contained) | 10.0.15 | MIT | smoke test `dotnet: 10.0.15`; runtime files in payload | Include .NET's THIRD-PARTY-NOTICES. Native redistributables inside the runtime pack (`D3DCompiler_47_cor3.dll`, `PenImc_cor3.dll`, `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll`, `msquic.dll`) are covered by the runtime's own notices: **owner to confirm** |
| System.Speech | 10.0.0 | MIT | `Directory.Packages.props` | MIT notice |
| Microsoft.Data.Sqlite / .Core | 10.0.0 | MIT | props; v0.10.0 SBOM | MIT notice |
| SQLitePCLRaw.lib.e_sqlite3 (security pin) | 2.1.13 | Apache-2.0 | props (GHSA-2m69-gcr7-jv3q pin) | Apache-2.0 text |
| SQLitePCLRaw.bundle_e_sqlite3, .core, .provider.e_sqlite3 | 2.1.11 | Apache-2.0 | v0.10.0 SBOM | Apache-2.0 text |
| SQLite engine (`e_sqlite3.dll`) | unresolved | Public domain (`blessing`) | payload | none required |
| Microsoft.Playwright | 1.65.1 | **MIT** (the existing root `THIRD-PARTY-NOTICES.md` says Apache-2.0: wrong for the .NET package) | nuget.org page | MIT notice |
| Playwright driver package (`.playwright/package`) | bundled with 1.65.1 | Apache-2.0 | `LICENSE`, `NOTICE`, `ThirdPartyNotices.txt` in payload | NOTICE ships (ok) |
| **Node.js** (`.playwright/node/win32_x64/node.exe`) | unresolved | MIT (+ bundled OpenSSL, ICU, libuv, V8 … notices in its `LICENSE`) | payload | Its `LICENSE` ships. **Not listed in the root notices today (gap)** |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT | v0.10.0 SBOM, payload | MIT notice |
| System.ComponentModel.Annotations | 5.0.0 | MIT | v0.10.0 SBOM | MIT notice |
| Windows SDK .NET projection (`ocr\Microsoft.Windows.SDK.NET.dll`, `ocr\WinRT.Runtime.dll`, with VoxStride's own `ocr\VoxStride.Ocr.dll`; used only for Windows OCR and PDF page rendering, loaded in its own load context on the first OCR request) | from the .NET 10 SDK (`Microsoft.Windows.SDK.NET.Ref`), **version unresolved** | MIT (C#/WinRT); projection package licence **to confirm from the CI payload** | payload DLLs | MIT notice; version and licence to be filled from CI |
| winget-cli translated `show` field labels (137 short strings in `VoxStride.Core.Packages.WingetLabels`, from `Localization/Resources/*/winget.resw` at f311fc21) | 2026-12-01 | MIT (© Microsoft Corporation) | source file header | MIT notice |
| Vortice.Direct3D11, .D3DCompiler, .DXGI | 3.8.3 | MIT | props | MIT notice |
| Vortice.DirectX, Vortice.Mathematics, SharpGen.Runtime, SharpGen.Runtime.COM | **unresolved** | MIT (repository record) | payload DLLs | MIT notice; versions to be filled from CI |
| DejaVu Sans 2.37, **subset** embedded in `VoxStride.Core.dll` (U11-D: text in PNG diagrams, maps, compositions) | 2.37 | DejaVu fonts licence = Bitstream Vera Fonts licence (`Bitstream-Vera`, © 2003 Bitstream, Inc.) **and** Arev Fonts licence (`LicenseRef-Arev-Fonts`, © 2006 Tavmjong Bah, for glyphs imported from Arev); DejaVu changes public domain. Redistribution, modification and sale as part of larger software allowed; a modified font must not be named "Bitstream", "Vera", "Tavmjong Bah" or "Arev"; may not be sold on its own | `src/VoxStride.Core/Creative/Fonts/LICENSE-DejaVu.txt`; subset by fontTools from Debian `fonts-dejavu-core` 2.37 (source sha256 `ae7b7855…837280`) | Both copyright + permission notices must accompany it: ship the full `LICENSE-DejaVu.txt` text in the root notices (**to add before a commercial release**, like L-1) |
| Natural Earth 1:50m admin-0 countries and breakaway/disputed areas (country outlines for `create_map`, 2026-12-02), embedded in `VoxStride.Core.dll` as `Creative/Data/outlines-ne50m.txt.gz` | natural-earth-vector ca96624 (geojson), simplified to 0.02° by `tools/MapData/make_outlines.py` | Public domain (naturalearthdata.com terms of use) | `src/VoxStride.Core/Creative/Data/LICENSE-NaturalEarth.md` | None required; credited on every map that draws outlines |
| Inno Setup (installer engine inside the setup .exe) | 6.x (release fallback pins 6.7.1) | Inno Setup licence (commercial use permitted) | `installer/VoxStride.iss` | keep its copyright notice |
| Prototype Cinematic Nova `Assets/Characters3D/nova.vrm` (modified VRM1_Constraint_Twist_Sample v1.0.1, © 2022 pixiv Inc.) | — | VRM Public License 1.0 (redistribution + modification allowed, corporate commercial use allowed, credit not required) | `docs/licenses/cinematic-assets.md` | compatible; prototype art |
| Classic/premium 2D characters (XAML from `tools/CharacterArt`) | — | own | generator code in repo | — |
| Browser extension (`extension/`) | 1.2.0 | own; no third-party libraries | `extension/*` | — |
| **Application icon** `Assets/voxstride.ico` (+ `voxstride.png` resource) | — | **unknown** | added in `b36a33e` (2026-11-26) with no generator, source file or provenance note | **Finding L-3: unknown provenance, shipped** |

Not redistributed: Microsoft Edge/Chrome, UI Automation, Windows speech engines, Segoe UI fonts (system fonts; no
fonts are bundled), `d3dcompiler_47.dll` (in-box). No audio files ship; earcons are generated in memory.

## 2. Not shipped (tests, tools, CI)

xunit 2.9.3 and xunit.runner.visualstudio 3.1.5 (Apache-2.0), Microsoft.NET.Test.Sdk 18.12.0 (MIT) and its
TestPlatform/CodeCoverage packages; Vortice.DirectComposition, HelixToolkit.Wpf.SharpDX / .SharpDX.Assimp 3.1.2 (MIT;
Assimp BSD-3-Clause) in `tools/Avatar3D/RendererProbe`; Python art-tool packages (OpenCV headless Apache-2.0, Pillow
HPND, NumPy BSD-3-Clause, moderngl MIT); `imageio-ffmpeg` in the CI demo step (bundles an FFmpeg binary whose licence
is LGPL or GPL depending on the build; **CI-only, must never be shipped**); gitleaks 8.28.0 (MIT) in CI.

## 3. Character art status (none of it is in the installer today)

Recorded exactly from `docs/characters/`, `art/characters/*/` and `tools/AvatarArt/characters/*.json`. Nothing here
adds prompts, model versions or provenance that those files do not contain. SHA-256 of every master was re-checked
against its `SHA256SUMS.txt` (all OK, 2026-12-01).

| Asset | Status (profile JSON) | Provenance record | Gap |
|---|---|---|---|
| Nova master N1 `nova_master_neutral.png` (`95b57618…b851c`) | Owner-approved 2026-11-30 | ChatGPT image generation; "DALL-E generation metadata (specific model version not verified)"; generation ID and prompt recorded in `nova_provenance.txt` | Model version not verified; rights = AI-output terms |
| Nova `nova_eyes_closed.png` | Owner-approved N2 asset | Owner-supplied, composited onto the master (`kit/PROVENANCE.md`) | as master |
| Nova five mouth shapes | Development assets, "needs correction" (`asset_tracker.csv`) | Owner-supplied batch 2026-11-30 | not final art |
| `nova_review.vxart` | Review build, not shipped | built by `kit_build.py` from the above | — |
| Zara master (`9c5368ae…`) | `approved` (owner decision 2026-11-30) | ChatGPT image generation; "model version, exact original generation prompt and selected cutout generation ID are not recoverable" | **No prompt/ID/model** (provenance file now records the 2026-11-30 21:10 approval and hash) |
| Sage master (`8c3173f6…`) | `approved` (owner decision 2026-11-30) | same wording as Zara | **No prompt/ID/model** (provenance file updated likewise) |
| Ayaan, Kai masters | `received_candidate` | same wording | same gaps |
| Rehan master | `replacement_requested` (kept for reference only) | same wording | same gaps |
| `tests/fixtures/artistic/nova-fixture.vxart` | test fixture, `shippable: false` | crop of an owner reference image | must never ship |
| `docs/design-references/cinematic/` (20 PNG) | reference only | "AI-generated concept boards" supplied by the owner; generator and terms not recorded | reference only |

## 4. Licence compatibility with closed-source commercial distribution

- **No GPL/LGPL/AGPL or non-commercial licence** in the shipped set. All shipped licences are MIT, Apache-2.0, public
  domain, Inno Setup, VRM-1.0 (corporate commercial use allowed) or the DejaVu font licence (Bitstream Vera + Arev; U11-D font subset).
- **L-1 Notices incomplete.** MIT and Apache-2.0 require the licence/copyright text to travel with binaries. The
  shipped root `THIRD-PARTY-NOTICES.md` lists components but includes no licence texts, omits Node.js and the Playwright
  driver, and misstates Microsoft.Playwright's licence. Fix before a commercial release: replace it with this list plus
  the full MIT and Apache-2.0 texts and the upstream copyright lines (copied from the packages, not retyped).
- **L-2 AI-generated character art.** All six masters are AI-generated images. Rights depend on the generating
  service's output terms; exclusive ownership is not guaranteed (already noted in `docs/licenses/artwork-driven-assets.md`).
  For five of them the prompt, generation ID and model version are not recoverable. Owner/legal decision required before
  any of them ships. (The Zara/Sage status mismatch between profile JSON and provenance files is resolved on this branch.)
- **L-3 App icon provenance unknown** (shipped since v0.2). Owner to confirm who made it, or replace it with an icon of
  recorded origin.
- **L-4 Product licence.** `LICENSE` allows only personal use of the installer by individuals. Selling or licensing
  VoxStride commercially needs an end-user licence agreement and terms (owner decision). The source repository is public;
  the licence text says "proprietary", but anyone can read the code.
- **L-5 Provider terms.** Claude, Gemini and OpenAI are called with the user's own keys (BYOK); each provider's API terms
  bind the key owner. The owner should review whether these terms allow use inside a product sold to third parties
  (links are shown in the app's Privacy page, `MainWindow.xaml:625`).
- **L-6 Existing SPDX SBOM scope.** `scripts/New-Sbom.py` (attached to releases) lists every solution package,
  including test-only xunit packages, with `NOASSERTION` licences, and omits Node.js, the Playwright driver, the .NET
  runtime and assets. **Authoritative for licence/distribution review: the CycloneDX SBOM from `tools/Sbom/make_sbom.py`.**
  `New-Sbom.py` now also calls it with CI's resolved package list and writes `<name>.cdx.json` next to the SPDX file
  (CI: `TestResults/VoxStride.cdx.json` in the uploaded artifact; release: `artifacts/VoxStride-<v>.cdx.json`, not yet
  uploaded as a release asset because `release.yml` was not changed). `docs/release/sbom.json` is the offline snapshot.
