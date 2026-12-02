"""Retarget glTF skeletal clips (e.g. Quaternius Universal Animation Library, UE-mannequin skeleton) into VoxStride's
shared humanoid clip library: VRM 1.0 *normalized* bone rotations (world-aligned axes at a T-pose rest: +X = the
character's left, +Y up, +Z forward), the same convention AvatarPoser applies to every VRM. Any VRM 1.0 character plays
the library without per-character code; limb proportions only scale the hips offset (hip-height units).

How:
  1. Facing: the source is turned so its toes point to +Z (VRM 1.0 forward).
  2. T-pose reference: each mapped bone's rest world rotation is pre-rotated (minimal rotation, no twist) so the bone
     points along the canonical T-pose direction (arms ±X, legs −Y, spine/neck +Y, fingers ±X). Bones without a canonical
     direction (hips, feet, toes, thumbs, head) keep their rest orientation.
  3. Per frame: D[b] = A[b]·T[b]⁻¹ (world delta from the T-pose), normalized local = D[parent]⁻¹·D[b] along the VRM
     humanoid hierarchy (a missing intermediate source bone just folds into the next one).
  4. Hips translation: (pelvis − rest pelvis) / rest pelvis height. Root-motion speed (hip heights per second) is measured
     from the *_RM file so the desktop controller can move the window at the clip's own pace (no foot sliding).

Output: gzip JSON {"format": "voxstride-humanoid-clips", "version": 1, ...}. Quaternions are x, y, z, w.

  python3 -I tools/Avatar3D/anim/retarget_humanoid.py <in-place.glb> <root-motion.glb|-> <out.vxanim.json.gz> <clip=name[:loop]> ...
Dev tool only (numpy + scipy)."""
import gzip, json, math, struct, sys
import numpy as np
from scipy.spatial.transform import Rotation as R, Slerp

# UE mannequin (Quaternius UAL) -> VRM 1.0 humanoid. "_l" is the character's left.
MAP = {"pelvis": "hips", "spine_01": "spine", "spine_02": "chest", "spine_03": "upperChest", "neck_01": "neck", "Head": "head"}
for s, side in (("l", "left"), ("r", "right")):
    MAP.update({f"clavicle_{s}": f"{side}Shoulder", f"upperarm_{s}": f"{side}UpperArm", f"lowerarm_{s}": f"{side}LowerArm",
                f"hand_{s}": f"{side}Hand", f"thigh_{s}": f"{side}UpperLeg", f"calf_{s}": f"{side}LowerLeg",
                f"foot_{s}": f"{side}Foot", f"ball_{s}": f"{side}Toes",
                f"thumb_01_{s}": f"{side}ThumbMetacarpal", f"thumb_02_{s}": f"{side}ThumbProximal", f"thumb_03_{s}": f"{side}ThumbDistal"})
    for f, v in (("index", "Index"), ("middle", "Middle"), ("ring", "Ring"), ("pinky", "Little")):
        MAP.update({f"{f}_01_{s}": f"{side}{v}Proximal", f"{f}_02_{s}": f"{side}{v}Intermediate", f"{f}_03_{s}": f"{side}{v}Distal"})

# VRM humanoid parent of each bone (for normalized locals)
VRM_PARENT = {"spine": "hips", "chest": "spine", "upperChest": "chest", "neck": "upperChest", "head": "neck"}
for side in ("left", "right"):
    VRM_PARENT.update({f"{side}Shoulder": "upperChest", f"{side}UpperArm": f"{side}Shoulder", f"{side}LowerArm": f"{side}UpperArm",
                       f"{side}Hand": f"{side}LowerArm", f"{side}UpperLeg": "hips", f"{side}LowerLeg": f"{side}UpperLeg",
                       f"{side}Foot": f"{side}LowerLeg", f"{side}Toes": f"{side}Foot",
                       f"{side}ThumbMetacarpal": f"{side}Hand", f"{side}ThumbProximal": f"{side}ThumbMetacarpal", f"{side}ThumbDistal": f"{side}ThumbProximal"})
    for v in ("Index", "Middle", "Ring", "Little"):
        VRM_PARENT.update({f"{side}{v}Proximal": f"{side}Hand", f"{side}{v}Intermediate": f"{side}{v}Proximal", f"{side}{v}Distal": f"{side}{v}Intermediate"})

