"""Validation rules per asset kind (kit_check.check_edit) on synthetic images: face edits keep transparency and every
pixel outside their area; body poses may change the silhouette inside their area only; removal layers never add
pixels; separate layers must be non-empty and sharp.   python3 -I tools/AvatarArt/test_kit_check.py"""
import os, sys, tempfile
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit_check import check_edit

W, H = 200, 300
FACE = (0.40, 0.30, 0.60, 0.40)          # x 80-120, y 90-120
ARM = (0.50, 0.20, 1.00, 1.00)           # viewer's right, x 100-200, y 60-300


def master():
    a = np.zeros((H, W, 4), np.uint8)
    yy, xx = np.mgrid[0:H, 0:W]
    body = ((xx - 100) / 60.0) ** 2 + ((yy - 200) / 110.0) ** 2 < 1
    head = ((xx - 100) / 30.0) ** 2 + ((yy - 100) / 35.0) ** 2 < 1
    rng = np.random.default_rng(1)
    a[..., :3] = (rng.integers(0, 255, (H, W, 3)) * 0.2 + 150).astype(np.uint8)
    a[..., 3] = np.where(body | head, 255, 0)
    return a


def run(kind, edit, region):
    out = tempfile.mkdtemp()
    rep = {}
    issues = check_edit(Image.fromarray(master(), "RGBA"), Image.fromarray(edit, "RGBA"), region, rep, out, "t", kind)
    return issues, rep


def has(issues, text):
    return any(text in i for i in issues)


def main():
    m = master()
    # face: a composited edit inside the area, alpha untouched -> OK, exact
    e = m.copy(); e[95:115, 85:115, :3] = 40
    iss, rep = run("face", e, FACE); assert not iss and rep["exactComposite"], (iss, rep)
    # face: transparency changed (a semi-transparent hole) -> rejected
    e2 = e.copy(); e2[100:104, 90:94, 3] = 120
    iss, _ = run("face", e2, FACE); assert has(iss, "transparency changed"), iss
    # face: something outside the area changed -> not an exact composite
    e3 = e.copy(); e3[200:220, 60:90, :3] = 20
    iss, rep = run("face", e3, FACE); assert not rep["exactComposite"] and has(iss, "not an exact composite"), iss
    # face: nothing changed -> missing edit
    iss, _ = run("face", m.copy(), FACE); assert has(iss, "barely changed"), iss
    # body pose: a raised arm adds opaque pixels inside the gesture area -> OK
    p = m.copy(); p[70:160, 150:175, 3] = 255; p[70:160, 150:175, :3] = 160
    iss, rep = run("body-pose", p, ARM); assert not iss and rep["silhouetteAddedPx"] > 1000, (iss, rep)
    # body pose: silhouette changed outside the gesture area -> rejected
    p2 = p.copy(); p2[150:200, 50:70, 3] = 0
    iss, _ = run("body-pose", p2, ARM); assert has(iss, "outside the gesture area"), iss
    # body pose: the arm runs off the canvas -> cut off
    p3 = m.copy(); p3[60:120, 160:200, 3] = 255; p3[60:120, 160:200, :3] = 160
    iss, _ = run("body-pose", p3, ARM); assert has(iss, "cut off"), iss
    # body pose: a hazy new outline -> rejected
    p4 = m.copy(); p4[70:160, 150:175, 3] = 110
    iss, _ = run("body-pose", p4, ARM); assert has(iss, "hazy"), iss
    # body layer: removal may make pixels transparent (OK) but never add any
    r = m.copy(); r[150:250, 150:160, 3] = 0
    iss, _ = run("body-layer", r, ARM); assert not iss, iss
    r2 = m.copy(); r2[70:160, 150:175, 3] = 255
    iss, _ = run("body-layer", r2, ARM); assert has(iss, "may only repaint or remove"), iss
    # separate layer: empty -> rejected; a clean shape -> OK
    iss, _ = run("separate-layer", np.zeros_like(m), None); assert has(iss, "empty"), iss
    hb = np.zeros_like(m); hb[40:200, 50:150] = (90, 60, 140, 255)
    iss, rep = run("separate-layer", hb, None); assert not iss and rep["bbox"] == [50, 40, 150, 200], (iss, rep)
    # size mismatch
    iss, _ = run("face", np.zeros((H, W + 2, 4), np.uint8), FACE); assert has(iss, "differs from the master"), iss
    print("PASSED")


if __name__ == "__main__":
    main()
