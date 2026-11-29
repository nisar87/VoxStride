"""VoxStride artistic rig kit: turns aligned RGBA layers (one per part, same canvas) into a validated
2.5D character package (manifest.json + atlas.png + licenses.json in a zip) for VoxStride.Core.Artistic.

Layers -> trimmed (with offsets kept) -> padded atlas -> per-part triangle grid covering the part's alpha ->
deformation keys baked from Python functions of canvas position. Deterministic; no network.
"""
import io, json, math, zipfile
import numpy as np
from PIL import Image


class Part:
    def __init__(self, pid, rgba, draw, mask=None, step=24, opacity=1.0):
        """rgba: HxWx4 uint8 on the full canvas (straight alpha)."""
        self.id, self.rgba, self.draw, self.mask, self.step, self.opacity = pid, rgba, draw, mask, step, opacity
        self.bone = None   # optional skeleton bone this part is attached to
        a = rgba[..., 3]
        ys, xs = np.nonzero(a > 0)
        if len(xs) == 0: raise ValueError(f'part {pid} is empty')
        pad = 2
        self.x0, self.y0 = max(int(xs.min()) - pad, 0), max(int(ys.min()) - pad, 0)
        self.x1, self.y1 = min(int(xs.max()) + pad + 1, rgba.shape[1]), min(int(ys.max()) + pad + 1, rgba.shape[0])
        self.keys = []   # (param, value, offsets[N,2] or None, opacity)
        self._mesh()

    def _mesh(self):
        """Regular grid over the trimmed box; keep cells that contain any alpha (with a 1-cell dilation)."""
        a = self.rgba[self.y0:self.y1, self.x0:self.x1, 3] > 0
        w, h, s = self.x1 - self.x0, self.y1 - self.y0, self.step
        nx, ny = max(1, math.ceil(w / s)), max(1, math.ceil(h / s))
        xs = np.linspace(0, w, nx + 1); ys = np.linspace(0, h, ny + 1)
        occ = np.zeros((ny, nx), bool)
        for j in range(ny):
            for i in range(nx):
                occ[j, i] = a[int(ys[j]):max(int(ys[j + 1]), int(ys[j]) + 1), int(xs[i]):max(int(xs[i + 1]), int(xs[i]) + 1)].any()
        occ2 = occ.copy()
        occ2[1:] |= occ[:-1]; occ2[:-1] |= occ[1:]; occ2[:, 1:] |= occ[:, :-1]; occ2[:, :-1] |= occ[:, 1:]
        vid = {}; verts = []; tris = []
        def v(i, j):
            if (i, j) not in vid: vid[(i, j)] = len(verts); verts.append((self.x0 + xs[i], self.y0 + ys[j]))
            return vid[(i, j)]
        for j in range(ny):
            for i in range(nx):
                if not occ2[j, i]: continue
                a_, b_, c_, d_ = v(i, j), v(i + 1, j), v(i + 1, j + 1), v(i, j + 1)
                tris += [(a_, b_, c_), (a_, c_, d_)]
        self.verts = np.array(verts, np.float32); self.tris = np.array(tris, np.int32)

    def key(self, param, value, fn=None, opacity=1.0):
        """fn(points[N,2]) -> offsets[N,2] in canvas px (None = no movement)."""
        off = None if fn is None else np.asarray(fn(self.verts.copy()), np.float32).reshape(-1, 2)
        self.keys.append((param, float(value), off, float(opacity)))
        return self


def pack_atlas(parts, pad=4, max_size=4096):
    """Shelf packing of trimmed boxes (sorted by height) into a power-of-two-ish square atlas."""
    boxes = sorted(parts, key=lambda p: -(p.y1 - p.y0))
    for size in (512, 1024, 2048, 4096):
        if size > max_size: break
        x = y = shelf = 0; place = {}; ok = True
        for p in boxes:
            w, h = p.x1 - p.x0 + 2 * pad, p.y1 - p.y0 + 2 * pad
            if x + w > size: x, y, shelf = 0, y + shelf, 0
            if y + h > size or w > size: ok = False; break
            place[p.id] = (x + pad, y + pad); x += w; shelf = max(shelf, h)
        if ok:
            atlas = np.zeros((size, size, 4), np.uint8)
            for p in parts:
                ax, ay = place[p.id]; crop = p.rgba[p.y0:p.y1, p.x0:p.x1]
                atlas[ay:ay + crop.shape[0], ax:ax + crop.shape[1]] = crop
                p.atlas_xy = (ax, ay)
            return atlas, size
    raise ValueError('layers do not fit in a 4096 atlas')


