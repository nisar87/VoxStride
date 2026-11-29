"""TECHNICAL FIXTURE ONLY (not production art): builds a rigged 2.5D test character from a crop of the owner's
reference image 01_Nova_Cinematic_Hero.png, to develop and verify the artistic renderer before the approved master
artwork and layers exist. Hidden regions (eye whites, skin under brows, mouth interior) are filled by local
inpainting/painting and are visibly approximate. Do not ship.

    python nova_fixture.py <hero.png> <out.vxart> [overlay.png]
"""
import sys, json
import numpy as np, cv2
from PIL import Image, ImageDraw
import rigkit

S = 2.0                         # upscale of the crop
CROP = (230, 0, 800, 640)       # hero-image pixels

def C(p):                       # hero px -> canvas px
    return ((p[0] - CROP[0]) * S, (p[1] - CROP[1]) * S)

# ---- landmarks measured on the hero image (pixels) ----
EYE = {
    'L': dict(upper=[(480, 178), (490, 171), (500, 167), (511, 165), (524, 167), (535, 172), (544, 186)],
              lower=[(544, 186), (533, 189), (520, 190), (505, 189), (491, 185), (480, 178)], iris=(510, 178), r=13.5),
    'R': dict(upper=[(601, 199), (610, 191), (620, 187), (631, 186), (643, 191), (652, 199), (656, 207)],
              lower=[(656, 207), (645, 210), (633, 211), (620, 208), (609, 204), (601, 199)], iris=(624, 197), r=12.5),
}
BROW = {'L': [(462, 152), (476, 138), (498, 128), (522, 124), (546, 127), (566, 138), (564, 147), (542, 142), (520, 141), (500, 146), (482, 153), (468, 160)],
        'R': [(602, 168), (610, 155), (626, 148), (646, 148), (663, 155), (670, 166), (662, 170), (644, 163), (627, 163), (612, 169)]}
LIP_TOP = [(512, 276), (530, 272), (548, 270), (563, 272), (580, 274), (598, 280), (618, 296)]
SEAM = [(512, 277), (530, 281), (548, 284), (565, 286), (585, 288), (603, 291), (618, 297)]
LIP_BOT = [(618, 297), (605, 305), (588, 310), (566, 312), (545, 307), (528, 297), (512, 278)]
FACE_C = (560, 230)
NOSE = (585, 245)

def poly_mask(shape, pts, feather=0.0):
    m = Image.new('L', (shape[1], shape[0]), 0); ImageDraw.Draw(m).polygon([C(p) for p in pts], fill=255)
    a = np.asarray(m).astype(np.float32) / 255
    if feather: a = cv2.GaussianBlur(a, (0, 0), feather)
    return a

def interp_line(pts, x):
    xs = [C(p)[0] for p in pts]; ys = [C(p)[1] for p in pts]
    order = np.argsort(xs); return np.interp(x, np.array(xs)[order], np.array(ys)[order])

def layer(img, alpha):
    out = np.zeros(img.shape[:2] + (4,), np.uint8); out[..., :3] = img[..., :3]; out[..., 3] = np.clip(alpha * 255, 0, 255).astype(np.uint8)
    return out

