# Artwork-driven character assets: licence and provenance record

| Asset | Source | Licence / rights | Shipped? |
|---|---|---|---|
| `src/VoxStride.Desktop/Assets/Characters2D/nova.vxart` | **Technical fixture**: built by `tools/AvatarArt/nova_fixture.py` from a crop of `01_Nova_Cinematic_Hero.png` in the owner's `VoxStride_Cinematic_Design_References.zip` | Owner reference material, internal development only. Provenance in the package says `technical-fixture`, `shippable: false` | Copied to the build for the opt-in preview mode only. **Must be replaced by owner-approved master art before any release.** |
| `tools/AvatarArt/*.py` | Original VoxStride code | Project licence | Dev tools (not shipped) |
| `VoxStride.Core.Artistic`, `D3DArtisticRenderer` | Original VoxStride code | Project licence | Shipped |
| OpenCV (`opencv-python-headless`), Pillow, NumPy, moderngl | Dev-time Python packages for the art tools | Apache-2.0 / HPND / BSD / MIT | Not shipped |

Evaluated, not adopted (nothing downloaded beyond the repositories):

| Project | Licence | Reason |
|---|---|---|
| See-through | Apache-2.0 (weights on Hugging Face; terms to be checked before use) | Needs an 8–16 GB GPU |
| Qwen-Image-Layered | Apache-2.0 | GPU |
| Inochi2D | BSD-2 | D/OpenGL; our D3D path is simpler to host |
| TripoSR | MIT | GPU |

The Figma image generator is paid (AI credits) and was **not** used.