# canonical T-pose direction of each bone towards its child: (vrm bone, source child, direction)
CANON = [("spine", "spine_02", (0, 1, 0)), ("chest", "spine_03", (0, 1, 0)), ("upperChest", "neck_01", (0, 1, 0)), ("neck", "Head", (0, 1, 0))]
for s, side, x in (("l", "left", 1), ("r", "right", -1)):
    CANON += [(f"{side}Shoulder", f"upperarm_{s}", (x, 0, 0)), (f"{side}UpperArm", f"lowerarm_{s}", (x, 0, 0)),
              (f"{side}LowerArm", f"hand_{s}", (x, 0, 0)), (f"{side}Hand", f"middle_01_{s}", (x, 0, 0)),
              (f"{side}UpperLeg", f"calf_{s}", (0, -1, 0)), (f"{side}LowerLeg", f"foot_{s}", (0, -1, 0))]
    for f, v in (("index", "Index"), ("middle", "Middle"), ("ring", "Ring"), ("pinky", "Little")):
        CANON += [(f"{side}{v}Proximal", f"{f}_02_{s}", (x, 0, 0)), (f"{side}{v}Intermediate", f"{f}_03_{s}", (x, 0, 0))]


class Gltf:
    def __init__(self, path):
        b = open(path, "rb").read(); assert b[:4] == b"glTF"
        n = struct.unpack("<I", b[12:16])[0]; self.j = json.loads(b[20:20 + n])
        o = 20 + n; ln = struct.unpack("<I", b[o:o + 4])[0]; self.bin = b[o + 8:o + 8 + ln]
        self.nodes = self.j["nodes"]; self.parent = [-1] * len(self.nodes)
        for i, nd in enumerate(self.nodes):
            for c in nd.get("children", []): self.parent[c] = i
        self.idx = {nd.get("name"): i for i, nd in enumerate(self.nodes)}
        self.order = sorted(range(len(self.nodes)), key=self.depth)

    def depth(self, i):
        d = 0
        while self.parent[i] >= 0: i = self.parent[i]; d += 1
        return d

    def acc(self, i):
        a = self.j["accessors"][i]; bv = self.j["bufferViews"][a["bufferView"]]
        nc = {"SCALAR": 1, "VEC3": 3, "VEC4": 4}[a["type"]]; assert a["componentType"] == 5126
        o = bv.get("byteOffset", 0) + a.get("byteOffset", 0)
        return np.frombuffer(self.bin, np.float32, a["count"] * nc, o).reshape(a["count"], nc).astype(np.float64)

    def rest(self, i):
        nd = self.nodes[i]
        return (np.array(nd.get("translation", [0, 0, 0]), float), np.array(nd.get("rotation", [0, 0, 0, 1]), float),
                np.array(nd.get("scale", [1, 1, 1]), float))

    def anim(self, name):
        a = next(x for x in self.j["animations"] if x["name"] == name)
        tracks, dur = {}, 0.0
        for ch in a["channels"]:
            s = a["samplers"][ch["sampler"]]; t = self.acc(s["input"])[:, 0]; v = self.acc(s["output"])
            tracks[(ch["target"]["node"], ch["target"]["path"])] = (t, v, s.get("interpolation", "LINEAR")); dur = max(dur, t[-1])
        return tracks, dur

    def world(self, tracks=None, time=0.0):
        """world (rotation, position) of every node at `time` (scale is folded into positions)."""
        Wr, Wm = [None] * len(self.nodes), [None] * len(self.nodes)
        for i in self.order:
            t, r, s = self.rest(i)
            if tracks:
                if (i, "rotation") in tracks: r = sample(tracks[(i, "rotation")], time, rot=True)
                if (i, "translation") in tracks: t = sample(tracks[(i, "translation")], time)
                if (i, "scale") in tracks: s = sample(tracks[(i, "scale")], time)
            m = np.eye(4); m[:3, :3] = R.from_quat(r).as_matrix() * s; m[:3, 3] = t
            p = self.parent[i]
            Wm[i] = m if p < 0 else Wm[p] @ m
            Wr[i] = R.from_quat(r) if p < 0 else Wr[p] * R.from_quat(r)
        return Wr, [w[:3, 3] for w in Wm]


def sample(track, time, rot=False):
    t, v, interp = track
    if time <= t[0] or len(t) == 1: return v[0]
    if time >= t[-1]: return v[-1]
    k = int(np.searchsorted(t, time) - 1); u = (time - t[k]) / (t[k + 1] - t[k])
    if interp == "STEP": return v[k]
    if rot: return Slerp([0, 1], R.from_quat([v[k], v[k + 1]]))([u]).as_quat()[0]
    return v[k] * (1 - u) + v[k + 1] * u


