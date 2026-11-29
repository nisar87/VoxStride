"""Rewrites a GLB: replaces images, appends meshes/nodes/materials, and repacks the binary chunk."""
import json, struct, io
import numpy as np

class GlbEditor:
    def __init__(self, path):
        b = open(path, 'rb').read()
        n = struct.unpack('<I', b[12:16])[0]
        self.j = json.loads(b[20:20 + n]); off = 20 + n
        ln = struct.unpack('<I', b[off:off + 4])[0]
        bin_ = b[off + 8:off + 8 + ln]
        self.views = []
        for v in self.j['bufferViews']:
            o = v.get('byteOffset', 0); self.views.append(bytes(bin_[o:o + v['byteLength']]))

    def view_bytes(self, i): return self.views[i]

    def set_image(self, index, png_bytes, mime='image/png'):
        im = self.j['images'][index]; self.views[im['bufferView']] = png_bytes; im['mimeType'] = mime

    def add_view(self, data, target=None, stride=None):
        v = {'buffer': 0, 'byteLength': len(data)}
        if target: v['target'] = target
        if stride: v['byteStride'] = stride
        self.j['bufferViews'].append(v); self.views.append(bytes(data)); return len(self.views) - 1

    def add_accessor(self, arr, ctype, type_, target=None, minmax=False):
        arr = np.ascontiguousarray(arr)
        vi = self.add_view(arr.tobytes(), target)
        a = {'bufferView': vi, 'componentType': ctype, 'count': int(arr.shape[0]), 'type': type_}
        if minmax: a['min'] = arr.min(0).tolist(); a['max'] = arr.max(0).tolist()
        self.j['accessors'].append(a); return len(self.j['accessors']) - 1

    def add_image(self, png_bytes, name):
        vi = self.add_view(png_bytes)
        self.j['images'].append({'bufferView': vi, 'mimeType': 'image/png', 'name': name})
        self.j.setdefault('textures', []).append({'source': len(self.j['images']) - 1, 'sampler': 0})
        return len(self.j['textures']) - 1

    def save(self, path):
        out = bytearray()
        for v, data in zip(self.j['bufferViews'], self.views):
            while len(out) % 4: out.append(0)
            v['byteOffset'] = len(out); v['byteLength'] = len(data); out += data
        while len(out) % 4: out.append(0)
        self.j['buffers'] = [{'byteLength': len(out)}]
        js = json.dumps(self.j, separators=(',', ':'), ensure_ascii=False).encode('utf-8')
        js += b' ' * ((4 - len(js) % 4) % 4)
        total = 12 + 8 + len(js) + 8 + len(out)
        with open(path, 'wb') as f:
            f.write(struct.pack('<III', 0x46546C67, 2, total))
            f.write(struct.pack('<II', len(js), 0x4E4F534A)); f.write(js)
            f.write(struct.pack('<II', len(out), 0x004E4942)); f.write(out)
        return total
