"""Face stage: Nova's face from MPFB CC0 targets plus sculpt moves, keeping every face shape and proxy in step."""
import json, os
from mathutils import Vector
from artkit import Character, FaceEdit, log
import bpy

def eye_centres(ch):
    e = ch.eyes; m = ch.body.matrix_world.inverted() @ e.matrix_world
    out = {}
    for side in (1, -1):
        vs = [m @ v.co for v in e.data.vertices if (m @ v.co).x * side > 0]
        out[side] = sum(vs, Vector()) / len(vs)
    return out

def landmarks(ch):
    c = eye_centres(ch); L = {}
    for side, p in c.items():
        L[('eye', side)] = p
        L[('eye_outer', side)] = p + Vector((side * 0.016, -0.004, 0.001))
        L[('eye_inner', side)] = p + Vector((-side * 0.014, -0.006, -0.001))
        L[('eye_upper', side)] = p + Vector((0, -0.012, 0.009))
        L[('eye_lower', side)] = p + Vector((0, -0.012, -0.009))
    return L

def run(ch, spec_path):
    spec = json.load(open(spec_path))
    fe = FaceEdit(ch)
    for rel, w in spec.get('targets', {}).items(): fe.apply_target(rel, w)
    # bake a little of some expressions into the neutral face (e.g. a warm resting smile)
    keys = ch.body.data.shape_keys.key_blocks if ch.body.data.shape_keys else {}
    for name, w in spec.get('bakeShapes', {}).items():
        kb = keys.get(name) if keys else None
        if kb is None: log('no shape', name); continue
        basis = keys[0]
        for i in range(fe.n): fe.delta[i] += (kb.data[i].co - basis.data[i].co) * w
        log('baked shape', name, w)
    L = landmarks(ch)
    for mv in spec.get('sculpt', []):
        for side in (1, -1):
            p = L[(mv['at'], side)]
            off = mv.get('offset'); off = (off[0] * side, off[1], off[2]) if off else None
            fe.soft(p, mv['radius'], offset=off, scale=mv.get('scale'))
    fe.commit()
    return fe
