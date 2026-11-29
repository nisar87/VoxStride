"""Accessories stage: Nova's signature headphones and crystal pendant (original hard-surface models)."""
import bpy, bmesh, math
from mathutils import Vector, Matrix
from artkit import log
from materials import srgb, principled
from outfit import skin_nearest, bone_heads

def mats():
    shell, b = principled('nova_hp_shell', srgb('#E6E3F0'), 0.16); b.inputs['Metallic'].default_value = 0.45; b.inputs['Roughness'].default_value = 0.25
    b.inputs['Coat Weight'].default_value = 0.8; b.inputs['Coat Roughness'].default_value = 0.04
    if 'Thin Film Thickness' in b.inputs: b.inputs['Thin Film Thickness'].default_value = 260
    glow, g = principled('nova_hp_glow', srgb('#9A63FF'), 0.25)
    g.inputs['Emission Color'].default_value = (*srgb('#BB94FF'), 1); g.inputs['Emission Strength'].default_value = 12.0
    cushion, c = principled('nova_hp_cushion', srgb('#2B1748'), 0.5); c.inputs['Sheen Weight'].default_value = 0.3
    chain, ch_ = principled('nova_chain', srgb('#DADAE6'), 0.12); ch_.inputs['Metallic'].default_value = 1.0
    crystal, cr = principled('nova_crystal', srgb('#8A4DFF'), 0.03)
    cr.inputs['Transmission Weight'].default_value = 0.6; cr.inputs['IOR'].default_value = 1.6
    cr.inputs['Emission Color'].default_value = (*srgb('#B48CFF'), 1); cr.inputs['Emission Strength'].default_value = 0.8
    return dict(shell=shell, glow=glow, cushion=cushion, chain=chain, crystal=crystal)

def to_object(bm, name, mat_list, ch, bone='head'):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    for m in mat_list: me.materials.append(m)
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    for p in me.polygons: p.use_smooth = True
    o.parent = ch.rig; o.matrix_parent_inverse = ch.rig.matrix_world.inverted()
    g = o.vertex_groups.new(name=bone); g.add(list(range(len(me.vertices))), 1.0, 'REPLACE')
    md = o.modifiers.new('Armature', 'ARMATURE'); md.object = ch.rig
    return o

def cylinder(bm, centre, axis, radius, depth, segs=48, mat=0, cap_out=True):
    """A closed cylinder along `axis` from centre to centre+axis*depth. Returns (inner ring, outer ring) of verts."""
    axis = axis.normalized(); a = axis.orthogonal().normalized(); b = axis.cross(a)
    rings = []
    for k, d in enumerate((0.0, depth)):
        rings.append([bm.verts.new(centre + axis * d + (a * math.cos(t) + b * math.sin(t)) * radius) for t in [i / segs * 2 * math.pi for i in range(segs)]])
    for i in range(segs):
        j = (i + 1) % segs; f = bm.faces.new((rings[0][i], rings[0][j], rings[1][j], rings[1][i])); f.material_index = mat
    for r, flip in ((rings[0], True), (rings[1], False)):
        f = bm.faces.new(list(reversed(r)) if flip else r); f.material_index = mat
    return rings

def torus(bm, centre, axis, R, r, segs=48, tube=12, mat=0):
    axis = axis.normalized(); a = axis.orthogonal().normalized(); b = axis.cross(a)
    grid = []
    for i in range(segs):
        t = i / segs * 2 * math.pi; radial = a * math.cos(t) + b * math.sin(t)
        grid.append([bm.verts.new(centre + radial * (R + r * math.cos(s)) + axis * r * math.sin(s)) for s in [k / tube * 2 * math.pi for k in range(tube)]])
    for i in range(segs):
        for k in range(tube):
            f = bm.faces.new((grid[i][k], grid[(i + 1) % segs][k], grid[(i + 1) % segs][(k + 1) % tube], grid[i][(k + 1) % tube])); f.material_index = mat

