"""Hair stage: Nova's original hairstyle as real-time hair cards.

1. Roots are sampled on the scalp above a designed hairline (side part on her right).
2. Each lock is *grown*: it leaves the scalp along a style flow, gravity takes over, and it collides with the
   body (BVH of the rest pose), so the hair drapes over the head and shoulders. Layers (inner→outer) keep
   growing further from the surface, which is what gives the volume.
3. Waves are added along each lock, then each lock becomes a tapered card (UV: u across, v root→tip) that
   lies on the surface it falls over.
4. A strand atlas (RGBA) is drawn procedurally: clumps of thin strands, root-dark → tip-light violet.
"""
import bpy, bmesh, math, random, os
import numpy as np
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
from artkit import log
import face as F

def strand_atlas(path, cols=8, size=(1024, 2048), root='#1F0833', mid='#6624B0', tip='#9E63DD', seed=3):
    from materials import hex2rgb
    rng = np.random.default_rng(seed); W, H = size; cw = W // cols
    rgb = np.zeros((H, W, 3), np.float32); cov = np.zeros((H, W), np.float32)
    yy = np.arange(H, dtype=np.float32) / H
    grad = np.zeros((H, 3), np.float32)
    r, m, t = (np.array(hex2rgb(c), np.float32) for c in (root, mid, tip))
    for i, v in enumerate(yy):
        grad[i] = r * (1 - v / 0.35) + m * (v / 0.35) if v < 0.35 else m * (1 - (v - 0.35) / 0.65) + t * ((v - 0.35) / 0.65)
    for c in range(cols):
        dense = 1.0 - c / cols * 0.55                   # columns 0.. are dense (inner layers), last ones wispy
        n = int(170 * dense) + 40
        x0 = c * cw
        for s in range(n):
            u = np.clip(rng.normal(0.5, 0.2), 0.03, 0.97)
            sway = rng.uniform(-0.05, 0.05); freq = rng.uniform(1, 3); ph = rng.uniform(0, 6.3)
            end = rng.uniform(0.72, 1.0) if rng.random() < 0.5 else 1.0     # some strands end early: natural tips
            width = rng.uniform(0.7, 1.6); bright = rng.uniform(0.75, 1.25)
            ys = np.arange(int(H * end))
            xs = x0 + (u + sway * np.sin(ys / H * freq * 6.28 + ph) * (ys / H)) * cw
            taper = np.clip(1 - (ys / H) / end, 0.15, 1) ** 0.6
            for dx in (-1, 0, 1):
                xi = np.clip((xs + dx).astype(int), x0, x0 + cw - 1)
                a = np.clip(width * taper - abs(dx) * 0.6, 0, 1) * (0.55 + 0.45 * dense)
                cov[ys, xi] = np.maximum(cov[ys, xi], a)
                rgb[ys, xi] = np.maximum(rgb[ys, xi], grad[ys] * bright * a[:, None])
        # soft base fill so dense columns hide what's behind
        uu = (np.arange(cw) / cw)
        base = np.clip(1 - np.abs(uu - 0.5) / 0.34, 0, 1) ** 0.6 * 0.9 * (0.55 + 0.45 * dense)
        ramp = np.clip((yy[:, None] - 0.04) / 0.22, 0, 1) * np.clip(1 - yy[:, None] * 0.5, 0, 1)   # roots: strands only
        cov[:, x0:x0 + cw] = np.maximum(cov[:, x0:x0 + cw], base[None, :] * ramp)
    col = np.where(cov[..., None] > 0, np.clip(rgb / np.maximum(cov[..., None], 1e-3), 0, 1.4), grad[:, None, :])
    col = np.where(rgb.sum(-1, keepdims=True) > 0, col, grad[:, None, :] * 0.9)
    img = np.concatenate([np.clip(col, 0, 1), cov[..., None]], -1)
    from PIL import Image
    Image.fromarray((img * 255).astype(np.uint8), 'RGBA').save(path); log('hair atlas', path)
    return path

