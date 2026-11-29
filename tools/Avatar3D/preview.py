"""Headless preview renderer (OpenGL via moderngl/EGL) with an MToon-like toon shader.
Mirrors the shading model of the runtime renderer so art can be iterated locally. Dev tool only."""
import math, sys
import numpy as np, moderngl
from PIL import Image
sys.path.insert(0, __file__.rsplit('/', 1)[0])
from vrm import Glb, Model

VS = '''#version 330
uniform mat4 mvp; uniform float outline;
in vec3 pos; in vec3 nrm; in vec2 uv;
out vec3 vN; out vec2 vUV; out vec3 vP;
void main(){ vec3 p = pos + nrm*outline; vN=nrm; vUV=uv; vP=pos; gl_Position = mvp*vec4(p,1.0); }'''
FS = '''#version 330
uniform sampler2D tex; uniform sampler2D etex; uniform vec3 shade; uniform float shift; uniform float toony; uniform vec3 L; uniform vec3 eye;
uniform vec4 baseColor; uniform int isOutline; uniform vec3 outlineColor; uniform vec3 rim; uniform float rimPower; uniform vec3 tint; uniform vec3 emissive;
uniform float metallic; uniform float roughness; uniform int pbr; uniform int hairCard; uniform int role;
uniform sampler2DShadow shadowMap; uniform mat4 lightVP; uniform int shadowOn; uniform float shadowTexel;
float shadowAt(vec3 wp, vec3 N){ if (shadowOn==0) return 1.0; vec4 lp = lightVP*vec4(wp + N*0.004, 1.0); vec3 q = lp.xyz/lp.w*0.5+0.5;
  if (q.x<0.0||q.y<0.0||q.x>1.0||q.y>1.0||q.z>1.0) return 1.0; float s=0.0;
  for (int y=-1;y<=1;y++) for (int x=-1;x<=1;x++) s += texture(shadowMap, vec3(q.xy+vec2(x,y)*shadowTexel, q.z-0.0015)); return s/9.0; }
in vec3 vN; in vec2 vUV; in vec3 vP; out vec4 o;
// mirror of VoxStride.Render3D's Studio()/PbrLite()/Kajiya-Kay (keep in sync)
vec3 studio(vec3 R){ float y=R.y; vec3 c=mix(vec3(0.10,0.08,0.16),vec3(0.75,0.70,0.95),smoothstep(-0.3,0.7,y));
  c+=vec3(1.0,0.97,1.0)*1.6*exp(-pow((y-0.25)/0.10,2.0))*smoothstep(0.0,0.6,abs(R.x)+0.2);
  c+=vec3(0.8,0.6,1.0)*0.8*exp(-pow((R.x+0.7)/0.25,2.0)-pow((y-0.1)/0.4,2.0)); return c; }
vec3 pbrLite(vec3 base, vec3 diffuse, vec3 N, vec3 V, vec3 Ld, float sh, float roughness){ vec3 H=normalize(Ld+V);
  float nl=clamp(dot(N,Ld),0.0,1.0), nh=clamp(dot(N,H),0.0,1.0), nv=max(dot(N,V),1e-3), vh=clamp(dot(V,H),0.0,1.0);
  float a=max(roughness*roughness,0.002), a2=a*a, d=nh*nh*(a2-1.0)+1.0; float D=a2/(3.14159*d*d);
  vec3 F0=mix(vec3(0.04),base,metallic); vec3 F=F0+(1.0-F0)*pow(1.0-vh,5.0);
  vec3 spec=min(D*F*nl*0.25,vec3(4.0))*sh; vec3 Fe=F0+(max(vec3(1.0-roughness),F0)-F0)*pow(1.0-nv,5.0);
  vec3 env=mix(studio(reflect(-V,N)),vec3(0.45,0.42,0.55),roughness*roughness);
  float gloss=(1.0-roughness)*(1.0-roughness);
  return diffuse*(1.0-metallic)+spec+env*Fe*(metallic>0.5?1.0:0.5*gloss); }
void main(){
  vec4 b = texture(tex, vUV)*baseColor; if (b.a < 0.5) discard; b.rgb *= tint;
  if (isOutline==1){ o = vec4(outlineColor*mix(vec3(1.0),b.rgb,0.5),1.0); return; }
  vec3 N = normalize(vN); vec3 V = normalize(eye - vP);
  if (dot(N,V) < 0.0) N = -N;
  vec3 Ld = normalize(L); float sh = shadowAt(vP, N); float ndl = dot(N, Ld);
  float s = (role==1 ? (ndl+0.45)/1.45 : ndl) + shift;
  s = clamp((s - (-1.0+toony)) / max((1.0-toony) - (-1.0+toony), 1e-3), 0.0, 1.0);
  s *= mix(0.45, 1.0, sh);
  vec3 amb = pbr==1 ? vec3(0.10,0.09,0.13)*mix(0.65,1.25,N.y*0.5+0.5) : vec3(0.0);
  vec3 c = mix(b.rgb*shade, b.rgb, s) + b.rgb*amb;
  c *= vec3(1.0, 0.98, 1.02);
  if (role==1) c += b.rgb*vec3(0.95,0.35,0.25)*0.12*smoothstep(-0.35,0.1,ndl)*(1.0-smoothstep(0.1,0.65,ndl*sh));
  if (pbr==1) c = pbrLite(b.rgb, c, N, V, Ld, sh, role==2 ? 0.06 : roughness);
  if (hairCard==1){ vec3 T = dFdx(vP)*dFdy(vUV.y) - dFdy(vP)*dFdx(vUV.y);
    if (dot(T,T) > 1e-12){ T=normalize(T); vec3 H=normalize(normalize(L)+V); float th=dot(T,H); float sTH=sqrt(clamp(1.0-th*th,0.0,1.0));
      c += (pow(sTH,70.0)*0.30*mix(vec3(1.0),b.rgb,0.3) + pow(sTH,12.0)*0.08*b.rgb)*sh; } }
  float f = pow(1.0 - clamp(dot(N,V),0.0,1.0), rimPower);
  c += rim * f;
  c += emissive * texture(etex, vUV).rgb;
  o = vec4(c, 1.0);
}'''

