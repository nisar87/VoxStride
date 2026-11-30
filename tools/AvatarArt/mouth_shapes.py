"""Speech mouth shapes from a character's OWN lips (no generative model): her closed lips from the approved master are
warped open (lower lip and jaw down, upper lip slightly up, corners closed; O pinched, E widened, smile lifted), only the
newly visible mouth interior is painted (cavity, teeth, tongue) at 4x resolution with soft shading and grain, and the
result is composited inside the permitted mouth area so every other pixel of the master stays identical.

    python3 -I tools/AvatarArt/mouth_shapes.py <master.png> <landmarks.json> <out-dir> [--profile nova] [--shapes A,O,E,FV,smile_open]

Outputs <prefix>_mouth_<shape>.png (full canvas) and a comparison sheet. These are review candidates: an artist- or
model-made edit may look better; an independent visual review decides whether they are good enough to ship.
"""
import argparse, json, math, os, sys
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

SS = 4  # supersampling factor

# shape parameters (pixels of the 1024x1536 master; scaled by the mouth width for other characters)
SHAPES = {
    #            open (lower, upper)  width   pinch  spread  lift   upper teeth  lower teeth  tongue
    "A":          dict(low=16, up=3,  hw=0.86, pinch=0.0,  spread=0.0, lift=0.0, uteeth=0.28, lteeth=0.0,  tongue=0.45, pw=1.1),
    "O":          dict(low=12, up=4,  hw=0.52, pinch=0.30, spread=0.0, lift=0.0, uteeth=0.10, lteeth=0.0,  tongue=0.30, pw=0.6),
    "E":          dict(low=6,  up=2.0, hw=0.86, pinch=0.0, spread=0.14, lift=1.5, uteeth=0.75, lteeth=0.0, tongue=0.0, pw=1.3),
    "FV":         dict(low=1,  up=4.5,hw=0.66, pinch=0.0, spread=0.0, lift=0.0, uteeth=1.0,  lteeth=0.0,  tongue=0.0, tuck=5.5, pw=1.2),
    "smile_open": dict(low=7,  up=2.5,  hw=0.84, pinch=0.0,  spread=0.04, lift=5.0, uteeth=0.62, lteeth=0.0,  tongue=0.25, pw=1.2),
}


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def find_seam(rgb, x0, x1, y0, y1):
    """The dark line where the lips meet, per column (smoothed)."""
    xs = np.arange(x0, x1 + 1)
    lum = rgb[..., :3].astype(np.float32).sum(-1)
    ys = np.array([y0 + int(np.argmin(lum[y0:y1, x])) for x in xs], np.float32)
    k = np.ones(7) / 7
    return xs, np.convolve(np.pad(ys, 3, mode="edge"), k, mode="valid")


