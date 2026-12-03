"""Minimal glTF 2.0 / VRM 1.0 reader + CPU skinning/morphs for previews and the asset pipeline.
Dev tool only (not shipped). numpy + Pillow."""
import json, struct, io, math
import numpy as np

CT = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
NC = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}

class Glb:
    def __init__(self, path_or_bytes):
        b = open(path_or_bytes, 'rb').read() if isinstance(path_or_bytes, str) else path_or_bytes
        assert b[:4] == b'glTF', 'not a GLB'
        n = struct.unpack('<I', b[12:16])[0]
        self.json = json.loads(b[20:20 + n])
        off = 20 + n
        ln = struct.unpack('<I', b[off:off + 4])[0]
        self.bin = bytearray(b[off + 8:off + 8 + ln])

    def view(self, i):
        bv = self.json['bufferViews'][i]; o = bv.get('byteOffset', 0)
        return bytes(self.bin[o:o + bv['byteLength']])

    def acc(self, i):
        a = self.json['accessors'][i]; dt = CT[a['componentType']]; nc = NC[a['type']]
        if 'bufferView' in a:
            bv = self.json['bufferViews'][a['bufferView']]
            o = bv.get('byteOffset', 0) + a.get('byteOffset', 0)
            stride = bv.get('byteStride', 0); isz = np.dtype(dt).itemsize * nc
            if stride and stride != isz:
                raw = np.frombuffer(self.bin, np.uint8, a['count'] * stride, o).reshape(a['count'], stride)[:, :isz]
                arr = np.frombuffer(raw.tobytes(), dt).reshape(a['count'], nc)
            else:
                arr = np.frombuffer(self.bin, dt, a['count'] * nc, o).reshape(a['count'], nc)
        else:
            arr = np.zeros((a['count'], nc), dt)
        arr = arr.astype(np.float32) if dt == np.float32 else arr.copy()
        if a.get('normalized') and dt != np.float32:
            arr = arr.astype(np.float32) / np.iinfo(dt).max
        if 'sparse' in a:
            s = a['sparse']; idx = np.frombuffer(self.view(s['indices']['bufferView']), CT[s['indices']['componentType']], s['count'])
            vals = np.frombuffer(self.view(s['values']['bufferView']), dt, s['count'] * nc).reshape(s['count'], nc)
            arr = arr.astype(np.float32).copy(); arr[idx] = vals
        return arr

    def image(self, i):
        from PIL import Image
        im = self.json['images'][i]
        return Image.open(io.BytesIO(self.view(im['bufferView']))).convert('RGBA')

def quat_mat(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]], np.float32)

def quat_mul(a, b):
    ax, ay, az, aw = a; bx, by, bz, bw = b
    return np.array([aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
                     aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz], np.float32)

def quat_axis(axis, deg):
    a = np.array(axis, np.float32); a /= np.linalg.norm(a); h = math.radians(deg) / 2
    return np.array([*(a * math.sin(h)), math.cos(h)], np.float32)

def trs(t, r, s):
    m = np.eye(4, dtype=np.float32); m[:3, :3] = quat_mat(r) * np.array(s, np.float32); m[:3, 3] = t
    return m

