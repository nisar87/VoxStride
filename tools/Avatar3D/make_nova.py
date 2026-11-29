"""Builds the prototype Cinematic Nova from pixiv's VRM1_Constraint_Twist_Sample (VRM Public License 1.0:
redistribution and modification allowed, commercial use allowed, credit not required). Reproducible:
  python3 make_nova.py <source.vrm> <out.vrm>
Changes: Nova's violet hair and eyes, a pearl/lavender outfit, deeper toon shading, studio headphones built from
real geometry (rigid, parented to the head bone), smaller textures, and updated meta. Provenance: docs/licenses/cinematic-assets.md."""
import sys, io, colorsys, math
import numpy as np
from PIL import Image
sys.path.insert(0, __file__.rsplit('/', 1)[0])
from glbwrite import GlbEditor

src, dst = sys.argv[1], sys.argv[2]
e = GlbEditor(src); j = e.j

def img(i): return Image.open(io.BytesIO(e.view_bytes(j['images'][i]['bufferView']))).convert('RGBA')
def png(im): b = io.BytesIO(); im.save(b, 'PNG', optimize=True); return b.getvalue()
def idx(name): return next(i for i, im in enumerate(j['images']) if im.get('name') == name)

def recolor(im, hue, sat_mul=1.0, sat_add=0.0, val_mul=1.0, val_add=0.0, min_sat=0.0):
    a = np.asarray(im).astype(np.float32) / 255
    rgb = a[..., :3]
    mx = rgb.max(-1); mn = rgb.min(-1); v = mx; s = np.where(mx > 1e-5, (mx - mn) / np.maximum(mx, 1e-5), 0)
    s = np.clip(np.maximum(s * sat_mul + sat_add, min_sat), 0, 1); v = np.clip(v * val_mul + val_add, 0, 1)
    h = np.full_like(v, hue)
    i = np.floor(h * 6).astype(int) % 6; f = h * 6 - np.floor(h * 6)
    p = v * (1 - s); q = v * (1 - f * s); t = v * (1 - (1 - f) * s)
    out = np.zeros_like(rgb)
    for k, (r, g, b) in enumerate([(v, t, p), (q, v, p), (p, v, t), (p, q, v), (t, p, v), (v, p, q)]):
        m = i == k; out[..., 0][m] = r[m]; out[..., 1][m] = g[m]; out[..., 2][m] = b[m]
    res = np.concatenate([out, a[..., 3:]], -1)
    return Image.fromarray((res * 255 + 0.5).clip(0, 255).astype(np.uint8), 'RGBA')

def tint(im, rgb, amount=1.0):
    a = np.asarray(im).astype(np.float32) / 255; t = np.array(rgb, np.float32)
    a[..., :3] = a[..., :3] * (1 - amount + amount * t)
    return Image.fromarray((a * 255 + 0.5).clip(0, 255).astype(np.uint8), 'RGBA')

def shrink(im, size): return im.resize((min(im.width, size), min(im.height, size)), Image.LANCZOS) if max(im.size) > size else im

VIOLET = 0.745
# hair: brown -> deep violet with lavender highlights
for name in ['Hair_00', 'HairBack_00']:
    e.set_image(idx(name), png(shrink(recolor(img(idx(name)), VIOLET, sat_mul=1.25, sat_add=0.12, val_mul=0.95, min_sat=0.35), 1024)))
# eyes: violet irises
e.set_image(idx('EyeIris_00'), png(recolor(img(idx('EyeIris_00')), 0.76, sat_mul=1.1, sat_add=0.25, val_mul=1.08, min_sat=0.45)))
# outfit: pearl top with a lavender cast, obsidian-violet bottoms
e.set_image(idx('Tops_01'), png(shrink(tint(img(idx('Tops_01')), (0.94, 0.92, 1.0)), 1024)))
e.set_image(idx('Bottoms_01'), png(shrink(tint(img(idx('Bottoms_01')), (0.42, 0.36, 0.62), 0.9), 512)))
# smaller textures where the companion size doesn't need 2K
for name, size in [('Body_00', 1024), ('Face_00', 1024), ('Body_00_nml', 512), ('HairBack_00_nml', 256), ('Hair_00_nml', 512), ('Hair_00_spe', 512), ('Thumbnail', 512)]:
    e.set_image(idx(name), png(shrink(img(idx(name)), size)))

# materials: deeper toon shading, plum outlines, a soft rim
for m in j['materials']:
    mt = m.get('extensions', {}).get('VRMC_materials_mtoon')
    if not mt: continue
    n = m['name']
    if 'HAIR' in n and m.get('emissiveTexture'): m['emissiveFactor'] = [0.42, 0.32, 0.62]   # lavender anime highlight band instead of orange
    if 'HAIR' in n: mt['shadeColorFactor'] = [0.52, 0.42, 0.78]; mt['parametricRimColorFactor'] = [0.18, 0.12, 0.3]; mt['parametricRimFresnelPowerFactor'] = 4
    elif 'CLOTH' in n: mt['shadeColorFactor'] = [0.74, 0.7, 0.92]; mt['parametricRimColorFactor'] = [0.12, 0.1, 0.2]
    elif 'SKIN' in n: mt['shadeColorFactor'] = [0.93, 0.7, 0.76]
    if 'outlineColorFactor' in mt: mt['outlineColorFactor'] = [0.16, 0.08, 0.22]

