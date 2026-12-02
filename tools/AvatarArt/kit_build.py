"""Builds a character .vxart from its delivered art kit and profile (tools/AvatarArt/characters/<id>.json).

    python3 -I tools/AvatarArt/kit_build.py <kit-folder> <landmarks.json> <out.vxart> [--profile nova] [--height 1536] [--preview <dir>]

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


def build(kit, landmarks, out, height=None, preview=None, provenance_note=None, profile="nova"):
    from kit_spec import load_profile
    prof = load_profile(profile) if isinstance(profile, str) else profile
    height = height or prof.runtime_height
    master_path = os.path.join(kit, prof.master)
    m = key_grey(rgba(master_path))
    master_full = m.copy()
    exact_edits = {}
    FH, FW = m.shape[:2]                                                   # the full delivered canvas (every edit has it too)
    crop = prof.data["canvas"].get("runtimeCrop") or [0, 0, FW, FH]       # character-specific: e.g. empty space above the head
    cx0, cy0, cx1, cy1 = [int(v) for v in crop]
    m = m[cy0:cy1, cx0:cx1].copy()
    H0, W0 = m.shape[:2]
    s = min(1.0, height / H0)
    W, H = round(W0 * s), round(H0 * s)
    if s < 1:
        m = np.asarray(Image.fromarray(m, "RGBA").resize((W, H), Image.LANCZOS))
    L = json.loads(json.dumps(landmarks))
    def shift(v, key=""):   # landmarks are measured on the full master: move them into the cropped canvas
        if isinstance(v, dict): return {k: shift(x, k) for k, x in v.items()}
        if isinstance(v, list) and v and isinstance(v[0], list): return [shift(x, key) for x in v]
        if isinstance(v, list) and len(v) == 2: return [v[0] - cx0, v[1] - cy0]
        if isinstance(v, list) and len(v) == 4: return [v[0] - cx0, v[1] - cy0, v[2] - cx0, v[3] - cy0]
        if isinstance(v, list) and len(v) == 3 and key == "pendant": return [v[0] - cx0, v[1] - cy0, v[2]]
        if isinstance(v, (int, float)) and key.endswith("_y"): return v - cy0
        return v
    L = {k: (shift(v, k) if k not in ("head_radius", "about") else v) for k, v in L.items()}
    def S(v):  # scale landmark values
        return [x * s for x in v] if isinstance(v, list) else v * s
    boxes = {}
    for grp in ("eyes", "brows"):
        for k, e in L.get(grp, {}).items():
            boxes[f"{grp}.{k}"] = [int(round(x)) for x in S(e["box"])]
    boxes["mouth"] = [int(round(x)) for x in S(L["mouth"]["box"])]
    fc, nose, hr = np.array(S(L["face_center"])), np.array(S(L["nose"])), S(L["head_radius"])
    chin_y, sh_y = S(L["chin_y"]), S(L["shoulder_y"])

    parts, params, report = [], list(BASE_PARAMS), {"canvas": [W, H], "crop": [cx0, cy0, cx1, cy1], "scale": s, "variants": {}}
    def add_param(name, lo=0, hi=1, d=0):
        if name not in [q[0] for q in params]: params.append((name, lo, hi, d))
    parts.append(rigkit.Part("base", m, 0, step=max(16, W // 48)))

    def aligned(fname):
        """The edit, aligned to the master (global then on the skin ring of its features) and colour-matched."""
        p = os.path.join(kit, fname)
        if not os.path.exists(p):
            return None
        full = key_grey(rgba(p, (FW, FH)))
        # composited edit: identical to the master everywhere outside the file's edit area (profile) -> exact, no re-alignment
        region = next((r for f_, st, r, w in prof.kit if f_ == fname and r), None)
        if region is not None:
            outside = np.ones((FH, FW), bool)
            outside[int(region[1] * FH):int(region[3] * FH), int(region[0] * FW):int(region[2] * FW)] = False
            same = np.abs(full.astype(np.int16) - master_full.astype(np.int16)).max(-1)[outside]
            exact_edits[fname] = bool(same.max() <= 2)
        e = full[cy0:cy1, cx0:cx1].copy()
        if s < 1:
            e = np.asarray(Image.fromarray(e, "RGBA").resize((W, H), Image.LANCZOS))
        if exact_edits.get(fname):
            return e, (0.0, 0.0)
        dx, dy, _ = phase_shift(m, e)
        return shift_image(e, dx, dy), (dx, dy)

    def refine(e, keys, exact=False):
        bx = np.array([boxes[k] for k in keys])
        x0, y0, x1, y1 = bx[:, 0].min(), bx[:, 1].min(), bx[:, 2].max(), bx[:, 3].max()
        pad = int(0.25 * max(x1 - x0, y1 - y0))
        box = [max(0, x0 - pad), max(0, y0 - pad), min(W, x1 + pad), min(H, y1 + pad)]
        fboxes = [boxes[k] for k in keys]
        if exact:                                                          # composited onto the master: already exact
            return e.astype(np.float32), (0.0, 0.0), np.ones(3, np.float32)
        ldx, ldy = ring_shift(m, e, ring_mask(m, e, box, fboxes, 2))
        e2 = shift_image(e, ldx, ldy) if (ldx or ldy) else e
        ring = ring_mask(m, e2, box, fboxes, 2)
        gain = np.ones(3, np.float32)
        if ring.sum() > 50:
            mm = np.median(m[..., :3][ring].astype(np.float32), 0); em = np.median(e2[..., :3][ring].astype(np.float32), 0)
            gain = np.clip(mm / np.maximum(em, 1), 0.8, 1.25)
        out_ = e2.astype(np.float32); out_[..., :3] = np.clip(out_[..., :3] * gain, 0, 255)
        return out_, (ldx, ldy), gain

    def feature_mask(keys, core=0.5, outer=1.4):
        """Soft mask over the features: opaque out to `core` × padding, fading to 0 at `outer` × padding."""
        mk = np.zeros((H, W), np.float32)
        for k in keys:
            b = boxes[k]; pp = 0.25 * max(b[2] - b[0], b[3] - b[1])
            fe = max(2.0, pp * (outer - core))
            mk = np.maximum(mk, soft_box_mask((H, W), [b[0] - pp * outer, b[1] - pp * outer, b[2] + pp * outer, b[3] + pp * outer], fe))
        return mk

    # ---- face layer: finely meshed so brows, lids and mouth corners can deform; the closed-eye art sits inside it,
    # hidden under the open-eye layers until a blink moves the lids down ----
    import cv2
    face = m.astype(np.float32).copy()
    closed = aligned(prof.file("eyes_closed"))
    closed_cores = {}
    eye_keys = [k for k in ("eyes.L", "eyes.R") if k in boxes]
    if closed is not None:
        for k in eye_keys:
            c, sh, gain = refine(closed[0], [k], exact_edits.get(prof.file("eyes_closed"), False))
            if exact_edits.get(prof.file("eyes_closed")):
                # composited edit: the closed-eye art is exactly the pixels that were changed (this eye's side), slightly grown
                changed = (np.abs(c[..., :3] - m[..., :3].astype(np.float32)).max(-1) > 1.5).astype(np.uint8)
                side = np.zeros_like(changed); bx = boxes[k]; pad_ = int(0.6 * (bx[2] - bx[0]))
                side[max(0, bx[1] - pad_):bx[3] + pad_, max(0, bx[0] - pad_):bx[2] + pad_] = 1
                core = cv2.GaussianBlur(cv2.dilate(changed * side, np.ones((5, 5), np.uint8)).astype(np.float32), (0, 0), 1.2)
                bk = "brows." + k[-1]
                if bk in boxes:   # never above the open-eye layer's top edge (just under the brow), so it can't show at rest
                    core = core * np.clip(np.arange(H) - (boxes[bk][3] - 1 + 2) + 1, 0, 1).astype(np.float32)[:, None]
                closed_cores[k] = core
            else:
                core = feature_mask([k], core=0.6, outer=0.95)           # covers everything the lid can uncover
                bk = "brows." + k[-1]
                if bk in boxes:   # ... but stays below the open-eye layer's fade under the brow, so it never shows at rest
                    top = boxes[bk][3] - 1; ramp = 2
                    core = core * np.clip(np.arange(H) - (top + ramp) + 1, 0, 1).astype(np.float32)[:, None]
            face[..., :3] = face[..., :3] * (1 - core[..., None]) + c[..., :3] * core[..., None]
            report["variants"][f"eye.closed.{k[-1]}"] = {"file": prof.file("eyes_closed"), "exact": exact_edits.get(prof.file("eyes_closed"), False), "param": f"blink{k[-1]}", "globalShift": [round(closed[1][0], 2), round(closed[1][1], 2)], "localShift": [round(sh[0], 2), round(sh[1], 2)], "gain": [round(float(x), 3) for x in gain]}
    fmask = np.zeros((H, W), np.float32)
    cv2.ellipse(fmask, (int(fc[0]), int(fc[1] + 0.05 * hr)), (int(hr * 0.92), int(hr * 1.12)), 0, 0, 360, 1.0, -1)
    fmask = cv2.GaussianBlur(fmask, (0, 0), hr * 0.08)
    # every facial feature lies completely inside the face layer, whatever the face's shape (eye corners, lash wings)
    feats = [k for k in boxes if k.startswith(("eyes.", "brows."))] + ["mouth"]
    fmask = np.maximum(fmask, feature_mask(feats, core=1.6, outer=2.4))
    face[..., 3] = face[..., 3] * fmask
    parts.append(rigkit.Part("face", face.astype(np.uint8), 2, step=max(4, W // 170)))

    # ---- open eyes: real lids that close (geometry), never a transparent cross-fade ----
    for k in eye_keys:
        side = k[-1]
        mk = feature_mask([k], core=1.0, outer=1.6)                       # opaque beyond the hidden closed-eye art (≤ 0.95)
        if k in closed_cores:                                             # ... and over every pixel of it, corners included
            mk = np.maximum(mk, cv2.dilate((closed_cores[k] > 0.01).astype(np.uint8), np.ones((7, 7), np.uint8)).astype(np.float32))
        bk = "brows." + k[-1]
        if bk in boxes:                                                    # never carry part of the eyebrow down with the lid
            top = boxes[bk][3] - 1; ramp = 2                                # opaque from just under the brow's lower edge
            rows = np.clip((np.arange(H) - top) / ramp, 0, 1).astype(np.float32)
            mk = mk * rows[:, None]
        eye = m.astype(np.float32).copy(); eye[..., 3] = eye[..., 3] * mk
        part = rigkit.Part(f"eye.open.{side}", eye.astype(np.uint8), 10, step=max(3, W // 340))
        b = boxes[k]; cx = (b[0] + b[2]) / 2; hw = (b[2] - b[0]) / 2 + 0.3 * (b[3] - b[1])
        y_low = b[1] + 0.68 * (b[3] - b[1])                                 # where upper and lower lids meet
        y_lid = b[1] + 0.32 * (b[3] - b[1])                                 # base of the upper lashes (the lid edge)
        y_rig = b[1] - 1                                                    # tips of the upper lashes (top of the eye box)
        y_top = boxes[bk][3] + 1 if bk in boxes else b[1] - 0.6 * (b[3] - b[1])   # the crease under the brow stays put
        def close(p, b=b, cx=cx, hw=hw, y_low=y_low, y_lid=y_lid, y_rig=y_rig, y_top=y_top):
            # a real upper lid: the lid edge with its lashes travels down as one piece to meet the lower lid, only the bare
            # skin between the crease and the lash tips stretches (so lashes never smear and no layer edge comes into view);
            # the eye below the lid is covered/compressed, and the lower lid rises a little
            wx = np.clip((hw - np.abs(p[:, 0] - cx)) / (0.3 * hw), 0, 1)     # the whole lid descends evenly; corners taper
            y = p[:, 1]
            lid = (y_low - y_lid) * 0.97
            dy = np.where(y < y_top, 0,
                 np.where(y < y_rig, lid * (y - y_top) / max(1.0, y_rig - y_top),
                 np.where(y < y_lid, lid,
                 np.where(y < y_low, (y_low - y) * 0.97, (y_low - y) * 0.25))))
            return np.stack([np.zeros(len(p)), dy * wx], 1)
        # the open eye hands over to the closed-eye art only in the last moment of the closure (≤ 1 frame of a blink)
        part.key(f"blink{side}", 0.9, lambda p, f=close: f(p) * 0.9, opacity=1.0).key(f"blink{side}", 0.97, lambda p, f=close: f(p) * 0.97, opacity=0.0) \
            .key(f"blink{side}", 1, close, opacity=0.0)
        def squint(p, b=b, cx=cx, hw=hw, y_low=y_low, f=close):     # happy narrowing: the lid a quarter closed, the lower lid up
            wx = np.clip((hw - np.abs(p[:, 0] - cx)) / (0.3 * hw), 0, 1)
            lower = np.where(p[:, 1] > y_low, -(p[:, 1] - y_low) * 0.2, 0) * wx   # (close() already lifts it by 0.25)
            return f(p) * 0.25 + np.stack([np.zeros(len(p)), lower], 1)
        part.key("eyeSquint", 1, squint)
        add_param(f"blink{side}")
        parts.append(part)

    # ---- painted variants (mouth shapes, surprise, concern): opaque once shown; the mouth's opening is geometry ----
    mb = boxes["mouth"]; mcx = (mb[0] + mb[2]) / 2; mcy = (mb[1] + mb[3]) / 2
    for fname, pid, param, keys, order in prof.variants:
        if param in ("blinkL", "blinkR"):
            continue                                                    # handled as lids above
        al = aligned(fname)
        if al is None:
            continue
        e2, sh, gain = refine(al[0], keys, exact_edits.get(fname, False))
        mk = feature_mask(keys, core=0.5, outer=1.4)
        if exact_edits.get(fname):
            # composited edit: the layer is exactly the pixels the artist changed (grown 3 px, softly edged), so the render
            # equals the delivered art; a fixed oval would drop changes near the edit area's corners and blend the rest
            changed = (np.abs(e2[..., :3] - m[..., :3].astype(np.float32)).max(-1) > 1.5).astype(np.uint8)
            mk = cv2.GaussianBlur(cv2.dilate(changed, np.ones((7, 7), np.uint8)).astype(np.float32), (0, 0), 1.0)
            mk = np.clip(mk * 1.5, 0, 1)
            if pid.startswith("mouth."):
                # the chin contour is never taken from a mouth shape: from just below the lowest lower lip (the mouth box
                # bottom + 8 px) the layer fades over 6 px into the face layer's chin, so the jaw line is identical in
                # every shape and the closing squash cannot drag a second chin line; lips and cheeks stay exactly as painted
                ys_ = np.arange(H, dtype=np.float32)[:, None]
                cut = mb[3] + 8                                          # the lowest painted lower lip ends ~9 px below the box
                mk = mk * np.clip(1 - (ys_ - cut) / 6, 0, 1)
                # below the lips, the jaw sides (where a redrawn jaw shadow meets the master's jaw line) also come from the
                # face layer: outside the mouth width (+8 px) the layer fades out over 10 px from the mouth box bottom down
                xs_ = np.arange(W, dtype=np.float32)[None, :]
                side = np.clip(np.maximum(mb[0] - 8 - xs_, xs_ - (mb[2] + 8)) / 10, 0, 1)
                below = np.clip((ys_ - (mb[3] + 2)) / 10, 0, 1)
                mk = mk * (1 - side * below)
                # the master's jaw line passes INSIDE the mouth box's lower corners, so the two rules above leave the edit's
                # redrawn jaw shadow there (dark notches under F / smile-open, dragged up by the closing squash). Below
                # the mouth centre the layer is limited to an oval around the lips (box + 8 px, 6 px soft edge): it
                # holds the widest lower lip at the centre and excludes the box corners, where only chin and jaw are.
                hx, hy = (mb[2] - mb[0]) / 2 + 8, (mb[3] - mb[1]) / 2 + 8
                r = np.sqrt(((xs_ - mcx) / hx) ** 2 + ((ys_ - mcy) / hy) ** 2)
                oval = np.clip((1 - r) * hy / 6, 0, 1)
                mk = mk * np.where(ys_ > mcy, oval, 1.0)
        patch = e2.copy(); patch[..., 3] = patch[..., 3] * mk
        if patch[..., 3].max() < 1:
            continue
        part = rigkit.Part(pid, patch.astype(np.uint8), order, step=6)
        if pid.startswith("mouth."):
            part.key(param, 0, None, opacity=0.0).key(param, 1, None, opacity=1.0)
            def squash(p):
                # nearly closed: the lower lip (and the opening above it) is pushed up towards the closed-lip seam; the
                # upper lip, the philtrum and the chin skin stay where the art put them, so a painted shape that also
                # changed skin down to the chin never drags a second jaw line or a crease along with it
                seam = mb[1] + 0.27 * (mb[3] - mb[1]); lb = mb[3] + 4; ramp = 0.4 * (mb[3] - mb[1])
                wx = np.clip(1 - (np.abs(p[:, 0] - mcx) / (0.52 * (mb[2] - mb[0]))) ** 4, 0, 1)   # zero beyond the lip corners: the jaw sides never move
                y = p[:, 1]
                d = -0.6 * (np.minimum(y, lb) - seam) * np.clip(1 - np.maximum(y - lb, 0) / ramp, 0, 1)
                return np.stack([np.zeros(len(p)), np.where(y > seam, d, 0) * wx], 1)
            part.key("mouthOpen", 0, squash).key("mouthOpen", 1, None)
            add_param("mouthOpen")
        else:
            # expressions: the geometry (below) moves first; the painted version takes over near the end, quickly
            part.key(param, 0, None, opacity=0.0).key(param, 0.55, None, opacity=0.0).key(param, 0.9, None, opacity=1.0)
        parts.append(part)
        add_param(param)
        report["variants"][pid] = {"file": fname, "param": param, "globalShift": [round(al[1][0], 2), round(al[1][1], 2)],
                                   "localShift": [round(sh[0], 2), round(sh[1], 2)], "gain": [round(float(x), 3) for x in gain]}

    # ---- body: independent torso, arms and hands on bones, back hair, pendant (stage N3; skipped without the body kit) ----
    import body_build
    body = None
    if "body" in L:
        body = {k: (S(v) if isinstance(v, (list, int, float)) else v) for k, v in L["body"].items() if k != "poses"}
        body["poses"] = {n: {k: S(v) for k, v in q.items()} for n, q in L["body"].get("poses", {}).items()}
        if "pendant" in L["body"]: body["pendant"] = S(L["body"]["pendant"])
    bones, arm_rig = body_build.build_body({"rigkit": rigkit, "prof": prof, "m": m, "W": W, "H": H, "body": body,
                                            "aligned": lambda f: aligned(f), "parts": parts, "add_param": add_param, "report": report})

    # ---- shared deformation: every part gets identical warps so features stay attached ----
    def depth_w(p):
        d = np.linalg.norm(p - fc, axis=1) / (hr * 1.6)
        w = np.clip(1 - d, 0, 1) ** 1.3
        w += 0.5 * np.exp(-np.sum((p - nose) ** 2, 1) / (2 * (hr * 0.18) ** 2))
        return w[:, None]
    yaw_px, pitch_px, roll_deg = 0.09 * hr, 0.06 * hr, 5.0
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
        # shoulders and upper chest rise most, the head rides along a little, the lower body barely moves
        y = p[:, 1]
        sh = np.exp(-((y - (sh_y + 0.15 * hr)) / (0.55 * hr)) ** 2) * 0.016 * H
        above = np.where(y < sh_y, 0.007 * H, 0)
        below = np.clip(1 - (y - sh_y) / (2.5 * hr), 0, 1) * 0.006 * H
        return np.stack([np.zeros(len(p)), -np.maximum(np.maximum(sh, above), below)], 1)
    def shoulders(p, amount):
        # shrug/slump: the shoulder line moves most, the head rides along partly, the lower body stays
        y = p[:, 1]
        band = np.exp(-((y - sh_y) / (0.6 * hr)) ** 2)
        head = np.where(y < sh_y - 0.3 * hr, 0.45, 0)
        w = np.maximum(band, head) * np.clip(1 - (y - sh_y) / (2.0 * hr), 0, 1)
        return np.stack([np.zeros(len(p)), -w * 0.022 * H * amount], 1)
    def jaw(p):   # chin and lower lip area drop a little; the painted open shapes carry the real opening
        below = np.clip((p[:, 1] - mcy) / max(1, (mb[3] - mb[1]) * 0.5), 0, 1) * np.clip((chin_y + 0.25 * hr - p[:, 1]) / (0.25 * hr), 0, 1)
        side = np.exp(-((p[:, 0] - mcx) ** 2) / (2 * (0.45 * hr) ** 2))
        return np.stack([np.zeros(len(p)), below * side * 0.04 * hr], 1)
    def g2(p, c, r):
        return np.exp(-np.sum((p - np.array(c)) ** 2, 1) / (2 * r * r))
    corners = [(mb[0] + 0.1 * (mb[2] - mb[0]), mcy), (mb[2] - 0.1 * (mb[2] - mb[0]), mcy)]
    def smile(p):
        wl = g2(p, corners[0], 0.11 * hr); wr = g2(p, corners[1], 0.11 * hr)
        cheeks = sum(g2(p, ((boxes[k][0] + boxes[k][2]) / 2, boxes[k][3] + 0.12 * hr), 0.12 * hr) for k in eye_keys) if eye_keys else 0
        return np.stack([(wr - wl) * 0.018 * hr, -(wl + wr) * 0.04 * hr - cheeks * 0.012 * hr], 1)
    def brow(key, up, inner=0.0):
        if key not in boxes:
            return lambda p: np.zeros((len(p), 2))
        b = boxes[key]; c = ((b[0] + b[2]) / 2, (b[1] + b[3]) / 2); r = 0.55 * (b[2] - b[0])
        toward = np.sign(fc[0] - c[0])                                   # direction of the inner end
        def f(p):
            w = g2(p, c, r)
            tilt = 1 + inner * toward * (p[:, 0] - c[0]) / max(1, (b[2] - b[0]) / 2)   # inner end moves more (worry)
            return np.stack([np.zeros(len(p)), -w * up * hr * np.clip(tilt, 0, 2)], 1)
        return f
    def lids_wide(p):
        out = np.zeros((len(p), 2))
        for k in eye_keys:
            b = boxes[k]; c = ((b[0] + b[2]) / 2, b[1] + 0.3 * (b[3] - b[1]))
            out[:, 1] -= g2(p, c, 0.45 * (b[2] - b[0])) * 0.018 * hr
        return out
    face_local = lambda part: part.id == "face" or part.id.startswith(("eye.open", "mouth.", "concern", "surprise"))
    bL, bR = "brows.L", "brows.R"
    scalp = np.array([fc[0], fc[1] - hr])
    def hair_sway(deg):
        def f(p):   # bends from the scalp: tips move most
            d = np.clip((p[:, 1] - scalp[1]) / (2.5 * hr), 0, 1) ** 1.3
            return np.stack([np.radians(deg) * (p[:, 1] - scalp[1]) * d, np.zeros(len(p))], 1)
        return f
    for part in parts:
        limb = part.id.startswith(("arm.", "hand.", "accessory."))
        k = getattr(part, "secondary", 1.0)
        if not limb:                                                      # limbs follow their bones, not the head
            part.key("headYaw", 1, lambda p, k=k: turn(yaw_px, 0)(p) * k).key("headYaw", -1, lambda p, k=k: turn(-yaw_px, 0)(p) * k)
            part.key("headPitch", 1, lambda p, k=k: turn(0, pitch_px)(p) * k).key("headPitch", -1, lambda p, k=k: turn(0, -pitch_px)(p) * k)
            part.key("headRoll", 1, lambda p, k=k: roll(1)(p) * k).key("headRoll", -1, lambda p, k=k: roll(-1)(p) * k)
        if part.id == "hair.back":
            part.key("hairSway", 30, hair_sway(30)).key("hairSway", -30, hair_sway(-30))
            add_param("hairSway", -30, 30, 0)
        part.key("breath", 1, breath)
        part.key("shoulderLift", 1, lambda p: shoulders(p, 1.0)).key("shoulderLift", -1, lambda p: shoulders(p, -0.7))
        if part.id in ("base", "face") or part.id.startswith("mouth."):
            part.key("jawOpen", 1, jaw)
        if face_local(part):
            part.key("smile", 1, smile)
            both = lambda p, u=1.0: brow(bL, 0.07 * u)(p) + brow(bR, 0.07 * u)(p)
            part.key("browRaise", 1, both).key("browRaise", -1, lambda p: both(p, -0.5))
            part.key("browRaiseL", 1, brow(bL, 0.07)).key("browRaiseL", -1, brow(bL, -0.035))
            part.key("browRaiseR", 1, brow(bR, 0.07)).key("browRaiseR", -1, brow(bR, -0.035))
            part.key("browConcern", 1, lambda p: brow(bL, 0.035, inner=0.9)(p) + brow(bR, 0.035, inner=0.9)(p))
            part.key("surprise", 1, lambda p: both(p, 1.2) + lids_wide(p))
            # puzzled: one brow up, the other slightly down, mouth pulled a little to one side
            part.key("confusion", 1, lambda p: brow(bR, 0.08)(p) + brow(bL, -0.03)(p)
                     + np.stack([g2(p, corners[1], 0.1 * hr) * 0.012 * hr, -g2(p, corners[1], 0.1 * hr) * 0.01 * hr], 1))
    for name, lo in (("eyeSquint", 0), ("shoulderLift", -1), ("smile", 0), ("browRaise", -1), ("browRaiseL", -1), ("browRaiseR", -1), ("browConcern", 0), ("surprise", 0), ("confusion", 0)):
        add_param(name, lo, 1, 0)

    prov = {"kind": "production-candidate", "shippable": False, "source": "owner art kit (see nova_provenance.txt)",
            "note": provenance_note or "Built by kit_build.py; shippable only after owner approval and licence review."}
    lic = {"assets": [{"name": f"{prof.id}-kit", "source": "owner-generated art kit", "license": "see nova_provenance.txt", "ship": False}]}
    manifest, atlas = rigkit.write_package(out, prof.id, (W, H), params, parts, prov, lic, bones=bones,
                                           extra={"armRig": arm_rig} if arm_rig else None)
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
    ap.add_argument("--height", type=int, default=None)
    ap.add_argument("--profile", default="nova")
    ap.add_argument("--preview", default=None)
    a = ap.parse_args()
    with open(a.landmarks) as f:
        lm = json.load(f)
    rep = build(a.kit, lm, a.out, a.height, a.preview, profile=a.profile)
    print(json.dumps(rep, indent=2))


if __name__ == "__main__":
    main()