def write_package(path, character_id, canvas, params, parts, provenance, licenses, bones=None, extra=None):
    """bones: optional [{'id','parent','pivot':[x,y],'param','rest','scale'}], parents first (see ArtisticBone)."""
    parts = sorted(parts, key=lambda p: p.draw)        # back to front, as the runtime draws them (stable)
    atlas, size = pack_atlas(parts)
    jparts = []
    for p in parts:
        ax, ay = p.atlas_xy
        uv = np.stack([(p.verts[:, 0] - p.x0 + ax) / size, (p.verts[:, 1] - p.y0 + ay) / size], 1)
        jparts.append({'id': p.id, 'drawOrder': p.draw, **({'mask': p.mask} if p.mask else {}), **({'bone': p.bone} if p.bone else {}), 'opacity': p.opacity,
                       'vertices': [round(float(c), 2) for c in p.verts.reshape(-1)],
                       'uvs': [round(float(c), 6) for c in np.clip(uv, 0, 1).reshape(-1)],
                       'indices': [int(i) for i in p.tris.reshape(-1)],
                       'keys': [{'param': k, 'value': v, **({'offsets': [round(float(c), 2) for c in off.reshape(-1)]} if off is not None else {}), 'opacity': op}
                                for k, v, off, op in p.keys]})
    manifest = {'schemaVersion': 1, 'characterId': character_id, 'styleId': 'artistic-2.5d', 'canvas': {'width': canvas[0], 'height': canvas[1]},
                'atlas': 'atlas.png', 'alphaMode': 'straight-premultiply-at-upload',
                'parameters': [{'name': n, 'min': a, 'max': b, 'default': d} for n, a, b, d in params],
                'parts': jparts, 'provenance': provenance, **({'bones': bones} if bones else {}), **(extra or {})}
    buf = io.BytesIO(); Image.fromarray(atlas, 'RGBA').save(buf, 'PNG', optimize=True)
    with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED) as z:
        z.writestr('manifest.json', json.dumps(manifest, separators=(',', ':')))
        z.writestr('atlas.png', buf.getvalue())
        z.writestr('licenses.json', json.dumps(licenses, indent=1))
    return manifest, atlas


def load_package(path):
    with zipfile.ZipFile(path) as z:
        m = json.loads(z.read('manifest.json')); atlas = np.asarray(Image.open(io.BytesIO(z.read(m['atlas']))).convert('RGBA'))
    return m, atlas


def evaluate(manifest, values):
    """Mirror of VoxStride.Core.Artistic.ArtisticPose.Evaluate (keep in sync)."""
    params = {p['name']: p for p in manifest['parameters']}
    out = []
    for part in manifest['parts']:
        pos = np.array(part['vertices'], np.float32).reshape(-1, 2); op = part.get('opacity', 1.0)
        groups = {}
        for k in part.get('keys', []): groups.setdefault(k['param'], []).append(k)
        for name, keys in groups.items():
            d = params[name]; v = min(max(values.get(name, d['default']), d['min']), d['max'])
            if not any(k['value'] == d['default'] for k in keys): keys = keys + [{'param': name, 'value': d['default'], 'opacity': 1.0}]
            keys = sorted(keys, key=lambda k: k['value'])
            hi = 0
            while hi < len(keys) and keys[hi]['value'] < v: hi += 1
            if hi == 0: a = b = keys[0]
            elif hi == len(keys): a = b = keys[-1]
            else: a, b = keys[hi - 1], keys[hi]
            t = (v - a['value']) / (b['value'] - a['value']) if b['value'] > a['value'] else 0.0
            for kk, w in ((a, 1 - t), (b, t)):
                if 'offsets' in kk and w: pos += np.array(kk['offsets'], np.float32).reshape(-1, 2) * w
            op *= a.get('opacity', 1) * (1 - t) + b.get('opacity', 1) * t
        out.append((part, pos, float(np.clip(op, 0, 1))))
    # skeleton (mirror of ArtisticPose): world transforms parents first, then rigid per-part transforms
    world = {}
    for b in manifest.get('bones', []):
        d = params[b['param']]; v = min(max(values.get(b['param'], d['default']), d['min']), d['max'])
        a = math.radians((v - b.get('rest', 0)) * b.get('scale', 1)); c, s_ = math.cos(a), math.sin(a)
        px, py = b['pivot']
        L = np.array([[c, -s_, px - c * px + s_ * py], [s_, c, py - s_ * px - c * py], [0, 0, 1]])
        world[b['id']] = world[b['parent']] @ L if b.get('parent') else L
    if world:
        for i, (part, pos, op) in enumerate(out):
            if part.get('bone'):
                M = world[part['bone']]
                out[i] = (part, (pos @ M[:2, :2].T + M[:2, 2]).astype(np.float32), op)
    return out
