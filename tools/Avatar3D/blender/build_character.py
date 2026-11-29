"""Builds a rigged, expressive 3D companion from free CC0 parts and writes a VRM 1.0 file + preview renders.
Parts: MakeHuman/MPFB2 base mesh, modelling targets, standard 'game_engine' rig (CC0); asset packs (CC0):
makehuman_system_assets (eyes, eyebrows, eyelashes, hair, clothes), skins01, faceunits01 (ARKit), visemes01.
Hair colour, materials, headphones and the VRM conversion are done by this script.
Usage (Blender 5 as a Python module, MPFB enabled):  python build_character.py -- <character.json> <outdir>"""
import bpy, bmesh, sys, os, json, math, importlib, addon_utils, glob
from mathutils import Vector, kdtree

spec_path, outdir = sys.argv[-2], sys.argv[-1]
spec = json.load(open(spec_path)); os.makedirs(outdir, exist_ok=True)
addon_utils.enable('bl_ext.user_default.mpfb', default_set=True)
M = 'bl_ext.user_default.mpfb'
imp = lambda m, k: getattr(importlib.import_module(M + m), k)
HS = imp('.services.humanservice', 'HumanService'); TS = imp('.services.targetservice', 'TargetService')
HOP = imp('.entities.objectproperties', 'HumanObjectProperties'); LS = imp('.services.locationservice', 'LocationService')
FS = imp('.services.faceservice', 'FaceService'); AS = imp('.services.assetservice', 'AssetService')
log = lambda *a: print('[build]', *a, flush=True)
for o in list(bpy.data.objects): bpy.data.objects.remove(o)

def find(subdir, pattern, ext='mhclo'):
    roots = AS.get_asset_roots(subdir)
    hits = sorted(p for r in roots for p in glob.glob(os.path.join(r, '**', f'*.{ext}'), recursive=True))
    sel = [p for p in hits if pattern.lower() in os.path.basename(p).lower()]
    log(subdir, 'available:', [os.path.basename(p) for p in hits][:60])
    if not sel: raise SystemExit(f'no {subdir} asset matching {pattern}')
    log(subdir, 'chosen:', sel[0]); return sel[0]

# ---------- body ----------
h = HS.create_human()
for k, v in spec['macros'].items(): HOP.set_value(k, v, entity_reference=h)
TS.reapply_macro_details(h)
T = LS.get_mpfb_data('targets')
for rel, w in spec.get('targets', {}).items():
    p = os.path.join(T, rel)
    if os.path.exists(p): TS.load_target(h, p, weight=w)
    else: log('missing target', rel)
# bake the modelling into the basis so the face shapes are relative to the final face
bpy.context.view_layer.objects.active = h
if h.data.shape_keys:
    h.shape_key_add(name='bake', from_mix=True)
    keys = h.data.shape_keys.key_blocks
    for i, v in enumerate(h.data.vertices): v.co = keys['bake'].data[i].co
    for kb in list(keys): h.shape_key_remove(kb)

# remember each vertex's MakeHuman index, so MPFB's CC0 targets can still be applied after masking (artistic tools)
idx = h.data.attributes.new('mh_index', 'INT', 'POINT'); idx.data.foreach_set('value', list(range(len(h.data.vertices))))

# ---------- rig (before the proxies, so MPFB weights hair, clothes, eyes and teeth to it) ----------
rig = HS.add_builtin_rig(h, 'game_engine')
log('rig bones', len(rig.data.bones))

# ---------- skin, proxies ----------
HS.set_character_skin(find('skins', spec['skin'], 'mhmat'), h)
parts = {}
for kind, subdir, asset_type in [('eyes', 'eyes', 'Eyes'), ('eyebrows', 'eyebrows', 'Eyebrows'), ('eyelashes', 'eyelashes', 'Eyelashes'), ('hair', 'hair', 'Hair'), ('teeth', 'teeth', 'Teeth')] + [(f'clothes{i}', 'clothes', 'Clothes') for i in range(len(spec.get('clothes', [])))]:
    pattern = spec['clothes'][int(kind[7:])] if kind.startswith('clothes') else spec.get(kind)
    if not pattern: log('none', kind); continue
    try:
        parts[kind] = HS.add_mhclo_asset(find(subdir, pattern), h, asset_type=asset_type, subdiv_levels=0)
        log('added', kind, 'verts', len(parts[kind].data.vertices), 'faces', len(parts[kind].data.polygons), 'slots', len(parts[kind].material_slots))
    except SystemExit as e: log('skip', kind, e)