class Collider:
    def __init__(self, body, extra=()):
        # collide with the smooth (subdivided) surface; the rest pose, object space
        tmp = body.modifiers.new('collide_subd', 'SUBSURF'); tmp.levels = 2
        arm = [m for m in body.modifiers if m.type == 'ARMATURE']
        for m in arm: m.show_viewport = False
        dg = bpy.context.evaluated_depsgraph_get(); ev = body.evaluated_get(dg); me = ev.to_mesh()
        bm = bmesh.new(); bm.from_mesh(me)
        ev.to_mesh_clear(); body.modifiers.remove(tmp)
        for m in arm: m.show_viewport = True
        for o in extra:                     # garments (jacket + collar) so hair falls over them
            am = [m for m in o.modifiers if m.type == 'ARMATURE']
            for m in am: m.show_viewport = False
            e2 = o.evaluated_get(bpy.context.evaluated_depsgraph_get()); m2 = e2.to_mesh(); m2.transform(o.matrix_world)
            m2.transform(body.matrix_world.inverted()); bm.from_mesh(m2); e2.to_mesh_clear()
            for m in am: m.show_viewport = True
        bmesh.ops.triangulate(bm, faces=bm.faces[:])
        self.bvh = BVHTree.FromBMesh(bm); bm.free()
    def push(self, p, clearance):
        loc, nrm, _, d = self.bvh.find_nearest(p)
        if loc is None: return p, Vector((0, 0, 1))
        out = p - loc
        if out.dot(nrm) < 0: d = -d                     # inside the body
        if d < clearance: p = loc + nrm * clearance
        return p, nrm

def scalp_roots(ch, n, hairline, rng):
    """Random points on the scalp above the hairline (area-weighted)."""
    me = ch.body.data; tris = []
    bm = bmesh.new(); bm.from_mesh(me); bmesh.ops.triangulate(bm, faces=bm.faces[:])
    for f in bm.faces:
        c = f.calc_center_median()
        if hairline(c): tris.append(([v.co.copy() for v in f.verts], f.normal.copy(), f.calc_area()))
    bm.free()
    areas = np.array([t[2] for t in tris]); areas /= areas.sum()
    out = []
    for k in rng.choice(len(tris), n, p=areas):
        (a, b, c), nrm, _ = tris[k]; r1, r2 = rng.random(), rng.random()
        if r1 + r2 > 1: r1, r2 = 1 - r1, 1 - r2
        out.append((a + (b - a) * r1 + (c - a) * r2, nrm))
    log('scalp', len(tris), 'triangles, roots', n)
    return out

def grow(col, p, flow_fn, length, clearance, exit_z, fall_bias=Vector((0, 0, 0)), step=0.006, fall_clear=None):
    """Comb the lock along the offset shell (distance `clearance` from the skin) following `flow_fn(p, n)`,
    until it drops below `exit_z`; then let it fall (gravity + `fall_bias`) with collision only."""
    loc, nrm, _, _ = col.bvh.find_nearest(p)
    pts = [loc + nrm * clearance * 0.85]; travelled = 0.0; on_shell = True; d = None   # start on the lock's own shell
    while travelled < length:
        q0 = pts[-1]
        if on_shell:
            loc, nrm, _, _ = col.bvh.find_nearest(q0)
            f = flow_fn(q0, nrm); f = (f - nrm * f.dot(nrm)).normalized()
            d = f if d is None else (d * 0.6 + f * 0.4).normalized()
            q = q0 + d * step
            loc, nrm, _, _ = col.bvh.find_nearest(q); q = loc + nrm * clearance        # stay on the shell
            # leave the shell below ear level, or where the skull turns under (occiput) so locks don't loop inward
            if q.z < exit_z or (nrm.z < -0.12 and travelled > 0.03): on_shell = False
        else:
            g = (Vector((0, 0, -1)) + fall_bias).normalized()
            d = (d + g * 0.12).normalized()
            q = q0 + d * step
            q, _ = col.push(q, clearance * 0.8 if fall_clear is None else fall_clear)
        d = (q - q0).normalized() if (q - q0).length > 1e-6 else d
        pts.append(q); travelled += step
    return pts

def wave(pts, amp, wavelength, phase, axis_hint):
    out = [pts[0]]; s = 0.0
    for i in range(1, len(pts)):
        s += (pts[i] - pts[i - 1]).length
        tan = (pts[min(i + 1, len(pts) - 1)] - pts[i - 1]).normalized()
        side = tan.cross(axis_hint).normalized() if tan.cross(axis_hint).length > 1e-4 else Vector((1, 0, 0))
        k = min(1.0, max(0.0, (s - 0.10) / 0.12))           # waves start below the crown, fade in
        out.append(pts[i] + side * amp * k * math.sin(s / wavelength * 2 * math.pi + phase))
    return out

