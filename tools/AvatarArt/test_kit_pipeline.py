"""Synthetic end-to-end test of the art-kit pipeline (kit_check + kit_build). Not art: flat shapes only.
Each 'edit' is the master with one feature changed, plus the kind of damage a generator introduces (a few px shift,
slight colour drift), so alignment and colour matching are exercised.  python3 -I tools/AvatarArt/test_kit_pipeline.py"""
import json, os, sys, tempfile
import numpy as np
from PIL import Image, ImageDraw, ImageFilter
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import kit_build, rigkit

W, H = 1024, 1536
EYES = {"L": (438, 445), "R": (586, 445)}
MOUTH = (512, 576)

def draw(eyes="open", mouth="closed", brows="neutral", wide=False):
    im = Image.new("RGBA", (W, H), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    d.ellipse([290, 170, 734, 700], fill=(106, 61, 255, 255))                       # back hair
    d.rounded_rectangle([250, 790, 774, 1536], 90, fill=(237, 230, 255, 255))        # jacket
    d.rectangle([467, 600, 557, 820], fill=(236, 196, 178, 255))                     # neck
    d.ellipse([352, 255, 672, 655], fill=(246, 212, 196, 255))                       # face
    # skin texture so alignment has something to lock on
    rng = np.random.default_rng(1)
    for _ in range(400):
        x, y = rng.integers(370, 655), rng.integers(280, 640); c = int(rng.integers(-12, 12))
        d.point((int(x), int(y)), fill=(246 + c // 2, 212 + c, 196 + c, 255))
    for k, (x, y) in EYES.items():
        by = y - (48 if wide else 38) if brows != "worried" else y - 40
        tilt = (6 if k == "L" else -6) if brows == "worried" else 0
        d.line([(x - 30, by + tilt), (x + 30, by - tilt)], fill=(90, 50, 150, 255), width=7)
        if eyes == "open":
            r = 22 if wide else 16
            d.ellipse([x - 30, y - r, x + 30, y + r], fill=(255, 255, 255, 255))
            d.ellipse([x - 12, y - 12, x + 12, y + 12], fill=(122, 70, 210, 255)); d.ellipse([x - 5, y - 5, x + 5, y + 5], fill=(20, 10, 30, 255))
            d.arc([x - 32, y - r - 4, x + 32, y + r], 190, 350, fill=(40, 20, 50, 255), width=5)
        else:
            d.arc([x - 30, y - 10, x + 30, y + 12], 15, 165, fill=(40, 20, 50, 255), width=5)
    mx, my = MOUTH
    if mouth == "closed": d.ellipse([mx - 34, my - 9, mx + 34, my + 9], fill=(206, 96, 120, 255)); d.line([(mx - 30, my), (mx + 30, my)], fill=(150, 60, 80, 255), width=2)
    else:
        w, h = {"A": (30, 26), "E": (40, 12), "O": (18, 20), "F": (32, 8), "S": (42, 20)}[mouth]
        d.ellipse([mx - w - 6, my - h - 6, mx + w + 6, my + h + 6], fill=(206, 96, 120, 255))
        d.ellipse([mx - w, my - h, mx + w, my + h], fill=(110, 30, 45, 255))
        if mouth in ("A", "E", "S", "F"): d.rectangle([mx - w + 6, my - h, mx + w - 6, my - h + 7], fill=(250, 248, 245, 255))
    return im.filter(ImageFilter.GaussianBlur(0.8))

def damage(im, dx, dy, tint):
    a = np.asarray(im).astype(np.float32); a[..., :3] = np.clip(a[..., :3] * tint, 0, 255)
    im = Image.fromarray(a.astype(np.uint8), "RGBA")
    return im.transform(im.size, Image.AFFINE, (1, 0, -dx, 0, 1, -dy), resample=Image.BILINEAR)

def main():
    tmp = tempfile.mkdtemp(prefix="novakit-")
    kit = os.path.join(tmp, "kit"); os.makedirs(kit)
    master = draw(); master.save(os.path.join(kit, "nova_master_neutral.png"))
    files = {"nova_eyes_closed.png": dict(eyes="closed"), "nova_mouth_A.png": dict(mouth="A"), "nova_mouth_E.png": dict(mouth="E"),
             "nova_mouth_O.png": dict(mouth="O"), "nova_mouth_FV.png": dict(mouth="F"), "nova_mouth_smile_open.png": dict(mouth="S"),
             "nova_eyes_wide.png": dict(wide=True), "nova_concerned.png": dict(brows="worried")}
    rng = np.random.default_rng(5)
    for f, kw in files.items():
        damage(draw(**kw), float(rng.uniform(-3, 3)), float(rng.uniform(-3, 3)), np.array([1.03, 0.98, 1.0])).save(os.path.join(kit, f))
    lm = {"face_center": [512, 455], "nose": [512, 515], "head_radius": 200,
          "eyes": {k: {"box": [x - 34, y - 26, x + 34, y + 26]} for k, (x, y) in EYES.items()},
          "brows": {k: {"box": [x - 36, y - 62, x + 36, y - 26]} for k, (x, y) in EYES.items()},
          "mouth": {"box": [MOUTH[0] - 50, MOUTH[1] - 34, MOUTH[0] + 50, MOUTH[1] + 34]}, "chin_y": 655, "shoulder_y": 815}
    out = os.path.join(tmp, "nova.vxart"); prev = os.path.join(tmp, "preview")
    rep = kit_build.build(kit, lm, out, 1536, prev, profile="synthetic")
    print(json.dumps(rep, indent=1))
    failures = []
    if rep["neutral"]["meanDiff"] > 0.5: failures.append(f"neutral differs from the master: {rep['neutral']}")
    for pid in ("face", "eye.open.L", "eye.open.R", "mouth.a", "mouth.e", "mouth.o", "mouth.f", "mouth.smile-open", "surprise", "concern"):
        if pid not in rep["parts"]: failures.append(f"missing part {pid}")
    for pid, v in rep["variants"].items():
        g, l = v["globalShift"], v["localShift"]
        if max(abs(g[0] + l[0]), abs(g[1] + l[1])) > 4.5: failures.append(f"{pid}: alignment {g}+{l}")
        if not (0.9 < v["gain"][0] < 1.0 and 1.0 < v["gain"][1] < 1.06): failures.append(f"{pid}: colour gain {v['gain']} did not undo the tint")
    # the opened mouth must actually show in the evaluated rig, aligned with the undamaged drawing
    from preview2d import Renderer2D
    m, atlas = rigkit.load_package(out)
    r = Renderer2D(m, atlas, W, H)
    got = np.asarray(r.render({"mouthA": 1, "mouthOpen": 1}).convert("RGB")).astype(np.float32)
    want = np.asarray(Image.alpha_composite(Image.new("RGBA", (W, H), (0, 0, 0, 255)), draw(mouth="A")).convert("RGB")).astype(np.float32)
    x0, y0, x1, y1 = 462, 542, 562, 610
    err = np.abs(got[y0:y1, x0:x1] - want[y0:y1, x0:x1]).mean()
    print("mouthA region error vs. ground truth:", round(float(err), 2))
    if err > 12: failures.append(f"mouthA region error {err:.1f}")
    Image.fromarray(np.concatenate([want[y0 - 60:y1 + 60, x0 - 80:x1 + 80], got[y0 - 60:y1 + 60, x0 - 80:x1 + 80]], 1).astype(np.uint8)).save(os.path.join(prev, "mouthA-truth-vs-rig.png"))
    # eyes: open at rest, the closed-eye art (not a see-through mix) when the lids are down
    for vals, truth, name in (({}, draw(), "open"), ({"blinkL": 1, "blinkR": 1}, draw(eyes="closed"), "closed")):
        got = np.asarray(r.render(vals).convert("RGB")).astype(np.float32)
        want = np.asarray(Image.alpha_composite(Image.new("RGBA", (W, H), (0, 0, 0, 255)), truth).convert("RGB")).astype(np.float32)
        ex0, ey0, ex1, ey1 = 400, 415, 624, 475
        e = np.abs(got[ey0:ey1, ex0:ex1] - want[ey0:ey1, ex0:ex1]).mean()
        print(f"eyes {name} error vs. ground truth:", round(float(e), 2))
        if e > 8: failures.append(f"eyes {name} region error {e:.1f}")
    print("preview:", prev)
    print("FAILED:\n- " + "\n- ".join(failures) if failures else "PASSED")
    return 1 if failures else 0

if __name__ == "__main__":
    sys.exit(main())
