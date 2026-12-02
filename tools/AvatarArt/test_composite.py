"""composite.py turns a drifting, shifted, opaque generator edit into an exact face composite that kit_check accepts.
    python3 -I tools/AvatarArt/test_composite.py"""
import os, sys, tempfile, json, shutil
import numpy as np
from PIL import Image, ImageDraw
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE)
import composite, kit_check, kit_spec

prof = kit_spec.load_profile("nova")
master = os.path.join(HERE, "..", "..", "art", "characters", "nova", "master", prof.master)
tmp = tempfile.mkdtemp(prefix="composite-"); kit = os.path.join(tmp, "kit"); os.makedirs(kit)
shutil.copy(master, os.path.join(kit, prof.master))
M = Image.open(master).convert("RGBA"); W, H = M.size
raw = Image.new("RGB", (W, H), (235, 235, 238)); raw.paste(M, (3, -2), M)                      # opaque background, shifted 3,-2
a = np.asarray(raw).astype(np.int16); a = np.clip(a + np.random.default_rng(1).integers(-6, 7, a.shape), 0, 255).astype(np.uint8)  # colour drift everywhere
raw = Image.fromarray(a); x0, y0, x1, y1 = composite.area_box(prof, "mouth_A", W, H)
ImageDraw.Draw(raw).ellipse([x0 + 40 + 3, y0 + 35 - 2, x1 - 40 + 3, y1 - 30 - 2], fill=(120, 40, 50))   # the "open mouth"
rp = os.path.join(tmp, "chatgpt_raw.png"); raw.save(rp)
rep = composite.composite(rp, "nova_mouth_A.png", "nova", master, os.path.join(kit, "nova_mouth_A.png"))
failures = []
if abs(rep["shift"][0] - 3) > 0.6 or abs(rep["shift"][1] + 2) > 0.6: failures.append(f"shift not found: {rep['shift']}")
out = np.asarray(Image.open(os.path.join(kit, "nova_mouth_A.png")).convert("RGBA")).astype(int); m = np.asarray(M).astype(int)
inside = np.zeros((H, W), bool); inside[y0:y1, x0:x1] = True
if np.abs(out[~inside] - m[~inside]).max() != 0: failures.append("pixels outside the edit area changed")
if not np.array_equal(out[..., 3], m[..., 3]): failures.append("transparency differs from the master")
if np.abs(out[inside] - m[inside]).max() < 30: failures.append("the edit area did not change")
print("FAILED:\n- " + "\n- ".join(failures) if failures else "PASSED"); sys.exit(1 if failures else 0)