class Model:
    def __init__(self, glb: Glb):
        self.g = glb; j = glb.json
        self.nodes = j['nodes']
        self.parent = [-1] * len(self.nodes)
        for i, n in enumerate(self.nodes):
            for c in n.get('children', []): self.parent[c] = i
        self.rest = []
        for n in self.nodes:
            if 'matrix' in n:                                   # column-major TRS matrix -> translation, rotation, scale
                from scipy.spatial.transform import Rotation as _R
                M = np.array(n['matrix'], np.float64).reshape(4, 4).T
                sc = np.linalg.norm(M[:3, :3], axis=0); rot = _R.from_matrix(M[:3, :3] / sc).as_quat()
                self.rest.append((M[:3, 3].astype(np.float32), rot.astype(np.float32), sc.astype(np.float32))); continue
            self.rest.append((np.array(n.get('translation', [0, 0, 0]), np.float32), np.array(n.get('rotation', [0, 0, 0, 1]), np.float32), np.array(n.get('scale', [1, 1, 1]), np.float32)))
        v = j['extensions'].get('VRMC_vrm')
        if v is not None:
            self.bones = {k: b['node'] for k, b in v['humanoid']['humanBones'].items()}
            self.expressions = v.get('expressions', {}).get('preset', {}) | v.get('expressions', {}).get('custom', {})
        else:   # VRM 0.x: preview through pose_from_dump (the C# loader converts; world matrices come from the app's poser)
            v0 = j['extensions']['VRM']
            self.bones = {b['bone']: b['node'] for b in v0['humanoid']['humanBones']}
            self.expressions = {}
            # mirror Vrm0Converter for shading: VRM 0.x MToon properties -> VRMC_materials_mtoon (else glTF's metallic default 1 makes them look like metal)
            props = {mp.get('name'): mp for mp in v0.get('materialProperties', []) if mp.get('shader') == 'VRM/MToon'}
            for mat in j.get('materials', []):
                mp = props.get(mat.get('name'))
                if mp is None: continue
                fl, vec = mp.get('floatProperties', {}), mp.get('vectorProperties', {})
                mat.setdefault('extensions', {})['VRMC_materials_mtoon'] = {
                    'shadeColorFactor': (vec.get('_ShadeColor') or [0.9, 0.9, 0.9])[:3], 'shadingToonyFactor': fl.get('_ShadeToony', 0.9),
                    'shadingShiftFactor': max(-1, min(1, fl.get('_ShadeShift', 0))), 'parametricRimColorFactor': (vec.get('_RimColor') or [0, 0, 0])[:3]}
        self.prims = []
        for ni, n in enumerate(self.nodes):
            if 'mesh' not in n: continue
            mesh = j['meshes'][n['mesh']]
            for p in mesh['primitives']:
                a = p['attributes']
                d = dict(node=ni, skin=n.get('skin'), material=p['material'],
                         pos=glb.acc(a['POSITION']), nrm=glb.acc(a['NORMAL']), uv=glb.acc(a['TEXCOORD_0']) if 'TEXCOORD_0' in a else None,
                         idx=glb.acc(p['indices']).reshape(-1).astype(np.uint32),
                         targets=[(glb.acc(t['POSITION']), glb.acc(t['NORMAL']) if 'NORMAL' in t else None) for t in p.get('targets', [])])
                if 'JOINTS_0' in a:
                    d['joints'] = glb.acc(a['JOINTS_0']).astype(np.int32); d['weights'] = glb.acc(a['WEIGHTS_0']).astype(np.float32)
                self.prims.append(d)
        self.skins = [(s['joints'], glb.acc(s['inverseBindMatrices']).reshape(-1, 4, 4).transpose(0, 2, 1)) for s in j.get('skins', [])]

    def rest_world_rot(self):
        if not hasattr(self, '_rwr'):
            R = [None] * len(self.nodes)
            def g(i):
                if R[i] is None:
                    r = self.rest[i][1]; R[i] = r if self.parent[i] < 0 else quat_mul(g(self.parent[i]), r)
                return R[i]
            self._rwr = [g(i) for i in range(len(self.nodes))]
        return self._rwr

    def normalized(self, rot):
        """Humanoid rotations given in world-aligned axes at rest (+X = character's left, +Y up, +Z forward)
        -> local deltas for world(). Same convention as three-vrm's normalized bones."""
        out = {}
        for n, q in rot.items():
            rw = self.rest_world_rot()[n]; inv = np.array([-rw[0], -rw[1], -rw[2], rw[3]], np.float32)
            out[n] = quat_mul(quat_mul(inv, q), rw)
        return out

    def world(self, local_rot=None, root_offset=None):
        """local_rot: {node: quat} multiplied onto the rest rotation."""
        W = [None] * len(self.nodes)
        def g(i):
            if W[i] is not None: return W[i]
            t, r, s = self.rest[i]
            if local_rot and i in local_rot: r = quat_mul(r, local_rot[i])
            if root_offset is not None and self.parent[i] == -1: t = t + root_offset
            m = trs(t, r, s)
            W[i] = m if self.parent[i] < 0 else g(self.parent[i]) @ m
            return W[i]
        for i in range(len(self.nodes)): g(i)
        return W

    def morph_weights(self, expr_weights):
        """expression name -> weight  ==> {(node, targetIndex): weight}"""
        out = {}
        for name, w in expr_weights.items():
            e = self.expressions.get(name)
            if not e or w == 0: continue
            for b in e.get('morphTargetBinds', []):
                k = (b['node'], b['index']); out[k] = min(1.0, out.get(k, 0) + b['weight'] * w)
        return out

    def pose(self, local_rot=None, mw=None, root_offset=None):
        """Returns list of (prim, positions, normals) in world space."""
        W = self.world(local_rot, root_offset); res = []
        for p in self.prims:
            pos = p['pos'].copy(); nrm = p['nrm'].copy()
            if mw:
                for ti, (dp, dn) in enumerate(p['targets']):
                    w = mw.get((p['node'], ti), 0)
                    if w: pos += w * dp; nrm += w * dn if dn is not None else 0
            if p['skin'] is not None:
                joints, ibm = self.skins[p['skin']]
                J = np.stack([W[jn] @ ibm[k] for k, jn in enumerate(joints)])
                M = np.einsum('vk,vkij->vij', p['weights'], J[p['joints']])
                ph = np.concatenate([pos, np.ones((len(pos), 1), np.float32)], 1)
                pos = np.einsum('vij,vj->vi', M, ph)[:, :3]
                nrm = np.einsum('vij,vj->vi', M[:, :3, :3], nrm)
            else:
                M = W[p['node']]; pos = pos @ M[:3, :3].T + M[:3, 3]; nrm = nrm @ M[:3, :3].T
            nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-6)
            res.append((p, pos.astype(np.float32), nrm.astype(np.float32)))
        return res

def pose_from_dump(model, world, morphs):
    """Skins with world matrices computed by the C# AvatarPoser (System.Numerics row-vector convention)."""
    W = [np.array(w, np.float32).reshape(4, 4) for w in world]
    res = []
    for pi, p in enumerate(model.prims):
        pos = p['pos'].copy(); nrm = p['nrm'].copy()
        for ti, (dp, dn) in enumerate(p['targets']):
            w = morphs[pi][ti] if ti < len(morphs[pi]) else 0
            if w: pos += w * dp; nrm = nrm + (w * dn if dn is not None else 0)
        if p['skin'] is not None:
            joints, ibm_col = model.skins[p['skin']]
            ibm = ibm_col.transpose(0, 2, 1)          # back to row-vector (System.Numerics) layout
            J = np.stack([ibm[k] @ W[jn] for k, jn in enumerate(joints)])
            M = np.einsum('vk,vkij->vij', p['weights'], J[p['joints']])
            ph = np.concatenate([pos, np.ones((len(pos), 1), np.float32)], 1)
            pos = np.einsum('vj,vji->vi', ph, M)[:, :3]
            nrm = np.einsum('vj,vji->vi', nrm, M[:, :3, :3])
        else:
            M = W[p['node']]; pos = pos @ M[:3, :3] + M[3, :3]; nrm = nrm @ M[:3, :3]
        nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-6)
        res.append((p, pos.astype(np.float32), nrm.astype(np.float32)))
    return res
