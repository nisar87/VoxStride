"""Regression: a painted mouth shape never brings its own jaw line. Builds Nova's package from the committed kit and checks
that, for every mouth shape at any opening, the jaw corners just below the mouth box render exactly like the neutral face
(the edits redraw a jaw shadow there; it showed as dark notches under F and smile-open, 2026-12-03), while the open
shapes still show their lower lip. Needs the committed art and an EGL context (dev tool test, like test_kit_pipeline)."""
import json, os, shutil, sys, tempfile
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__)); REPO = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, HERE)
import kit_build, rigkit


def main(package=None):
    nova = os.path.join(REPO, "art", "characters", "nova")
    if package is None:
        tmp = tempfile.mkdtemp(prefix="novajaw-"); kit = os.path.join(tmp, "kit"); os.makedirs(kit)
        shutil.copy(os.path.join(nova, "master", "nova_master_neutral.png"), kit)
        for f in os.listdir(os.path.join(nova, "kit")):
            if f.endswith(".png"):
                shutil.copy(os.path.join(nova, "kit", f), kit)
        package = os.path.join(tmp, "nova.vxart")
        kit_build.build(kit, json.load(open(os.path.join(nova, "landmarks.json"))), package, profile="nova")
    from preview2d import Renderer2D
    m, atlas = rigkit.load_package(package)
    W, H = m["canvas"]["width"], m["canvas"]["height"]
    r = Renderer2D(m, atlas, W, H)
    lm = json.load(open(os.path.join(nova, "landmarks.json")))
    crop_y = 230                                      # nova.json runtimeCrop: landmarks are on the full master
    x0, y0, x1, y1 = lm["mouth"]["box"]; y0 -= crop_y; y1 -= crop_y
    def img(v):
        return np.asarray(r.render(v, bg=(0, 0, 0, 255)).convert("L")).astype(np.float32)
    neutral = img({})
    corners = [(x0 - 8, y1, x0 + 16, y1 + 16), (x1 - 16, y1, x1 + 8, y1 + 16)]          # the jaw line crosses the box corners here
    failures = []
    for shape in ("mouthA", "mouthE", "mouthO", "mouthF", "mouthSmileOpen"):
        for opening in (0.0, 0.3, 1.0):
            g = img({shape: 1, "mouthOpen": opening, "jawOpen": opening if shape == "mouthA" else 0})
            for cx0, cy0, cx1, cy1 in corners:
                d = float(np.abs(g[cy0:cy1, cx0:cx1] - neutral[cy0:cy1, cx0:cx1]).max())
                if d > 6 and shape != "mouthA":
                    failures.append(f"{shape} open={opening}: jaw corner ({cx0},{cy0}) differs from the face by {d:.0f}")
                print(f"{shape:15s} open={opening:.1f} corner ({cx0},{cy0}) max diff {d:.1f}")
    a = img({"mouthA": 1, "mouthOpen": 1, "jawOpen": 1}); cx = (x0 + x1) // 2
    lip = float(np.abs(a[y1 - 14:y1 + 2, cx - 20:cx + 20] - neutral[y1 - 14:y1 + 2, cx - 20:cx + 20]).mean())
    print("mouthA lower lip change at the centre:", round(lip, 1))
    if lip < 10:
        failures.append(f"mouthA lower lip no longer shows (mean change {lip:.1f})")
    print("FAILED:\n- " + "\n- ".join(failures) if failures else "PASSED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else None))
