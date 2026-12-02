"""Head wrap: fit the rigged MakeHuman head (with its face shapes, eyes, brows, lashes, teeth) onto another
character's sculpted head, so different free bases can share VoxStride's rig and facial animation.

Steps: similarity alignment (eye midpoint + head height) -> thin-plate-spline warp through facial landmarks ->
projection onto the target's skin (eyes and mouth interior excluded) -> smoothing -> falloff at the neck.
The result goes through FaceEdit, so every shape key and proxy follows.
"""
import bpy, bmesh, math
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree
from artkit import FaceEdit, log
import face as F

def load_target(path, name, skin_materials=None, subdiv=1, multires_level=None):
    """World-space vertex array, BVH of skin faces only, and the object (from another .blend, linked in)."""
    with bpy.data.libraries.load(path, link=False) as (src, dst): dst.objects = [name]
    o = dst.objects[0]; bpy.context.scene.collection.objects.link(o); o.hide_render = True
    for m in list(o.modifiers):
        if m.type == 'MULTIRES': m.levels = multires_level if multires_level is not None else m.total_levels
        elif m.type != 'SUBSURF': o.modifiers.remove(m)
    if subdiv and not any(m.type in ('SUBSURF', 'MULTIRES') for m in o.modifiers):
        s = o.modifiers.new('s', 'SUBSURF'); s.levels = subdiv
    dg = bpy.context.evaluated_depsgraph_get(); ev = o.evaluated_get(dg); me = ev.to_mesh()
    bm = bmesh.new(); bm.from_mesh(me); bm.transform(o.matrix_world)
    if skin_materials is not None:
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.material_index not in skin_materials], context='FACES')
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    verts = np.array([v.co[:] for v in bm.verts]); bvh = BVHTree.FromBMesh(bm); bm.free(); ev.to_mesh_clear()
    return o, verts, bvh

def tps_fit(src, dst, reg=1e-6):
    """3D thin-plate spline (kernel |r|) mapping src landmarks to dst. Returns f(points)->points."""
    src = np.asarray(src, float); dst = np.asarray(dst, float); n = len(src)
    K = np.linalg.norm(src[:, None] - src[None], axis=2)
    P = np.hstack([np.ones((n, 1)), src])
    A = np.zeros((n + 4, n + 4)); A[:n, :n] = K + reg * np.eye(n); A[:n, n:] = P; A[n:, :n] = P.T
    b = np.zeros((n + 4, 3)); b[:n] = dst
    w = np.linalg.solve(A, b)
    def f(pts):
        pts = np.asarray(pts, float); U = np.linalg.norm(pts[:, None] - src[None], axis=2)
        return U @ w[:n] + np.hstack([np.ones((len(pts), 1)), pts]) @ w[n:]
    return f

def mh_landmarks(ch):
    """Named landmarks on the MakeHuman head (body object space)."""
    L = F.landmarks(ch); b = ch.body
    co = np.array([v.co[:] for v in b.data.vertices])
    eL, eR = L[('eye', 1)], L[('eye', -1)]; em = (eL + eR) / 2
    lips = np.array([co[i] for i in ch.material_verts('lips')])
    ears = ch.material_verts('ears')
    earL = Vector(np.mean([co[i] for i in ears if co[i][0] > 0], 0)); earR = Vector(np.mean([co[i] for i in ears if co[i][0] < 0], 0))
    face = co[(np.abs(co[:, 0]) < 0.012) & (co[:, 2] < em.z) & (co[:, 2] > em.z - 0.16)]
    nose = face[np.argmin(face[:, 1] + 0 * face[:, 2])]                                   # most forward point on the midline
    mid_lips = lips[np.abs(lips[:, 0]) < 0.006]
    upper, lower = mid_lips[np.argmax(mid_lips[:, 2])], mid_lips[np.argmin(mid_lips[:, 2])]
    cL, cR = lips[np.argmax(lips[:, 0])], lips[np.argmin(lips[:, 0])]
    chin_c = co[(np.abs(co[:, 0]) < 0.01) & (co[:, 2] < lower[2] - 0.02) & (co[:, 2] > lower[2] - 0.07)]
    chin = chin_c[np.argmin(chin_c[:, 1])] if len(chin_c) else lower - np.array([0, 0, 0.05])     # most forward point below the lip
    top = co[np.argmax(co[:, 2])]
    head = co[co[:, 2] > em.z - 0.02]; back = head[np.argmax(head[:, 1])]
    return dict(eyeL=eL[:], eyeR=eR[:], earL=earL[:], earR=earR[:], nose=nose, upper=upper, lower=lower, mouthL=cL, mouthR=cR,
                chin=chin, top=top, back=back)

