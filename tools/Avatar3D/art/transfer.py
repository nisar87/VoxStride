"""Transfer an external head (e.g. a TRELLIS.2 GLB) onto VoxStride's rigged CC0 topology.

The rig's mesh keeps its vertex count, UVs, skin weights, skeleton and every shape key; only vertex positions move
(through artkit.FaceEdit, so each shape key keeps exactly its own delta) and, optionally, the candidate's colour is
baked into the rig's own UV layout. See docs/characters/production-pack-3d/progress/EXTERNAL_HEAD_INTAKE.md.

    # 1. front view of the candidate for landmark picking (orthographic, calibrated)
    python transfer.py -- prepare <candidate.glb> <outdir> [--rotate-z DEG]
    # 2. transfer (candidate JSON: path, rotate_z, landmarks2d measured on <outdir>/candidate-front.png)
    python transfer.py -- apply <rig.blend> <candidate.json> <outdir> [--bake]

Only geometry/colour come from the candidate. No code from the candidate's tool runs here.
"""
import sys, os, json, math, hashlib, faulthandler
faulthandler.enable()
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import bpy, bmesh, numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree
import artkit
from artkit import Character, log

FRONT = {'res': 1024}

# ---------- candidate import ----------
def import_candidate(path, rotate_z=0.0, name='candidate'):
    """Import GLB/glTF/OBJ/PLY, join all meshes, apply transforms, put the head's front towards -Y (VoxStride/VRM)."""
    before = set(bpy.data.objects)
    ext = os.path.splitext(path)[1].lower()
    if ext in ('.glb', '.gltf'): bpy.ops.import_scene.gltf(filepath=path)
    elif ext == '.obj': bpy.ops.wm.obj_import(filepath=path, forward_axis='NEGATIVE_Z', up_axis='Y')
    elif ext == '.ply': bpy.ops.wm.ply_import(filepath=path)
    else: raise SystemExit(f'unsupported candidate format: {ext} (use .glb, .gltf, .obj or .ply)')
    meshes = [o for o in bpy.data.objects if o not in before and o.type == 'MESH']
    if not meshes: raise SystemExit('the candidate contains no mesh')
    bpy.ops.object.select_all(action='DESELECT')
    for o in meshes: o.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    if len(meshes) > 1: bpy.ops.object.join()
    o = bpy.context.view_layer.objects.active; o.name = name
    o.parent = None; o.matrix_world = o.matrix_world  # keep world transform
    if rotate_z: o.rotation_euler.z += math.radians(rotate_z)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    for x in [x for x in bpy.data.objects if x not in before and x is not o]: bpy.data.objects.remove(x)
    o.hide_render = False
    log('candidate', os.path.basename(path), 'verts', len(o.data.vertices), 'faces', len(o.data.polygons),
        'uv layers', len(o.data.uv_layers), 'materials', len(o.data.materials))
    return o

def bounds(o):
    v = np.array([o.matrix_world @ x.co for x in o.data.vertices]); return v.min(0), v.max(0)

def front_camera(o, res=1024):
    """Orthographic front camera (looking +Y) fitted to the top 40 % of the candidate = the head."""
    lo, hi = bounds(o); h = hi[2] - lo[2]
    top = hi[2]; head_lo = top - 0.40 * h if h > 0.5 * (hi[0] - lo[0]) * 3 else lo[2]   # tall (bust) vs head-only
    cx = (lo[0] + hi[0]) / 2; cz = (head_lo + top) / 2; size = max(top - head_lo, hi[0] - lo[0]) * 1.05
    s = bpy.context.scene
    cam = bpy.data.objects.new('front', bpy.data.cameras.new('front')); s.collection.objects.link(cam); s.camera = cam
    cam.data.type = 'ORTHO'; cam.data.ortho_scale = size
    cam.location = (cx, lo[1] - 2.0, cz); cam.rotation_euler = (math.radians(90), 0, 0)
    s.render.resolution_x = s.render.resolution_y = res
    return {'cx': float(cx), 'cz': float(cz), 'size': float(size), 'res': int(res), 'y': float(lo[1] - 2.0)}

