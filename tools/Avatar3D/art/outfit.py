"""Outfit stage: Nova's jacket, top, pants and boots, built from the body's own surface.

Each garment is a region of the body mesh (by bone weights), pushed out along the normals (ease), with
openings cut and details added. Because the vertices come from the body, the skin weights are copied
exactly, so garments deform with the body and don't poke through. Body faces fully covered by clothes
are marked (`covered`) so the exporter can drop them.
"""
import bpy, bmesh, math
from mathutils import Vector
from artkit import log
from materials import srgb, principled

def bone_heads(ch):
    return {b.name: ch.rig.matrix_world @ b.head_local for b in ch.rig.data.bones}

def weights(ch):
    """per-vertex {bone: weight} for the body (bone groups only)."""
    names = {g.index: g.name for g in ch.body.vertex_groups}; bones = set(ch.rig.data.bones.keys())
    out = []
    for v in ch.body.data.vertices:
        out.append({names[g.group]: g.weight for g in v.groups if names[g.group] in bones and g.weight > 0})
    return out

def region_copy(ch, keep_face, name, ease, offset_fn=None):
    """Copy the body faces for which keep_face(face_centre, vertex_weights) is true; offset along normals."""
    W = weights(ch)
    bm = bmesh.new(); bm.from_mesh(ch.body.data)
    bm.verts.ensure_lookup_table(); bm.faces.ensure_lookup_table()
    drop = []
    for f in bm.faces:
        c = f.calc_center_median()
        w = {}
        for v in f.verts:
            for k, x in W[v.index].items(): w[k] = w.get(k, 0) + x / len(f.verts)
        if not keep_face(c, w): drop.append(f)
    covered = {f.index for f in bm.faces} - {f.index for f in drop}
    bmesh.ops.delete(bm, geom=drop, context='FACES')
    bm.normal_update()
    for v in bm.verts:
        e = ease(v.co) if callable(ease) else ease
        v.co += v.normal * e
        if offset_fn: v.co += offset_fn(v.co)
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    for a in [a.name for a in me.attributes if a.name == 'mh_index']: me.attributes.remove(me.attributes[a])
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    o.matrix_world = ch.body.matrix_world.copy()
    # skin weights: same vertex groups as the body (only bones); copy names, data came with the mesh
    for g in ch.body.vertex_groups: o.vertex_groups.new(name=g.name)
    bones = set(ch.rig.data.bones.keys())
    for g in list(o.vertex_groups):
        if g.name not in bones: o.vertex_groups.remove(g)
    o.parent = ch.rig; o.matrix_parent_inverse = ch.rig.matrix_world.inverted()
    md = o.modifiers.new('Armature', 'ARMATURE'); md.object = ch.rig
    for p in me.polygons: p.use_smooth = True
    return o, covered

_BVH = {}
def body_bvh(ch, levels=1, smooth=25):
    """BVH of a smoothed copy of the body (rest pose): garments rest on the large forms, not on small details."""
    from mathutils.bvhtree import BVHTree
    if (levels, smooth) in _BVH: return _BVH[(levels, smooth)]
    tmp = ch.body.modifiers.new('drape_subd', 'SUBSURF'); tmp.levels = levels
    sm = ch.body.modifiers.new('drape_smooth', 'SMOOTH'); sm.factor = 1.0; sm.iterations = smooth
    arm = [m for m in ch.body.modifiers if m.type == 'ARMATURE']
    for m in arm: m.show_viewport = False
    dg = bpy.context.evaluated_depsgraph_get(); ev = ch.body.evaluated_get(dg); me = ev.to_mesh()
    bm = bmesh.new(); bm.from_mesh(me); bmesh.ops.triangulate(bm, faces=bm.faces[:]); bvh = BVHTree.FromBMesh(bm); bm.free()
    ev.to_mesh_clear(); ch.body.modifiers.remove(tmp); ch.body.modifiers.remove(sm)
    for m in arm: m.show_viewport = True
    _BVH[(levels, smooth)] = bvh
    return bvh

