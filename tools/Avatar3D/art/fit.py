"""Calibrated landmark fit (D1): warp the rigged CC0 base's face to a character's approved front artwork.

    python fit.py -- <base.blend> <fit2d.json> <outdir> [tag] [--iters N]

How it works (character-independent; the character only supplies fit2d.json):
1. Landmarks on the 3D base are found from geometry (eye mesh, lid ring, brow proxy, lips material, midline, silhouette).
2. The artwork landmarks are normalised by inter-pupil distance (IPD) about the pupil midpoint and mirrored to a
   symmetric face. Pupils define the frame, so head scale and eye height of the rig are kept.
3. A Gaussian RBF (solved exactly at the control points, zero at anchors on the skull back, crown and neck) moves the
   head in X/Z (front plane) only. Depth is a design decision, not measured from a single image.
4. The move goes through FaceEdit, so every shape key (visemes, ARKit 52), brows, lashes, eyes and teeth stay in step.
Repeated a few times because silhouette and lid points are re-found after each move.

Writes <outdir>/fit.blend, <outdir>/fit-report.json (normalised errors before/after) and renders.
"""
import sys, os, json, math, faulthandler
faulthandler.enable()
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import bpy, numpy as np
from mathutils import Vector
import artkit
from artkit import Character, FaceEdit, log

# ---------- 2D (artwork) ----------
def norm2d(spec):
    (lx, ly), (rx, ry) = spec['pupils']
    mx, my = (lx + rx) / 2, (ly + ry) / 2; ipd = math.hypot(rx - lx, ry - ly)
    out = {}
    for name, pts in spec['points'].items():
        if len(pts) == 2:   # mirror: average |u| and v of both sides
            u = (abs(pts[0][0] - mx) + abs(pts[1][0] - mx)) / 2 / ipd
            v = ((pts[0][1] - my) + (pts[1][1] - my)) / 2 / ipd
        else: u, v = 0.0, (pts[0][1] - my) / ipd
        out[name] = (u, v)
    return out, (mx, my, ipd)

# ---------- 3D (base) ----------
def _verts(o):
    m = o.matrix_world
    return np.array([tuple(m @ v.co) for v in o.data.vertices])