def relax(pts, iters=6, k=0.5):
    """Laplacian smoothing of a lock path (ends fixed): removes the kinks from shell snapping."""
    p = [q.copy() for q in pts]
    for _ in range(iters):
        p = [p[0]] + [p[i] * (1 - k) + (p[i - 1] + p[i + 1]) * (k / 2) for i in range(1, len(p) - 1)] + [p[-1]]
    return p

def resample(pts, n):
    seg = [0.0]
    for i in range(1, len(pts)): seg.append(seg[-1] + (pts[i] - pts[i - 1]).length)
    L = seg[-1]; out = []; j = 0
    for k in range(n):
        s = L * k / (n - 1)
        while j < len(seg) - 2 and seg[j + 1] < s: j += 1
        f = (s - seg[j]) / max(seg[j + 1] - seg[j], 1e-9); out.append(pts[j].lerp(pts[j + 1], f))
    return out

def build(ch, outdir, style, seed=11, extra=()):
    rng = np.random.default_rng(seed); random.seed(seed)
    L = F.landmarks(ch); E = (L[('eye', 1)] + L[('eye', -1)]) / 2
    top = max(v.co.z for v in ch.body.data.vertices)
    hc = Vector((0, E.y + 0.075, E.z + 0.02))             # head centre (behind the eyes)
    part_x = style.get('partX', -0.028)
    def hairline(c):
        f = (c.y - (E.y - 0.02)) / 0.18                    # 0 at the forehead -> 1 at the back
        zl = E.z + 0.052 - max(0.0, min(1.0, f)) * 0.115
        side = abs(c.x) > 0.055 and c.y < hc.y + 0.02 and c.z < E.z + 0.035   # around the ears/temples
        return c.z > zl and not side and c.z < top + 0.01
    col = Collider(ch.body, extra)
    roots = scalp_roots(ch, style.get('locks', 560), hairline, rng)
    atlas = strand_atlas(os.path.join(outdir, 'nova_hair.png'), cols=8)
    verts, faces, uvs, layer_of = [], [], [], []
    def add_card(pts, width, colidx, cols=8):
        n = len(pts); base = len(verts)
        for i, p in enumerate(pts):
            t = i / (n - 1)
            tan = (pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]).normalized()
            out = (p - hc).normalized() if p.z > hc.z - 0.06 else Vector((p.x, p.y - hc.y, 0)).normalized()
            side = tan.cross(out).normalized()
            if side.length < 0.5: side = Vector((1, 0, 0))
            w = width * (1 - 0.45 * t ** 1.6) * (0.6 + 0.4 * min(1, t * 6))
            verts.append(p - side * w * 0.5); verts.append(p + side * w * 0.5)
            u0 = colidx / cols; u1 = (colidx + 1) / cols
            uvs.append((u0, 1 - t)); uvs.append((u1, 1 - t))
        for i in range(n - 1):
            a = base + i * 2; faces.append((a, a + 1, a + 3, a + 2))
    layers = style.get('layers', [
        {'share': 0.40, 'clear': 0.008, 'width': 0.040, 'cols': [0, 1, 2]},
        {'share': 0.35, 'clear': 0.022, 'width': 0.034, 'cols': [1, 2, 3, 4]},
        {'share': 0.25, 'clear': 0.042, 'width': 0.030, 'cols': [2, 3, 4, 5, 6]}])
    k = 0; total = len(roots); made = 0; guides = []
    def smooth(a, b, x): t = max(0.0, min(1.0, (x - a) / (b - a))); return t * t * (3 - 2 * t)
    ear_z = E.z - 0.03
    for li, ly in enumerate(layers):
        cnt = int(total * ly['share'])
        for p, nrm in roots[k:k + cnt]:
            away = 1.0 if p.x >= part_x else -1.0
            fringe = p.y < E.y + 0.045 and away > 0 and p.z > E.z + 0.035 and p.x < part_x + 0.07
            temple = p.y < hc.y - 0.01 and abs(p.x) > 0.045 and p.z < E.z + 0.05 and not fringe
            if fringe:      # across the forehead, above the brows, until past the outer eye corner; then down the temple
                def flow(q, n):
                    if q.x < 0.068: return Vector((1.0, -0.2, 0.0 if q.z < E.z + 0.045 else -0.35))
                    return Vector((0.25, -0.2, -1.0))
                length = rng.uniform(0.42, 0.56); bias = Vector((0.1, -0.18, 0))
            elif temple:    # face-framing: down the side of the face, then onto the front of the shoulder (not the chest)
                flow = lambda q, n, a=away: Vector((a * 0.35, -0.05, -1.0))
                length = rng.uniform(0.44, 0.58); bias = Vector((0.3 * away, -0.12, 0))
            else:           # one continuous field: away from the part at the front, straight down the back
                def flow(q, n, a=away):
                    w = smooth(E.y + 0.02, hc.y + 0.03, q.y)
                    top = Vector((a * 0.7, 0.25, -1.0)); back = Vector((0.15 if q.x > 0 else -0.15, 0.25, -1.0))
                    return top.lerp(back, w)
                length = rng.uniform(*style.get('length', (0.52, 0.70))); bias = Vector((0, 0.22, 0))
            crown = max(0.0, min(1.0, (p.z - (E.z + 0.06)) / 0.05)) * max(0.0, 1 - abs(p.x) / 0.06)
            clear = ly['clear'] * (1 - 0.45 * crown)
            pts = relax(grow(col, p, flow, length, clear, ear_z + rng.uniform(-0.02, 0.02), bias), 10)
            amp = style.get('waveAmp', 0.014) * rng.uniform(0.7, 1.3)
            pts = wave(pts, amp, style.get('waveLen', 0.16) * rng.uniform(0.85, 1.2), rng.uniform(0, 6.3), Vector((0, 0, 1)))
            pts = relax([col.push(q, ly['clear'] * 0.7)[0] for q in pts], 2, 0.35)
            pts = resample(pts, 36)
            guides.append(('fringe' if fringe else 'temple' if temple else 'crown', li, pts))
            add_card(pts, ly['width'] * rng.uniform(0.8, 1.25) * (1 - 0.4 * crown), int(rng.choice(ly['cols'])))
            made += 1
        k += cnt
    # scalp layer: many short, narrow cards combed along the same flow, staying on the head (fine-grained crown)
    sroots = scalp_roots(ch, style.get('scalpCards', 1400), hairline, rng)
    for p, nrm in sroots:
        away = 1.0 if p.x >= part_x else -1.0
        def sflow(q, n, a=away):
            w = smooth(E.y + 0.02, hc.y + 0.03, q.y)
            return Vector((a * 0.7, 0.25, -1.0)).lerp(Vector((0.15 if q.x > 0 else -0.15, 0.25, -1.0)), w)
        fr = p.y < E.y + 0.045 and away > 0 and p.z > E.z + 0.035 and p.x < part_x + 0.07
        f = (lambda q, n: Vector((1.0, -0.2, 0.0 if q.z < E.z + 0.045 else -0.35))) if fr else sflow
        pts = grow(col, p, f, rng.uniform(0.10, 0.16), rng.uniform(0.004, 0.012), -10.0, Vector((0, 0, 0)))
        pts = resample(relax(pts, 6), 10)
        add_card(pts, rng.uniform(0.012, 0.017), int(rng.choice([0, 1, 2, 3])))
        made += 1
    cap(ch, o_name='Human.nova_hair_cap', hairline=hairline)
    me = bpy.data.meshes.new('nova_hair'); me.from_pydata([tuple(v) for v in verts], [], faces); me.update()
    uvl = me.uv_layers.new(name='UVMap')
    for poly in me.polygons:
        for li_ in poly.loop_indices: uvl.data[li_].uv = uvs[me.loops[li_].vertex_index]
    o = bpy.data.objects.new('Human.nova_hair', me); bpy.context.scene.collection.objects.link(o)
    o.matrix_world = ch.body.matrix_world.copy()
    for poly in me.polygons: poly.use_smooth = True
    material(o, atlas)
    bind_to_head(ch, o)
    log('hair cards', made, 'tris', len(faces) * 2)
    build.guides = guides
    return o