def from_to(a, b):
    a = np.asarray(a, float) / np.linalg.norm(a); b = np.asarray(b, float) / np.linalg.norm(b)
    c = np.cross(a, b); d = float(np.dot(a, b))
    if d < -0.999999:
        ax = np.cross(a, [1, 0, 0]); ax = ax if np.linalg.norm(ax) > 1e-6 else np.cross(a, [0, 1, 0])
        return R.from_rotvec(ax / np.linalg.norm(ax) * math.pi)
    q = np.array([*c, 1 + d]); return R.from_quat(q / np.linalg.norm(q))


def build(src, rm, clips, fps=30):
    I = src.idx
    restR, restP = src.world()
    # facing: toes forward -> +Z
    fwd = restP[I["ball_l"]] - restP[I["foot_l"]]; fwd[1] = 0; fwd /= np.linalg.norm(fwd)
    C = R.from_rotvec([0, math.atan2(fwd[0], fwd[2]) * -1, 0]) if abs(fwd[2] - 1) > 1e-6 else R.identity()
    # check: after C the character's left (ue "_l") must be +X
    lx = C.apply(restP[I["upperarm_l"]] - restP[I["upperarm_r"]])[0]
    assert lx > 0, "source left side is not +X after facing correction (mirrored skeleton?)"
    vrm_of = {v: k for k, v in MAP.items() if k in I}
    T = {}                                                                   # T-pose reference world rotation (VRM frame)
    for v, k in vrm_of.items(): T[v] = C * restR[I[k]]
    for v, child, d in CANON:
        if v in vrm_of and child in I:
            cur = C.apply(restP[I[child]] - restP[I[vrm_of[v]]])
            if np.linalg.norm(cur) > 1e-6: T[v] = from_to(cur, d) * T[v]
    hip_h = float(C.apply(restP[I["pelvis"]])[1] - min(C.apply(restP[I["ball_l"]])[1], C.apply(restP[I["foot_l"]])[1]))
    rest_pelvis = C.apply(restP[I["pelvis"]])

    def parent_of(v):
        p = VRM_PARENT.get(v)
        while p is not None and p not in vrm_of: p = VRM_PARENT.get(p)
        return p

    out = []
    for spec in clips:
        name, _, flags = spec.partition(":"); loop = "loop" in flags or name.endswith("_Loop")
        tracks, dur = src.anim(name); n = max(2, int(round(dur * fps)) + (0 if loop else 1))
        bones = {v: [] for v in vrm_of}; hips = []
        for f in range(n):
            Wr, Wp = src.world(tracks, min(f / fps, dur))
            D = {v: (C * Wr[I[k]]) * T[v].inv() for v, k in vrm_of.items()}
            for v in vrm_of:
                p = parent_of(v)
                q = (D[p].inv() * D[v]) if p else D[v]
                x = q.as_quat()
                if x[3] < 0: x = -x
                bones[v].append([round(float(c), 4) for c in x])
            hips.append([round(float(c), 4) for c in (C.apply(Wp[I["pelvis"]]) - rest_pelvis) / hip_h])
        speed = 0.0
        if rm is not None and any(a["name"] == name for a in rm.j["animations"]):
            rt, rd = rm.anim(name)
            _, p0 = rm.world(rt, 0.0); _, p1 = rm.world(rt, rd)
            d = C.apply(p1[rm.idx["pelvis"]] - p0[rm.idx["pelvis"]]); d[1] = 0
            speed = round(float(np.linalg.norm(d) / max(rd, 1e-6) / hip_h), 4)
        out.append({"name": name, "fps": fps, "frames": n, "loop": loop, "speed": speed,
                    "bones": {v: sum(q, []) for v, q in bones.items()}, "hips": sum(hips, [])})
        print(f"{name}: {n} frames, {dur:.2f}s, loop={loop}, speed={speed} hip-heights/s", file=sys.stderr)
    return out, hip_h


def main(argv):
    src = Gltf(argv[0]); rm = Gltf(argv[1]) if argv[1] != "-" else None
    clips, hip_h = build(src, rm, argv[3:])
    doc = {"format": "voxstride-humanoid-clips", "version": 1, "rotation": "vrm-normalized", "quaternion": "xyzw",
           "hipsUnit": "rest hip height", "speedUnit": "hip heights per second", "sourceHipHeight": round(hip_h, 4), "clips": clips}
    raw = json.dumps(doc, separators=(",", ":")).encode()
    with open(argv[2], "wb") as f: f.write(gzip.compress(raw, 9, mtime=0))
    print(f"{len(clips)} clips, {len(raw)} bytes json -> {argv[2]}", file=sys.stderr)


if __name__ == "__main__":
    main(sys.argv[1:])