def v_emblem(bm, centre, axis, size, depth, mat):
    axis = axis.normalized(); up = Vector((0, 0, 1)); side = up.cross(axis).normalized(); up = axis.cross(side).normalized()
    w, h = size * 0.5, size * 0.55
    pts = [(-w, h), (-w * 0.5, h), (0, -h * 0.2), (w * 0.5, h), (w, h), (0, -h)]
    vs = [bm.verts.new(centre + side * x + up * y) for x, y in pts]; f = bm.faces.new(vs); f.material_index = mat
    ex = bmesh.ops.extrude_face_region(bm, geom=[f])
    for v in [x for x in ex['geom'] if isinstance(x, bmesh.types.BMVert)]: v.co += axis * depth
    for x in ex['geom']:
        if isinstance(x, bmesh.types.BMFace): x.material_index = mat

def sweep(pts, profile, side_axis):
    """Sweep a closed 2D profile (x along `side_axis`, y along the curve normal) along `pts` with bmesh."""
    bm = bmesh.new(); rings = []
    for i, p in enumerate(pts):
        t = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]).normalized()
        a = side_axis - t * side_axis.dot(t); a.normalize(); n = t.cross(a).normalized()
        rings.append([bm.verts.new(p + a * x + n * y) for x, y in profile])
    k = len(profile)
    for i in range(len(rings) - 1):
        for j in range(k):
            bm.faces.new((rings[i][j], rings[i][(j + 1) % k], rings[i + 1][(j + 1) % k], rings[i + 1][j]))
    bm.faces.new(list(reversed(rings[0]))); bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    return bm

def headphones(ch, hair=None, look=None):
    M = mats()
    ears = ch.material_verts('ears')
    hair_vs = [hair.matrix_world @ v.co for v in hair.data.vertices] if hair else []
    tops = []
    bm = bmesh.new()
    for side in (1, -1):
        vs = [ch.co(i) for i in ears if ch.co(i).x * side > 0]
        ec = sum(vs, Vector()) / len(vs) + Vector((0, 0.004, 0.006))
        near = [p for p in hair_vs if p.x * side > 0 and (Vector((0, p.y, p.z)) - Vector((0, ec.y, ec.z))).length < 0.045]
        xs = sorted(abs(p.x) for p in near)
        x_hair = xs[int(len(xs) * 0.8)] if xs else abs(ec.x) + 0.02
        x_out = min(max(x_hair - 0.006, abs(ec.x) + 0.014), abs(ec.x) + 0.05)        # sit on the hair, compress it a little
        axis = Vector((side, 0.0, 0.0)); R = 0.045
        base = Vector((side * x_out, ec.y, ec.z))
        torus(bm, base + axis * 0.006, axis, R * 0.78, 0.011, mat=2)                  # cushion
        cylinder(bm, base + axis * 0.010, axis, R, 0.030, mat=0)                       # cup shell
        torus(bm, base + axis * 0.040, axis, R * 0.80, 0.0032, mat=1)                  # glowing ring
        cylinder(bm, base + axis * 0.040, axis, R * 0.70, 0.004, mat=0)                # cap inside the ring
        v_emblem(bm, base + axis * 0.0445, axis, 0.03, 0.0018, mat=1)                  # V
        tops.append(base + axis * 0.024 + Vector((0, 0, R * 0.92)))
    o = to_object(bm, 'Human.nova_headphones', [M['shell'], M['glow'], M['cushion']], ch)
    # headband: an arc over the hair from cup to cup (rounded-rectangle profile)
    # the band hugs the hair: measure the hair's outer radius per angle in the band's plane, then smooth it
    by = tops[0].y; zc = tops[0].z; xl, xr = tops[0].x, tops[1].x
    plane = [p for p in hair_vs if abs(p.y - by) < 0.02 and p.z > zc - 0.01]
    angles = [i / 40 * math.pi for i in range(41)]
    radii = []
    for t in angles:
        d = Vector((math.cos(t), 0, math.sin(t)))
        rs = [Vector((p.x, 0, p.z - zc)).length for p in plane if Vector((p.x, 0, p.z - zc)).normalized().dot(d) > 0.995]
        rs.sort(); radii.append(rs[int(len(rs) * 0.9)] if rs else None)
    base_r = abs(xl)
    radii = [r if r is not None else base_r for r in radii]
    radii = [max(r, base_r * 0.98) + 0.005 for r in radii]
    for _ in range(4): radii = [radii[0]] + [(radii[i - 1] + 2 * radii[i] + radii[i + 1]) / 4 for i in range(1, len(radii) - 1)] + [radii[-1]]
    pts = [Vector((math.cos(t) * r, by, zc + math.sin(t) * r)) for t, r in zip(angles, radii)]
    pts[0] = tops[0].copy(); pts[-1] = tops[1].copy()
    top_hair = max(p.z for p in pts)
    w, h = 0.013, 0.0042
    profile = [(-w, -h), (0, -h * 1.25), (w, -h), (w * 1.12, 0), (w, h), (0, h * 1.25), (-w, h), (-w * 1.12, 0)]
    band = to_object(sweep(pts, profile, Vector((0, 1, 0))), 'Human.nova_headband', [M['shell']], ch)
    log('headphones: cups at x', round(abs(xl), 3), 'band top', round(top_hair, 3))
    return o, band