def cap(ch, o_name, hairline):
    """An opaque under-layer over the scalp (2 mm out) so no skin shows between cards."""
    bm = bmesh.new(); bm.from_mesh(ch.body.data)
    bm.faces.ensure_lookup_table()
    keep = [f for f in bm.faces if hairline(f.calc_center_median())]
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f not in set(keep)], context='FACES')
    for v in bm.verts: v.co += v.normal * 0.002
    me = bpy.data.meshes.new(o_name); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new(o_name, me); bpy.context.scene.collection.objects.link(o); o.matrix_world = ch.body.matrix_world.copy()
    for a in list(me.attributes):
        if a.name == 'mh_index': me.attributes.remove(a)
    m = bpy.data.materials.new('nova_hair_cap'); m.use_nodes = True
    b = m.node_tree.nodes['Principled BSDF']; b.inputs['Base Color'].default_value = (0.05, 0.015, 0.12, 1); b.inputs['Roughness'].default_value = 0.85; b.inputs['Specular IOR Level'].default_value = 0.2
    me.materials.clear(); me.materials.append(m)
    for poly in me.polygons: poly.use_smooth = True
    bind_to_head(ch, o); log('hair cap', len(me.polygons), 'faces')
    return o

def material(o, atlas):
    m = bpy.data.materials.new('nova_hair'); m.use_nodes = True; nt = m.node_tree; b = nt.nodes['Principled BSDF']
    t = nt.nodes.new('ShaderNodeTexImage'); t.image = bpy.data.images.load(atlas)
    nt.links.new(t.outputs['Color'], b.inputs['Base Color'])
    # alpha test (like the runtime's MASK mode): hair reads as solid strands instead of translucent smoke
    gt = nt.nodes.new('ShaderNodeMath'); gt.operation = 'GREATER_THAN'; gt.inputs[1].default_value = 0.4
    nt.links.new(t.outputs['Alpha'], gt.inputs[0]); nt.links.new(gt.outputs[0], b.inputs['Alpha'])
    b.inputs['Roughness'].default_value = 0.42; b.inputs['Anisotropic'].default_value = 0.6; b.inputs['Specular IOR Level'].default_value = 0.3
    ut = nt.nodes.new('ShaderNodeTangent'); ut.direction_type = 'UV_MAP'; ut.uv_map = 'UVMap'
    nt.links.new(ut.outputs['Tangent'], b.inputs['Tangent'])
    b.inputs['Sheen Weight'].default_value = 0.08; b.inputs['Sheen Tint'].default_value = (0.8, 0.7, 1.0, 1)
    m.blend_method = 'HASHED' if hasattr(m, 'blend_method') else None
    m.use_backface_culling = False
    o.data.materials.append(m)

