"""Materials stage: Nova's own eye texture (procedural), eye/cornea/skin shading. Original work, no stock textures needed."""
import bpy, math, os
import numpy as np
from artkit import log

IRIS_UV = [(0.290, 0.291), (0.706, 0.703)]   # measured from the CC0 eye UV layout
IRIS_R, PUPIL_R = 0.150, 0.048

def hex2rgb(h): h = h.lstrip('#'); return tuple(int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))

def eye_texture(path, size=1024, iris_outer='#4B23B8', iris_mid='#7A4DFF', iris_inner='#C9A6FF', seed=7):
    """Stylised violet iris: dark limbal ring, radial fibres, a light inner ring and a warm catchlight."""
    rng = np.random.default_rng(seed)
    y, x = np.mgrid[0:size, 0:size].astype(np.float32) / size
    v = 1 - y   # image rows top->bottom, UV v bottom->top
    img = np.zeros((size, size, 3), np.float32)
    # sclera: soft warm white with a faint shadow towards the edge of each eyeball island
    sclera = np.array(hex2rgb('#F4EEF2'))
    img[:] = sclera
    fib_n = 160; phases = rng.uniform(0, 2 * np.pi, fib_n); amps = rng.uniform(0.2, 1.0, fib_n)
    for cu, cv in IRIS_UV:
        dx, dy = x - cu, v - cv; r = np.sqrt(dx * dx + dy * dy); a = np.arctan2(dy, dx)
        isl = np.clip(1 - np.clip((r - 0.16) / 0.12, 0, 1), 0, 1)
        img *= (0.86 + 0.14 * isl)[..., None]
        t = np.clip(r / IRIS_R, 0, 1)
        o, m_, i_ = (np.array(hex2rgb(c)) for c in (iris_outer, iris_mid, iris_inner))
        col = np.where((t < 0.55)[..., None], i_ * (1 - (t / 0.55)[..., None]) + m_ * (t / 0.55)[..., None],
                       m_ * (1 - ((t - 0.55) / 0.45)[..., None]) + o * ((t - 0.55) / 0.45)[..., None])
        fib = np.zeros_like(r)
        for k in range(24): fib += amps[k] * np.cos(a * (7 + k * 3) + phases[k])
        fib = fib / 8
        col = col * (1 + 0.18 * fib[..., None] * (t > 0.3)[..., None])
        limbal = np.clip((t - 0.82) / 0.18, 0, 1) ** 1.5
        col = col * (1 - 0.75 * limbal[..., None])
        pupil = np.clip(1 - (r - PUPIL_R) / 0.006, 0, 1)
        col = col * (1 - pupil[..., None]) + np.array([0.02, 0.01, 0.04]) * pupil[..., None]
        inside = np.clip(1 - (r - IRIS_R) / 0.004, 0, 1)[..., None]
        img = img * (1 - inside) + col * inside
        # catchlights (key light upper-left, small fill lower-right)
        for (ox, oy, rr, s) in [(-0.040, 0.045, 0.026, 1.0), (0.050, -0.040, 0.010, 0.6)]:
            d = np.sqrt((x - cu - ox) ** 2 + (v - cv - oy) ** 2)
            g = np.clip(1 - (d - rr * 0.6) / (rr * 0.4), 0, 1)[..., None] * s
            img = img * (1 - g) + np.array([1.0, 0.98, 1.0]) * g
    img = np.clip(img, 0, 1) ** (1 / 1.0)
    from PIL import Image
    Image.fromarray((img * 255).astype(np.uint8)).save(path); log('eye texture', path)
    return path

def principled(name, color=(0.8, 0.8, 0.8), rough=0.5):
    m = bpy.data.materials.new(name); m.use_nodes = True
    b = m.node_tree.nodes['Principled BSDF']; b.inputs['Base Color'].default_value = (*color, 1); b.inputs['Roughness'].default_value = rough
    return m, b

def eyes(ch, outdir):
    tex = eye_texture(os.path.join(outdir, 'nova_eye.png'))
    me = ch.eyes.data; uv = me.uv_layers.active.data
    m, b = principled('nova_eye', rough=0.35)
    t = m.node_tree.nodes.new('ShaderNodeTexImage'); t.image = bpy.data.images.load(tex)
    m.node_tree.links.new(t.outputs['Color'], b.inputs['Base Color'])
    b.inputs['Coat Weight'].default_value = 0.0
    c, cb = principled('nova_cornea', rough=0.02)
    cb.inputs['Transmission Weight'].default_value = 1.0; cb.inputs['IOR'].default_value = 1.376
    me.materials.clear(); me.materials.append(m); me.materials.append(c)
    for p in me.polygons:
        p.material_index = 1 if all(uv[l].uv.x > 0.85 and uv[l].uv.y < 0.15 for l in p.loop_indices) else 0
    log('eyes: iris + cornea materials')

def srgb(h):
    c = hex2rgb(h); return tuple(((x + 0.055) / 1.055) ** 2.4 if x > 0.04045 else x / 12.92 for x in c)

class Nodes:
    def __init__(self, mat): self.t = mat.node_tree; self.n = self.t.nodes; self.l = self.t.links
    def add(self, kind, **inputs):
        nd = self.n.new(kind)
        for k, v in inputs.items():
            if k in nd.inputs: nd.inputs[k].default_value = v
        return nd
    def link(self, a, b): self.l.new(a, b)