# ---- headphones: real geometry, rigid, parented to the head bone ----
head = j['extensions']['VRMC_vrm']['humanoid']['humanBones']['head']['node']
def node_world(i):
    import numpy as np
    def q2m(q):
        x, y, z, w = q
        return np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)], [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)], [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])
    parents = {c: p for p, n in enumerate(j['nodes']) for c in n.get('children', [])}
    chain = []; k = i
    while k is not None: chain.append(k); k = parents.get(k)
    M = np.eye(4)
    for k in reversed(chain):
        n = j['nodes'][k]; L = np.eye(4); L[:3, :3] = q2m(n.get('rotation', [0, 0, 0, 1])) * np.array(n.get('scale', [1, 1, 1])); L[:3, 3] = n.get('translation', [0, 0, 0]); M = M @ L
    return M
HW = node_world(head)

verts, norms, uvs, tris = {}, {}, {}, {}
def add(part, v, n, uv, t):
    base = len(verts.setdefault(part, [])); verts[part] += v; norms.setdefault(part, []).extend(n); uvs.setdefault(part, []).extend(uv)
    tris.setdefault(part, []).extend([(a + base, b + base, c + base) for a, b, c in t])

def tube(part, path, radius, seg=14, flat=1.0):
    """sweeps a circle (scaled by `flat` along the path's binormal) along a polyline"""
    v, n, uv, t = [], [], [], []
    P = np.array(path)
    for i, p in enumerate(P):
        d = P[min(i + 1, len(P) - 1)] - P[max(i - 1, 0)]; d /= np.linalg.norm(d)
        a = np.cross(d, [0, 0, 1.0]); a = a / np.linalg.norm(a) if np.linalg.norm(a) > 1e-6 else np.array([1.0, 0, 0]); b = np.cross(d, a)
        for k in range(seg):
            ang = 2 * math.pi * k / seg; dirv = a * math.cos(ang) + b * math.sin(ang) * flat
            v.append(tuple(p + dirv * radius)); nn = a * math.cos(ang) + b * math.sin(ang) / max(flat, 1e-3); n.append(tuple(nn / np.linalg.norm(nn))); uv.append((k / seg, i / (len(P) - 1)))
    for i in range(len(P) - 1):
        for k in range(seg):
            a0 = i * seg + k; a1 = i * seg + (k + 1) % seg; b0 = a0 + seg; b1 = a1 + seg
            t += [(a0, b0, a1), (a1, b0, b1)]
    add(part, v, n, uv, t)

def disc_cyl(part, center, axis, r_out, depth, seg=40, cap=True):
    axis = np.array(axis, float); axis /= np.linalg.norm(axis)
    u = np.cross(axis, [0, 1.0, 0]); u /= np.linalg.norm(u); w = np.cross(axis, u)
    c0 = np.array(center); c1 = c0 + axis * depth
    v, n, uv, t = [], [], [], []
    for k in range(seg):
        ang = 2 * math.pi * k / seg; d = u * math.cos(ang) + w * math.sin(ang)
        v += [tuple(c0 + d * r_out), tuple(c1 + d * r_out * 0.94)]; n += [tuple(d), tuple(d)]; uv += [(k / seg, 0), (k / seg, 1)]
    for k in range(seg):
        a0, a1 = 2 * k, 2 * k + 1; b0, b1 = 2 * ((k + 1) % seg), 2 * ((k + 1) % seg) + 1
        t += [(a0, b0, a1), (a1, b0, b1)]
    if cap:
        ci = len(v); v.append(tuple(c1)); n.append(tuple(axis)); uv.append((0.5, 0.5))
        rim = len(v)
        for k in range(seg):
            ang = 2 * math.pi * k / seg; d = u * math.cos(ang) + w * math.sin(ang)
            v.append(tuple(c1 + d * r_out * 0.94)); n.append(tuple(axis)); uv.append((0.5 + 0.5 * math.cos(ang), 0.5 + 0.5 * math.sin(ang)))
        t += [(ci, rim + k, rim + (k + 1) % seg) for k in range(seg)]
    add(part, v, n, uv, t)