def bind_to_head(ch, o):
    o.parent = ch.rig
    o.matrix_parent_inverse = ch.rig.matrix_world.inverted()
    head = next(b.name for b in ch.rig.data.bones if b.name.lower() == 'head')
    g = o.vertex_groups.new(name=head); g.add(list(range(len(o.data.vertices))), 1.0, 'REPLACE')
    md = o.modifiers.new('Armature', 'ARMATURE'); md.object = ch.rig


# ---------------------------------------------------------------------------------------------------------
# Technique 2: clump grooming (stylised film hair). Replaces the uniform-shell look ("helmet") of technique 1.
# ---------------------------------------------------------------------------------------------------------
def poisson_roots(ch, n, hairline, rng, min_dist):
    cand = scalp_roots(ch, n * 12, hairline, rng); out = []
    for p, nrm in cand:
        if all((p - q).length >= min_dist for q, _ in out): out.append((p, nrm))
        if len(out) >= n: break
    return out

def keep_face_clear(pts, E, hc, half_width=0.078, brow=0.028, chin_drop=0.16):
    """Design rule: below the brow line no hair sits in front of the face (eyes, nose, mouth, chin).
    Points inside the face mask are pushed sideways past the cheek line (smoothly), then the path is relaxed."""
    def mask(ps):
        out = []
        for q in ps:
            if E.z - chin_drop < q.z < E.z + brow and q.y < hc.y - 0.035 and abs(q.x) < half_width:
                side = 1.0 if q.x >= 0 else -1.0
                q = Vector((side * half_width, max(q.y, hc.y - 0.05), q.z))
            out.append(q)
        return out
    out = mask(pts)
    for _ in range(3): out = mask(relax(out, 1, 0.4))   # relax, then re-apply: smoothing must never pull hair back over the face
    return out

