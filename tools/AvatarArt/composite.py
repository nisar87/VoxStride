"""Turn a raw image-generator edit (e.g. ChatGPT) into an exact kit file: aligned to the master, only the measured edit
area taken, everything else the master's own pixels. Works for any character (profile-driven).

    python3 -I tools/AvatarArt/composite.py <raw.png> <kit-file-name> [--profile nova] [--master <master.png>] [--out <file>]

e.g. composite.py chatgpt_ah.png nova_mouth_A.png  ->  nova_mouth_A.png that kit_check accepts as an exact composite.
- Size: a raw image of another size is resized to the master's canvas (same aspect expected; refused otherwise).
- Alignment: whole-image translation by phase correlation outside the edit area (generators shift by a few pixels).
- face: colour from the raw image inside the area (soft 6 px edge kept inside the area), transparency = master's.
- body-pose / body-layer: inside the area the raw image's colour AND transparency (it must be a transparent PNG).
- separate-layer (back hair): the raw image as it is (transparent PNG, master canvas).
"""
import argparse, json, os, sys
import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE)
import kit_spec


def area_box(prof, suffix, W, H):
    e = next(k for k in prof.data["kit"] if k["suffix"] == suffix)
    if not e.get("region"): return (0, 0, W, H)
    x0, y0, x1, y1 = e["region"]
    return (int(round(x0 * W)), int(round(y0 * H)), int(round(x1 * W)), int(round(y1 * H)))


def soft_mask(W, H, box, feather):
    import cv2
    m = np.zeros((H, W), np.float32); x0, y0, x1, y1 = box
    m[y0 + feather:y1 - feather, x0 + feather:x1 - feather] = 1
    if feather > 0: m = cv2.GaussianBlur(m, (0, 0), feather / 2)
    inside = np.zeros_like(m); inside[y0:y1, x0:x1] = 1
    return m * inside                                    # never reaches outside the area


def align(master, raw, box):
    """Shift (dx, dy) that best puts raw on master, measured outside the edit area."""
    import cv2
    g = lambda a: cv2.cvtColor(a[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    a, b = g(master), g(raw); x0, y0, x1, y1 = box
    w = np.ones_like(a); w[y0:y1, x0:x1] = 0
    if w.mean() < 0.2: return 0.0, 0.0                   # whole-canvas edits: nothing stable to align on
    (dx, dy), _ = cv2.phaseCorrelate(a * w, b * w)
    return dx, dy


def composite(raw_path, name, profile="nova", master_path=None, out=None):
    import cv2
    prof = kit_spec.load_profile(profile)
    suffix = name[len(prof.prefix) + 1:-4] if name.endswith(".png") else name
    kind = prof.kind(suffix)
    master_path = master_path or os.path.join(HERE, "..", "..", "art", "characters", prof.id, "master", prof.master)
    M = np.asarray(Image.open(master_path).convert("RGBA")).copy(); H, W = M.shape[:2]
    R0 = Image.open(raw_path).convert("RGBA")
    if abs(R0.width / R0.height - W / H) > 0.01: raise SystemExit(f"{raw_path}: aspect {R0.width}x{R0.height} differs from the master {W}x{H}; regenerate in the same framing")
    R = np.asarray(R0.resize((W, H), Image.LANCZOS) if R0.size != (W, H) else R0).copy()
    box = area_box(prof, suffix, W, H)
    dx, dy = align(M, R, box)
    if abs(dx) > 0.25 or abs(dy) > 0.25:
        R = cv2.warpAffine(R, np.float32([[1, 0, -dx], [0, 1, -dy]]), (W, H), flags=cv2.INTER_LANCZOS4, borderMode=cv2.BORDER_REPLICATE)
    if kind == "separate-layer":
        out_img = R
    else:
        m = soft_mask(W, H, box, 6 if kind == "face" else 3)[..., None]
        out_img = M.astype(np.float32).copy()
        out_img[..., :3] = M[..., :3] * (1 - m) + R[..., :3] * m
        if kind != "face":
            if R0.mode != "RGBA" or R[..., 3].min() == 255: raise SystemExit(f"{raw_path}: {kind} needs a transparent PNG (the new silhouette comes from its transparency)")
            out_img[..., 3:] = M[..., 3:] * (1 - m) + R[..., 3:] * m
        out_img = np.clip(np.round(out_img), 0, 255).astype(np.uint8)
    out = out or name
    Image.fromarray(out_img, "RGBA").save(out)
    rep = {"file": os.path.basename(out), "kind": kind, "area": box, "shift": [round(float(dx), 2), round(float(dy), 2)], "raw": os.path.basename(raw_path)}
    print(json.dumps(rep)); return rep


if __name__ == "__main__":
    ap = argparse.ArgumentParser(); ap.add_argument("raw"); ap.add_argument("name"); ap.add_argument("--profile", default="nova")
    ap.add_argument("--master"); ap.add_argument("--out"); a = ap.parse_args()
    composite(a.raw, a.name, a.profile, a.master, a.out)
