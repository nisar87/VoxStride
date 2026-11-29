"""Builds Nova from the rigged CC0 base with VoxStride's own art kit, and renders the fixed look-dev shots.

    python nova_build.py -- <base.blend> <outdir> [tag] [shots...]

Stages: face (nova/face.json) -> eyes + skin -> outfit -> hair (collides with the jacket) -> headphones + pendant.
Writes <outdir>/nova.blend and <outdir>/r/<tag>-<shot>.png.
"""
import sys, os, time, json, faulthandler
faulthandler.enable()
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import bpy
import artkit, face, materials, outfit, hair, accessories, lookdev
from artkit import log

def build(base, out, look=None, candidate=None):
    look = look or json.load(open(os.path.join(os.path.dirname(__file__), 'nova', 'look.json'))) if os.path.exists(os.path.join(os.path.dirname(__file__), 'nova', 'look.json')) else {}
    t0 = time.time(); artkit.open_blend(base); ch = artkit.Character()
    here = os.path.join(os.path.dirname(__file__), 'nova')
    cand = json.load(open(candidate)) if candidate else {}
    if 'wrap' in cand:
        import wrap
        w = cand['wrap']
        o, tv, tb = wrap.load_target(w['path'], w['object'], set(w['skin']) if w.get('skin') is not None else None)
        if 'landmarks' in w: lm = w['landmarks']; eL, eR, cL, cR, up, lo = (lm[k] for k in ('eyeL', 'eyeR', 'mouthL', 'mouthR', 'upper', 'lower'))
        else: eL, eR, cL, cR, up, lo = wrap.landmarks_from_materials(o, set(w['eyes']), set(w['mouth']), set(w['skin']))
        tl = wrap.target_landmarks(tv, eL, eR, cL, cR, up, lo)
        wrap.wrap_head(ch, tv, tb, tl, strength=w.get('strength', 1.0))
        bpy.data.objects.remove(o)
    face.run(ch, os.path.join(here, cand.get('face', 'face.json')))
    materials.eyes(ch, out); materials.skin(ch, look)
    for o in (ch.body, ch.teeth):
        m = o.modifiers.new('subd', 'SUBSURF'); m.levels = 1; m.render_levels = 2
    clothes = outfit.run(ch, look)
    # save + reload between stages: Blender's dependency graph can hold stale data from the temporary
    # curve conversions, which crashed the next evaluation (observed twice); a reload gives a clean state
    stage = os.path.join(out, 'stage-outfit.blend'); bpy.ops.wm.save_as_mainfile(filepath=stage)
    artkit.open_blend(stage); ch = artkit.Character()
    hs = look.get('hair', {})
    builder = hair.build_clumps if hs.get('technique', 'clumps') == 'clumps' else hair.build
    h = builder(ch, out, hs, extra=[bpy.data.objects['Human.nova_jacket']])
    stage = os.path.join(out, 'stage-hair.blend'); bpy.ops.wm.save_as_mainfile(filepath=stage)
    artkit.open_blend(stage); ch = artkit.Character(); h = bpy.data.objects['Human.nova_hair']
    accessories.headphones(ch, h, look); accessories.pendant(ch)
    log('built in', round(time.time() - t0, 1), 's')
    return ch

if __name__ == '__main__':
    a = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else sys.argv[1:]
    base, out = a[0], a[1]; tag = a[2] if len(a) > 2 else 'nova'
    shots = a[3:] or ['face-front', 'face-34', 'face-side', 'bust-front', 'bust-34', 'back-34', 'body-front', 'body-34']
    os.makedirs(out, exist_ok=True)
    ch = build(base, out, candidate=os.environ.get('CANDIDATE'))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out, 'nova.blend'))
    lookdev.render_shots(ch.rig, os.path.join(out, 'r'), shots, prefix=f'{tag}-', samples=int(os.environ.get('SAMPLES', 16)), res=(360, 450))