def pendant(ch, outfit_objs=None):
    M = mats(); H = bone_heads(ch); neck_z = H['neck_01'].z; cy = H['spine_03'].y
    from outfit import body_bvh
    bvh = body_bvh(ch)
    # find the chest surface under the pendant
    loc, n, _, _ = bvh.ray_cast(Vector((0, cy - 0.3, neck_z - 0.10)), Vector((0, 1, 0)), 1.0)
    pc = loc + Vector((0, -0.008, 0))
    chain = []
    for side in (-1, 1):
        for t in [i / 16 for i in range(17)]:
            x = side * 0.048 * (1 - t) ** 0.8; z = (neck_z + 0.004) * (1 - t) + (pc.z + 0.018) * t
            p = Vector((x, cy - 0.2, z)); hit = bvh.ray_cast(p, Vector((0, 1, 0)), 0.4)
            if hit[0]: chain.append(hit[0] + hit[1] * 0.003)
        if side == -1: chain.reverse()
    chain = sorted(chain, key=lambda p: p.x)
    cu = bpy.data.curves.new('chain', 'CURVE'); cu.dimensions = '3D'; cu.bevel_depth = 0.0009; cu.bevel_resolution = 2
    sp = cu.splines.new('POLY'); sp.points.add(len(chain) - 1)
    for i, p in enumerate(chain): sp.points[i].co = (*p, 1)
    tmp = bpy.data.objects.new('chain', cu); bpy.context.scene.collection.objects.link(tmp)
    me = bpy.data.meshes.new_from_object(tmp.evaluated_get(bpy.context.evaluated_depsgraph_get())); bpy.data.objects.remove(tmp)
    co = bpy.data.objects.new('Human.nova_chain', me); bpy.context.scene.collection.objects.link(co); me.materials.append(M['chain']); skin_nearest(ch, co)
    # crystal: an elongated faceted bipyramid with a small silver cap
    bm = bmesh.new(); top = bm.verts.new(pc + Vector((0, 0, 0.013))); bot = bm.verts.new(pc + Vector((0, 0, -0.022)))
    ring = [bm.verts.new(pc + Vector((math.cos(a) * 0.008, math.sin(a) * 0.004 - 0.002, 0))) for a in [i / 6 * 2 * math.pi for i in range(6)]]
    for i in range(6):
        j = (i + 1) % 6; bm.faces.new((top, ring[i], ring[j])); bm.faces.new((bot, ring[j], ring[i]))
    me2 = bpy.data.meshes.new('crystal'); bm.to_mesh(me2); bm.free(); me2.materials.append(M['crystal'])
    cr = bpy.data.objects.new('Human.nova_crystal', me2); bpy.context.scene.collection.objects.link(cr); skin_nearest(ch, cr)
    for p in me2.polygons: p.use_smooth = False
    log('pendant at', tuple(round(x, 3) for x in pc))
    return co, cr
