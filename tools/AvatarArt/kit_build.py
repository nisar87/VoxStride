"""Builds a Nova .vxart from the delivered art kit (docs/VoxStride_Nova_Asset_Contract.md).

    python3 -I tools/AvatarArt/kit_build.py <kit-folder> <landmarks.json> <out.vxart> [--height 1536] [--preview <dir>]

The master stays untouched; every face-kit edit is aligned to it (global, then per feature), colour-matched on a ring
around the feature so no seam shows, cut with a soft mask and stored as a variant part that the runtime fades in with
an opacity key. Every part carries the same head/breath warp keys so features stay attached during motion.
Drawing order of the mouth shapes matches ArtisticFaceDriver.VisemeChannels (stacking opacities).

landmarks.json (canvas px of the master; measured once when the master is approved):
  {"face_center":[x,y], "nose":[x,y], "head_radius": r,
   "eyes":{"L":{"box":[x0,y0,x1,y1]}, "R":{"box":[...]}},       # viewer's left / right eye, lids and lashes inside
   "brows":{"L":{"box":[...]}, "R":{"box":[...]}},
   "mouth":{"box":[x0,y0,x1,y1]},                                  # widest open shape must fit, lips included
   "chin_y": y, "shoulder_y": y}
Missing kit files are skipped (the part and its parameter are simply absent). Deterministic, local, no network.
"""
import argparse, json, os, sys
import numpy as np
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rigkit  # noqa: E402

Image.MAX_IMAGE_PIXELS = 64_000_000

# file -> (part id, parameter, feature box key(s), draw order). Mouth order = ArtisticFaceDriver.VisemeChannels.
VARIANTS = [
    ("nova_concerned.png", "concern", "browConcern", ["brows.L", "brows.R"], 5),
    ("nova_eyes_wide.png", "surprise", "surprise", ["eyes.L", "eyes.R", "brows.L", "brows.R"], 6),
    ("nova_eyes_closed.png", "eye.closed.L", "blinkL", ["eyes.L"], 10),
    ("nova_eyes_closed.png", "eye.closed.R", "blinkR", ["eyes.R"], 10),
    ("nova_mouth_A.png", "mouth.a", "mouthA", ["mouth"], 20),
    ("nova_mouth_E.png", "mouth.e", "mouthE", ["mouth"], 21),
    ("nova_mouth_O.png", "mouth.o", "mouthO", ["mouth"], 22),
    ("nova_mouth_FV.png", "mouth.f", "mouthF", ["mouth"], 23),
    ("nova_mouth_smile_open.png", "mouth.smile-open", "mouthSmileOpen", ["mouth"], 25),
]
BASE_PARAMS = [("headYaw", -1, 1, 0), ("headPitch", -1, 1, 0), ("headRoll", -1, 1, 0), ("breath", 0, 1, 0), ("jawOpen", 0, 1, 0)]


def rgba(path, size=None):
    im = Image.open(path).convert("RGBA")
    if size and im.size != size:
        im = im.resize(size, Image.LANCZOS)
    return np.asarray(im, np.uint8).copy()


