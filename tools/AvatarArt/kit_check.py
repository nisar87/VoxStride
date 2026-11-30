"""Checks a delivered character art kit against its profile (tools/AvatarArt/characters/<id>.json; Nova's human-readable
contract is docs/VoxStride_Nova_Asset_Contract.md).

    python3 -I tools/AvatarArt/kit_check.py <kit-folder> [--profile nova] [--out <report-folder>] [--key-background]

For the master: size, 2:3 aspect, real transparency (or, with --key-background, a flat background turned into alpha),
empty margins, no haze/glow, silhouette inside the guides, plus composites on white/black/grey and the guide overlay.
For each edit (eyes closed, mouth shapes, poses): same canvas, global alignment to the master, how much changed
outside the area that was supposed to change (identity/texture drift), and that the intended area really changed.
Read-only on the inputs; writes report.json, report.md and preview PNGs. Never uploads anything.
"""
import argparse, json, os, sys
import numpy as np
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit_spec import load_profile  # noqa: E402

Image.MAX_IMAGE_PIXELS = 64_000_000


def load(path):
    im = Image.open(path)
    im.load()
    return im


def key_flat_background(rgb, tol=18.0, feather=10.0):
    """Turns a flat, single-colour background (sampled from the four corners) into alpha. Soft edge, no spill fix."""
    a = np.asarray(rgb.convert("RGB"), np.float32)
    h, w, _ = a.shape
    k = max(4, min(h, w) // 64)
    corners = np.concatenate([a[:k, :k].reshape(-1, 3), a[:k, -k:].reshape(-1, 3), a[-k:, :k].reshape(-1, 3), a[-k:, -k:].reshape(-1, 3)])
    bg = np.median(corners, 0)
    spread = float(np.abs(corners - bg).max())
    d = np.sqrt(((a - bg) ** 2).sum(-1))
    alpha = np.clip((d - tol) / feather, 0, 1)
    out = np.dstack([a, alpha * 255]).astype(np.uint8)
    return Image.fromarray(out, "RGBA"), bg.tolist(), spread


def check_master(im, report, out, prof):
    ASPECT, GUIDES, MIN_SIZE = prof.aspect, prof.guides, prof.min_size
    issues = []
    w, h = im.size
    report["size"] = [w, h]
    if w < MIN_SIZE[0] or h < MIN_SIZE[1]:
        issues.append(f"too small: {w}x{h}, minimum {MIN_SIZE[0]}x{MIN_SIZE[1]}")
    if abs(w / h - ASPECT) > 0.01:
        issues.append(f"aspect {w}:{h} does not match the profile's {prof.data['canvas']['aspect'][0]}:{prof.data['canvas']['aspect'][1]}")
    if im.mode != "RGBA":
        issues.append(f"no transparency channel (mode {im.mode})")
        return issues
    a = np.asarray(im, np.uint8)[..., 3].astype(np.float32) / 255
    transparent = float((a < 0.02).mean())
    report["transparentFraction"] = round(transparent, 3)
    if transparent < 0.2:
        issues.append(f"only {transparent:.0%} of the canvas is transparent: background probably not removed")
    corners = [a[0, 0], a[0, -1], a[-1, 0]]
    if max(corners) > 0.02:
        issues.append("top/side corners are not transparent")
    # haze: faint pixels far from the silhouette (glow, smoke, background remnants)
    solid = a > 0.9
    from scipy import ndimage  # local CPU only
    dist = ndimage.distance_transform_edt(~solid)
    haze = (a > 0.03) & (a < 0.9) & (dist > max(6, w / 170))
    report["hazePixels"] = int(haze.sum())
    if haze.sum() > w * h * 0.002:
        issues.append(f"{int(haze.sum())} faint pixels away from the silhouette (glow, haze or background remnants)")
    ys, xs = np.nonzero(a > 0.1)
    if len(xs):
        top = ys.min() / h
        report["silhouetteTop"] = round(float(top), 3)
        if top < GUIDES["head_top_min_y"]:
            issues.append(f"hair reaches {top:.1%} from the top; keep the top {GUIDES['head_top_min_y']:.0%} empty")
        m = GUIDES["side_margin_x"]
        side = a[:, : int(m * w)].sum() + a[:, int((1 - m) * w):].sum()
        frac = float(side / max(1, a.sum()))
        report["sideMarginFraction"] = round(frac, 4)
        if frac > 0.02:
            issues.append(f"{frac:.1%} of the character is in the outer {m:.0%} side margins (needed for gestures)")
        bottom = a[-3:].mean()
        report["bodyMeetsBottom"] = bool(bottom > 0.05)
    # composites
    for name, col in (("white", (255, 255, 255)), ("black", (0, 0, 0)), ("grey", (128, 128, 128))):
        bg = Image.new("RGBA", im.size, col + (255,))
        bg.alpha_composite(im)
        bg.convert("RGB").save(os.path.join(out, f"master-on-{name}.png"))
    guide = os.path.join(os.path.dirname(os.path.abspath(__file__)), f"{prof.id}_guide_{prof.min_size[0]}x{prof.min_size[1]}.png")
    if not os.path.exists(guide):
        import make_guide
        make_guide.make(prof, guide)
    if os.path.exists(guide):
        g = load(guide).convert("RGBA").resize(im.size, Image.BILINEAR)
        bg = Image.new("RGBA", im.size, (70, 70, 80, 255))
        bg.alpha_composite(im)
        bg.alpha_composite(g)
        bg.convert("RGB").save(os.path.join(out, "master-with-guides.png"))
    return issues


def align(master, edit):
    """Global translation of edit relative to master (phase correlation on luminance)."""
    import cv2
    a = cv2.cvtColor(master[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    b = cv2.cvtColor(edit[..., :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    (dx, dy), resp = cv2.phaseCorrelate(a, b)
    return dx, dy, resp


def check_edit(master_im, im, region, report, out, stem, kind="face"):
    """Validates one kit edit against the master by its kind (see kit_spec.Profile.kind):
    face            transparency identical to the master everywhere; outside the area every pixel unchanged (an exact
                    composite, which the build uses as-is); the area itself must change.
    body-pose       a gesture: inside the area colour and silhouette may change (a raised arm adds opaque pixels, a moved
                    hand leaves transparent ones); outside the area colour and transparency unchanged; the new outline must
                    not run off the canvas or leave a hazy fringe.
    body-layer      parts removed and filled in (arms removed, jacket completed): inside the area pixels may be repainted
                    or become transparent but never appear where the master is transparent; outside unchanged.
    separate-layer  a new layer (hair behind the head): not compared with the master; must be non-empty, sharp-edged and
                    the same canvas."""
    import cv2
    issues = []
    report["kind"] = kind
    if im.size != master_im.size:
        issues.append(f"size {im.size[0]}x{im.size[1]} differs from the master {master_im.size[0]}x{master_im.size[1]}")
        return issues
    m = np.asarray(master_im.convert("RGBA"), np.uint8)
    e = np.asarray(im.convert("RGBA"), np.uint8)
    h, w = m.shape[:2]
    if kind == "separate-layer":
        a = e[..., 3]
        ys, xs = np.nonzero(a > 25)
        if not len(xs):
            issues.append("the layer is empty (fully transparent)")
            return issues
        report["bbox"] = [int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1]
        fringe = float(((a > 12) & (a < 230)).sum()) / max(1, int((a >= 230).sum()))
        report["softFringeRatio"] = round(fringe, 3)
        if fringe > 0.25:
            issues.append(f"very soft or hazy edges ({fringe:.0%} of the layer is semi-transparent): keep a clean cut-out")
        return issues
    mask = np.zeros((h, w), bool)
    if region:
        x0, y0, x1, y1 = region
        mask[int(y0 * h):int(y1 * h), int(x0 * w):int(x1 * w)] = True
    am = m[..., 3].astype(np.int16); ae = e[..., 3].astype(np.int16)
    da = np.abs(am - ae)
    raw = np.abs(m.astype(np.int16) - e.astype(np.int16)).max(-1)
    # exact composite: nothing outside the area changed at all (colour or transparency)
    out_raw = raw[~mask] if region else raw.ravel()
    report["outsideMaxDiff"] = int(out_raw.max()) if out_raw.size else 0
    exact = bool(region) and report["outsideMaxDiff"] <= 2
    report["exactComposite"] = exact
    if kind == "face":
        report["alphaMaxDiff"] = int(da.max())
        changed_a = int((da > 2).sum())
        if changed_a:
            ys, xs = np.nonzero(da > 2)
            issues.append(f"transparency changed in {changed_a} pixels (x {xs.min()}-{xs.max()}, y {ys.min()}-{ys.max()}): face edits must keep the master's alpha channel exactly")
    else:
        if region:
            out_a = int((da[~mask] > 2).sum())
            if out_a:
                issues.append(f"transparency changed in {out_a} pixels outside the gesture area: the rest of the silhouette must stay as in the master")
        added = (ae > 25) & (am <= 25); removed = (am > 25) & (ae <= 25)
        report["silhouetteAddedPx"] = int((added & mask).sum()); report["silhouetteRemovedPx"] = int((removed & mask).sum())
        if kind == "body-layer" and report["silhouetteAddedPx"] > 200:
            issues.append(f"{report['silhouetteAddedPx']} new opaque pixels where the master is transparent: a removal layer may only repaint or remove")
        if kind == "body-pose":
            border = np.zeros((h, w), bool); border[:2, :] = border[-2:, :] = True; border[:, :2] = border[:, -2:] = True
            cut = int((added & border).sum())
            if cut > 20:
                issues.append(f"the new outline touches the canvas edge ({cut} px): the hand or arm is cut off")
            new_soft = (ae > 12) & (ae < 230) & (am <= 12) & mask
            ratio = float(new_soft.sum()) / max(1, report["silhouetteAddedPx"])
            report["newSoftEdgeRatio"] = round(ratio, 3)
            if report["silhouetteAddedPx"] > 500 and ratio > 0.3:
                issues.append(f"the new outline is hazy ({ratio:.0%} semi-transparent): keep a clean edge like the master's")
    if not exact:
        # not an exact composite: measure (and allow for) a small global shift, then judge drift outside the area
        dx, dy, resp = align(m, e)
        report["shift"] = [round(dx, 2), round(dy, 2)]
        if abs(dx) > 2 or abs(dy) > 2:
            issues.append(f"shifted by ({dx:.1f}, {dy:.1f}) px: will be re-aligned, but please keep framing identical")
        M = np.float32([[1, 0, -dx], [0, 1, -dy]])
        e = cv2.warpAffine(e, M, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT)
        if kind == "face" and region:
            issues.append("not an exact composite: pixels outside the edit area differ from the master (they will be re-aligned and colour-matched; composite the edit onto the master to keep them identical)")
    amf = m[..., 3:4].astype(np.float32) / 255
    aef = e[..., 3:4].astype(np.float32) / 255
    diff = np.abs(m[..., :3].astype(np.float32) * amf - e[..., :3].astype(np.float32) * aef).max(-1) + np.abs(amf - aef)[..., 0] * 255
    outside = diff[~mask & ((amf[..., 0] > 0.1) | (aef[..., 0] > 0.1))]
    inside = diff[mask]
    if region and outside.size and not exact:
        report["outsideMeanDiff"] = round(float(outside.mean()), 2)
        report["outsideP99Diff"] = round(float(np.percentile(outside, 99)), 1)
        changed = float((outside > 20).mean())
        report["outsideChangedFraction"] = round(changed, 4)
        if changed > 0.03:
            issues.append(f"{changed:.0%} of the character outside the edit area changed noticeably: identity, colour, hair or texture drift")
        elif outside.mean() > 6:
            issues.append(f"the rest of the image changed (mean difference {outside.mean():.1f}/255 outside the edit area): identity, hair or texture drift")
    if region and inside.size:
        report["insideMeanDiff"] = round(float(inside.mean()), 2)
        if inside.mean() < 2 and not (kind == "face" and inside.max() > 30):
            issues.append("the edit area barely changed: the requested change may be missing")
    heat = np.clip(diff * 4, 0, 255).astype(np.uint8)
    heat = cv2.applyColorMap(heat, cv2.COLORMAP_INFERNO)
    if region:
        x0, y0, x1, y1 = region
        cv2.rectangle(heat, (int(x0 * w), int(y0 * h)), (int(x1 * w), int(y1 * h)), (0, 255, 0), 2)
    Image.fromarray(heat[..., ::-1]).save(os.path.join(out, f"{stem}-diff.png"))
    return issues


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("kit")
    ap.add_argument("--out", default=None)
    ap.add_argument("--profile", default="nova", help="character profile id or path to a profile .json")
    ap.add_argument("--key-background", action="store_true", help="turn a flat single-colour background into alpha")
    args = ap.parse_args()
    out = args.out or os.path.join(args.kit, "_check")
    os.makedirs(out, exist_ok=True)
    result = {"files": {}}
    prof = load_profile(args.profile)
    master_path = os.path.join(args.kit, prof.master)
    if not os.path.exists(master_path):
        print(f"{prof.master} is missing; nothing else can be checked yet.")
        return 2
    master = load(master_path)
    if master.mode != "RGBA" and args.key_background:
        master, bg, spread = key_flat_background(master)
        result["keyedBackground"] = {"colour": [round(c) for c in bg], "cornerSpread": round(spread, 1)}
        master.save(os.path.join(out, prof.master[:-4] + ".keyed.png"))
    for name, stage, region, what in prof.kit:
        p = os.path.join(args.kit, name)
        entry = {"stage": stage, "what": what, "present": os.path.exists(p)}
        result["files"][name] = entry
        if not entry["present"]:
            continue
        stem = name[:-4]
        if name == prof.master:
            entry["issues"] = check_master(master, entry, out, prof)
        else:
            im = load(p)
            if im.mode != "RGBA" and args.key_background:
                im, _, _ = key_flat_background(im)
            entry["issues"] = check_edit(master, im, region, entry, out, stem, prof.kind(name))
        entry["status"] = "ok" if not entry["issues"] else "check"
    with open(os.path.join(out, "report.json"), "w") as f:
        json.dump(result, f, indent=2)
    lines = [f"# {prof.data.get('displayName', prof.id)} art kit check", ""]
    for name, e in result["files"].items():
        mark = "missing" if not e["present"] else ("OK" if e.get("status") == "ok" else "CHECK")
        lines.append(f"- **{name}** ({e['stage']}, {prof.kind(name)}, {e['what']}): {mark}")
        for i in e.get("issues", []):
            lines.append(f"  - {i}")
    with open(os.path.join(out, "report.md"), "w") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    sys.exit(main())
