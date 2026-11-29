"""CI helper: open Blender Studio's Human Base Meshes bundle (CC0) and keep the female base meshes (+ eyes)
in a compact .blend for the art kit. Lists every object so the choice is documented."""
import bpy, sys, os
src, out = sys.argv[sys.argv.index('--') + 1:][:2]
bpy.ops.wm.open_mainfile(filepath=src, load_ui=False, use_scripts=False)
for o in bpy.data.objects:
    if o.type == 'MESH':
        print('OBJ', o.name, 'verts', len(o.data.vertices), 'dims', tuple(round(x, 3) for x in o.dimensions), 'mods', [m.type for m in o.modifiers],
              'keys', len(o.data.shape_keys.key_blocks) if o.data.shape_keys else 0, 'asset', o.asset_data is not None, flush=True)
for c in bpy.data.collections: print('COL', c.name, [o.name for o in c.objects][:12])
keep = {o for o in bpy.data.objects if o.type == 'MESH' and any(k in o.name.lower() for k in ('female', 'woman', 'eye', 'head'))}
for o in list(bpy.data.objects):
    if o not in keep: bpy.data.objects.remove(o)
bpy.ops.outliner.orphans_purge(do_recursive=True)
bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
print('KEPT', [o.name for o in keep], os.path.getsize(out))