def key_grey(a, tol=18.0, feather=10.0):
    """If the image has no transparency, turn a flat background (corner colour) into alpha."""
    if a[..., 3].min() < 250:
        return a
    rgb = a[..., :3].astype(np.float32)
    k = max(4, min(a.shape[:2]) // 64)
    c = np.concatenate([rgb[:k, :k].reshape(-1, 3), rgb[:k, -k:].reshape(-1, 3), rgb[-k:, :k].reshape(-1, 3), rgb[-k:, -k:].reshape(-1, 3)])
    bg = np.median(c, 0)
    alpha = np.clip((np.sqrt(((rgb - bg) ** 2).sum(-1)) - tol) / feather, 0, 1)
    a = a.copy(); a[..., 3] = (alpha * 255).astype(np.uint8)
    return a


def shift_image(a, dx, dy):
    import cv2
    M = np.float32([[1, 0, -dx], [0, 1, -dy]])
    return cv2.warpAffine(a, M, (a.shape[1], a.shape[0]), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT)


def phase_shift(a, b, box=None):
    import cv2
    ga = cv2.cvtColor(a[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    gb = cv2.cvtColor(b[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    if box is not None:
        x0, y0, x1, y1 = box
        ga, gb = ga[y0:y1, x0:x1], gb[y0:y1, x0:x1]
        win = cv2.createHanningWindow((ga.shape[1], ga.shape[0]), cv2.CV_32F)
        (dx, dy), r = cv2.phaseCorrelate(ga, gb, win)
    else:
        (dx, dy), r = cv2.phaseCorrelate(ga, gb)
    return dx, dy, r


def ring_mask(m, e, box, feature_boxes, margin):
    """Pixels around the feature (inside box, outside every feature box grown by margin) that are opaque in both."""
    h, w = m.shape[:2]
    r = np.zeros((h, w), bool)
    r[box[1]:box[3], box[0]:box[2]] = True
    for b in feature_boxes:
        r[max(0, b[1] - margin):b[3] + margin, max(0, b[0] - margin):b[2] + margin] = False
    return r & (m[..., 3] > 230) & (e[..., 3] > 230)


def ring_shift(m, e, ring, search=6):
    """Integer search (+ parabolic sub-pixel) of the shift of e that best matches m on the ring (luminance SSD)."""
    import cv2
    gm = cv2.cvtColor(m[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    ge = cv2.cvtColor(e[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    ys, xs = np.nonzero(ring)
    if len(xs) < 100:
        return 0.0, 0.0
    ok = (ys >= search) & (ys < gm.shape[0] - search) & (xs >= search) & (xs < gm.shape[1] - search)
    ys, xs = ys[ok], xs[ok]
    ref = gm[ys, xs]
    cost = np.zeros((2 * search + 1, 2 * search + 1), np.float64)
    for j, dy in enumerate(range(-search, search + 1)):
        for i, dx in enumerate(range(-search, search + 1)):
            cost[j, i] = np.mean((ge[ys + dy, xs + dx] - ref) ** 2)
    j, i = np.unravel_index(np.argmin(cost), cost.shape)
    def sub(c0, c1, c2):
        d = c0 - 2 * c1 + c2
        return 0.0 if d <= 1e-9 else 0.5 * (c0 - c2) / d
    fx = sub(cost[j, i - 1], cost[j, i], cost[j, i + 1]) if 0 < i < 2 * search else 0.0
    fy = sub(cost[j - 1, i], cost[j, i], cost[j + 1, i]) if 0 < j < 2 * search else 0.0
    return i - search + fx, j - search + fy


def soft_box_mask(shape, box, feather):
    """Rounded soft mask: 1 inside the box shrunk by the feather, fading to 0 at the box edge."""
    import cv2
    h, w = shape
    x0, y0, x1, y1 = box
    m = np.zeros((h, w), np.float32)
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    ax, ay = max(1, (x1 - x0) / 2 - feather), max(1, (y1 - y0) / 2 - feather)
    cv2.ellipse(m, (int(cx), int(cy)), (int(ax), int(ay)), 0, 0, 360, 1.0, -1)
    k = int(feather) * 2 + 1
    return cv2.GaussianBlur(m, (k, k), feather / 2)


def build(kit, landmarks, out, height=1536, preview=None, provenance_note=None):
    master_path = os.path.join(kit, "nova_master_neutral.png")
    m = key_grey(rgba(master_path))
    H0, W0 = m.shape[:2]
    s = min(1.0, height / H0)
    W, H = round(W0 * s), round(H0 * s)
    if s < 1:
        m = np.asarray(Image.fromarray(m, "RGBA").resize((W, H), Image.LANCZOS))
    L = json.loads(json.dumps(landmarks))
    def S(v):  # scale landmark values
        return [x * s for x in v] if isinstance(v, list) else v * s
    boxes = {}
    for grp in ("eyes", "brows"):
        for k, e in L.get(grp, {}).items():
            boxes[f"{grp}.{k}"] = [int(round(x)) for x in S(e["box"])]
    boxes["mouth"] = [int(round(x)) for x in S(L["mouth"]["box"])]
    fc, nose, hr = np.array(S(L["face_center"])), np.array(S(L["nose"])), S(L["head_radius"])
    chin_y, sh_y = S(L["chin_y"]), S(L["shoulder_y"])

    parts, params, report = [], list(BASE_PARAMS), {"canvas": [W, H], "scale": s, "variants": {}}
    parts.append(rigkit.Part("base", m, 0, step=max(16, W // 48)))

    edits = {}
    for fname, pid, param, keys, order in VARIANTS:
        p = os.path.join(kit, fname)
        if not os.path.exists(p):
            continue
        if fname not in edits:
            e = key_grey(rgba(p, (W0, H0)))
            if s < 1:
                e = np.asarray(Image.fromarray(e, "RGBA").resize((W, H), Image.LANCZOS))
            dx, dy, _ = phase_shift(m, e)
            edits[fname] = (shift_image(e, dx, dy), (dx, dy))
        e, g = edits[fname]
        # union box of the feature(s), padded
        bx = np.array([boxes[k] for k in keys])
        x0, y0, x1, y1 = bx[:, 0].min(), bx[:, 1].min(), bx[:, 2].max(), bx[:, 3].max()
        pad = int(0.25 * max(x1 - x0, y1 - y0))
        box = [max(0, x0 - pad), max(0, y0 - pad), min(W, x1 + pad), min(H, y1 + pad)]
        # local refinement on the skin ring around the feature (the feature itself changed, so it can't be used)
        fboxes = [boxes[k] for k in keys]
        ring = ring_mask(m, e, box, fboxes, 2)
        ldx, ldy = ring_shift(m, e, ring)
        e2 = shift_image(e, ldx, ldy) if (ldx or ldy) else e
        feather = max(3.0, 0.18 * min(x1 - x0, y1 - y0) + pad * 0.5)
        mask = np.zeros((H, W), np.float32)
        for k in keys:
            b = boxes[k]
            pp = int(0.25 * max(b[2] - b[0], b[3] - b[1]))
            mask = np.maximum(mask, soft_box_mask((H, W), [b[0] - pp, b[1] - pp, b[2] + pp, b[3] + pp], max(3.0, pp * 0.9)))
        # colour match on the same ring (median per channel), so the patch edge disappears
        ring = ring_mask(m, e2, box, fboxes, 2)
        gain = np.ones(3, np.float32)
        if ring.sum() > 50:
            mm = np.median(m[..., :3][ring].astype(np.float32), 0); em = np.median(e2[..., :3][ring].astype(np.float32), 0)
            gain = np.clip(mm / np.maximum(em, 1), 0.8, 1.25)
        patch = e2.astype(np.float32)
        patch[..., :3] = np.clip(patch[..., :3] * gain, 0, 255)
        patch[..., 3] = patch[..., 3] * mask
        patch = patch.astype(np.uint8)
        if patch[..., 3].max() == 0:
            continue
        part = rigkit.Part(pid, patch, order, step=8)
        part.opacity = 1.0
        part.key(param, 0, None, opacity=0.0).key(param, 1, None, opacity=1.0)
        parts.append(part)
        if param not in [q[0] for q in params]:
            params.append((param, 0, 1, 0))
        report["variants"][pid] = {"file": fname, "param": param, "globalShift": [round(g[0], 2), round(g[1], 2)],
                                   "localShift": [round(ldx, 2), round(ldy, 2)], "gain": [round(float(x), 3) for x in gain]}

    # ---- shared deformation: every part gets identical warps so features stay attached ----
    def depth_w(p):
        d = np.linalg.norm(p - fc, axis=1) / (hr * 1.6)
        w = np.clip(1 - d, 0, 1) ** 1.3
        w += 0.5 * np.exp(-np.sum((p - nose) ** 2, 1) / (2 * (hr * 0.18) ** 2))
        return w[:, None]
    yaw_px, pitch_px, roll_deg = 0.055 * hr, 0.035 * hr, 3.0
    def turn(dx, dy):
        return lambda p: depth_w(p) * np.array([dx, dy])
    def roll(sign):
        def f(p):
            a = np.radians(roll_deg * sign); c, s_ = np.cos(a), np.sin(a)
            q = p - np.array([fc[0], chin_y])
            r = np.stack([q[:, 0] * c - q[:, 1] * s_, q[:, 0] * s_ + q[:, 1] * c], 1)
            w = np.clip((sh_y - p[:, 1]) / max(1, sh_y - (fc[1] - hr)), 0, 1)[:, None]   # head and hair above the shoulders
            return (r - q) * w
        return f
    def breath(p):
        w = np.clip((p[:, 1] - sh_y + 0.3 * hr) / (0.8 * hr), 0, 1)
        return np.stack([np.zeros(len(p)), -w * 0.012 * H], 1)
    mb = boxes["mouth"]
    def jaw(p):   # chin and lower lip area drop a little; the painted open shapes carry the real opening
        cx = (mb[0] + mb[2]) / 2; my = (mb[1] + mb[3]) / 2
        below = np.clip((p[:, 1] - my) / max(1, (mb[3] - mb[1]) * 0.5), 0, 1) * np.clip((chin_y + 0.25 * hr - p[:, 1]) / (0.25 * hr), 0, 1)
        side = np.exp(-((p[:, 0] - cx) ** 2) / (2 * (0.45 * hr) ** 2))
        return np.stack([np.zeros(len(p)), below * side * 0.03 * hr], 1)
    for part in parts:
        part.key("headYaw", 1, turn(yaw_px, 0)).key("headYaw", -1, turn(-yaw_px, 0))
        part.key("headPitch", 1, turn(0, pitch_px)).key("headPitch", -1, turn(0, -pitch_px))
        part.key("headRoll", 1, roll(1)).key("headRoll", -1, roll(-1))
        part.key("breath", 1, breath)
        if part.id == "base" or part.id.startswith("mouth."):
            part.key("jawOpen", 1, jaw)

    prov = {"kind": "production-candidate", "shippable": False, "source": "owner art kit (see nova_provenance.txt)",
            "note": provenance_note or "Built by kit_build.py; shippable only after owner approval and licence review."}
    lic = {"assets": [{"name": "nova-kit", "source": "owner-generated art kit", "license": "see nova_provenance.txt", "ship": False}]}
    manifest, atlas = rigkit.write_package(out, "nova", (W, H), params, parts, prov, lic)
    report["parts"] = [p.id for p in parts]
    report["triangles"] = int(sum(len(p["indices"]) // 3 for p in manifest["parts"]))
    report["atlas"] = list(atlas.shape[:2])
    if preview:
        os.makedirs(preview, exist_ok=True)
        report["neutral"] = render_checks(out, m, preview)
    return report


def render_checks(pkg, master, out):
    """Neutral fidelity against the master plus a contact sheet of every channel at 1 (preview renderer)."""
    from preview2d import Renderer2D
    manifest, atlas = rigkit.load_package(pkg)
    W, H = manifest["canvas"]["width"], manifest["canvas"]["height"]
    r = Renderer2D(manifest, atlas, W, H)
    def premul(x):
        x = x.astype(np.float32) / 255
        return np.dstack([x[..., :3] * x[..., 3:], x[..., 3:]]) * 255
    neutral = np.asarray(r.render({}))
    diff = np.abs(premul(neutral) - premul(master))
    res = {"meanDiff": round(float(diff.mean()), 3), "p99Diff": round(float(np.percentile(diff, 99)), 2), "maxDiff": round(float(diff.max()), 1)}
    names = [p["name"] for p in manifest["parameters"]]
    tiles = [("neutral", {})] + [(n, {n: 1}) for n in names if n not in ("breath",)] + [("headYaw -1", {"headYaw": -1})]
    th = 420; tw = int(th * W / H)
    sheet = Image.new("RGB", (tw * min(6, len(tiles)), th * ((len(tiles) + 5) // 6)), (60, 60, 70))
    for i, (label, vals) in enumerate(tiles):
        img = r.render(vals, bg=(128, 128, 128))
        t = img.convert("RGB").resize((tw, th), Image.LANCZOS)
        from PIL import ImageDraw
        ImageDraw.Draw(t).text((6, 6), label, fill=(255, 255, 0))
        sheet.paste(t, ((i % 6) * tw, (i // 6) * th))
    sheet.save(os.path.join(out, "kit-channels.png"))
    return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("kit"); ap.add_argument("landmarks"); ap.add_argument("out")
    ap.add_argument("--height", type=int, default=1536)
    ap.add_argument("--preview", default=None)
    a = ap.parse_args()
    with open(a.landmarks) as f:
        lm = json.load(f)
    rep = build(a.kit, lm, a.out, a.height, a.preview)
    print(json.dumps(rep, indent=2))


if __name__ == "__main__":
    main()
