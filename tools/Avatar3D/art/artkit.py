"""VoxStride art kit: shared helpers for the original Nova work (Blender 5.x, headless).

Everything here is VoxStride's own code. Inputs are the rigged CC0 MakeHuman base (`base.blend` from the
character-build workflow) and MPFB's CC0 target data. No third-party code runs here.
"""
import bpy, bmesh, gzip, math, os, sys, json
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
from mathutils.kdtree import KDTree

def log(*a): print('[art]', *a, flush=True)

def open_blend(path):
    bpy.ops.wm.open_mainfile(filepath=path, load_ui=False, use_scripts=False)

class Character:
    """The rigged base: body, rig and the face proxies (eyes, brows, lashes, teeth)."""
    def __init__(self):
        self.body = next(o for o in bpy.data.objects if o.type == 'MESH' and 'mh_index' in o.data.attributes)
        self.rig = self.body.parent
        self.parts = {o.name.split('.', 1)[-1]: o for o in bpy.data.objects if o.type == 'MESH' and o is not self.body and o.parent is self.rig}
        self.eyes = next((o for n, o in self.parts.items() if 'poly' in n), None)
        self.brows = next((o for n, o in self.parts.items() if 'eyebrow' in n), None)
        self.lashes = next((o for n, o in self.parts.items() if 'eyelash' in n), None)
        self.teeth = next((o for n, o in self.parts.items() if 'teeth' in n), None)
        idx = [0] * len(self.body.data.vertices)
        self.body.data.attributes['mh_index'].data.foreach_get('value', idx)
        self.mh_to_v = {m: i for i, m in enumerate(idx)}
        self.scale = 0.1  # MakeHuman decimetres -> metres (verified by measure_target())

    # ---- coordinates (object space of the body; the character faces -Y, up is +Z) ----
    def co(self, i): return self.body.data.vertices[i].co
    def head_top(self): return max(v.co.z for v in self.body.data.vertices)

    def material_verts(self, needle):
        names = list(self.body.data.get('slot_names', [m.name if m else '' for m in self.body.data.materials]))
        mats = [i for i, n in enumerate(names) if needle in n]
        vs = set()
        for p in self.body.data.polygons:
            if p.material_index in mats: vs.update(p.vertices)
        return sorted(vs)