for kind, o in parts.items():
    log('rigged', kind, o.name, 'parent', o.parent.name if o.parent else None, 'groups', len(o.vertex_groups), 'verts', len(o.data.vertices),
        'mods', [(m.type, getattr(m, 'vertex_group', ''), getattr(m, 'invert_vertex_group', None), getattr(m, 'object', None) and m.object.name) for m in o.modifiers],
        'hide_render', o.hide_render, 'bbox', [tuple(round(c, 2) for c in (o.matrix_world @ Vector(b))) for b in (o.bound_box[0], o.bound_box[6])])
    # keep only groups that are rig bones, then normalise and limit to 4 influences (glTF skinning)
    bones = set(rig.data.bones.keys())
    for g in list(o.vertex_groups):
        if g.name not in bones: o.vertex_groups.remove(g)
    bpy.ops.object.select_all(action='DESELECT'); o.select_set(True); bpy.context.view_layer.objects.active = o
    if o.vertex_groups:
        bpy.ops.object.vertex_group_limit_total(group_select_mode='ALL', limit=4)
        bpy.ops.object.vertex_group_normalize_all(group_select_mode='ALL', lock_active=False)
    bpy.context.view_layer.update()
    ev = o.evaluated_get(bpy.context.evaluated_depsgraph_get()).to_mesh()
    zs = [(o.matrix_world @ v.co).z for v in ev.vertices]
    log('normalised', kind, 'groups', len(o.vertex_groups), 'deformed z range', round(min(zs), 2), round(max(zs), 2))
    o.evaluated_get(bpy.context.evaluated_depsgraph_get()).to_mesh_clear()
    # a proxy's own mask hides what another proxy covers: an empty or unknown group would hide the whole proxy
    for m in list(o.modifiers):
        if m.type == 'MASK':
            g = o.vertex_groups.get(m.vertex_group)
            n = sum(1 for v in o.data.vertices for e in v.groups if g and e.group == g.index)
            log('proxy mask', kind, m.vertex_group, 'members', n, 'inverted', m.invert_vertex_group)
            if n == 0 or not m.invert_vertex_group: o.modifiers.remove(m)

# ---------- face: ARKit face units + visemes (CC0 packs) ----------
FS.load_targets(h, load_microsoft_visemes=False, load_meta_visemes=True, load_arkit_faceunits=True)
keys = h.data.shape_keys.key_blocks
log('face shapes', len(keys), [k.name for k in keys][:12])
# eyebrows/eyelashes don't carry the face shapes: copy each nearby body vertex's motion onto them
body_kd = kdtree.KDTree(len(h.data.vertices))
for v in h.data.vertices: body_kd.insert(v.co, v.index)
body_kd.balance()
for kind in ('eyebrows', 'eyelashes', 'eyes', 'teeth'):
    o = parts.get(kind)
    if not o or o.type != 'MESH': continue
    if not o.data.shape_keys: o.shape_key_add(name='Basis', from_mix=False)
    near = []
    for v in o.data.vertices:
        w = h.matrix_world.inverted() @ (o.matrix_world @ v.co)
        near.append(body_kd.find_n(w, 3))
    for kb in keys[1:]:
        if kind == 'eyes' and not kb.name.startswith('eyeLook'): continue
        sk = o.shape_key_add(name=kb.name, from_mix=False)
        for i, n in enumerate(near):
            ws = [1 / max(d, 1e-4) for _, _, d in n]; tot = sum(ws)
            delta = sum(((kb.data[idx].co - keys[0].data[idx].co) * (w / tot) for (_, idx, _), w in zip(n, ws)), Vector())
            sk.data[i].co = o.data.vertices[i].co + delta

# ---------- materials: plain, exportable PBR (base colour + alpha), Nova's hair colour ----------
def simple_material(o, tint=None, rough=0.55, alpha=False):
    for slot in o.material_slots:
        m = slot.material
        if not m or not m.use_nodes: continue
        def all_images(tree, depth=0):
            out = []
            for n in tree.nodes:
                if n.type == 'TEX_IMAGE' and n.image: out.append(n.image)
                elif n.type == 'GROUP' and n.node_tree and depth < 4: out += all_images(n.node_tree, depth + 1)
            return out
        imgs = all_images(m.node_tree)
        bad = ('normal', 'bump', '_ao', 'ambient', 'rough', 'spec', 'metal', 'displace', 'sss', 'opacity', 'mask', 'trans')
        img = next((i for i in imgs if 'diffuse' in i.name.lower() or 'albedo' in i.name.lower() or 'color' in i.name.lower()), None) \
            or next((i for i in imgs if not any(b in i.name.lower() for b in bad)), None)
        log('material', m.name, 'images', [i.name for i in imgs], '->', img.name if img else None)
        nm = bpy.data.materials.new(m.name + '_x'); nm.use_nodes = True
        b = nm.node_tree.nodes['Principled BSDF']; b.inputs['Roughness'].default_value = rough
        if img:
            t = nm.node_tree.nodes.new('ShaderNodeTexImage'); t.image = img
            if tint:
                mix = nm.node_tree.nodes.new('ShaderNodeMix'); mix.data_type = 'RGBA'; mix.blend_type = 'MULTIPLY'; mix.inputs['Factor'].default_value = 1
                nm.node_tree.links.new(t.outputs['Color'], mix.inputs['A']); mix.inputs['B'].default_value = (*tint, 1)
                nm.node_tree.links.new(mix.outputs['Result'], b.inputs['Base Color'])
            else: nm.node_tree.links.new(t.outputs['Color'], b.inputs['Base Color'])
            if alpha: nm.node_tree.links.new(t.outputs['Alpha'], b.inputs['Alpha'])
        elif tint: b.inputs['Base Color'].default_value = (*tint, 1)
        else: b.inputs['Base Color'].default_value = (*spec.get('skinTone', [0.93, 0.76, 0.68]), 1)
        slot.material = nm