def build_clumps(ch, outdir, style, seed=11, extra=()):
    rng = np.random.default_rng(seed)
    L = F.landmarks(ch); E = (L[('eye', 1)] + L[('eye', -1)]) / 2
    top = max(v.co.z for v in ch.body.data.vertices)
    hc = Vector((0, E.y + 0.075, E.z + 0.02)); part_x = style.get('partX', -0.028)
    def hairline(c):
        f = (c.y - (E.y - 0.02)) / 0.18
        zl = E.z + 0.052 - max(0.0, min(1.0, f)) * 0.115
        side = abs(c.x) > 0.055 and c.y < hc.y + 0.02 and c.z < E.z + 0.035
        return c.z > zl and not side and c.z < top + 0.01
    def smooth(a, b, x): t = max(0.0, min(1.0, (x - a) / (b - a))); return t * t * (3 - 2 * t)
    col = Collider(ch.body, extra)
    atlas = strand_atlas(os.path.join(outdir, 'nova_hair.png'), cols=8)
    verts, faces, uvs = [], [], []
    def ribbon(pts, widths, normal_fn, colidx, cols=8):
        n = len(pts); base = len(verts)
        for i, p in enumerate(pts):
            t = i / (n - 1); tan = (pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]).normalized()
            side = tan.cross(normal_fn(i, p, tan)).normalized()
            if side.length < 0.5: side = Vector((1, 0, 0))
            w = widths[i]
            verts.append(p - side * w * 0.5); verts.append(p + side * w * 0.5)
            uvs.append((colidx / cols, 1 - t)); uvs.append(((colidx + 1) / cols, 1 - t))
        for i in range(n - 1):
            a = base + i * 2; faces.append((a, a + 1, a + 3, a + 2))
    ear_z = E.z - 0.03
    # 1) clump spines
    roots = poisson_roots(ch, style.get('clumps', 190), hairline, rng, style.get('clumpSpacing', 0.0145))
    made = 0
    for p, nrm in roots:
        away = 1.0 if p.x >= part_x else -1.0
        fringe = p.y < E.y + 0.045 and away > 0 and p.z > E.z + 0.035 and p.x < part_x + 0.07
        temple = p.y < hc.y - 0.01 and abs(p.x) > 0.045 and p.z < E.z + 0.05 and not fringe
        dpart = abs(p.x - part_x)
        lift = 0.012 + 0.03 * math.exp(-dpart / 0.03) * smooth(E.y - 0.02, E.y + 0.06, p.y) + rng.uniform(-0.004, 0.008)   # volume at the part
        if fringe:
            def flow(q, n):
                if q.x < 0.088: return Vector((1.0, -0.15, 0.25 if q.z < E.z + 0.062 else -0.2))
                return Vector((0.45, -0.1, -1.0))
            length = rng.uniform(0.15, 0.22); bias = Vector((0.3, -0.05, 0))      # short side-swept fringe: ends above the eye
        elif temple:
            flow = lambda q, n, a=away: Vector((a * 0.35, -0.05, -1.0)); length = rng.uniform(0.44, 0.56); bias = Vector((0.32 * away, 0.02, 0))   # outside the collar, onto the shoulder
        else:
            def flow(q, n, a=away):
                w = smooth(E.y + 0.02, hc.y + 0.03, q.y)
                return Vector((a * 0.7, 0.25, -1.0)).lerp(Vector((0.15 if q.x > 0 else -0.15, 0.25, -1.0)), w)
            length = rng.uniform(*style.get('length', (0.50, 0.68))); bias = Vector((0.10 * (1 if p.x > 0 else -1), 0.06, 0))   # down the back, resting on it
        exit_z = ear_z + rng.uniform(-0.05, 0.03)                     # staggered: no seam at the nape
        spine = relax(grow(col, p, flow, length, lift, exit_z, bias, fall_clear=0.009), 10)
        # coherent S-waves: phase follows position so neighbouring clumps wave together
        phase = (p.x * 18 + p.y * 9) + rng.uniform(-0.6, 0.6)
        spine = wave(spine, style.get('waveAmp', 0.026) * rng.uniform(0.8, 1.2) * (0.35 if fringe else 1.0), style.get('waveLen', 0.19) * rng.uniform(0.9, 1.1), phase, Vector((0, 0, 1)))
        spine = resample(relax([col.push(q, min(lift * 0.6, 0.009) if q.z < exit_z else lift * 0.6)[0] for q in spine], 2, 0.35), 34)
        spine = keep_face_clear(spine, E, hc, brow=0.028 if fringe else 0.055)
        back = p.y > hc.y - 0.02
        R = rng.uniform(0.010, 0.017) * (0.6 if fringe else 1.35 if back else 1.15 if not temple else 1.0)
        widths = [2 * R * (1 - 0.6 * (i / 33) ** 1.5) * (0.55 + 0.45 * min(1, i / 4)) for i in range(34)]
        # three crossed cards around the spine: volume from every angle
        for k, ang in enumerate((0.0,) if fringe else (0.0, 1.05, 2.1)):     # the fringe lies flat on the forehead
            def nf(i, q, tan, ang=ang):
                out = (q - hc).normalized() if q.z > hc.z - 0.06 else Vector((q.x, q.y - hc.y, 0)).normalized()
                out = (out - tan * out.dot(tan)).normalized()
                return out * math.cos(ang) + tan.cross(out) * math.sin(ang)
            ribbon(spine, [w * (1.0 if k == 0 else 0.8) for w in widths], nf, int(rng.choice([0, 1, 2, 3] if k == 0 else [2, 3, 4, 5, 6])))
        made += 1
    # 2) back under-layer: wide, dense cards close to the head so no gaps show between clumps
    for p, nrm in scalp_roots(ch, style.get('underCards', 170), lambda c: hairline(c) and c.y > hc.y + 0.015 and c.z < hc.z + 0.07, rng):   # behind the ears only
        def uflow(q, n): return Vector((0.12 if q.x > 0 else -0.12, 0.25, -1.0))
        sp = relax(grow(col, p, uflow, rng.uniform(0.45, 0.6), 0.006, ear_z + rng.uniform(-0.05, 0.02), Vector((0.06 * (1 if p.x > 0 else -1), 0.04, 0))), 10)
        sp = wave(sp, 0.018, 0.19, (p.x * 18 + p.y * 9), Vector((0, 0, 1)))
        sp = keep_face_clear(resample(relax([col.push(q, 0.005)[0] for q in sp], 2, 0.35), 30), E, hc, brow=0.055)
        ribbon(sp, [0.05 * (1 - 0.45 * (i / 29) ** 1.5) for i in range(30)], lambda i, q, tan: (q - hc).normalized() if q.z > hc.z - 0.06 else Vector((q.x, q.y - hc.y, 0)).normalized(), int(rng.choice([0, 1])))
    # 3) short scalp cards for coverage between clumps
    for p, nrm in scalp_roots(ch, style.get('scalpCards', 900), hairline, rng):
        away = 1.0 if p.x >= part_x else -1.0
        def sflow(q, n, a=away):
            w = smooth(E.y + 0.02, hc.y + 0.03, q.y)
            return Vector((a * 0.7, 0.25, -1.0)).lerp(Vector((0.15 if q.x > 0 else -0.15, 0.25, -1.0)), w)
        pts = keep_face_clear(resample(relax(grow(col, p, sflow, rng.uniform(0.08, 0.14), rng.uniform(0.004, 0.010), -10.0), 6), 8), E, hc, brow=0.028)
        ribbon(pts, [0.014 * (1 - 0.5 * i / 7) for i in range(8)], lambda i, q, tan: (q - hc).normalized(), int(rng.choice([0, 1, 2])))
    me = bpy.data.meshes.new('nova_hair'); me.from_pydata([tuple(v) for v in verts], [], faces); me.update()
    uvl = me.uv_layers.new(name='UVMap')
    for poly in me.polygons:
        for li_ in poly.loop_indices: uvl.data[li_].uv = uvs[me.loops[li_].vertex_index]
        poly.use_smooth = True
    o = bpy.data.objects.new('Human.nova_hair', me); bpy.context.scene.collection.objects.link(o); o.matrix_world = ch.body.matrix_world.copy()
    material(o, atlas); bind_to_head(ch, o)
    cap(ch, o_name='Human.nova_hair_cap', hairline=hairline)
    log('clump hair:', made, 'clumps, tris', len(faces) * 2)
    return o