class FaceEdit:
    """Edits the body's rest shape and keeps everything consistent:
    every shape key gets the same delta, and brows/lashes/teeth/eyes follow the surface."""
    def __init__(self, ch: Character, eye_scale=True):
        self.ch = ch; b = ch.body; self.eye_scale = eye_scale   # False: eyes move but keep their size (fit.py)
        self.n = len(b.data.vertices)
        self.rest = [v.co.copy() for v in b.data.vertices]
        self.delta = [Vector() for _ in range(self.n)]
        # bind proxies to the closest body triangle (barycentric + normal offset)
        bm = bmesh.new(); bm.from_mesh(b.data); bmesh.ops.triangulate(bm, faces=bm.faces[:]); bm.verts.ensure_lookup_table(); bm.faces.ensure_lookup_table()
        self.tris = [tuple(v.index for v in f.verts) for f in bm.faces]
        self.bvh = BVHTree.FromBMesh(bm); bm.free()
        self.bind = {}
        for o in (ch.brows, ch.lashes):
            if not o: continue
            m = b.matrix_world.inverted() @ o.matrix_world
            data = []
            for v in o.data.vertices:
                p = m @ v.co
                loc, nrm, fi, d = self.bvh.find_nearest(p)
                a, bb, c = (self.rest[k] for k in self.tris[fi])
                w = barycentric(loc, a, bb, c)
                data.append((fi, w, (p - loc).dot(nrm)))
            self.bind[o] = data

    def move(self, i, d): self.delta[i] += d

    def apply_target(self, relpath, weight, root=None):
        root = root or os.environ.get('MPFB_TARGETS', '/tmp/mpfb2/src/mpfb/data/targets')
        n = 0
        with gzip.open(os.path.join(root, relpath), 'rt') as f:
            for line in f:
                line = line.strip()
                if not line or line[0] in '#"': continue
                p = line.split()
                vi = self.ch.mh_to_v.get(int(p[0]))
                if vi is None: continue
                x, y, z = float(p[1]), float(p[2]), float(p[3])
                self.delta[vi] += Vector((x, -z, y)) * self.ch.scale * weight; n += 1
        log('target', relpath, weight, 'verts', n)

    def soft(self, centre, radius, offset=None, scale=None, mask=None, falloff='smooth'):
        """Move (offset) and/or scale (per axis, about `centre`) every vertex within `radius`, with a smooth falloff."""
        for i in range(self.n):
            if mask is not None and i not in mask: continue
            p = self.rest[i] + self.delta[i]; d = (p - centre).length
            if d >= radius: continue
            t = 1 - d / radius; w = t * t * (3 - 2 * t) if falloff == 'smooth' else t
            dd = Vector()
            if offset is not None: dd += Vector(offset) * w
            if scale is not None:
                rel = p - centre; dd += Vector((rel.x * (scale[0] - 1), rel.y * (scale[1] - 1), rel.z * (scale[2] - 1))) * w
            self.delta[i] += dd

    def symmetric_soft(self, centre, radius, **kw):
        """The same move on both sides (mirror in X): offsets in x are mirrored."""
        c = Vector(centre); self.soft(c, radius, **kw)
        kw2 = dict(kw)
        if kw2.get('offset') is not None: o = kw2['offset']; kw2['offset'] = (-o[0], o[1], o[2])
        self.soft(Vector((-c.x, c.y, c.z)), radius, **kw2)

    def commit(self):
        b = self.ch.body; keys = b.data.shape_keys
        for kb in (keys.key_blocks if keys else []):
            for i, d in enumerate(self.delta):
                if d.length_squared: kb.data[i].co += d
        for i, d in enumerate(self.delta):
            if d.length_squared: b.data.vertices[i].co += d   # keep the mesh in step with the basis key
        new = [self.rest[i] + self.delta[i] for i in range(self.n)]
        # proxies follow the surface
        mi = b.matrix_world
        for o, data in self.bind.items():
            m = o.matrix_world.inverted() @ mi
            moves = []
            for v, (fi, w, off) in zip(o.data.vertices, data):
                a, bb, c = (new[k] for k in self.tris[fi])
                nrm = (bb - a).cross(c - a).normalized()
                p = a * w[0] + bb * w[1] + c * w[2] + nrm * off
                moves.append(m @ p - v.co)
            shift_all_keys(o, moves)
        # eyes: rigid per side, following the eyelid ring
        if self.ch.eyes: self._follow_eyes(new)
        if self.ch.teeth: self._follow_teeth(new)
        b.data.update(); log('face edit committed', sum(1 for d in self.delta if d.length_squared), 'verts moved')

    def _follow_eyes(self, new):
        e = self.ch.eyes; m = self.ch.body.matrix_world.inverted() @ e.matrix_world
        for side in (1, -1):
            vs = [v for v in e.data.vertices if (m @ v.co).x * side > 0]
            c = sum(((m @ v.co) for v in vs), Vector()) / len(vs)
            r = max(((m @ v.co) - c).length for v in vs)
            ring = [i for i in range(self.n) if (self.rest[i] - c).length < r * 1.6]
            if not ring: continue
            t = sum((self.delta[i] for i in ring), Vector()) / len(ring)
            s0 = sum(((self.rest[i] - c).length for i in ring)) / len(ring)
            c1 = sum((new[i] for i in ring), Vector()) / len(ring) - (sum((self.rest[i] for i in ring), Vector()) / len(ring)) + c
            s1 = sum(((new[i] - c1).length for i in ring)) / len(ring)
            k = (s1 / s0 if s0 else 1) if self.eye_scale else 1.0
            inv = m.inverted()
            moves = {}
            for v in vs:
                p = m @ v.co; q = c1 + (p - c) * k
                moves[v.index] = inv @ q - v.co
            shift_all_keys(e, [moves.get(i, Vector()) for i in range(len(e.data.vertices))])
            log('eye', 'L' if side > 0 else 'R', 'moved', tuple(round(x * 1000, 1) for x in (c1 - c)), 'mm, scale', round(k, 3))

    def _follow_teeth(self, new):
        t = self.ch.teeth; m = self.ch.body.matrix_world.inverted() @ t.matrix_world
        c = sum(((m @ v.co) for v in t.data.vertices), Vector()) / len(t.data.vertices)
        near = [i for i in range(self.n) if (self.rest[i] - c).length < 0.035]
        if not near: return
        d = sum((self.delta[i] for i in near), Vector()) / len(near)
        inv3 = m.inverted().to_3x3()
        shift_all_keys(t, [inv3 @ d] * len(t.data.vertices))

def barycentric(p, a, b, c):
    v0, v1, v2 = b - a, c - a, p - a
    d00, d01, d11, d20, d21 = v0.dot(v0), v0.dot(v1), v1.dot(v1), v2.dot(v0), v2.dot(v1)
    den = d00 * d11 - d01 * d01 or 1e-12
    v = (d11 * d20 - d01 * d21) / den; w = (d00 * d21 - d01 * d20) / den
    return (1 - v - w, v, w)

def shift_all_keys(o, moves):
    keys = o.data.shape_keys
    if keys:
        for kb in keys.key_blocks:
            for i, d in enumerate(moves): kb.data[i].co += d
    for i, d in enumerate(moves): o.data.vertices[i].co += d
    o.data.update()