def ring(part, center, axis, r_in, r_out, seg=48):
    axis = np.array(axis, float); axis /= np.linalg.norm(axis)
    u = np.cross(axis, [0, 1.0, 0]); u /= np.linalg.norm(u); w = np.cross(axis, u)
    v, n, uv, t = [], [], [], []
    for k in range(seg):
        ang = 2 * math.pi * k / seg; d = u * math.cos(ang) + w * math.sin(ang)
        v += [tuple(np.array(center) + d * r_in), tuple(np.array(center) + d * r_out)]; n += [tuple(axis)] * 2; uv += [(k / seg, 0), (k / seg, 1)]
    for k in range(seg):
        a0, a1 = 2 * k, 2 * k + 1; b0, b1 = 2 * ((k + 1) % seg), 2 * ((k + 1) % seg) + 1
        t += [(a0, a1, b0), (a1, b1, b0)]
    add(part, v, n, uv, t)

CX, CY, CZ = 0.122, 1.445, -0.018
for s in (-1, 1):
    ax = (s, 0, 0)
    disc_cyl('cushion', (s * (CX - 0.012), CY, CZ), ax, 0.043, 0.014, cap=False)
    disc_cyl('metal', (s * (CX + 0.002), CY, CZ), ax, 0.047, 0.026)
    ring('glow', (s * (CX + 0.0285), CY, CZ), ax, 0.028, 0.036)
# headband: an arc over the head, slightly flattened
arc = [(math.cos(a) * 0.128, CY + 0.01 + math.sin(a) * 0.178, CZ - 0.005) for a in np.linspace(math.radians(8), math.radians(172), 40)]
tube('metal', arc, 0.0105, seg=12, flat=1.8)
tube('cushion', [(x * 0.97, y - 0.009, z) for x, y, z in arc[6:-6]], 0.0075, seg=10, flat=1.6)

# bake into head-bone space
inv = np.linalg.inv(HW)
white = e.add_image(png(Image.new('RGBA', (4, 4), (255, 255, 255, 255))), 'HeadphoneWhite')
mesh_prims = []
mat_spec = {
    'metal': dict(color=[0.86, 0.85, 0.92, 1], shade=[0.55, 0.52, 0.68], rim=[0.35, 0.3, 0.5], emis=[0, 0, 0]),
    'cushion': dict(color=[0.16, 0.14, 0.2, 1], shade=[0.08, 0.07, 0.11], rim=[0.1, 0.08, 0.16], emis=[0, 0, 0]),
    'glow': dict(color=[0.62, 0.42, 1.0, 1], shade=[0.62, 0.42, 1.0], rim=[0, 0, 0], emis=[0.55, 0.36, 1.0]),
}
for part in ['cushion', 'metal', 'glow']:
    V = np.array(verts[part], np.float32); N = np.array(norms[part], np.float32)
    V = (np.c_[V, np.ones(len(V))] @ inv.T)[:, :3].astype(np.float32); N = (N @ inv[:3, :3].T).astype(np.float32); N /= np.linalg.norm(N, axis=1, keepdims=True)
    U = np.array(uvs[part], np.float32); T = np.array(tris[part], np.uint32).reshape(-1)
    sp = mat_spec[part]
    j['materials'].append({'name': f'Headphones_{part}', 'doubleSided': False, 'alphaMode': 'OPAQUE',
        'pbrMetallicRoughness': {'baseColorFactor': sp['color'], 'baseColorTexture': {'index': white}},
        'emissiveFactor': sp['emis'],
        'extensions': {'VRMC_materials_mtoon': {'specVersion': '1.0', 'shadeColorFactor': sp['shade'], 'shadingShiftFactor': 0.1, 'shadingToonyFactor': 0.75,
            'parametricRimColorFactor': sp['rim'], 'parametricRimFresnelPowerFactor': 3, 'outlineWidthMode': 'worldCoordinates' if part != 'glow' else 'none',
            'outlineWidthFactor': 0.0007 if part != 'glow' else 0, 'outlineColorFactor': [0.16, 0.08, 0.22]}}})
    mesh_prims.append({'attributes': {'POSITION': e.add_accessor(V, 5126, 'VEC3', 34962, minmax=True), 'NORMAL': e.add_accessor(N, 5126, 'VEC3', 34962),
                                      'TEXCOORD_0': e.add_accessor(U, 5126, 'VEC2', 34962)}, 'indices': e.add_accessor(T, 5125, 'SCALAR', 34963), 'material': len(j['materials']) - 1})
j['meshes'].append({'name': 'Headphones', 'primitives': mesh_prims})
j['nodes'].append({'name': 'Headphones', 'mesh': len(j['meshes']) - 1})
j['nodes'][head].setdefault('children', []).append(len(j['nodes']) - 1)

meta = j['extensions']['VRMC_vrm']['meta']
meta['name'] = 'Nova (Cinematic prototype)'
meta['authors'] = ['pixiv Inc. (base model: VRM1_Constraint_Twist_Sample)', 'VoxStride (Nova colours, headphones, materials)']
meta['version'] = 'voxstride-proto-1'
size = e.save(dst)
print(dst, f'{size / 1048576:.2f} MB')