def make_shape(master, lm, name, p, region):
    """Returns the full-canvas RGBA edit for one mouth shape."""
    import cv2
    H, W = master.shape[:2]
    rx0, ry0, rx1, ry1 = region
    (cl, cr) = lm["mouth"]["corners"]
    lips = lm["mouth"]["closedLips"]                                   # x0, y0, x1, y1 of the closed lips
    cx = (cl[0] + cr[0]) / 2; half = (cr[0] - cl[0]) / 2
    xs, seam = find_seam(master, int(cl[0]), int(cr[0]), lips[1] + 3, lips[1] + 20)
    seam_at = lambda x: np.interp(x, xs, seam)
    # work at SS x on the region
    crop = master[ry0:ry1, rx0:rx1].astype(np.float32)
    big = cv2.resize(crop, ((rx1 - rx0) * SS, (ry1 - ry0) * SS), interpolation=cv2.INTER_CUBIC)
    hb, wb = big.shape[:2]
    gy, gx = np.mgrid[0:hb, 0:wb].astype(np.float32)
    X = rx0 + (gx + 0.5) / SS - 0.5; Y = ry0 + (gy + 0.5) / SS - 0.5   # master coordinates of each output sample
    hw = half * p["hw"]
    u = np.clip(1 - (np.abs(X - cx) / max(1, hw)) ** 2.2, 0, 1) ** p["pw"]        # opening profile: 1 at the centre, 0 at the corners
    S = seam_at(X)
    # how far the lips part at this column, and the edges of the opening in the output
    low = p["low"] * u; up = p["up"] * u
    # smile: corners lift and the lips follow a little
    cornerw = np.exp(-((np.abs(X - cx) - half) / (0.35 * half)) ** 2) * smoothstep(rx0 + 4, rx0 + 18, X) * (1 - smoothstep(rx1 - 18, rx1 - 4, X))
    vfade = smoothstep(ry0 + 3, ry0 + 16, Y) * (1 - smoothstep(ry1 - 22, ry1 - 3, Y))
    lift = p["lift"] * cornerw * vfade * np.exp(-((Y - S) / 14) ** 2)
    S2 = S - lift                                                       # the seam after the lift
    U = S2 - up; L = S2 + low
    # backward map: where does each output sample come from?
    # above the opening: upper lip and skin shift up by `up`, fading out towards the nose
    fu = smoothstep(ry0 + 2, S2 - 2, Y)                                 # 0 near the region top, 1 at the lips
    sy_up = Y + up * fu + lift * fu
    # below the opening: lower lip shifts down by `low` (or up for a tucked F/V), the chin absorbs it towards the region bottom
    tuck = p.get("tuck", 0) * u
    lip_bottom = lips[3] + 2
    fl = np.where(Y <= lip_bottom + low, 1.0, 1 - smoothstep(lip_bottom + low, ry1 - 3, Y))
    sy_low = Y - (low - tuck) * fl + lift * fl
    # horizontal: O pinches towards the centre, E/smile spread to the sides (only around the lips)
    band = np.exp(-((Y - S) / 18) ** 2) * vfade
    sx = X + (X - cx) * (p["pinch"] - p["spread"]) * band * smoothstep(rx0 + 2, rx0 + 14, X) * (1 - smoothstep(rx1 - 14, rx1 - 2, X))
    sy = np.where(Y < U, sy_up, np.where(Y > L, sy_low, S))
    # sample the master (in SS crop space)
    mapx = ((sx - rx0 + 0.5) * SS - 0.5).astype(np.float32); mapy = ((sy - ry0 + 0.5) * SS - 0.5).astype(np.float32)
    warped = cv2.remap(big, mapx, mapy, cv2.INTER_CUBIC, borderMode=cv2.BORDER_REFLECT)
    # ---- the mouth interior (only where the lips have parted) ----
    rng = np.random.default_rng(7)
    g = np.maximum(L - U, 0)
    t = np.clip((Y - U) / np.maximum(g, 1e-3), 0, 1)                    # 0 at the upper lip, 1 at the lower lip
    inside = (Y >= U) & (Y <= L) & (g > 0.25)
    dark = np.array([46, 16, 20], np.float32); mid = np.array([112, 46, 52], np.float32)
    depth = np.clip(1 - np.abs(t - 0.5) * 2, 0, 1) * np.clip(u * 1.3, 0, 1)
    col = mid * (1 - depth[..., None]) + dark * depth[..., None]
    # tongue: a soft rounded shape resting low
    if p["tongue"] > 0:
        ty = L - g * p["tongue"] * 0.55; tw = hw * 0.55; th = g * p["tongue"]
        tm = np.clip(1 - ((X - cx) / max(1, tw)) ** 2 - ((Y - ty) / np.maximum(th, 1e-3)) ** 2, 0, 1) ** 0.6
        tongue = np.array([168, 72, 82], np.float32) * (0.82 + 0.18 * (1 - t))[..., None]
        col = col * (1 - tm[..., None]) + tongue * tm[..., None]
    # teeth: ivory bands under the upper lip / above the lower lip, softly shaded, with faint separations
    def teeth(edge, height, sign):
        if height <= 0:
            return None, None
        span = hw * 0.80
        th_ = np.minimum(g * height, 7.0) * np.clip(u * 1.4, 0, 1)
        d = (Y - edge) * sign                                           # distance from the lip into the mouth
        # tooth layout: centrals widest, narrowing towards the corners (in master pixels)
        ax = np.abs(X - cx)
        widths = [6.2, 5.0, 4.6, 4.2, 4.0, 4.0]
        edges = np.cumsum([0] + widths)
        idx = np.clip(np.searchsorted(edges, ax) - 1, 0, len(widths) - 1)
        lo = edges[idx]; wd = np.asarray(widths)[idx]
        f = np.clip((ax - lo) / wd, 0, 1)                                # 0..1 across one tooth
        tip = th_ * (1 - 0.10 * idx / 5) - 0.35 * (2 * f - 1) ** 4       # rounded biting edge per tooth
        m = smoothstep(-0.3, 0.7, d) * (1 - smoothstep(tip - 1.0, tip + 0.6, d)) * (ax < span) * (th_ > 0.6)
        m *= 1 - smoothstep(span - 3, span, ax)
        shade = (0.70 + 0.30 * smoothstep(0, 2.5, d)) * (1 - 0.30 * np.clip(ax / span, 0, 1) ** 1.5)
        gap = 1 - 0.12 * np.exp(-((f - 0) / 0.10) ** 2) * smoothstep(0.3, 1, d / np.maximum(tip, 1e-3)) * (ax > 1)
        c = np.array([222, 210, 198], np.float32) * (shade * gap)[..., None]
        return m, c
    for edge, h, sgn in ((U, p["uteeth"], 1), (L, p["lteeth"], -1)):
        m_, c_ = teeth(edge, h, sgn)
        if m_ is not None:
            col = col * (1 - m_[..., None]) + c_ * m_[..., None]
    # inner lip edges: a soft shadow line where the lips curl inwards
    edge_shadow = np.ones_like(Y)
    # the upper lip casts a soft shadow onto whatever is just below it
    edge_shadow *= 1 - 0.18 * np.exp(-np.maximum(Y - U, 0) / 2.0)
    col = col * edge_shadow[..., None]
    crease = np.array([128, 58, 62], np.float32)
    thin = 1 - smoothstep(0.8, 3.5, g)
    col = col * (1 - thin[..., None]) + crease * thin[..., None]
    col += rng.normal(0, 2.2, col.shape).astype(np.float32)           # the render's fine grain
    a = smoothstep(U - 0.5, U + 0.5, Y) * (1 - smoothstep(L - 0.5, L + 0.5, Y)) * inside * smoothstep(0.2, 1.4, g)
    out = warped.copy()
    out[..., :3] = warped[..., :3] * (1 - a[..., None]) + col * a[..., None]
    out[..., 3] = np.maximum(out[..., 3], a * 255)
    small = cv2.resize(np.clip(out, 0, 255), (rx1 - rx0, ry1 - ry0), interpolation=cv2.INTER_AREA)
    blur = cv2.GaussianBlur(small, (0, 0), 0.8)
    small[..., :3] = small[..., :3] + 0.12 * (small[..., :3] - blur[..., :3])
    res = master.copy()
    # composite: everything outside the permitted area stays the master's; a soft 3 px border inside it
    yy, xx = np.mgrid[ry0:ry1, rx0:rx1]
    border = np.minimum.reduce([xx - rx0, rx1 - 1 - xx, yy - ry0, ry1 - 1 - yy]).astype(np.float32)
    wgt = np.clip(border / 3.0, 0, 1)[..., None]
    res[ry0:ry1, rx0:rx1] = np.clip(crop * (1 - wgt) + small * wgt, 0, 255).astype(np.uint8)
    return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("master"); ap.add_argument("landmarks"); ap.add_argument("out")
    ap.add_argument("--profile", default="nova"); ap.add_argument("--shapes", default=",".join(SHAPES))
    a = ap.parse_args()
    from kit_spec import load_profile
    prof = load_profile(a.profile)
    master = np.asarray(Image.open(a.master).convert("RGBA"))
    lm = json.load(open(a.landmarks))
    H, W = master.shape[:2]
    os.makedirs(a.out, exist_ok=True)
    made = []
    for name in a.shapes.split(","):
        region = next(r for f, st, r, w in prof.kit if f == prof.file("mouth_" + name))
        box = [int(round(region[0] * W)), int(round(region[1] * H)), int(round(region[2] * W)), int(round(region[3] * H))]
        res = make_shape(master, lm, name, SHAPES[name], box)
        path = os.path.join(a.out, prof.file("mouth_" + name))
        Image.fromarray(res, "RGBA").save(path); made.append((name, res))
        print(path)
    if len(made) < len(SHAPES):
        return                                                          # the sheet is only written for a complete set
    # comparison sheet (x4)
    k = 4
    r0 = next(r for f, st, r, w in prof.kit if f == prof.file("mouth_A"))
    x0, y0, x1, y1 = int(round(r0[0] * W)), int(round(r0[1] * H)), int(round(r0[2] * W)), int(round(r0[3] * H))
    tiles = [("master", master)] + made
    sheet = Image.new("RGB", ((x1 - x0) * k * 3, (y1 - y0) * k * ((len(tiles) + 2) // 3)), (30, 30, 30))
    from PIL import ImageDraw
    for i, (n, im) in enumerate(tiles):
        t = Image.fromarray(im[y0:y1, x0:x1, :3]).resize(((x1 - x0) * k, (y1 - y0) * k), Image.LANCZOS)
        ImageDraw.Draw(t).text((6, 6), n, fill=(255, 255, 0)); sheet.paste(t, ((i % 3) * (x1 - x0) * k, (i // 3) * (y1 - y0) * k))
    sheet.save(os.path.join(a.out, "mouth_shapes_sheet.png"))


if __name__ == "__main__":
    main()
