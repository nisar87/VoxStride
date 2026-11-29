"""Headless renderer for artistic 2.5D packages (OpenGL/EGL): premultiplied alpha, draw order, masks.
Mirrors the runtime renderer's rules so art and rigs can be checked frame by frame. Dev tool."""
import numpy as np, moderngl
from PIL import Image
from rigkit import evaluate

VS = '''#version 330
uniform vec2 canvas; uniform vec2 offset; uniform float scale;
in vec2 pos; in vec2 uv; out vec2 vUV;
void main(){ vec2 p = (pos * scale + offset) / canvas * 2.0 - 1.0; gl_Position = vec4(p.x, -p.y, 0.0, 1.0); vUV = uv; }'''
FS = '''#version 330
uniform sampler2D atlas; uniform sampler2D maskTex; uniform int useMask; uniform float opacity; uniform vec2 target;
in vec2 vUV; out vec4 o;
void main(){ vec4 c = texture(atlas, vUV) * opacity;                 // atlas is premultiplied
  if (useMask == 1) c *= texture(maskTex, gl_FragCoord.xy / target).a;
  o = c; }'''

class Renderer2D:
    def __init__(self, manifest, atlas, w, h):
        self.m = manifest; self.w, self.h = w, h
        self.ctx = moderngl.create_standalone_context(backend='egl')
        a = atlas.astype(np.float32) / 255; a[..., :3] *= a[..., 3:4]               # premultiply at upload
        self.tex = self.ctx.texture((atlas.shape[1], atlas.shape[0]), 4, (a * 255 + 0.5).astype(np.uint8).tobytes())
        self.tex.build_mipmaps(); self.tex.filter = (moderngl.LINEAR_MIPMAP_LINEAR, moderngl.LINEAR)
        self.prog = self.ctx.program(vertex_shader=VS, fragment_shader=FS)
        self.fbo = self.ctx.simple_framebuffer((w, h), components=4)
        self.mtex = self.ctx.texture((w, h), 4); self.mfbo = self.ctx.framebuffer(color_attachments=[self.mtex])
        self.ids = {p['id']: i for i, p in enumerate(manifest['parts'])}

    def _draw(self, part, pos, op):
        uv = np.array(part['uvs'], np.float32).reshape(-1, 2)
        vbo = self.ctx.buffer(np.concatenate([pos, uv], 1).astype(np.float32).tobytes())
        ibo = self.ctx.buffer(np.array(part['indices'], np.int32).tobytes())
        vao = self.ctx.vertex_array(self.prog, [(vbo, '2f 2f', 'pos', 'uv')], ibo)
        self.prog['opacity'].value = op; vao.render(); vao.release(); vbo.release(); ibo.release()

    def render(self, values, scale=1.0, offset=(0, 0), bg=None):
        ev = evaluate(self.m, values); P = self.prog
        P['canvas'].value = (self.w, self.h); P['scale'].value = scale; P['offset'].value = tuple(offset); P['target'].value = (self.w, self.h)
        self.ctx.enable(moderngl.BLEND); self.ctx.blend_func = (moderngl.ONE, moderngl.ONE_MINUS_SRC_ALPHA)
        self.tex.use(0); P['atlas'].value = 0; P['maskTex'].value = 1
        self.fbo.use(); self.fbo.clear(0, 0, 0, 0)
        for part, pos, op in ev:
            if op <= 0: continue
            if part.get('mask'):
                mp, mpos, _ = ev[self.ids[part['mask']]]
                self.mfbo.use(); self.mfbo.clear(0, 0, 0, 0); P['useMask'].value = 0; self._draw(mp, mpos, 1.0)
                self.fbo.use(); self.mtex.use(1); P['useMask'].value = 1
            else: P['useMask'].value = 0
            self._draw(part, pos, op)
        img = np.frombuffer(self.fbo.read(components=4), np.uint8).reshape(self.h, self.w, 4)[::-1]
        im = Image.fromarray(img.copy(), 'RGBA')
        # stored premultiplied -> straight for PNG
        a = np.asarray(im).astype(np.float32); al = np.maximum(a[..., 3:4], 1) / 255
        a[..., :3] = np.clip(a[..., :3] / al, 0, 255); im = Image.fromarray(a.astype(np.uint8), 'RGBA')
        if bg is not None: b = Image.new('RGBA', im.size, bg); im = Image.alpha_composite(b, im)
        return im