def ellipsoid_mask(N, coord, centre, radii, softness=1.0):
    """1 at `centre`, falling smoothly to 0 at the ellipsoid surface (object space)."""
    sub = N.add('ShaderNodeVectorMath'); sub.operation = 'SUBTRACT'; sub.inputs[1].default_value = centre; N.link(coord, sub.inputs[0])
    sc = N.add('ShaderNodeVectorMath'); sc.operation = 'MULTIPLY'; sc.inputs[1].default_value = tuple(1 / r for r in radii); N.link(sub.outputs[0], sc.inputs[0])
    ln = N.add('ShaderNodeVectorMath'); ln.operation = 'LENGTH'; N.link(sc.outputs[0], ln.inputs[0])
    mr = N.add('ShaderNodeMapRange'); mr.interpolation_type = 'SMOOTHSTEP'; mr.inputs['From Min'].default_value = 1.0
    mr.inputs['From Max'].default_value = 1.0 - softness; mr.inputs['To Min'].default_value = 0; mr.inputs['To Max'].default_value = 1
    N.link(ln.outputs['Value'], mr.inputs['Value']); return mr.outputs['Result']

def skin(ch, look):
    """Nova's skin: warm peach base, subsurface, cheek blush, mauve eyeshadow, nose warmth; glossy rose lips."""
    import face as F
    L = F.landmarks(ch)
    body = ch.body.data
    m = bpy.data.materials.new('nova_skin'); m.use_nodes = True; N = Nodes(m)
    b = N.n['Principled BSDF']
    tc = N.add('ShaderNodeTexCoord'); coord = tc.outputs['Object']
    base = srgb(look.get('skin', '#E3B29C'))
    col = N.add('ShaderNodeRGB'); col.outputs[0].default_value = (*base, 1); cur = col.outputs[0]
    def layer(mask, colour, strength, blend='MIX'):
        nonlocal cur
        mul = N.add('ShaderNodeMath'); mul.operation = 'MULTIPLY'; mul.inputs[1].default_value = strength; N.link(mask, mul.inputs[0])
        mx = N.add('ShaderNodeMix'); mx.data_type = 'RGBA'; mx.blend_type = blend
        sock = lambda coll, ident: next(x for x in coll if x.identifier == ident)
        N.link(mul.outputs[0], sock(mx.inputs, 'Factor_Float')); N.link(cur, sock(mx.inputs, 'A_Color'))
        sock(mx.inputs, 'B_Color').default_value = (*srgb(colour), 1)
        cur = sock(mx.outputs, 'Result_Color')
    for side in (1, -1):
        e = L[('eye', side)]
        layer(ellipsoid_mask(N, coord, (e.x + side * 0.012, e.y - 0.006, e.z - 0.030), (0.024, 0.03, 0.018)), look.get('blush', '#E58A8C'), 0.45)
        layer(ellipsoid_mask(N, coord, (e.x + side * 0.002, e.y - 0.004, e.z + 0.008), (0.022, 0.03, 0.011), 0.8), look.get('shadow', '#B48AD6'), 0.30, 'MULTIPLY')
        layer(ellipsoid_mask(N, coord, (e.x + side * 0.016, e.y + 0.004, e.z + 0.004), (0.009, 0.02, 0.004), 0.7), look.get('liner', '#3A2450'), 0.10, 'MULTIPLY')
    mid = (L[('eye', 1)] + L[('eye', -1)]) / 2
    layer(ellipsoid_mask(N, coord, (0, mid.y - 0.03, mid.z - 0.035), (0.012, 0.03, 0.014)), '#E89A90', 0.25)
    N.link(cur, b.inputs['Base Color'])
    b.inputs['Roughness'].default_value = look.get('skinRough', 0.46)
    b.inputs['Subsurface Weight'].default_value = 0.22
    b.inputs['Subsurface Radius'].default_value = (1.0, 0.35, 0.18); b.inputs['Subsurface Scale'].default_value = 0.012
    b.inputs['Sheen Weight'].default_value = 0.12; b.inputs['Sheen Tint'].default_value = (*srgb('#E9D7FF'), 1)
    b.inputs['Specular IOR Level'].default_value = 0.45
    # micro-variation in roughness so highlights aren't plastic
    nz = N.add('ShaderNodeTexNoise'); nz.inputs['Scale'].default_value = 900; N.link(coord, nz.inputs['Vector'])
    bump = N.add('ShaderNodeBump'); bump.inputs['Strength'].default_value = 0.02; bump.inputs['Distance'].default_value = 0.0002
    N.link(nz.outputs['Fac'], bump.inputs['Height']); N.link(bump.outputs['Normal'], b.inputs['Normal'])
    lips, lb = principled('nova_lips', srgb(look.get('lips', '#C9707A')), look.get('lipsRough', 0.42))
    lb.inputs['Subsurface Weight'].default_value = 0.25; lb.inputs['Subsurface Radius'].default_value = (1.0, 0.3, 0.2); lb.inputs['Subsurface Scale'].default_value = 0.006
    lb.inputs['Coat Weight'].default_value = 0.1; lb.inputs['Coat Roughness'].default_value = 0.08
    names = [mm.name if mm else '' for mm in body.materials]
    if 'slot_names' not in body: body['slot_names'] = names      # keep the MakeHuman regions (ears, nails...) addressable
    for i, n in enumerate(names):
        body.materials[i] = lips if 'lips' in n else m
    log('skin: procedural Nova skin + lips')
    return m
