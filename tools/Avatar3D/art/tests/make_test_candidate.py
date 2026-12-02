"""Synthetic "external head" fixture for transfer.py (engineering test, not art).

    python make_test_candidate.py -- <rig.blend> <outdir>

From the rig: apply a clearly different face (MPFB CC0 targets), cut the head, close the eye holes, triangulate +
decimate (new topology, like a generated mesh), new UVs + a generated colour grid texture, arbitrary scale/offset, export GLB.
Writes <outdir>/test_candidate.glb and <outdir>/test_candidate.json (ground-truth landmarks in import space).
"""
import sys, os, json, faulthandler
faulthandler.enable()
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import bpy, bmesh, numpy as np
from mathutils import Vector, Matrix
import artkit, wrap
from artkit import Character, FaceEdit, log

DIFFERENT_FACE = {"chin/chin-prominent-incr.target.gz": 1.0, "nose/nose-scale-vert-incr.target.gz": 0.8,
                  "cheek/l-cheek-bones-incr.target.gz": 1.0, "cheek/r-cheek-bones-incr.target.gz": 1.0,
                  "mouth/mouth-scale-horiz-incr.target.gz": 0.7, "head/head-oval.target.gz": 0.8}
SCALE, OFFSET = 0.55, Vector((0.12, -0.2, -0.35))

a = sys.argv[sys.argv.index('--') + 1:]; rig, out = a[0], a[1]; os.makedirs(out, exist_ok=True)
artkit.open_blend(rig); ch = Character()
fe = FaceEdit(ch)
for rel, w in DIFFERENT_FACE.items():
    try: fe.apply_target(rel, w)
    except FileNotFoundError: log('skip missing target', rel)
fe.commit()
lm = wrap.mh_landmarks(ch)
mw = ch.body.matrix_world.copy()   # landmarks are in body object space; the mesh is exported in world space
# head-only surface (skin + eyeballs joined so the eyes are a closed, painted-over surface)
dg = bpy.context.evaluated_depsgraph_get()
def mesh_copy(o):
    ev = o.evaluated_get(dg); me = bpy.data.meshes.new_from_object(ev); me.transform(o.matrix_world)
    return me
bm = bmesh.new(); bm.from_mesh(mesh_copy(ch.body)); bm.from_mesh(mesh_copy(ch.eyes))
eye_z = (lm['eyeL'][2] + lm['eyeR'][2]) / 2
bmesh.ops.delete(bm, geom=[v for v in bm.verts if v.co.z < eye_z - 0.20], context='VERTS')
me = bpy.data.meshes.new('cand'); bm.to_mesh(me); bm.free()
o = bpy.data.objects.new('test_candidate', me); bpy.context.scene.collection.objects.link(o)
# new topology: triangulate + collapse-decimate (a voxel remesh drops the open skull top, so it is not used)
r = o.modifiers.new('t', 'TRIANGULATE'); r = o.modifiers.new('r', 'DECIMATE'); r.ratio = 0.45
bpy.context.view_layer.objects.active = o; bpy.ops.object.modifier_apply(modifier='t'); bpy.ops.object.modifier_apply(modifier='r')
bpy.ops.object.select_all(action='DESELECT'); o.select_set(True)
bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT'); bpy.ops.uv.smart_project(); bpy.ops.object.mode_set(mode='OBJECT')
img = bpy.data.images.new('grid', 512, 512); img.generated_type = 'COLOR_GRID'
img.filepath_raw = os.path.join(out, 'grid.png'); img.file_format = 'PNG'; img.save()
m = bpy.data.materials.new('cand'); m.use_nodes = True; t = m.node_tree.nodes.new('ShaderNodeTexImage'); t.image = img
m.node_tree.links.new(t.outputs['Color'], m.node_tree.nodes['Principled BSDF'].inputs['Base Color']); me.materials.append(m)
T = Matrix.Translation(OFFSET) @ Matrix.Scale(SCALE, 4); o.data.transform(T)
for x in [x for x in bpy.data.objects if x is not o]: bpy.data.objects.remove(x)
bpy.ops.object.select_all(action='DESELECT'); o.select_set(True)
bpy.ops.export_scene.gltf(filepath=os.path.join(out, 'test_candidate.glb'), use_selection=True, export_yup=True)
lm3 = {k: list(T @ (mw @ Vector(lm[k]))) for k in ('eyeL', 'eyeR', 'mouthL', 'mouthR', 'upper', 'lower', 'nose', 'chin', 'earL', 'earR')}
json.dump({'_doc': 'synthetic fixture: ground-truth landmarks (Blender space after GLB import)', 'path': 'test_candidate.glb',
           'landmarks3d': lm3, 'bake_size': 1024}, open(os.path.join(out, 'test_candidate.json'), 'w'), indent=1)
log('fixture verts', len(me.vertices), 'faces', len(me.polygons))