def px_to_ray(cam, x, y):
    """Pixel in the front render -> world ray origin (x, y0, z), direction +Y."""
    k = cam['size'] / cam['res']
    return Vector((cam['cx'] + (x - cam['res'] / 2) * k, cam['y'], cam['cz'] - (y - cam['res'] / 2) * k))

def prepare(path, out, rotate_z=0.0):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    o = import_candidate(path, rotate_z)
    cam = front_camera(o, FRONT['res'])
    s = bpy.context.scene; s.render.engine = 'BLENDER_EEVEE_NEXT' if 'BLENDER_EEVEE_NEXT' in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties['engine'].enum_items] else 'CYCLES'
    if s.render.engine == 'CYCLES': s.cycles.samples = 8; s.cycles.device = 'CPU'
    w = bpy.data.worlds.new('w'); s.world = w; w.use_nodes = True; w.node_tree.nodes['Background'].inputs[1].default_value = 3.0   # flat, bright light for landmark picking
    s.view_settings.view_transform = 'Standard'
    s.render.filepath = os.path.join(out, 'candidate-front.png'); bpy.ops.render.render(write_still=True)
    json.dump(cam, open(os.path.join(out, 'candidate-front-camera.json'), 'w'), indent=1)
    log('front view', s.render.filepath, 'camera', cam)

# ---------- landmarks ----------
def landmarks3d(o, cam, lm2d):
    """Back-project 2D landmarks (pixels in candidate-front.png) onto the candidate surface by ray casting."""
    dg = bpy.context.evaluated_depsgraph_get(); bvh = BVHTree.FromObject(o, dg)
    out = {}
    for k, (x, y) in lm2d.items():
        loc, nrm, fi, d = bvh.ray_cast(px_to_ray(cam, x, y), Vector((0, 1, 0)))
        if loc is None: raise SystemExit(f'landmark {k} at ({x}, {y}) misses the candidate surface')
        out[k] = np.array(loc[:])
    # eye centres sit behind the painted surface: push them in by a typical eyeball radius
    for k in ('eyeL', 'eyeR'):
        if k in out: out[k] = out[k] + np.array([0, 0.011, 0])
    return out

# ---------- invariants ----------
def _h(a): return hashlib.sha256(np.ascontiguousarray(a).tobytes()).hexdigest()[:16]

def snapshot(ch):
    b = ch.body; me = b.data; n = len(me.vertices)
    uv = np.zeros(len(me.loops) * 2); me.uv_layers.active.data.foreach_get('uv', uv)
    groups = []
    for v in me.vertices: groups.append(tuple(sorted((g.group, round(g.weight, 6)) for g in v.groups)))
    keys = me.shape_keys.key_blocks
    basis = np.zeros(n * 3); keys[0].data.foreach_get('co', basis)
    deltas = {}
    for kb in keys[1:]:
        a = np.zeros(n * 3); kb.data.foreach_get('co', a); deltas[kb.name] = a - basis
    bones = [(bn.name, tuple(round(x, 6) for r in bn.matrix_local for x in r)) for bn in ch.rig.data.bones]
    return {'verts': n, 'faces': len(me.polygons), 'uv_hash': _h(uv), 'weights_hash': hashlib.sha256(repr(groups).encode()).hexdigest()[:16],
            'bones_hash': hashlib.sha256(repr(bones).encode()).hexdigest()[:16], 'bones': len(bones),
            'shape_keys': [k.name for k in keys], 'deltas': deltas, 'basis': basis.reshape(-1, 3)}

def compare(a, b):
    worst = max(float(np.abs(a['deltas'][k] - b['deltas'][k]).max()) for k in a['deltas'])
    moved = np.linalg.norm(b['basis'] - a['basis'], axis=1)
    r = {k: {'before': a[k], 'after': b[k], 'same': a[k] == b[k]} for k in ('verts', 'faces', 'uv_hash', 'weights_hash', 'bones_hash', 'bones')}
    r['shape_keys'] = {'count': len(b['shape_keys']), 'same_names': a['shape_keys'] == b['shape_keys']}
    r['shape_delta_max_change_m'] = worst
    r['basis_moved'] = {'verts_moved_over_0.1mm': int((moved > 1e-4).sum()), 'max_mm': round(float(moved.max()) * 1000, 2)}
    r['ok'] = all(v['same'] for k, v in r.items() if isinstance(v, dict) and 'same' in v) and r['shape_keys']['same_names'] and worst < 1e-6
    return r

