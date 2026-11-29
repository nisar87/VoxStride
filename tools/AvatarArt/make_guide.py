"""Draws a character's positioning guide (transparent PNG at the profile's minimum size) from its profile guides.
    python3 -I tools/AvatarArt/make_guide.py [--profile nova] [out.png]"""
import argparse, os, sys
from PIL import Image, ImageDraw, ImageFont
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit_spec import load_profile  # noqa: E402


def make(prof, out):
    W, H = prof.min_size
    G = prof.guides
    im = Image.new("RGBA", (W, H), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    try:
        f = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", max(12, W // 50)); fs = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", max(10, W // 64))
    except OSError:
        f = fs = ImageFont.load_default()
    red, cy, gr, yl = (255, 60, 60, 255), (0, 200, 255, 255), (40, 220, 90, 255), (255, 200, 0, 255)
    def hy(key, c, label):
        if key in G:
            y = G[key] * H; d.line([(0, y), (W, y)], fill=c, width=2); d.text((8, y - f.size - 4), f"{label}  y={round(y)}", fill=c, font=f)
    m = G.get("side_margin_x", 0)
    if m:
        d.rectangle([0, 0, m * W, H], fill=(255, 0, 0, 40)); d.rectangle([(1 - m) * W, 0, W, H], fill=(255, 0, 0, 40))
    if "head_top_min_y" in G:
        d.rectangle([0, 0, W, G["head_top_min_y"] * H], fill=(255, 0, 0, 40))
    hy("head_top_min_y", red, "hair top must be below"); hy("eye_line_y", cy, "eye line"); hy("mouth_y", cy, "lips"); hy("chin_y", cy, "chin")
    hy("shoulder_y", gr, "shoulders"); hy("hands_top_y", yl, "hands zone top"); hy("hands_bottom_y", yl, "hands zone bottom")
    for k in ("pupil_left_x", "pupil_right_x"):
        if k in G and "eye_line_y" in G:
            x, y = G[k] * W, G["eye_line_y"] * H; d.ellipse([x - 10, y - 10, x + 10, y + 10], outline=cy, width=3)
    d.line([(W / 2, 0), (W / 2, H)], fill=(255, 255, 255, 160), width=1)
    for k in ("shoulder_left_x", "shoulder_right_x"):
        if k in G and "shoulder_y" in G:
            X = G[k] * W; d.line([(X, G["shoulder_y"] * H - 30), (X, G["shoulder_y"] * H + 30)], fill=gr, width=4)
    colours = [(255, 0, 255, 255), (255, 140, 0, 255)]
    for i, (fname, stage, region, what) in enumerate([k for k in prof.kit if k[2] and k[1] == "N2"][:2]):
        r = region; c = colours[i % 2]
        d.rectangle([r[0] * W, r[1] * H, r[2] * W, r[3] * H], outline=c, width=2); d.text((r[2] * W + 6, r[1] * H), what, fill=c, font=fs)
    d.text((8, H - 2 * f.size - 16), f"{prof.data.get('displayName', prof.id)} guide {W}x{H}. Red = keep empty. Centre line = face centre.", fill=(255, 255, 255, 255), font=f)
    im.save(out)
    return out


if __name__ == "__main__":
    ap = argparse.ArgumentParser(); ap.add_argument("--profile", default="nova"); ap.add_argument("out", nargs="?")
    a = ap.parse_args(); p = load_profile(a.profile)
    print(make(p, a.out or os.path.join(os.path.dirname(os.path.abspath(__file__)), f"{p.id}_guide_{p.min_size[0]}x{p.min_size[1]}.png")))