simple_material(h, rough=0.5)
for kind, o in parts.items():
    if kind == 'hair':
        simple_material(o, tint=tuple(spec.get('hairTint', [1, 1, 1])), rough=0.35, alpha=True)
        for slot in o.material_slots: slot.material.name = 'hair_' + slot.material.name   # to_vrm makes 'hair' materials alpha-tested
        for slot in o.material_slots:
            for n in slot.material.node_tree.nodes:
                if n.type == 'TEX_IMAGE' and n.image:
                    import numpy as _np; _px = _np.empty(len(n.image.pixels), dtype=_np.float32); n.image.pixels.foreach_get(_px); a = _px[3::4]
                    log('hair texture', n.image.name, tuple(n.image.size), 'transparent share', round(float((a < 0.5).mean()) if len(a) else 0.0, 3))
    elif kind in ('eyebrows', 'eyelashes'): simple_material(o, tint=tuple(spec.get('browTint', [1, 1, 1])), alpha=True)
    elif kind == 'eyes':
        simple_material(o, tint=tuple(spec.get('eyeTint', [1, 1, 1])), rough=0.1)
        # optional iris texture from the CC0 eye materials (e.g. 'purple', 'lightblue')
        pngs = sorted(p for r in AS.get_asset_roots('eyes') for p in glob.glob(os.path.join(r, '**', '*.png'), recursive=True))
        log('eye textures', sorted({os.path.basename(p) for p in pngs})[:40])
        want = spec.get('eyeTexture')
        pick = next((p for p in pngs if want and want.lower() in os.path.basename(p).lower() and 'normal' not in p.lower()), None)
        if pick:
            img = bpy.data.images.load(pick)
            for slot in o.material_slots:
                for n in slot.material.node_tree.nodes:
                    if n.type == 'TEX_IMAGE': n.image = img
            log('eye texture', pick)
    else:
        original = [sl.material for sl in o.material_slots]
        simple_material(o, tint=tuple(spec.get('clothTint', [1, 1, 1])) if kind.startswith('clothes') else None)
        if kind.startswith('clothes') and spec.get('clothFlat'):
            # a solid colour (no printed pattern) shaded by the asset's own ambient-occlusion map, so folds stay readable
            for sl, m0 in zip(o.material_slots, original):
                imgs = [n.image for n in m0.node_tree.nodes if n.type == 'TEX_IMAGE' and n.image] if m0 and m0.node_tree else []
                ao = next((i for i in imgs if '_ao' in i.name.lower() or 'ambient' in i.name.lower()), None)
                tree = sl.material.node_tree
                for n in [n for n in tree.nodes if n.type in ('TEX_IMAGE', 'MIX')]: tree.nodes.remove(n)
                b = tree.nodes['Principled BSDF']; col = (*spec['clothFlat'], 1)
                if ao:
                    t = tree.nodes.new('ShaderNodeTexImage'); t.image = ao
                    mix = tree.nodes.new('ShaderNodeMix'); mix.data_type = 'RGBA'; mix.blend_type = 'MULTIPLY'; mix.inputs['Factor'].default_value = 1
                    tree.links.new(t.outputs['Color'], mix.inputs['A']); mix.inputs['B'].default_value = col
                    tree.links.new(mix.outputs['Result'], b.inputs['Base Color'])
                else: b.inputs['Base Color'].default_value = col
                log('flat cloth', sl.material.name, 'ao', ao.name if ao else None)