def persp(fovy, aspect, n, f):
    t = 1 / math.tan(math.radians(fovy) / 2)
    return np.array([[t / aspect, 0, 0, 0], [0, t, 0, 0], [0, 0, (f + n) / (n - f), 2 * f * n / (n - f)], [0, 0, -1, 0]], np.float32)

def look(eye, at, up=(0, 1, 0)):
    eye, at, up = map(lambda v: np.array(v, np.float32), (eye, at, up))
    f = at - eye; f /= np.linalg.norm(f); s = np.cross(f, up); s /= np.linalg.norm(s); u = np.cross(s, f)
    m = np.eye(4, dtype=np.float32); m[0, :3] = s; m[1, :3] = u; m[2, :3] = -f; m[:3, 3] = -m[:3, :3] @ eye
    return m

class Renderer:
    def __init__(self, model: Model, w=480, h=600, ssaa=2, overrides=None):
        self.m = model; self.w, self.h, self.ss = w, h, ssaa
        self.ctx = moderngl.create_standalone_context(backend='egl')
        self.prog = self.ctx.program(vertex_shader=VS, fragment_shader=FS)
        self.fbo = self.ctx.framebuffer(self.ctx.texture((w * ssaa, h * ssaa), 4), self.ctx.depth_renderbuffer((w * ssaa, h * ssaa)))
        j = model.g.json; self.tex = {}; self.etex = {}
        self.white = self.ctx.texture((1, 1), 4, bytes([255, 255, 255, 255])); self.overrides = overrides or {}
        for mi, mat in enumerate(j['materials']):
            ti = mat['pbrMetallicRoughness'].get('baseColorTexture', {}).get('index')
            if ti is None: continue
            img = self.overrides.get(('image', j['textures'][ti]['source'])) or model.g.image(j['textures'][ti]['source'])
            t = self.ctx.texture(img.size, 4, img.transpose(Image.FLIP_TOP_BOTTOM).tobytes() if False else img.tobytes()); t.build_mipmaps(); t.filter = (moderngl.LINEAR_MIPMAP_LINEAR, moderngl.LINEAR); t.anisotropy = 8
            self.tex[mi] = t
            ei = mat.get('emissiveTexture', {}).get('index')
            if ei is not None:
                eimg = model.g.image(j['textures'][ei]['source']); et = self.ctx.texture(eimg.size, 4, eimg.tobytes()); et.build_mipmaps(); self.etex[mi] = et

    def shadow_pass(self, draws, at, light, size=1024):
        """Mirror of the runtime's key-light shadow map (ortho 1.6 m, alpha-tested cards cast through alpha)."""
        ctx = self.ctx
        if not hasattr(self, 'sprog'):
            self.sprog = ctx.program(vertex_shader=VS, fragment_shader='''#version 330
uniform sampler2D tex; uniform vec4 baseColor; in vec3 vN; in vec2 vUV; in vec3 vP; out vec4 o;
void main(){ if ((texture(tex, vUV)*baseColor).a < 0.4) discard; o = vec4(1.0); }''')
            self.sdepth = ctx.depth_texture((size, size)); self.sdepth.compare_func = '<='; self.sdepth.repeat_x = self.sdepth.repeat_y = False
            self.sfbo = ctx.framebuffer(depth_attachment=self.sdepth)
        ld = np.array(light, np.float32); ld /= np.linalg.norm(ld); at = np.array(at, np.float32)
        o = np.eye(4, dtype=np.float32); h = 0.8; n, f = 0.5, 6.0
        o[0, 0] = 1 / h; o[1, 1] = 1 / h; o[2, 2] = -2 / (f - n); o[2, 3] = -(f + n) / (f - n)
        vp = o @ look(at + ld * 3, at)
        self.sfbo.use(); ctx.clear(depth=1.0); ctx.enable(moderngl.DEPTH_TEST); ctx.disable(moderngl.CULL_FACE)
        S = self.sprog; S['mvp'].write(vp.T.copy().tobytes())
        j = self.m.g.json
        for p, pos, nrm in draws:
            mat = j['materials'][p['material']] if isinstance(p['material'], int) else p['material']
            if mat.get('alphaMode') == 'BLEND': continue
            uvs = p['uv'] if p['uv'] is not None else np.zeros((len(pos), 2), np.float32)
            vbo = ctx.buffer(np.concatenate([pos, nrm, uvs], 1).astype(np.float32).tobytes()); ibo = ctx.buffer(p['idx'].astype(np.uint32).tobytes())
            vao = ctx.vertex_array(S, [(vbo, '3f 3f 2f', 'pos', 'nrm', 'uv')], ibo)
            (p.get('texture') or self.tex.get(p['material']) or self.white).use(0); S['tex'].value = 0
            S['baseColor'].value = tuple(mat.get('pbrMetallicRoughness', {}).get('baseColorFactor', [1, 1, 1, 1]))
            vao.render(); vao.release(); vbo.release(); ibo.release()
        return vp

    def render(self, posed, eye=(0, 1.38, 1.1), at=(0, 1.3, 0), fov=26, light=(-0.4, 0.6, 1.0), extra=None, shadows=True):
        ctx = self.ctx
        j = self.m.g.json
        draws = list(posed) + (extra or [])
        lvp = self.shadow_pass(draws, at, light) if shadows else np.eye(4, dtype=np.float32)
        self.fbo.use(); ctx.clear(0, 0, 0, 0); ctx.enable(moderngl.DEPTH_TEST)
        mvp = persp(fov, self.w / self.h, 0.05, 20) @ look(eye, at)
        P = self.prog; P['mvp'].write(mvp.T.copy().tobytes()); P['L'].value = tuple(light); P['eye'].value = tuple(eye)
        P['shadowOn'].value = 1 if shadows else 0; P['lightVP'].write(lvp.T.copy().tobytes()); P['shadowTexel'].value = 1 / 1024
        if shadows: self.sdepth.use(2); P['shadowMap'].value = 2
        for p, pos, nrm in draws:
            mat = j['materials'][p['material']] if isinstance(p['material'], int) else p['material']
            mt = mat.get('extensions', {}).get('VRMC_materials_mtoon', {})
            uvs = p['uv'] if p['uv'] is not None else np.zeros((len(pos), 2), np.float32)
            data = np.concatenate([pos, nrm, uvs], 1).astype(np.float32)
            vbo = ctx.buffer(data.tobytes()); ibo = ctx.buffer(p['idx'].astype(np.uint32).tobytes())
            vao = ctx.vertex_array(P, [(vbo, '3f 3f 2f', 'pos', 'nrm', 'uv')], ibo)
            tex = p.get('texture') or self.tex.get(p['material']) or self.white
            tex.use(0); P['tex'].value = 0
            (self.etex.get(p['material']) or self.white).use(1); P['etex'].value = 1
            pbrj = mat.get('pbrMetallicRoughness'); ispbr = pbrj is not None and not mt and 'KHR_materials_unlit' not in mat.get('extensions', {})
            bcf = list(pbrj.get('baseColorFactor', [1, 1, 1, 1]) if pbrj else [1, 1, 1, 1])
            if ispbr: bcf = [max(c, 0) ** (1 / 2.2) for c in bcf[:3]] + [bcf[3]]
            P['baseColor'].value = tuple(bcf)
            P['pbr'].value = 1 if ispbr else 0; P['metallic'].value = float(min(max(pbrj.get('metallicFactor', 1), 0), 1)) if ispbr else 0.0
            P['roughness'].value = float(min(max(pbrj.get('roughnessFactor', 1), 0.03), 1)) if ispbr else 1.0
            rolen = mat.get('extras', {}).get('voxstride', {}).get('shading', '')
            P['role'].value = {'skin': 1, 'eye': 2, 'hair': 3}.get(rolen, 0)
            P['hairCard'].value = 1 if ispbr and (rolen == 'hair' or (rolen == '' and mat.get('alphaMode') == 'MASK' and mat.get('doubleSided'))) else 0
            o = self.overrides.get(('mat', mat.get('name')), {})
            shade_default = ((0.84, 0.68, 0.70) if rolen == 'skin' else (0.52, 0.48, 0.64)) if ispbr else mt.get('shadeColorFactor', [1, 1, 1])
            P['shade'].value = tuple(o.get('shade', shade_default))
            P['shift'].value = o.get('shift', mt.get('shadingShiftFactor', 0)); P['toony'].value = o.get('toony', mt.get('shadingToonyFactor', 0.9) if mt else 0.5)
            P['rim'].value = tuple(o.get('rim', [a + b for a, b in zip(mt.get('parametricRimColorFactor', [0, 0, 0]), (0.06, 0.05, 0.1))])); P['rimPower'].value = o.get('rimPower', 3.0)
            em = mat.get('emissiveFactor', [0, 0, 0]); ems = mat.get('extensions', {}).get('KHR_materials_emissive_strength', {}).get('emissiveStrength', 1)
            em = [(max(c, 0) ** (1 / 2.2) if ispbr else c) * (ems if ispbr else 1) for c in em]
            P['tint'].value = tuple(o.get('tint', (1, 1, 1))); P['emissive'].value = tuple(o.get('emissive', em))
            ctx.disable(moderngl.CULL_FACE)
            P['isOutline'].value = 0; P['outline'].value = 0.0; vao.render()
            ow = o.get('outline', mt.get('outlineWidthFactor')) if mt.get('outlineWidthMode') == 'worldCoordinates' or 'outline' in o else None
            if ow:
                ctx.enable(moderngl.CULL_FACE); ctx.front_face = 'cw'
                P['isOutline'].value = 1; P['outline'].value = ow; P['outlineColor'].value = tuple(o.get('outlineColor', mt.get('outlineColorFactor', [0, 0, 0])))
                vao.render(); ctx.front_face = 'ccw'; ctx.disable(moderngl.CULL_FACE)
            vao.release(); vbo.release(); ibo.release()
        img = Image.frombytes('RGBA', self.fbo.size, self.fbo.color_attachments[0].read()).transpose(Image.FLIP_TOP_BOTTOM)
        return img.resize((self.w, self.h), Image.LANCZOS)

def over(img, bg):
    b = Image.new('RGBA', img.size, bg) if isinstance(bg, tuple) else bg.resize(img.size).convert('RGBA')
    return Image.alpha_composite(b, img)