def drape(ch, o, ease, iters=25, snap=None, bvh=None):
    """Fabric bridges hollows: Laplacian smoothing that never lets the garment sink into the body (+ease).
    `snap(co, is_boundary)` may return a corrected position for clean edges (openings, hems)."""
    bvh = bvh or body_bvh(ch)
    bm = bmesh.new(); bm.from_mesh(o.data); bm.verts.ensure_lookup_table()
    bnd = {v.index for v in bm.verts if v.is_boundary}
    nbr = [[e.other_vert(v).index for e in v.link_edges] for v in bm.verts]
    co = [v.co.copy() for v in bm.verts]
    for it in range(iters):
        new = []
        for i, v in enumerate(bm.verts):
            if not nbr[i]: new.append(co[i]); continue
            avg = sum((co[j] for j in nbr[i]), Vector()) / len(nbr[i])
            p = co[i].lerp(avg, 0.5)
            if snap: p = snap(p, i in bnd) or p
            loc, n, _, d = bvh.find_nearest(p)
            e = ease(p) if callable(ease) else ease
            if loc is not None:
                if (p - loc).dot(n) < e: p = loc + n * e
            new.append(p)
        co = new
    for i, v in enumerate(bm.verts): v.co = co[i]
    bm.to_mesh(o.data); bm.free(); o.data.update()

def mark_covered(ch, faces):
    me = ch.body.data
    a = me.attributes.get('covered') or me.attributes.new('covered', 'BOOLEAN', 'FACE')
    vals = [False] * len(me.polygons); a.data.foreach_get('value', vals)
    for i in faces: vals[i] = True
    a.data.foreach_set('value', vals)

def boundary_loops(o):
    bm = bmesh.new(); bm.from_mesh(o.data); bm.edges.ensure_lookup_table()
    edges = [e for e in bm.edges if e.is_boundary]
    loops = []; seen = set()
    for e in edges:
        if e.index in seen: continue
        loop = [e.verts[0].index, e.verts[1].index]; seen.add(e.index); cur = e.verts[1]
        while True:
            nxt = [x for x in cur.link_edges if x.is_boundary and x.index not in seen]
            if not nxt: break
            seen.add(nxt[0].index); cur = nxt[0].other_vert(cur)
            if cur.index == loop[0]: break
            loop.append(cur.index)
        loops.append(loop)
    pos = [v.co.copy() for v in bm.verts]; bm.free()
    return loops, pos

def tube_along(ch, pts, radius, name, mat, bone_of):
    """A piping tube through `pts` (object space), skinned to the bone given by bone_of(point)."""
    cu = bpy.data.curves.new(name, 'CURVE'); cu.dimensions = '3D'; cu.bevel_depth = radius; cu.bevel_resolution = 2
    sp = cu.splines.new('POLY'); sp.points.add(len(pts) - 1)
    for i, p in enumerate(pts): sp.points[i].co = (*p, 1)
    tmp = bpy.data.objects.new(name, cu); bpy.context.scene.collection.objects.link(tmp)
    dg = bpy.context.evaluated_depsgraph_get(); me = bpy.data.meshes.new_from_object(tmp.evaluated_get(dg))
    bpy.data.objects.remove(tmp); o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    me.materials.append(mat); skin_nearest(ch, o)
    return o

def skin_nearest(ch, o):
    """Copy skin weights from the nearest body vertex (for accessories)."""
    from mathutils.kdtree import KDTree
    W = weights(ch); kd = KDTree(len(ch.body.data.vertices))
    for i, v in enumerate(ch.body.data.vertices): kd.insert(v.co, i)
    kd.balance()
    for v in o.data.vertices:
        _, i, _ = kd.find(v.co)
        for b, w in W[i].items():
            g = o.vertex_groups.get(b) or o.vertex_groups.new(name=b); g.add([v.index], w, 'REPLACE')
    o.parent = ch.rig; o.matrix_parent_inverse = ch.rig.matrix_world.inverted()
    md = o.modifiers.new('Armature', 'ARMATURE'); md.object = ch.rig
    for p in o.data.polygons: p.use_smooth = True

