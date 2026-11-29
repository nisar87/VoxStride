"""Exports the art-kit Nova for VoxStride's runtime: bake procedural skin to a texture, drop hidden geometry,
apply garment modifiers, write glTF (skin + morphs) for tools/Avatar3D/blender/to_vrm.py.

    python nova_export.py -- <nova.blend> <out.glb>
"""
import sys, os, faulthandler
faulthandler.enable()
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import bpy, bmesh
import artkit
from artkit import log

def bake_skin(ch, path, size=2048):
    s = bpy.context.scene; s.render.engine = 'CYCLES'; s.cycles.samples = 4; s.cycles.device = 'CPU'
    m = bpy.data.materials['nova_skin']; nt = m.node_tree
    img = bpy.data.images.new('nova_skin_baked', size, size); img.colorspace_settings.name = 'sRGB'
    tn = nt.nodes.new('ShaderNodeTexImage'); tn.image = img
    for n in nt.nodes: n.select = False
    tn.select = True; nt.nodes.active = tn
    for o in bpy.data.objects: o.select_set(False)
    ch.body.select_set(True); bpy.context.view_layer.objects.active = ch.body
    for md in ch.body.modifiers: md.show_render = md.type != 'SUBSURF'
    bpy.ops.object.bake(type='DIFFUSE', pass_filter={'COLOR'}, margin=8, use_clear=True)
    img.filepath_raw = path; img.file_format = 'PNG'; img.save()
    # material for export: baked texture -> base colour
    b = nt.nodes['Principled BSDF']
    for l in list(nt.links):
        if l.to_socket == b.inputs['Base Color'] or l.to_socket == b.inputs['Normal']: nt.links.remove(l)
    nt.links.new(tn.outputs['Color'], b.inputs['Base Color'])
    log('skin baked', path)

def drop_faces(o, pred):
    bm = bmesh.new(); bm.from_mesh(o.data); bm.faces.ensure_lookup_table()
    gone = [f for f in bm.faces if pred(f)]
    bmesh.ops.delete(bm, geom=gone, context='FACES')
    # keep shape keys: bmesh carries them (shape layers)
    bm.to_mesh(o.data); bm.free(); o.data.update(); return len(gone)

def apply_mods(o):
    bpy.ops.object.select_all(action='DESELECT'); o.select_set(True); bpy.context.view_layer.objects.active = o
    for md in list(o.modifiers):
        if md.type in ('SUBSURF', 'SOLIDIFY'):
            if md.type == 'SUBSURF': md.levels = 1
            bpy.ops.object.modifier_apply(modifier=md.name)

def run(src, glb):
    artkit.open_blend(src); ch = artkit.Character(); out = os.path.dirname(glb)
    bake_skin(ch, os.path.join(out, 'nova_skin.png'))
    cov = ch.body.data.attributes.get('covered')
    if cov:
        vals = [False] * len(ch.body.data.polygons); cov.data.foreach_get('value', vals); hide = {i for i, v in enumerate(vals) if v}
        log('body faces under clothes dropped', drop_faces(ch.body, lambda f: f.index in hide))
    for md in list(ch.body.modifiers):
        if md.type == 'SUBSURF': ch.body.modifiers.remove(md)
    for md in list(ch.teeth.modifiers):
        if md.type == 'SUBSURF': ch.teeth.modifiers.remove(md)
    e = ch.eyes; ci = [i for i, m in enumerate(e.data.materials) if m and 'cornea' in m.name]
    if ci: log('cornea faces dropped', drop_faces(e, lambda f: f.material_index in ci)); e.data.materials.pop(index=ci[0])
    for o in bpy.data.objects:
        if o.type == 'MESH' and o.parent == ch.rig and o is not ch.body and not o.data.shape_keys: apply_mods(o)
    # hair: alpha straight from the atlas (to_vrm makes 'hair' materials alpha-tested at 0.5)
    hm = bpy.data.materials.get('nova_hair')
    if hm:
        nt = hm.node_tree; b = nt.nodes['Principled BSDF']; t = next(n for n in nt.nodes if n.type == 'TEX_IMAGE')
        for l in list(nt.links):
            if l.to_socket == b.inputs['Alpha']: nt.links.remove(l)
        nt.links.new(t.outputs['Alpha'], b.inputs['Alpha'])
    bpy.ops.object.select_all(action='DESELECT')
    objs = [ch.rig] + [o for o in bpy.data.objects if o.type == 'MESH' and o.parent == ch.rig]
    for o in objs: o.select_set(True)
    bpy.ops.export_scene.gltf(filepath=glb, export_format='GLB', use_selection=True, export_skins=True, export_morph=True,
                              export_morph_normal=False, export_apply=False, export_yup=True, export_image_format='AUTO', export_animations=False)
    tris = sum(sum(len(p.vertices) - 2 for p in o.data.polygons) for o in objs if o.type == 'MESH')
    log('exported', glb, os.path.getsize(glb), 'bytes,', tris, 'triangles,', len(objs) - 1, 'meshes')

if __name__ == '__main__':
    a = sys.argv[sys.argv.index('--') + 1:]
    run(a[0], a[1])