def build(hero_path, out_path, overlay=None):
    hero = Image.open(hero_path).convert('RGB').crop(CROP)
    W, H = int(hero.width * S), int(hero.height * S)
    src = np.asarray(hero.resize((W, H), Image.LANCZOS)).copy()
    shape = src.shape
    base = src.copy()
    # ---- hidden regions in the base: eyes without iris (sclera), skin under the brows, mouth interior ----
    for k, e in EYE.items():
        opening = poly_mask(shape, e['upper'] + e['lower'])
        cx, cy = C(e['iris']); yy, xx = np.mgrid[0:H, 0:W]
        irisd = ((xx - cx) ** 2 + (yy - cy) ** 2) < (e['r'] * S * 1.25) ** 2
        m = ((opening > 0.5) & irisd).astype(np.uint8) * 255
        # sclera colour sampled from her own visible eye white (inside the opening, outside the iris)
        vis = (opening > 0.8) & ~(((xx - cx) ** 2 + (yy - cy) ** 2) < (e['r'] * S * 1.4) ** 2)
        lum = src[..., :3].mean(-1)
        pick = vis & (lum > np.percentile(lum[vis], 60)) if vis.any() else vis
        sclera = np.median(src[pick][:, :3], 0).astype(np.float32) if pick.any() else np.array([230, 220, 230], np.float32)
        base = cv2.inpaint(base, m, 9, cv2.INPAINT_TELEA)
        a = cv2.GaussianBlur(m.astype(np.float32) / 255, (0, 0), 2)[..., None] * 0.75
        shade = np.clip((yy - (cy - e['r'] * S)) / (2 * e['r'] * S), 0, 1)[..., None]       # lid shadow at the top
        base = (base * (1 - a) + (sclera * (0.82 + 0.18 * shade)) * a).astype(np.uint8)
    for k, b in BROW.items():
        m = (poly_mask(shape, b) > 0.2).astype(np.uint8) * 255
        m = cv2.dilate(m, np.ones((13, 13), np.uint8)); base = cv2.inpaint(base, m, 15, cv2.INPAINT_TELEA)
    interior = poly_mask(shape, SEAM + LIP_BOT[1:-1])
    yy = np.mgrid[0:H, 0:W][0].astype(np.float32)
    seam_y = interp_line(SEAM, np.arange(W))[None, :]
    depth = np.clip((yy - seam_y) / (14 * S), 0, 1)[..., None]
    mouth = np.array([112, 34, 52], np.float32) * (1 - depth) + np.array([46, 10, 20], np.float32) * depth      # wine -> deep shadow
    xs = np.arange(W)[None, :].astype(np.float32)
    lx, rx = C(SEAM[0])[0], C(SEAM[-1])[0]
    across = np.clip(1 - np.abs((xs - (lx + rx) / 2) / ((rx - lx) * 0.34)), 0, 1) ** 0.6                  # teeth only in the middle
    tooth_h = (yy - seam_y) / (3.2 * S)
    teeth = (np.clip(1 - np.abs(tooth_h - 0.5) * 2, 0, 1) ** 0.5 * across)[..., None] * 0.9
    tshade = np.clip(1 - tooth_h, 0.55, 1)[..., None]
    mouth = mouth * (1 - teeth) + np.array([232, 222, 224], np.float32) * tshade * teeth
    base = (base * (1 - interior[..., None]) + mouth * interior[..., None]).astype(np.uint8)
    # feathered rectangle alpha for the whole fixture (no background separation in a reference crop)
    yy2, xx2 = np.mgrid[0:H, 0:W]
    edge = np.minimum.reduce([xx2, W - 1 - xx2, yy2, H - 1 - yy2]).astype(np.float32)
    frame_a = np.clip(edge / 40, 0, 1)

    parts = []
    P = lambda *a, **k: parts.append(rigkit.Part(*a, **k)) or parts[-1]
    pb = P('base', layer(base, frame_a), 0, step=40)
    for k, e in EYE.items():
        op = poly_mask(shape, e['upper'] + e['lower'], 0.6)
        P(f'eyewhite.{k}', layer(base, op), 10, step=10)
        cx, cy = C(e['iris']); yy3, xx3 = np.mgrid[0:H, 0:W]
        d = np.sqrt((xx3 - cx) ** 2 + (yy3 - cy) ** 2); ia = np.clip((e['r'] * S * 1.3 - d) / 2.0, 0, 1)
        P(f'iris.{k}', layer(src, ia), 11, mask=f'eyewhite.{k}', step=8)
        # upper lid band: original pixels from the crease down to the lash line (identical at rest)
        crease = [(x, y - 11) for x, y in e['upper']]
        lid = poly_mask(shape, crease + e['upper'][::-1], 0.6)
        P(f'lid.{k}', layer(src, lid), 12, step=6)
    for k, b in BROW.items():
        P(f'brow.{k}', layer(src, poly_mask(shape, b, 1.5)), 13, step=8)
    lip = poly_mask(shape, SEAM + LIP_BOT[1:-1], 0.8)
    P('lip.lower', layer(src, lip), 14, step=6)

    # ---- deformation keys ----
    fc, nose = np.array(C(FACE_C)), np.array(C(NOSE))
    def depth_w(p):
        """Pseudo depth: 1 on the face centre, more on the nose, fading to 0 by the outer hair/background."""
        d = np.linalg.norm(p - fc, axis=1) / (175 * S)
        w = np.clip(1 - d, 0, 1) ** 1.3
        w += 0.6 * np.exp(-np.sum((p - nose) ** 2, 1) / (2 * (28 * S) ** 2))
        return w[:, None]
    def turn(dx, dy):
        return lambda p: depth_w(p) * np.array([dx, dy]) * S
    for part in parts:
        part.key('headYaw', 1, turn(11, 0)).key('headYaw', -1, turn(-11, 0))
        part.key('headPitch', 1, turn(0, 7)).key('headPitch', -1, turn(0, -7))
        # breathing: rise of the lower canvas (shoulders/chest) only
        part.key('breath', 1, lambda p: np.stack([np.zeros(len(p)), -np.clip((p[:, 1] - C((0, 360))[1]) / (200 * S), 0, 1) * 3 * S], 1))
    by = {p.id: p for p in parts}
    for k, e in EYE.items():
        cx, cy = C(e['iris'])
        by[f'iris.{k}'].key('gazeX', 1, lambda p: np.tile([5.5 * S, 0], (len(p), 1))).key('gazeX', -1, lambda p: np.tile([-5.5 * S, 0], (len(p), 1)))
        by[f'iris.{k}'].key('gazeY', 1, lambda p: np.tile([0, 2.5 * S], (len(p), 1))).key('gazeY', -1, lambda p: np.tile([0, -2.5 * S], (len(p), 1)))
        up, lo = e['upper'], e['lower']
        def blink(p, up=up, lo=lo):
            yu = interp_line(up, p[:, 0]); yl = interp_line(lo, p[:, 0])
            band_top = yu - 11 * S
            w = np.clip((p[:, 1] - band_top) / np.maximum(yu - band_top, 1), 0, 1) ** 1.2      # 0 at the crease, 1 at the lashes
            return np.stack([np.zeros(len(p)), (yl - yu + 1.0 * S) * w], 1)
        by[f'lid.{k}'].key('blink', 1, blink)
        by[f'brow.{k}'].key('browRaise', 1, lambda p: np.tile([0, -4.5 * S], (len(p), 1))).key('browRaise', -1, lambda p: np.tile([0.5 * S, 3 * S], (len(p), 1)))
    mc = np.array(C((565, 288)))
    left, right = np.array(C(SEAM[0])), np.array(C(SEAM[-1]))
    def corners(p, up=7.0, out=3.5):
        wl = np.exp(-np.sum((p - left) ** 2, 1) / (2 * (14 * S) ** 2)); wr = np.exp(-np.sum((p - right) ** 2, 1) / (2 * (14 * S) ** 2))
        return np.stack([(-wl + wr) * out * S, -(wl + wr) * up * S], 1)
    def jaw(open_px):
        def f(p):
            seam = interp_line(SEAM, p[:, 0]); below = np.clip((p[:, 1] - seam) / (6 * S), 0, 1)
            far = np.exp(-np.sum((p - mc) ** 2, 1) / (2 * (60 * S) ** 2))
            return np.stack([np.zeros(len(p)), below * far * open_px * S], 1)
        return f
    for part in parts:
        if part.id in ('base', 'lip.lower'):
            part.key('smile', 1, corners)
    by['lip.lower'].key('mouthOpen', 1, lambda p: np.stack([np.zeros(len(p)), np.full(len(p), 9.0 * S)], 1))
    by['base'].key('mouthOpen', 1, lambda p: jaw(9.0)(p) * (np.array([[0, 1]]) * (p[:, 1:2] > interp_line(LIP_BOT, p[:, 0])[:, None] - 2 * S)))

    params = [('headYaw', -1, 1, 0), ('headPitch', -1, 1, 0), ('blink', 0, 1, 0), ('gazeX', -1, 1, 0), ('gazeY', -1, 1, 0),
              ('mouthOpen', 0, 1, 0), ('smile', 0, 1, 0), ('browRaise', -1, 1, 0), ('breath', 0, 1, 0)]
    prov = {'kind': 'technical-fixture', 'source': 'crop of owner reference 01_Nova_Cinematic_Hero.png', 'shippable': False,
            'note': 'For renderer/rig development only; hidden regions are approximate. Replace with owner-approved master art.'}
    lic = {'assets': [{'name': 'nova-fixture', 'source': 'VoxStride_Cinematic_Design_References.zip (owner-supplied reference)', 'license': 'owner reference, internal test only', 'ship': False}]}
    m, atlas = rigkit.write_package(out_path, 'nova-fixture', (W, H), params, parts, prov, lic)
    print('parts', len(parts), 'triangles', sum(len(p['indices']) // 3 for p in m['parts']), 'atlas', atlas.shape[:2], 'canvas', (W, H))
    if overlay:
        ov = Image.fromarray(src).convert('RGB'); d = ImageDraw.Draw(ov)
        for e in EYE.values():
            d.line([C(p) for p in e['upper']], fill=(0, 255, 0), width=2); d.line([C(p) for p in e['lower']], fill=(0, 200, 255), width=2)
            cx, cy = C(e['iris']); r = e['r'] * S; d.ellipse([cx - r, cy - r, cx + r, cy + r], outline=(255, 255, 0), width=2)
        for b in BROW.values(): d.polygon([C(p) for p in b], outline=(255, 0, 0))
        for line, col in ((LIP_TOP, (255, 0, 255)), (SEAM, (255, 255, 0)), (LIP_BOT, (0, 255, 255))): d.line([C(p) for p in line], fill=col, width=2)
        ov.crop((int(C((450, 110))[0]), int(C((450, 110))[1]), int(C((690, 330))[0]), int(C((690, 330))[1]))).save(overlay)
        Image.fromarray(base).crop((int(C((450, 110))[0]), int(C((450, 110))[1]), int(C((690, 330))[0]), int(C((690, 330))[1]))).save(overlay.replace('.png', '-base.png'))

if __name__ == '__main__':
    build(sys.argv[1], sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else None)