class Base3D:
    """Landmarks of the current body mesh in world space (character faces -Y, +Z up, +X = character's left)."""
    def __init__(self, ch, frame=None):
        self.ch = ch
        self.V = _verts(ch.body)
        names = [m.name if m else '' for m in ch.body.data.materials]
        mat = np.zeros(len(self.V), int)
        for p in ch.body.data.polygons:
            for vi in p.vertices: mat[vi] = p.material_index
        self.lips = np.where(np.array([('lips' in names[i]) for i in mat]))[0]
        self.ears = set(np.where(np.array([('ears' in names[i]) for i in mat]))[0].tolist())
        E = _verts(ch.eyes)
        self.eye = {}
        for side in (1, -1):
            e = E[E[:, 0] * side > 0]; c = e.mean(0); r = np.linalg.norm(e - c, axis=1).max()
            front = e[np.argmin(e[:, 1])]       # iris centre = most forward point
            self.eye[side] = (c, r, front)
        self.pupil = {s: self.eye[s][2] for s in (1, -1)}
        self.ipd = abs(self.pupil[1][0] - self.pupil[-1][0])
        self.pz = (self.pupil[1][2] + self.pupil[-1][2]) / 2
        self.drift = 0.0
        if frame:   # keep the first measurement as the frame, so moving/rescaling eyes cannot shift the targets
            cur = dict(self.pupil); self.drift = max(float(np.linalg.norm(cur[s] - frame[0][s])) for s in (1, -1))
            self.pupil, self.ipd, self.pz = frame

    def uv(self, p):  # front-plane projection normalised like the artwork
        return abs(p[0]) / self.ipd, (self.pz - p[2]) / self.ipd

    def find(self):
        V = self.V; L = {}   # name -> (vertex index per side or None, point)
        mid = np.where(np.abs(V[:, 0]) < 0.0035)[0]
        for side in (1, -1):
            c, r, front = self.eye[side]
            d = np.linalg.norm(V - c, axis=1)
            ring = np.where((d < r * 1.10) & (V[:, 1] < c[1] - 0.25 * r))[0]
            rx = V[ring, 0] * side
            L[('canthus_inner', side)] = ring[np.argmin(rx)]
            L[('canthus_outer', side)] = ring[np.argmax(rx)]
            near = ring[np.abs(V[ring, 0] - front[0]) < 0.004]
            L[('lid_upper', side)] = near[np.argmax(V[near, 2])]
            L[('lid_lower', side)] = near[np.argmin(V[near, 2])]
        lips = self.lips
        for side in (1, -1):
            s = lips[V[lips, 0] * side > 0]; L[('mouth_corner', side)] = s[np.argmax(np.abs(V[s, 0]))]
        lm = lips[np.abs(V[lips, 0]) < 0.004]
        L[('lip_top', 0)] = lm[np.argmax(V[lm, 2])]; L[('lip_bottom', 0)] = lm[np.argmin(V[lm, 2])]
        lt, lb = V[L[('lip_top', 0)]], V[L[('lip_bottom', 0)]]
        band = mid[(V[mid, 2] < self.pz - 0.25 * self.ipd) & (V[mid, 2] > lt[2])]
        tip = band[np.argmin(V[band, 1])]; L[('nose_tip', 0)] = tip
        t = V[tip]
        for side in (1, -1):
            b = np.where((np.abs(V[:, 2] - (t[2] - 0.006)) < 0.004) & (V[:, 0] * side > 0) & (V[:, 1] < t[1] + 0.016))[0]
            L[('nose_alar', side)] = b[np.argmax(np.abs(V[b, 0]))]
        under = mid[(V[mid, 2] < lb[2]) & (V[mid, 2] > lb[2] - 0.07) & (V[mid, 1] < lb[1] + 0.03)]
        L[('chin', 0)] = under[np.argmin(V[under, 2])]
        # silhouette at fixed artwork heights (front orthographic view), ears excluded
        head = np.array([i for i in np.where(V[:, 2] > V[L[('chin', 0)], 2] - 0.01)[0] if i not in self.ears])
        for name, v in self.levels.items():
            z = self.pz - v * self.ipd
            for side in (1, -1):
                b = head[(np.abs(V[head, 2] - z) < 0.0025) & (V[head, 0] * side > 0) & (V[head, 1] < self.pupil[1][1] + 0.06)]
                L[(name, side)] = b[np.argmax(np.abs(V[b, 0]))]
        # brows from the brow proxy
        B = _verts(self.ch.brows) if self.ch.brows else None
        brows = {}
        if B is not None:
            for side in (1, -1):
                s = B[B[:, 0] * side > 0]
                brows[('brow_inner', side)] = s[np.argmin(np.abs(s[:, 0]))]
                brows[('brow_peak', side)] = s[np.argmax(s[:, 2])]
                brows[('brow_outer', side)] = s[np.argmax(np.abs(s[:, 0]))]
        return L, brows

def errors(base, L, brows, target):
    out = {}
    for (name, side), vi in list(L.items()) + list(brows.items()):
        if name not in target: continue
        p = base.V[vi] if not isinstance(vi, np.ndarray) else vi
        u, v = base.uv(p); tu, tv = target[name]
        out.setdefault(name, []).append(math.hypot(u - tu, v - tv))
    return {k: round(float(np.mean(v)), 4) for k, v in out.items()}

def rbf_move(fe, base, L, brows, target, sigma=0.022, gain=1.0, smooth=0.0, only=None, skip=('lid_upper', 'lid_lower'), radius=0.20, anchors=True):
    V = base.V; ctrl, disp = [], []
    for (name, side), vi in L.items():
        if name not in target or name in skip or (only and name not in only): continue
        p = V[vi]; tu, tv = target[name]
        tx = (side if side else 0) * tu * base.ipd if side else 0.0
        tz = base.pz - tv * base.ipd
        dx = (tx - p[0]) if side else 0.0
        dz = 0.0 if name.startswith('contour') else tz - p[2]
        ctrl.append(p); disp.append((dx * gain, 0.0, dz * gain))
    # brows: move the skin under each brow point (the proxy then follows the surface)
    for (name, side), p in (brows.items() if (not only and os.environ.get('FIT_BROW_SKIN') == '1') else []):
        tu, tv = target[name]
        q = np.array(p); q[1] += 0.004   # just behind the proxy = skin
        ctrl.append(q); disp.append(((side * tu * base.ipd - p[0]) * gain, 0.0, ((base.pz - tv * base.ipd) - p[2]) * gain))
    # anchors (no move): crown, skull back, neck ring, the pupils (the frame)
    hc = np.array([0.0, base.pupil[1][1] + 0.09, base.pz])
    for a in ([] if not anchors else ([0, 0, 0.13], [0, 0.07, 0.05], [0.075, 0.05, 0.03], [-0.075, 0.05, 0.03], [0, 0.0, -0.17], [0.05, 0.02, -0.15], [-0.05, 0.02, -0.15], [0, -0.03, -0.15])):
        ctrl.append(hc + np.array(a)); disp.append((0, 0, 0))
    if only:   # local pass: hold the eye corners
        for s_ in (1, -1):
            for nm in ('canthus_inner', 'canthus_outer'): ctrl.append(V[L[(nm, s_)]]); disp.append((0, 0, 0))
    C = np.array(ctrl); D = np.array(disp)
    K = np.exp(-(np.linalg.norm(C[:, None] - C[None], axis=2) / sigma) ** 2) + np.eye(len(C)) * max(1e-4, smooth)
    W = np.linalg.solve(K, D)
    sel = np.where(np.linalg.norm(V - hc, axis=1) < 0.20)[0] if not only else np.where(np.min(np.linalg.norm(V[:, None] - C[None], axis=2), axis=1) < radius)[0]
    Phi = np.exp(-(np.linalg.norm(V[sel][:, None] - C[None], axis=2) / sigma) ** 2)
    M = Phi @ W
    inv = fe.ch.body.matrix_world.inverted().to_3x3()
    for k, i in enumerate(sel):
        if abs(M[k]).max() > 1e-6: fe.delta[i] += inv @ Vector(M[k])
    return float(np.abs(D).max())