def materials(look):
    pearl, b = principled('nova_pearl', srgb(look.get('pearl', '#ECE8F4')), 0.2)
    b.inputs['Metallic'].default_value = 0.15; b.inputs['Coat Weight'].default_value = 0.7; b.inputs['Coat Roughness'].default_value = 0.06
    b.inputs['Sheen Weight'].default_value = 0.25; b.inputs['Sheen Tint'].default_value = (*srgb('#D9C8FF'), 1)
    if 'Thin Film Thickness' in b.inputs: b.inputs['Thin Film Thickness'].default_value = 320; b.inputs['Thin Film IOR'].default_value = 1.4
    violet, vb = principled('nova_violet', srgb(look.get('violet', '#6A3DFF')), 0.32)
    vb.inputs['Coat Weight'].default_value = 0.4
    glow, gb = principled('nova_glow', srgb('#9B6BFF'), 0.3)
    gb.inputs['Emission Color'].default_value = (*srgb('#A57CFF'), 1); gb.inputs['Emission Strength'].default_value = 3.0
    top, tb = principled('nova_top', srgb(look.get('top', '#4A1FA8')), 0.42)
    tb.inputs['Sheen Weight'].default_value = 0.5; tb.inputs['Sheen Tint'].default_value = (*srgb('#B48CFF'), 1)
    silver, sb = principled('nova_silver', srgb('#D6D4E2'), 0.24); sb.inputs['Metallic'].default_value = 0.35
    sb.inputs['Coat Weight'].default_value = 0.5
    boots, bb = principled('nova_boots', srgb('#F2F0F7'), 0.3); bb.inputs['Coat Weight'].default_value = 0.4
    return dict(pearl=pearl, violet=violet, glow=glow, top=top, silver=silver, boots=boots)

