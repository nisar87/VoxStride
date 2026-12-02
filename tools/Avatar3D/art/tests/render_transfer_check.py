"""Evidence for transfer.py: the transferred rig with the baked colour, neutral and animated through its own shape
keys and head bone (proves deformation still works), plus the candidate itself from the same cameras.

    python render_transfer_check.py -- <transferred.blend> <baked.png> <candidate.glb> <outdir>
"""
import sys, os, math
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import bpy, artkit, lookdev, transfer
from artkit import Character
a = sys.argv[sys.argv.index('--') + 1:]; blend, baked, cand, out = a; os.makedirs(out, exist_ok=True)
S = int(os.environ.get('SAMPLES', 8))
artkit.open_blend(blend); ch = Character()
img = bpy.data.images.load(baked)
m = bpy.data.materials.new('baked'); m.use_nodes = True; t = m.node_tree.nodes.new('ShaderNodeTexImage'); t.image = img
m.node_tree.links.new(t.outputs['Color'], m.node_tree.nodes['Principled BSDF'].inputs['Base Color'])
for i in range(len(ch.body.data.materials)): ch.body.data.materials[i] = m
lookdev.render_shots(ch.rig, out, ['face-front', 'face-34', 'face-side'], prefix='rig-neutral-', samples=S, res=(320, 400))
kb = ch.body.data.shape_keys.key_blocks
for k, w in (('jawOpen', 0.55), ('mouthSmileLeft', 0.8), ('mouthSmileRight', 0.8), ('eyeBlinkLeft', 1.0)): kb[k].value = w
hb = ch.rig.pose.bones['head']; hb.rotation_mode = 'XYZ'; hb.rotation_euler = (0, 0, math.radians(-18))
lookdev.render_shots(ch.rig, out, ['face-front', 'face-34'], prefix='rig-animated-', samples=S, res=(320, 400))
# the candidate on its own, framed by the rig's cameras after the same placement the bake used is not needed: front only
bpy.ops.wm.read_factory_settings(use_empty=True)
o = transfer.import_candidate(cand); cam = transfer.front_camera(o, 400)
s = bpy.context.scene; s.render.engine = 'CYCLES'; s.cycles.samples = S; s.cycles.device = 'CPU'; s.render.film_transparent = True
w = bpy.data.worlds.new('w'); s.world = w; w.use_nodes = True
s.render.filepath = os.path.join(out, 'candidate-front.png'); bpy.ops.render.render(write_still=True)