def fit(ch, spec_path, iters=3, sigma=0.022):
    spec = json.load(open(spec_path)); target, _ = norm2d(spec)
    report = {'target_uv': {k: [round(a, 4) for a in v] for k, v in target.items()}, 'iterations': []}
    Base3D.levels = {k: v[1] for k, v in target.items() if k.startswith('contour')}
    frame = None; rest0 = [v.co.copy() for v in ch.body.data.vertices]
    for it in range(iters + 1):
        base = Base3D(ch, frame); frame = frame or (dict(base.pupil), base.ipd, base.pz)
        L, brows = base.find(); err = errors(base, L, brows, target)
        report['iterations'].append({'iter': it, 'mean_error_ipd': round(float(np.mean(list(err.values()))), 4), 'pupil_drift_mm': round(base.drift * 1000, 2), 'per_landmark': err})
        log('fit iter', it, 'mean error (IPD units)', report['iterations'][-1]['mean_error_ipd'])
        if it == iters: break
        fe = FaceEdit(ch, eye_scale=False); mx = rbf_move(fe, base, L, brows, target, sigma=sigma, gain=0.8, smooth=float(os.environ.get('FIT_SMOOTH', 0.2)), skip=tuple(x for x in os.environ.get('FIT_SKIP', 'lid_upper,lid_lower').split(',') if x)); fe.commit()
        if os.environ.get('FIT_LIDS') == '1':
            base = Base3D(ch, frame); L, brows = base.find()
            fe = FaceEdit(ch); rbf_move(fe, base, L, brows, target, sigma=0.006, gain=0.8, only=('lid_upper', 'lid_lower'), skip=(), radius=0.012, anchors=False); fe.commit()
        log('  max control move', round(mx * 1000, 1), 'mm')
    fit_brows(ch, base, target); base = Base3D(ch, frame); L, brows = base.find(); err = errors(base, L, brows, target)
    report['after_brows'] = {'mean_error_ipd': round(float(np.mean(list(err.values()))), 4), 'per_landmark': err}
    log('after brows, mean error', report['after_brows']['mean_error_ipd'])
    report['ipd_m'] = round(base.ipd, 5)
    report['folds'] = folds(ch, rest0)
    return report, base

def fit_brows(ch, base, target):
    """Brows are a separate proxy: per side, a least-squares similarity map in the front plane (x, z) takes the brow's
    inner/peak/outer points onto the artwork's; applied to every shape key of the proxy. The skin is not dragged."""
    o = ch.brows
    if not o: return
    mw = o.matrix_world; inv = mw.inverted()
    B = _verts(o); moves = []
    per = {}
    for side in (1, -1):
        s_ = B[B[:, 0] * side > 0]
        src = np.array([s_[np.argmin(np.abs(s_[:, 0]))], s_[np.argmax(s_[:, 2])], s_[np.argmax(np.abs(s_[:, 0]))]])[:, [0, 2]]
        dst = np.array([[side * target[n][0] * base.ipd, base.pz - target[n][1] * base.ipd] for n in ('brow_inner', 'brow_peak', 'brow_outer')])
        A = np.hstack([src, np.ones((3, 1))]); T, *_ = np.linalg.lstsq(A, dst, rcond=None)   # affine 3x2
        per[side] = T
    for v in o.data.vertices:
        w = mw @ v.co; side = 1 if w.x > 0 else -1
        x, z = np.array([w.x, w.z, 1.0]) @ per[side]
        moves.append(inv.to_3x3() @ Vector((x - w.x, 0.0, z - w.z)))
    artkit.shift_all_keys(o, moves); log('brows fitted')