def run(ch, look=None):
    look = look or {}; M = materials(look); H = bone_heads(ch)
    neck_z = H['neck_01'].z; chest_z = H['spine_03'].z; waist_z = H['spine_02'].z - 0.02; hip_z = H['pelvis'].z
    cy = H['spine_03'].y                                     # body centre line (front is -Y)
    def has(w, *names, t=0.3): return sum(w.get(n, 0) for n in names) > t
    hands = ('hand_l', 'hand_r') + tuple(f'{f}_0{i}_{s}' for f in ('index', 'middle', 'ring', 'pinky', 'thumb') for i in (1, 2, 3) for s in 'lr')
    # ---- top (violet, scoop neck), under the jacket ----
    def top_keep(c, w):
        if has(w, *hands, t=0.05) or has(w, 'upperarm_l', 'upperarm_r', 'lowerarm_l', 'lowerarm_r', t=0.55): return False
        scoop = neck_z - 0.075 if c.y < cy else neck_z - 0.02
        return waist_z - 0.07 < c.z < scoop
    top, cov_top = region_copy(ch, top_keep, 'Human.nova_top', 0.004); top.data.materials.append(M['top'])
    drape(ch, top, 0.005, 30)
    # ---- jacket: torso + full sleeves, open at the front, cropped at the waist ----
    def jacket_keep(c, w):
        if has(w, *hands, t=0.05): return False
        arm = has(w, 'upperarm_l', 'upperarm_r', 'lowerarm_l', 'lowerarm_r', t=0.4)
        if arm: return True
        if not (waist_z < c.z < neck_z + 0.005): return False
        if c.y < cy:                                          # front opening: a V that widens downwards
            t = (neck_z - c.z) / max(neck_z - waist_z, 1e-3)
            if abs(c.x) < 0.035 + 0.075 * t: return False
        return True
    def ease(p):
        return 0.011 + (0.006 if p.z > chest_z + 0.05 and abs(p.x) > 0.12 else 0.0)  # a little shoulder structure
    jacket, cov_j = region_copy(ch, jacket_keep, 'Human.nova_jacket', ease); jacket.data.materials.append(M['pearl'])
    bvh = body_bvh(ch)
    def jsnap(p, bnd):
        if not bnd: return None
        if p.y < cy and waist_z + 0.015 < p.z < neck_z - 0.02 and abs(p.x) < 0.14:      # front opening: a clean V
            t = (neck_z - p.z) / max(neck_z - waist_z, 1e-3)
            return Vector((math.copysign(0.035 + 0.075 * t, p.x), p.y, p.z))
        if p.z < waist_z + 0.025 and abs(p.x) < 0.2: return Vector((p.x, p.y, waist_z))   # straight hem
        if p.z > neck_z - 0.035 and abs(p.x) < 0.09: return Vector((p.x, p.y, max(p.z, neck_z - 0.012)))  # neckline
        return None
    drape(ch, jacket, ease, 45, jsnap, bvh)
    collar(ch, jacket, neck_z, cy)
    sol = jacket.modifiers.new('thick', 'SOLIDIFY'); sol.thickness = 0.003; sol.offset = 1.0
    jacket.modifiers.move(len(jacket.modifiers) - 1, 0)
    sub = jacket.modifiers.new('subd', 'SUBSURF'); sub.levels = 1; sub.render_levels = 2
    piping(ch, jacket, M['violet'], neck_z, waist_z, cy)
    sleeve_stripes(ch, M['violet'], H)
    badge(ch, M['glow'], H)
    # ---- pants and boots ----
    def pants_keep(c, w):
        if has(w, *hands, 'lowerarm_l', 'lowerarm_r', 'upperarm_l', 'upperarm_r', t=0.05): return False
        return c.z < waist_z - 0.03 and c.z > H['foot_l'].z + 0.07 and not has(w, 'foot_l', 'foot_r', 'ball_l', 'ball_r', t=0.3)
    pants, cov_p = region_copy(ch, pants_keep, 'Human.nova_pants', 0.006); pants.data.materials.append(M['silver'])
    def boots_keep(c, w): return c.z < H['foot_l'].z + 0.09 and not has(w, *hands, t=0.05)
    boots, cov_b = region_copy(ch, boots_keep, 'Human.nova_boots', 0.008); boots.data.materials.append(M['boots'])
    for o in (top, pants, boots):
        s2 = o.modifiers.new('subd', 'SUBSURF'); s2.levels = 1; s2.render_levels = 2
    # body faces fully under the clothes (keep the top's scoop area visible)
    mark_covered(ch, (cov_top & cov_j) | cov_p | cov_b)
    log('outfit: top', len(top.data.polygons), 'jacket', len(jacket.data.polygons), 'pants', len(pants.data.polygons), 'boots', len(boots.data.polygons))
    return dict(top=top, jacket=jacket, pants=pants, boots=boots)

def collar(ch, jacket, neck_z, cy):
    """Stand-up funnel collar: extrude the neckline boundary up and slightly out (open at the front)."""
    bm = bmesh.new(); bm.from_mesh(jacket.data); bm.verts.ensure_lookup_table()
    ring = [e for e in bm.edges if e.is_boundary and all(v.co.z > neck_z - 0.03 for v in e.verts)]
    res = bmesh.ops.extrude_edge_only(bm, edges=ring)
    new = [x for x in res['geom'] if isinstance(x, bmesh.types.BMVert)]
    for v in new:
        out = Vector((v.co.x, v.co.y - cy, 0)).normalized()
        front = v.co.y < cy
        v.co = Vector((v.co.x, v.co.y, neck_z + (0.045 if not front else 0.022))) + out * 0.022
    res2 = bmesh.ops.extrude_edge_only(bm, edges=[e for e in bm.edges if e.is_boundary and all(v in set(new) for v in e.verts)])
    for v in [x for x in res2['geom'] if isinstance(x, bmesh.types.BMVert)]:
        out = Vector((v.co.x, v.co.y - cy, 0)).normalized(); v.co += Vector((0, 0, 0.012)) + out * 0.012
    bm.to_mesh(jacket.data); bm.free()
    # skin collar verts to neck/spine like their source
    from outfit import skin_nearest as _s
    log('collar', len(new), 'verts')

