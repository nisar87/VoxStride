"""Body stage of kit_build: independent torso, arms (upper arm, forearm, hand shapes on a two-bone skeleton per side),
back hair and a swinging pendant, from the body kit (docs/VoxStride_Nova_Asset_Contract.md, stage N3).

Landmarks (canvas px of the master, in landmarks.json under "body"):
  "shoulderL"/"elbowL"/"wristL" and the same for R (viewer's left/right), "handRadius",
  optional "pendant": [x, y, r], and per delivered pose drawing "poses": {"wave": {"elbowR": [x, y], "wristR": [x, y]}, ...}.
Angles use the companion's arm convention (0° = pointing down, positive towards the viewer's left), so the runtime can
drive the art with the motion system's solved arms (ArtisticArmCalibration)."""
import math
import numpy as np


def angle(a, b):
    """Direction from a to b in the companion convention (CompanionMotion.SolveArm/HandAt), degrees."""
    return math.degrees(math.atan2(-(b[0] - a[0]), b[1] - a[1]))


def seg_dist(p, a, b):
    a = np.asarray(a, np.float32); b = np.asarray(b, np.float32); ab = b - a
    t = np.clip(((p - a) @ ab) / max(1e-6, ab @ ab), 0, 1)
    return np.linalg.norm(p - (a + t[:, None] * ab), axis=1)


def rot_about(px, py, deg):
    a = math.radians(deg); c, s = math.cos(a), math.sin(a)
    return np.array([[c, -s, px - c * px + s * py], [s, c, py - s * px - c * py], [0, 0, 1]])