def surface_error(ch, bvh, sel):
    co = np.array([ch.body.matrix_world @ ch.body.data.vertices[i].co for i in sel])
    d = np.array([bvh.find_nearest(Vector(p))[3] for p in co])
    return {'mean_mm': round(float(d.mean()) * 1000, 2), 'p95_mm': round(float(np.percentile(d, 95)) * 1000, 2), 'n': len(sel)}

# ---------- texture ----------
def bake_colour(ch, cand, out, size=2048, cage=0.012):
    """Bake the candidate's base colour into the rig's own UVs (selected-to-active, head region only)."""
    s = bpy.context.scene; s.render.engine = 'CYCLES'; s.cycles.device = 'CPU'; s.cycles.samples = 1
    img = bpy.data.images.new('head_from_candidate', size, size, alpha=True); img.colorspace_settings.name = 'sRGB'
    b = ch.body
    for mod in b.modifiers: mod.show_render = mod.type == 'ARMATURE'
    for m in b.data.materials:
        if not m: continue
        m.use_nodes = True; t = m.node_tree.nodes.new('ShaderNodeTexImage'); t.image = img; m.node_tree.nodes.active = t
    bpy.ops.object.select_all(action='DESELECT'); cand.select_set(True); b.select_set(True); bpy.context.view_layer.objects.active = b
    s.render.bake.use_selected_to_active = True; s.render.bake.cage_extrusion = cage; s.render.bake.max_ray_distance = cage * 2
    s.render.bake.margin = 8
    bpy.ops.object.bake(type='DIFFUSE', pass_filter={'COLOR'}, use_clear=True)
    p = os.path.join(out, 'head_basecolor_from_candidate.png'); img.filepath_raw = p; img.file_format = 'PNG'; img.save()
    a = np.array(img.pixels[:]).reshape(-1, 4); cover = float((a[:, 3] > 0.5).mean())
    log('baked', p, 'texel coverage', round(cover, 3)); return p, cover