def piping(ch, jacket, mat, neck_z, waist_z, cy):
    loops, pos = boundary_loops(jacket)
    front = [l for l in loops if len(l) > 20 and any(pos[i].y < cy and pos[i].z < neck_z - 0.05 for i in l)]
    for k, l in enumerate(front[:1]):
        pts = [pos[i] for i in l if pos[i].y < cy + 0.02 and pos[i].z > waist_z - 0.01]
        pts.sort(key=lambda p: (p.x > 0, -p.z if p.x > 0 else p.z))
        for side in (1, -1):
            sp = sorted([p for p in pts if p.x * side > 0], key=lambda p: -p.z)
            if len(sp) > 3: tube_along(ch, [p + Vector((0, -0.002, 0)) for p in sp], 0.0035, f'Human.nova_piping_{side}', mat, None)
    log('piping on', len(front), 'front edges')

def sleeve_stripes(ch, mat, H):
    for s in 'lr':
        a, b, c = H[f'upperarm_{s}'], H[f'lowerarm_{s}'], H[f'hand_{s}']
        out = Vector((1 if s == 'l' else -1, 0, 0))
        pts = []
        for t in [i / 24 for i in range(25)]:
            p = a.lerp(b, t * 2) if t < 0.5 else b.lerp(c, (t - 0.5) * 2)
            pts.append(p)
        # project the stripe onto the outside of the sleeve (top-outer line of the arm)
        from mathutils.bvhtree import BVHTree
        jacket = bpy.data.objects['Human.nova_jacket']
        bvh = BVHTree.FromObject(jacket, bpy.context.evaluated_depsgraph_get())
        line = []
        for p in pts:
            ray = (out * 0.6 + Vector((0, 0, 1)) * 0.8).normalized()
            hit = bvh.ray_cast(p + ray * 0.2, -ray, 0.3)
            if hit[0]: line.append(hit[0] + hit[1] * 0.0015)
        if len(line) > 4: tube_along(ch, line, 0.004, f'Human.nova_stripe_{s}', mat, None)

def badge(ch, mat, H):
    """A small glowing V on her left shoulder (the character's left = +X)."""
    p = H['upperarm_l'].lerp(H['lowerarm_l'], 0.22)
    from mathutils.bvhtree import BVHTree
    jacket = bpy.data.objects['Human.nova_jacket']; bvh = BVHTree.FromObject(jacket, bpy.context.evaluated_depsgraph_get())
    d = Vector((0.35, -1, 0.1)).normalized(); hit = bvh.ray_cast(p - d * 0.2, d, 0.3)
    if not hit[0]: return
    c, n = hit[0], hit[1]
    up = Vector((0, 0, 1)); side = n.cross(up).normalized(); up = side.cross(n).normalized()
    w, h, t = 0.022, 0.026, 0.004
    pts = [(-w, h), (-w * 0.55, h), (0, -h * 0.35), (w * 0.55, h), (w, h), (0, -h)]
    bm = bmesh.new(); vs = [bm.verts.new(c + n * 0.003 + side * x + up * y) for x, y in pts]; f = bm.faces.new(vs)
    ex = bmesh.ops.extrude_face_region(bm, geom=[f])
    for v in [x for x in ex['geom'] if isinstance(x, bmesh.types.BMVert)]: v.co += n * t
    me = bpy.data.meshes.new('nova_badge'); bm.to_mesh(me); bm.free(); me.materials.append(mat)
    o = bpy.data.objects.new('Human.nova_badge', me); bpy.context.scene.collection.objects.link(o); skin_nearest(ch, o)