def build_body(ctx):
    """ctx: dict with m (master rgba, runtime size), W, H, s (scale), body landmarks (runtime px), aligned(file) -> (img, shift),
    prof, rigkit, parts list, params list, add_param, report. Returns (bones, armRig) or (None, None) when the kit has no body."""
    import cv2
    rigkit, prof, m, W, H = ctx["rigkit"], ctx["prof"], ctx["m"], ctx["W"], ctx["H"]
    B = ctx["body"]
    removed = ctx["aligned"](prof.file("arms_removed"))
    if removed is None or B is None:
        return None, None
    torso = removed[0]
    # arm pixels: where the master differs from the arms-removed image
    diff = np.abs(m[..., :3].astype(np.int16) - torso[..., :3].astype(np.int16)).max(-1)
    adiff = np.abs(m[..., 3].astype(np.int16) - torso[..., 3].astype(np.int16))
    arm = ((diff > 28) | (adiff > 60)) & (m[..., 3] > 30)
    arm = cv2.morphologyEx(arm.astype(np.uint8), cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))
    arm = cv2.morphologyEx(arm, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8)).astype(bool)
    ys, xs = np.nonzero(arm)
    pts = np.stack([xs, ys], 1).astype(np.float32)
    hr = B.get("handRadius", 0.03 * H)
    segs = []
    for S in ("L", "R"):
        sh, el, wr = B[f"shoulder{S}"], B[f"elbow{S}"], B[f"wrist{S}"]
        segs += [(S, "upper", seg_dist(pts, sh, el)), (S, "fore", seg_dist(pts, el, wr)),
                 (S, "hand", np.maximum(0, np.linalg.norm(pts - np.asarray(wr, np.float32), axis=1) - hr * 0.9))]
    owner = np.argmin(np.stack([d for _, _, d in segs], 1), 1)
    joint = hr * 0.55                                                     # overlap at the joints: no gap when an arm bends
    parts, bones, rest, poses = ctx["parts"], [], {}, {}
    bi = next(i for i, p in enumerate(parts) if p.id == "base")
    parts[bi] = rigkit.Part("base", torso.copy(), 0, step=parts[bi].step)   # the torso without arms becomes the base
    for k, (S, seg, d) in enumerate(segs):
        sel = owner == k
        if seg != "hand":                                                 # extend each segment a little past its joints
            sel = sel | (d < joint)
        mask = np.zeros((H, W), np.float32); mask[ys[sel], xs[sel]] = 1
        mask = cv2.GaussianBlur(mask, (0, 0), 1.0)
        img = m.astype(np.float32).copy(); img[..., 3] = img[..., 3] * np.clip(mask * 1.5, 0, 1)
        if img[..., 3].max() < 1:
            continue
        pid = f"hand.{S}.relaxed" if seg == "hand" else f"arm.{S}.{seg}"
        part = rigkit.Part(pid, img.astype(np.uint8), 4 if seg == "upper" else 5 if seg == "fore" else 6, step=6)
        part.bone = f"arm.{S}.upper" if seg == "upper" else f"arm.{S}.fore"
        if seg == "hand":
            part.key(f"hand{S}.relaxed", 0, None, opacity=0.0).key(f"hand{S}.relaxed", 1, None, opacity=1.0)
            ctx["add_param"](f"hand{S}.relaxed", 0, 1, 1)
        parts.append(part)
    for S in ("L", "R"):
        sh, el, wr = B[f"shoulder{S}"], B[f"elbow{S}"], B[f"wrist{S}"]
        u = angle(sh, el); f = angle(el, wr) - u
        rest[f"shoulder{S}"], rest[f"elbow{S}"] = round(u, 2), round(f, 2)
        ctx["add_param"](f"shoulder{S}", -360, 360, round(u, 2)); ctx["add_param"](f"elbow{S}", -360, 360, round(f, 2))
        bones += [{"id": f"arm.{S}.upper", "pivot": [float(sh[0]), float(sh[1])], "param": f"shoulder{S}", "rest": round(u, 2), "scale": 1},
                  {"id": f"arm.{S}.fore", "parent": f"arm.{S}.upper", "pivot": [float(el[0]), float(el[1])], "param": f"elbow{S}", "rest": round(f, 2), "scale": 1}]
    # delivered pose drawings: the arm angles of each (calibration) and its hand drawing, moved back into the rest pose
    for pose in prof.data.get("bodyPoses", []):
        S, lm = pose["side"], B.get("poses", {}).get(pose["suffix"])
        al = ctx["aligned"](prof.file(pose["suffix"]))
        if al is None or lm is None:
            continue
        img = al[0]
        sh = B[f"shoulder{S}"]; el2, wr2 = lm[f"elbow{S}"], lm[f"wrist{S}"]
        pu = angle(sh, el2); pf = angle(el2, wr2) - pu
        if pose.get("gesture"):
            poses[pose["gesture"]] = {f"shoulder{S}": round(pu, 2), f"elbow{S}": round(pf, 2)}
        # the forearm bone's world transform in that pose, and its inverse: pose drawing -> rest frame
        upper = rot_about(sh[0], sh[1], pu - rest[f"shoulder{S}"])
        el_rest = B[f"elbow{S}"]
        fore = upper @ rot_about(el_rest[0], el_rest[1], pf - rest[f"elbow{S}"])
        hd = np.abs(img[..., :3].astype(np.int16) - torso[..., :3].astype(np.int16)).max(-1) > 28
        yy, xx = np.mgrid[0:H, 0:W]
        near = (xx - wr2[0]) ** 2 + (yy - wr2[1]) ** 2 < (hr * 1.7) ** 2
        hm = cv2.GaussianBlur((hd & near & (img[..., 3] > 30)).astype(np.float32), (0, 0), 1.0)
        cut = img.astype(np.float32).copy(); cut[..., 3] = cut[..., 3] * np.clip(hm * 1.5, 0, 1)
        inv = np.linalg.inv(fore)
        # a drawn pose can foreshorten the forearm a little: put the drawn wrist exactly on the rig's wrist
        wr_rest = np.asarray(B[f"wrist{S}"], np.float64); mapped = (inv @ [wr2[0], wr2[1], 1])[:2]
        inv[:2, 2] += wr_rest - mapped
        back = cv2.warpAffine(cut, inv[:2], (W, H), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT)
        pid = f"hand.{S}.{pose['hand']}"
        if any(p.id == pid for p in parts) or back[..., 3].max() < 1:
            continue
        part = rigkit.Part(pid, np.clip(back, 0, 255).astype(np.uint8), 6, step=5)
        part.bone = f"arm.{S}.fore"
        ch = f"hand{S}.{pose['hand']}"
        part.key(ch, 0, None, opacity=0.0).key(ch, 1, None, opacity=1.0)
        ctx["add_param"](ch, 0, 1, 0)
        parts.append(part)
        ctx["report"].setdefault("poses", {})[pose["suffix"]] = {"gesture": pose.get("gesture"), "angles": [round(pu, 1), round(pf, 1)]}
    # back hair: its own layer behind everything, lagging the head (hair sway)
    hb = ctx["aligned"](prof.file("hair_back"))
    if hb is not None:
        part = rigkit.Part("hair.back", hb[0], -1, step=max(10, W // 80))
        part.secondary = 0.6                                              # head motion reaches it at 60 %, with sway
        parts.append(part)
    # pendant: cut from the torso and hung on its own bone. It swings on its own pendulum channel (pendantSwing, degrees,
    # driven by ArtisticFaceDriver from the chest's motion), not with the hair. When <id>_pendant_removed.png is delivered,
    # the torso under it is repainted from that file, so no painted copy stays behind the swinging pendant.
    if "pendant" in B:
        px, py, pr = B["pendant"]
        yy, xx = np.mgrid[0:H, 0:W]
        pm = cv2.GaussianBlur((((xx - px) ** 2 + (yy - py) ** 2) < pr * pr).astype(np.float32), (0, 0), 1.0)
        img = torso.astype(np.float32).copy(); img[..., 3] = img[..., 3] * pm
        part = rigkit.Part("accessory.pendant", img.astype(np.uint8), 3, step=4)
        part.bone = "accessory.pendant"
        parts.append(part)
        under = ctx["aligned"](prof.file("pendant_removed"))
        base = next(p_ for p_ in parts if p_.id == "base")
        if under is not None:
            hole = cv2.GaussianBlur((((xx - px) ** 2 + (yy - py) ** 2) < (pr * 1.35) ** 2).astype(np.float32), (0, 0), 1.5)[..., None]
            rgb = base.rgba[..., :3].astype(np.float32) * (1 - hole) + under[0][..., :3].astype(np.float32) * hole
            base.rgba[..., :3] = np.clip(rgb, 0, 255).astype(np.uint8)
        ctx["report"]["pendant"] = {"filledFrom": "pendant_removed" if under is not None else None,
                                    "note": None if under is not None else "no pendant_removed art: the swing range is reduced because a painted copy stays on the torso"}
        bones.append({"id": "accessory.pendant", "pivot": [float(px), float(py - 2.5 * pr)], "param": "pendantSwing", "rest": 0,
                      "scale": 1.0 if under is not None else 0.35})
        ctx["add_param"]("pendantSwing", -15, 15, 0)
    return bones, {"rest": rest, "poses": poses}