def target_landmarks(verts, eyeL, eyeR, mouthL, mouthR, upper, lower, earL=None, earR=None, nose=None, chin=None):
    """Landmarks on the target: eyes/mouth given (from materials or picked), the rest found geometrically."""
    v = verts; em = (np.array(eyeL) + np.array(eyeR)) / 2
    head = v[v[:, 2] > em[2] - 0.20]
    if nose is None:
        f = head[(np.abs(head[:, 0] - em[0]) < 0.012) & (head[:, 2] < em[2]) & (head[:, 2] > em[2] - 0.12)]; nose = f[np.argmin(f[:, 1])]
    if chin is None:
        c = head[(np.abs(head[:, 0] - em[0]) < 0.01) & (head[:, 2] < lower[2] - 0.02) & (head[:, 2] > lower[2] - 0.07)]; chin = c[np.argmin(c[:, 1])]
    top = head[np.argmax(head[:, 2])]; hb = head[head[:, 2] > em[2] - 0.02]; back = hb[np.argmax(hb[:, 1])]
    if earL is None:     # ear centre: centroid of the outermost 1.2 cm of the head around eye height (as on the MakeHuman side)
        band = head[(head[:, 2] > em[2] - 0.045) & (head[:, 2] < em[2] + 0.02) & (head[:, 1] > em[1])]
        xm = band[:, 0].max(); earL = band[band[:, 0] > xm - 0.012].mean(0)
        xn = band[:, 0].min(); earR = band[band[:, 0] < xn + 0.012].mean(0)
    return dict(eyeL=eyeL, eyeR=eyeR, earL=earL, earR=earR, nose=nose, upper=upper, lower=lower, mouthL=mouthL, mouthR=mouthR, chin=chin, top=top, back=back)

def wrap_head(ch, tverts, tbvh, tlm, strength=1.0, project=0.85, relax_iters=4, neck_band=(0.0, 0.06), hold=None, eye_scale=True):
    """hold: body vertex indices that follow the warp but are not projected onto the target (eye sockets of a
    scanned/generated head whose eyes are painted on a closed surface)."""
    hold = hold or set()
    b = ch.body; mlm = mh_landmarks(ch)
    keys = ['eyeL', 'eyeR', 'earL', 'earR', 'nose', 'upper', 'lower', 'mouthL', 'mouthR', 'chin', 'top', 'back']
    M = np.array([np.asarray(mlm[k], float) for k in keys]); T = np.array([np.asarray(tlm[k], float) for k in keys])
    # similarity: match eye midpoint and eye-midpoint->chin height (keeps the character's body scale)
    me, te = (M[0] + M[1]) / 2, (T[0] + T[1]) / 2
    s = np.linalg.norm(M[9] - me) / max(np.linalg.norm(T[9] - te), 1e-6)
    T2 = (T - te) * s + me
    log('wrap: scale', round(s, 3), 'landmark offsets (mm):', {k: round(float(np.linalg.norm(M[i] - T2[i])) * 1000, 1) for i, k in enumerate(keys)})
    f = tps_fit(M, T2)
    co = np.array([v.co[:] for v in b.data.vertices])
    H = F.landmarks(ch); neck_z = (H[('eye', 1)].z) - 0.135
    w = np.clip((co[:, 2] - (neck_z + neck_band[0])) / (neck_band[1] - neck_band[0]), 0, 1); w = w * w * (3 - 2 * w)
    sel = np.where(w > 0)[0]
    warped = co.copy(); warped[sel] = f(co[sel])
    # project onto the target skin (in target space, then back): pull toward the surface, keep MH topology smooth
    inv = lambda p: (np.asarray(p) - me) / s + te
    fwd = lambda p: (np.asarray(p) - te) * s + me
    me_ = bmesh.new(); me_.from_mesh(b.data); me_.verts.ensure_lookup_table()
    nbr = [[e.other_vert(v).index for e in v.link_edges] for v in me_.verts]; me_.free()
    eye_mouth = set(ch.material_verts('lips'))
    for it in range(relax_iters + 1):
        for i in sel:
            loc, nrm, _, d = tbvh.find_nearest(Vector(inv(warped[i])))
            if loc is None: continue
            if i in hold: continue
            k = project * (0.4 if i in eye_mouth else 1.0)
            warped[i] = warped[i] * (1 - k) + fwd(loc[:]) * k
        if it < relax_iters:
            nw = warped.copy()
            for i in sel:
                if nbr[i]: nw[i] = warped[i] * 0.5 + warped[nbr[i]].mean(0) * 0.5
            warped = nw
    fe = FaceEdit(ch, eye_scale=eye_scale)
    for i in sel:
        d = (warped[i] - co[i]) * w[i] * strength
        fe.delta[i] += Vector(d)
    fe.commit()
    return fe

def landmarks_from_materials(o, eye_mats, mouth_mats, skin_mats):
    """Eye centres from eye-material faces; mouth corners and lip midpoints from the mouth-interior/skin border."""
    me = o.data; mw = o.matrix_world
    eyes = {1: [], -1: []}
    for p in me.polygons:
        if p.material_index in eye_mats:
            c = mw @ p.center; eyes[1 if c.x > 0 else -1].append(c[:])
    eL, eR = np.mean(eyes[1], 0), np.mean(eyes[-1], 0)
    border = set()
    vm = {}
    for p in me.polygons:
        for vi in p.vertices: vm.setdefault(vi, set()).add(p.material_index in mouth_mats)
    border = np.array([(mw @ me.vertices[vi].co)[:] for vi, s in vm.items() if s == {True, False}])
    em = (eL + eR) / 2
    border = border[(border[:, 2] < em[2] - 0.03) & (border[:, 2] > em[2] - 0.12) & (np.abs(border[:, 0] - em[0]) < 0.04)]
    cL, cR = border[np.argmax(border[:, 0])], border[np.argmin(border[:, 0])]
    mid = border[np.abs(border[:, 0] - em[0]) < 0.006]
    up, lo = mid[np.argmax(mid[:, 2])], mid[np.argmin(mid[:, 2])]
    # the outer lip line sits above/below the inner one; move the midpoints out by the typical lip half-height
    up = up + np.array([0, 0, 0.006]); lo = lo - np.array([0, 0, 0.007])
    return eL, eR, cL, cR, up, lo