# ---------- apply ----------
def apply(rig_blend, cand_json, out, bake=False):
    import wrap, face as F
    spec = json.load(open(cand_json)); base_dir = os.path.dirname(os.path.abspath(cand_json))
    artkit.open_blend(rig_blend); ch = Character(); before = snapshot(ch)
    cand = import_candidate(os.path.join(base_dir, spec['path']), spec.get('rotate_z', 0.0))
    if 'landmarks3d' in spec: tl = {k: np.array(v) for k, v in spec['landmarks3d'].items()}
    else:
        cam = spec.get('camera') or json.load(open(os.path.join(base_dir, spec['camera_file'])))
        tl = landmarks3d(cand, cam, spec['landmarks2d'])
    dg = bpy.context.evaluated_depsgraph_get(); me = cand.evaluated_get(dg).to_mesh()
    bm = bmesh.new(); bm.from_mesh(me); bm.transform(cand.matrix_world); bmesh.ops.triangulate(bm, faces=bm.faces[:])
    tverts = np.array([v.co[:] for v in bm.verts]); tbvh = BVHTree.FromBMesh(bm); bm.free(); cand.evaluated_get(dg).to_mesh_clear()
    tlm = wrap.target_landmarks(tverts, tl['eyeL'], tl['eyeR'], tl['mouthL'], tl['mouthR'], tl['upper'], tl['lower'],
                                tl.get('earL'), tl.get('earR'), tl.get('nose'), tl.get('chin'))
    # eye sockets: generated heads usually have eyes painted on a closed surface; keep the rig's own lids and eyeballs
    me2b = ch.body.matrix_world.inverted() @ ch.eyes.matrix_world   # eyes in body object space, like the body's own co
    E = np.array([me2b @ v.co for v in ch.eyes.data.vertices]); co = np.array([v.co[:] for v in ch.body.data.vertices])
    hold = set()
    for side in (1, -1):
        e = E[E[:, 0] * side > 0]; c = e.mean(0); r = np.linalg.norm(e - c, axis=1).max()
        hold |= set(np.where(np.linalg.norm(co - c, axis=1) < r * float(spec.get('eye_hold', 1.6)))[0].tolist())
    if spec.get('hold_mouth', True): hold |= set(ch.material_verts('lips'))
    H = F.landmarks(ch); neck_z = H[('eye', 1)].z - 0.135
    sel = np.where(co[:, 2] > neck_z + 0.06)[0]
    fe = wrap.wrap_head(ch, tverts, tbvh, tlm, strength=spec.get('strength', 1.0), project=spec.get('project', 0.85),
                        relax_iters=spec.get('relax', 4), hold=hold, eye_scale=False)
    after = snapshot(ch); report = {'invariants': compare(before, after)}
    # error measured in the target's space after the same similarity the wrap used
    mlm = wrap.mh_landmarks(ch)
    report['surface_distance_after'] = surface_error_scaled(ch, tlm, mlm, tbvh, [i for i in sel if i not in hold])
    report['held_vertices'] = len(hold)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out, 'transferred.blend'))
    if bake:   # put the candidate where the wrap put it: candidate space -> rig body object space -> world
        from mathutils import Matrix
        me_ = (np.asarray(mlm['eyeL']) + np.asarray(mlm['eyeR'])) / 2; te = (np.asarray(tlm['eyeL']) + np.asarray(tlm['eyeR'])) / 2
        s_ = np.linalg.norm(np.asarray(mlm['chin']) - me_) / max(np.linalg.norm(np.asarray(tlm['chin']) - te), 1e-6)
        cand.matrix_world = ch.body.matrix_world @ Matrix.Translation(Vector(me_)) @ Matrix.Scale(s_, 4) @ Matrix.Translation(Vector(-te))
        bpy.context.view_layer.update()
        p, cov = bake_colour(ch, cand, out, size=spec.get('bake_size', 2048)); report['bake'] = {'path': os.path.basename(p), 'coverage': cov}
    json.dump({k: v for k, v in report.items()}, open(os.path.join(out, 'transfer-report.json'), 'w'), indent=1, default=lambda x: x if not isinstance(x, np.generic) else x.item())
    log('invariants ok:', report['invariants']['ok'], '| surface distance', report['surface_distance_after'])
    return ch, report

def surface_error_scaled(ch, tlm, mlm, tbvh, sel):
    """Distance from the rig's head vertices to the candidate surface, in rig metres (candidate scaled by the wrap's
    eye-midpoint->chin similarity)."""
    me = (np.asarray(mlm['eyeL']) + np.asarray(mlm['eyeR'])) / 2; te = (np.asarray(tlm['eyeL']) + np.asarray(tlm['eyeR'])) / 2
    s = np.linalg.norm(np.asarray(mlm['chin']) - me) / max(np.linalg.norm(np.asarray(tlm['chin']) - te), 1e-6)
    co = np.array([ch.body.data.vertices[i].co[:] for i in sel])
    d = np.array([tbvh.find_nearest(Vector((p - me) / s + te))[3] * s for p in co])
    return {'mean_mm': round(float(d.mean()) * 1000, 2), 'p95_mm': round(float(np.percentile(d, 95)) * 1000, 2), 'verts': len(sel)}

if __name__ == '__main__':
    a = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else sys.argv[1:]
    rz = float(a[a.index('--rotate-z') + 1]) if '--rotate-z' in a else 0.0
    if a[0] == 'prepare': os.makedirs(a[2], exist_ok=True); prepare(a[1], a[2], rz)
    elif a[0] == 'apply': os.makedirs(a[3], exist_ok=True); apply(a[1], a[2], a[3], bake='--bake' in a)
    else: raise SystemExit(__doc__)
