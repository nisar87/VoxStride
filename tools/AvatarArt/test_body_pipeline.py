"""Synthetic end-to-end test of the body stage (shapes only, not art): torso, two-bone arms, hand shapes from pose
drawings, back hair and pendant.   python3 -I tools/AvatarArt/test_body_pipeline.py"""
import json, os, sys, tempfile
import numpy as np
from PIL import Image, ImageDraw, ImageFilter
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import kit_build, rigkit
import test_kit_pipeline as face

W, H = 1024, 1536
SH = {"L": (384, 840), "R": (640, 840)}
REST = {"L": ((330, 1060), (430, 1230)), "R": ((694, 1060), (594, 1230))}        # elbows out, hands together in front of the waist
def arm(sh, u, f, l1, l2):   # joint positions for companion-convention angles (constant limb lengths, like real arms)
    import math
    e = (sh[0] - math.sin(math.radians(u)) * l1, sh[1] + math.cos(math.radians(u)) * l1)
    w = (e[0] - math.sin(math.radians(u + f)) * l2, e[1] + math.cos(math.radians(u + f)) * l2)
    return (round(e[0]), round(e[1])), (round(w[0]), round(w[1]))
L1, L2 = 226, 197
WAVE = arm(SH["R"], -125, -55, L1, L2)                                             # right arm raised beside the head
THUMB = arm(SH["R"], -35, 150, L1, L2)