def folds(ch, rest0, limit_deg=60):
    """Count faces near the head whose normal rotated more than limit_deg: a cheap detector for creases and flips."""
    me = ch.body.data; cnt = 0; worst = 0.0; z0 = max(v.co.z for v in me.vertices) - 0.30
    for p in me.polygons:
        vs = p.vertices
        if rest0[vs[0]].z < z0: continue
        a, b, c = (rest0[i] for i in vs[:3]); n0 = (b - a).cross(c - a)
        a, b, c = (me.vertices[i].co for i in vs[:3]); n1 = (b - a).cross(c - a)
        if n0.length < 1e-12 or n1.length < 1e-12: continue
        ang = math.degrees(n0.angle(n1)); worst = max(worst, ang)
        if ang > limit_deg: cnt += 1
    return {'faces_over_%d_deg' % limit_deg: cnt, 'worst_deg': round(worst, 1)}

# ---------- evidence renders ----------
def clay(ch):
    m = bpy.data.materials.new('clay'); m.use_nodes = True
    b = m.node_tree.nodes['Principled BSDF']; b.inputs['Base Color'].default_value = (0.62, 0.55, 0.52, 1); b.inputs['Roughness'].default_value = 0.55
    ch.body.data.materials.clear(); ch.body.data.materials.append(m)
    for o in (ch.brows, ch.lashes):
        if o:
            k = bpy.data.materials.new('dark'); k.use_nodes = True; k.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = (0.05, 0.04, 0.05, 1)
            o.data.materials.clear(); o.data.materials.append(k)

def aligned_front(ch, base, spec, path, crop=(380, 420, 660, 740), scale=2):
    """Orthographic front camera calibrated so the pupils land on the artwork's pupil pixels inside `crop`."""
    _, (mx, my, ipd) = norm2d(spec); s = bpy.context.scene
    cam = bpy.data.objects.new('align', bpy.data.cameras.new('align')); s.collection.objects.link(cam); s.camera = cam
    cam.data.type = 'ORTHO'; w, h = crop[2] - crop[0], crop[3] - crop[1]; k = base.ipd / ipd
    cam.data.ortho_scale = max(w, h) * k
    cx, cy = (crop[0] + crop[2]) / 2, (crop[1] + crop[3]) / 2
    cam.location = ((cx - mx) * k, -1.5, base.pz - (cy - my) * k); cam.rotation_euler = (math.radians(90), 0, 0)
    s.render.resolution_x, s.render.resolution_y = w * scale, h * scale
    s.render.filepath = path; bpy.ops.render.render(write_still=True); log('rendered', path)
    return {'ortho_scale_m': cam.data.ortho_scale, 'cam_x': cam.location.x, 'cam_z': cam.location.z, 'crop': crop, 'm_per_px': k}

if __name__ == '__main__':
    a = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else sys.argv[1:]
    base_blend, spec_path, out = a[0], a[1], a[2]; tag = a[3] if len(a) > 3 and not a[3].startswith('--') else 'fit'
    iters = int(a[a.index('--iters') + 1]) if '--iters' in a else 3
    os.makedirs(out, exist_ok=True)
    artkit.open_blend(base_blend); ch = Character()
    spec = json.load(open(spec_path))
    report, base = fit(ch, spec_path, iters=iters, sigma=float(os.environ.get('FIT_SIGMA', 0.028)))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out, 'fit.blend'))
    if os.environ.get('RENDER', '1') == '1':
        import lookdev, materials
        materials.eyes(ch, out); clay(ch)
        lookdev.setup(ch.rig, samples=int(os.environ.get('SAMPLES', 16)), res=(360, 450))
        report['aligned_camera'] = aligned_front(ch, base, spec, os.path.join(out, f'{tag}-aligned.png'))
        lookdev.render_shots(ch.rig, os.path.join(out, 'r'), ['face-front', 'face-34', 'face-side'], prefix=f'{tag}-', samples=int(os.environ.get('SAMPLES', 16)), res=(360, 450))
    json.dump(report, open(os.path.join(out, 'fit-report.json'), 'w'), indent=1)