# remove body parts hidden under clothes (MPFB hides them with a mask modifier)
for mod in list(h.modifiers):
    if mod.type == 'MASK' and mod.vertex_group:
        # only the body may be in edit mode: Blender edits every selected mesh at once
        bpy.ops.object.select_all(action='DESELECT'); h.select_set(True); bpy.context.view_layer.objects.active = h
        bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='DESELECT')
        bpy.ops.object.vertex_group_set_active(group=mod.vertex_group); bpy.ops.object.vertex_group_select()
        # MASK keeps the group's vertices (or hides them when inverted): delete what the mask hides
        if not mod.invert_vertex_group: bpy.ops.mesh.select_all(action='INVERT')
        bpy.ops.mesh.delete(type='VERT'); bpy.ops.object.mode_set(mode='OBJECT')
        log('applied mask', mod.name, mod.vertex_group, 'inverted' if mod.invert_vertex_group else 'keep', 'verts left', len(h.data.vertices))
        h.modifiers.remove(mod)
for o in [h, *parts.values()]:
    for mod in list(o.modifiers):
        if mod.type == 'SUBSURF': o.modifiers.remove(mod)

# ---------- preview renders (Cycles) ----------
head_bone = rig.pose.bones.get('head')
top = (rig.matrix_world @ head_bone.head).z + 0.17 if head_bone else max((h.matrix_world @ v.co).z for v in h.data.vertices)
log('head top', top)
def render(name, yaw=0.0, expr=None):
    for kb in keys[1:]: kb.value = 0
    for o in parts.values():
        if o.type == 'MESH' and o.data.shape_keys:
            for kb in o.data.shape_keys.key_blocks[1:]: kb.value = 0
    for k, w in (expr or {}).items():
        if k in keys: keys[k].value = w
        for o in parts.values():
            if o.type == 'MESH' and o.data.shape_keys and k in o.data.shape_keys.key_blocks: o.data.shape_keys.key_blocks[k].value = w
    cam = bpy.data.objects.get('cam')
    if not cam:
        c = bpy.data.cameras.new('cam'); c.lens = 75; cam = bpy.data.objects.new('cam', c); bpy.context.scene.collection.objects.link(cam); bpy.context.scene.camera = cam
        for n, loc, e, col, size in [('key', (-0.9, -1.2, top + 0.5), 140, (1, 0.95, 0.92), 1.0), ('rim', (0.8, 0.9, top + 0.3), 260, (0.62, 0.48, 1.0), 0.6), ('fill', (1.2, -0.8, top - 0.3), 45, (0.85, 0.85, 1), 1.5)]:
            l = bpy.data.lights.new(n, 'AREA'); l.energy = e; l.color = col; l.size = size
            lo = bpy.data.objects.new(n, l); lo.location = loc; bpy.context.scene.collection.objects.link(lo)
            lo.rotation_euler = (Vector((0, 0, top - 0.25)) - lo.location).to_track_quat('-Z', 'Y').to_euler()
    a = math.radians(yaw); cam.location = (math.sin(a) * 1.2, -math.cos(a) * 1.2, top - 0.18)
    cam.rotation_euler = (Vector((0, 0, top - 0.24)) - cam.location).to_track_quat('-Z', 'Y').to_euler()
    s = bpy.context.scene; s.render.engine = 'CYCLES'; s.cycles.samples = 48; s.render.resolution_x = 480; s.render.resolution_y = 600
    s.render.film_transparent = True; s.view_settings.view_transform = 'AgX'
    s.render.filepath = os.path.join(outdir, f'{name}.png'); bpy.ops.render.render(write_still=True)
render('front'); render('three-quarter', 35); render('side', 90)
render('smile', 0, {'mouthSmileLeft': 0.8, 'mouthSmileRight': 0.8, 'cheekSquintLeft': 0.4, 'cheekSquintRight': 0.4})
render('talk-aa', 0, {'jawOpen': 0.45, 'viseme_aa': 0.8}); render('blink', 0, {'eyeBlinkLeft': 1, 'eyeBlinkRight': 1})
for kb in keys[1:]: kb.value = 0

# ---------- export glTF (skin + morphs) ----------
for kind, o in parts.items(): log('before export', kind, 'verts', len(o.data.vertices), 'faces', len(o.data.polygons), 'slots', [sl.material.name if sl.material else None for sl in o.material_slots])
bpy.ops.object.select_all(action='DESELECT')
for o in [rig, h, *parts.values()]: o.select_set(True)
glb = os.path.join(outdir, 'character.glb')
bpy.ops.export_scene.gltf(filepath=glb, export_format='GLB', use_selection=True, export_skins=True, export_morph=True, export_morph_normal=True,
                          export_apply=False, export_yup=True, export_image_format='AUTO', export_animations=False)
log('exported', glb, os.path.getsize(glb))
if spec.get('saveBlend'):
    # the rigged CC0 base for local artistic work (my own scripts); packed and compressed
    bpy.ops.file.pack_all()
    blend = os.path.join(outdir, 'base.blend')
    bpy.ops.wm.save_as_mainfile(filepath=blend, compress=True, copy=True)
    log('saved', blend, os.path.getsize(blend))