def figure(arms=True, right=None, hand_r="relaxed", hair_only=False, pendant=True):
    im = Image.new("RGBA", (W, H), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    d.ellipse([290, 170, 734, 700], fill=(106, 61, 255, 255))                     # back hair
    if hair_only:
        return im.filter(ImageFilter.GaussianBlur(0.8))
    base = face.draw()                                                             # the face kit's head, neck and torso
    im.alpha_composite(base)
    d = ImageDraw.Draw(im)
    if pendant:
        d.line([(512, 820), (512, 900)], fill=(200, 200, 215, 255), width=3); d.ellipse([496, 900, 528, 940], fill=(211, 140, 255, 255))
    if arms:
        for S in ("L", "R"):
            el, wr = (right if (S == "R" and right) else REST[S])
            sh = SH[S]
            d.line([sh, el], fill=(205, 195, 240, 255), width=58); d.ellipse([el[0] - 29, el[1] - 29, el[0] + 29, el[1] + 29], fill=(205, 195, 240, 255))
            d.line([el, wr], fill=(196, 186, 236, 255), width=50)
            h = hand_r if S == "R" else "relaxed"
            if h == "open": d.ellipse([wr[0] - 34, wr[1] - 48, wr[0] + 34, wr[1] + 30], fill=(240, 196, 176, 255)); [d.line([(wr[0] + dx, wr[1] - 30), (wr[0] + dx * 1.4, wr[1] - 78)], fill=(240, 196, 176, 255), width=12) for dx in (-24, -8, 8, 24)]
            elif h == "thumb": d.ellipse([wr[0] - 30, wr[1] - 26, wr[0] + 30, wr[1] + 26], fill=(236, 190, 170, 255)); d.rectangle([wr[0] - 8, wr[1] - 70, wr[0] + 8, wr[1] - 20], fill=(236, 190, 170, 255))
            else: d.ellipse([wr[0] - 30, wr[1] - 26, wr[0] + 30, wr[1] + 26], fill=(240, 196, 176, 255))
    return im.filter(ImageFilter.GaussianBlur(0.8))


def main():
    tmp = tempfile.mkdtemp(prefix="novabody-"); kit = os.path.join(tmp, "kit"); os.makedirs(kit)
    figure().save(os.path.join(kit, "nova_master_neutral.png"))
    figure(arms=False).save(os.path.join(kit, "nova_arms_removed.png"))
    figure(hair_only=True).save(os.path.join(kit, "nova_hair_back.png"))
    figure(pendant=False).save(os.path.join(kit, "nova_pendant_removed.png"))   # torso under the pendant
    figure(right=WAVE, hand_r="open").save(os.path.join(kit, "nova_wave.png"))
    figure(right=THUMB, hand_r="thumb").save(os.path.join(kit, "nova_thumbs_up.png"))
    lm = {"face_center": [512, 455], "nose": [512, 515], "head_radius": 200,
          "eyes": {k: {"box": [x - 34, y - 26, x + 34, y + 26]} for k, (x, y) in face.EYES.items()},
          "brows": {k: {"box": [x - 36, y - 62, x + 36, y - 26]} for k, (x, y) in face.EYES.items()},
          "mouth": {"box": [462, 542, 562, 610]}, "chin_y": 655, "shoulder_y": 815,
          "body": {"shoulderL": list(SH["L"]), "elbowL": list(REST["L"][0]), "wristL": list(REST["L"][1]),
                   "shoulderR": list(SH["R"]), "elbowR": list(REST["R"][0]), "wristR": list(REST["R"][1]),
                   "handRadius": 34, "pendant": [512, 920, 26],
                   "poses": {"wave": {"elbowR": list(WAVE[0]), "wristR": list(WAVE[1])}, "thumbs_up": {"elbowR": list(THUMB[0]), "wristR": list(THUMB[1])}}}}
    out = os.path.join(tmp, "nova.vxart"); prev = os.path.join(tmp, "preview")
    rep = kit_build.build(kit, lm, out, 1536, prev, profile="synthetic")
    print(json.dumps({k: rep[k] for k in ("parts", "triangles", "atlas", "neutral", "poses") if k in rep}, indent=1))
    failures = []
    for pid in ("base", "arm.L.upper", "arm.L.fore", "hand.L.relaxed", "arm.R.upper", "arm.R.fore", "hand.R.relaxed", "hand.R.open", "hand.R.thumb", "hair.back", "accessory.pendant"):
        if pid not in rep["parts"]: failures.append(f"missing part {pid}")
    if rep["neutral"]["meanDiff"] > 0.6: failures.append(f"rest pose differs from the master: {rep['neutral']}")
    m, atlas = rigkit.load_package(out)
    if "Wave" not in m.get("armRig", {}).get("poses", {}): failures.append("no Wave calibration")
    # pendant: its own pendulum channel, and no painted copy left on the torso when it swings
    pend = [b for b in m.get("bones", m.get("armRig", {}).get("bones", [])) if b.get("id") == "accessory.pendant"]
    if not pend or pend[0].get("param") != "pendantSwing": failures.append(f"pendant bone not on pendantSwing: {pend}")
    if rep.get("pendant", {}).get("filledFrom") != "pendant_removed": failures.append(f"torso under the pendant not repainted: {rep.get('pendant')}")
    from preview2d import Renderer2D
    r = Renderer2D(m, atlas, W, H)
    def arm_mask(img):   # sleeve/hand pixels on the viewer's right side above the waist
        a = np.asarray(img.convert("RGB")).astype(int)
        sleeve = (np.abs(a - [205, 195, 240]).max(-1) < 18) | (np.abs(a - [196, 186, 236]).max(-1) < 18) | (np.abs(a - [240, 196, 176]).max(-1) < 18)
        sleeve[:, :560] = False
        return sleeve
    sheet = []
    for name, vals, truth in (("wave", {"shoulderR": m["armRig"]["poses"]["Wave"]["shoulderR"], "elbowR": m["armRig"]["poses"]["Wave"]["elbowR"], "handR.relaxed": 0, "handR.open": 1}, figure(right=WAVE, hand_r="open")),
                              ("thumbs up", {"shoulderR": m["armRig"]["poses"]["ThumbsUp"]["shoulderR"], "elbowR": m["armRig"]["poses"]["ThumbsUp"]["elbowR"], "handR.relaxed": 0, "handR.thumb": 1}, figure(right=THUMB, hand_r="thumb"))):
        got = r.render(vals); a, b = arm_mask(got), arm_mask(Image.alpha_composite(Image.new("RGBA", (W, H), (0, 0, 0, 255)), truth))
        iou = (a & b).sum() / max(1, (a | b).sum())
        print(f"{name}: arm IoU vs. the pose drawing {iou:.2f}")
        if iou < 0.7: failures.append(f"{name} arm IoU {iou:.2f}")
        sheet.append((name, got, truth))
    tiles = [("rest", r.render({}))] + [(f"{n} (rig)", g) for n, g, _ in sheet] + [(f"{n} (drawing)", t) for n, _, t in sheet] + [("hair sway +30", r.render({"hairSway": 30, "headRoll": 1})), ("pendant +15", r.render({"pendantSwing": 15}))]
    tw, th = 300, 450; im = Image.new("RGB", (tw * len(tiles), th), (60, 60, 70))
    for i, (n, t) in enumerate(tiles):
        c = Image.alpha_composite(Image.new("RGBA", (W, H), (128, 128, 128, 255)), t.convert("RGBA")).convert("RGB").resize((tw, th))
        ImageDraw.Draw(c).text((5, 5), n, fill=(255, 255, 0)); im.paste(c, (i * tw, 0))
    im.save(os.path.join(prev, "body-sheet.png")); print("sheet:", os.path.join(prev, "body-sheet.png"))
    print("FAILED:\n- " + "\n- ".join(failures) if failures else "PASSED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
