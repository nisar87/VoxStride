"""Converts the small SVG subset used by the character art into WPF XAML.

Supported: <defs> with linearGradient / radialGradient (objectBoundingBox) and
filter (one feGaussianBlur), <g id data-pivot="x,y" data-cache="1" clip-path>,
<path>, <circle>, <ellipse>, <rect rx>, <clipPath>. Every <g id> becomes a named
Canvas with a TransformGroup: <id>_s (scale), <id>_r (rotate) around its pivot,
then <id>_t (translate), so the renderer can pose it without knowing the art.
"""
import re
import xml.etree.ElementTree as ET

NS = '{http://www.w3.org/2000/svg}'

def _color(c, opacity=1.0):
    if c is None or c == 'none':
        return None
    c = c.strip()
    if c.startswith('#') and len(c) == 4:
        c = '#' + ''.join(ch * 2 for ch in c[1:])
    named = {'white': '#FFFFFF', 'black': '#000000'}
    c = named.get(c.lower(), c)
    if not re.fullmatch(r'#[0-9A-Fa-f]{6}', c):
        raise ValueError('unsupported colour ' + c)
    a = max(0, min(255, round(opacity * 255)))
    return f'#{a:02X}{c[1:].upper()}'

def _num(v, d=0.0):
    return float(v) if v not in (None, '') else d

def _fmt(v):
    s = f'{v:.3f}'.rstrip('0').rstrip('.')
    return s if s not in ('-0', '') else '0'

class Converter:
    def __init__(self, root):
        self.root = root
        self.brushes = {}   # id -> xaml
        self.blur = {}      # filter id -> radius
        self.clips = {}     # clip id -> geometry
        self.names = set()
        for d in root.iter(NS + 'defs'):
            for el in d:
                self._def(el)
        for cp in root.iter(NS + 'clipPath'):
            self.clips[cp.get('id')] = self._geometry(list(cp)[0])

    def _def(self, el):
        tag = el.tag.replace(NS, '')
        if tag in ('linearGradient', 'radialGradient'):
            stops = []
            for s in el.findall(NS + 'stop'):
                stops.append(f'<GradientStop Offset="{_fmt(_num(s.get("offset")))}" Color="{_color(s.get("stop-color"), _num(s.get("stop-opacity"), 1))}"/>')
            if tag == 'linearGradient':
                head = (f'<LinearGradientBrush x:Key="{el.get("id")}" StartPoint="{_fmt(_num(el.get("x1"), 0))},{_fmt(_num(el.get("y1"), 0))}" '
                        f'EndPoint="{_fmt(_num(el.get("x2"), 1))},{_fmt(_num(el.get("y2"), 0))}">')
                tail = '</LinearGradientBrush>'
            else:
                cx, cy, r = _num(el.get('cx'), .5), _num(el.get('cy'), .5), _num(el.get('r'), .5)
                fx, fy = _num(el.get('fx'), cx), _num(el.get('fy'), cy)
                head = (f'<RadialGradientBrush x:Key="{el.get("id")}" Center="{_fmt(cx)},{_fmt(cy)}" RadiusX="{_fmt(r)}" RadiusY="{_fmt(r)}" '
                        f'GradientOrigin="{_fmt(fx)},{_fmt(fy)}">')
                tail = '</RadialGradientBrush>'
            self.brushes[el.get('id')] = head + ''.join(stops) + tail
        elif tag == 'filter':
            b = el.find(NS + 'feGaussianBlur')
            self.blur[el.get('id')] = _num(b.get('stdDeviation')) * 2.2

    def _ref(self, v):
        m = re.fullmatch(r'url\(#(.+)\)', v or '')
        return m.group(1) if m else None

    def _paint(self, v, opacity):
        r = self._ref(v)
        if r:
            if opacity < 0.999:
                return None, opacity  # opacity applied on the element instead
            return '{StaticResource ' + r + '}', 1.0
        return _color(v, opacity), 1.0

    def _geometry(self, el):
        tag = el.tag.replace(NS, '')
        if tag == 'path':
            return el.get('d').replace('\n', ' ')
        if tag == 'circle':
            cx, cy, r = _num(el.get('cx')), _num(el.get('cy')), _num(el.get('r'))
            return f'M{_fmt(cx - r)},{_fmt(cy)} A{_fmt(r)},{_fmt(r)} 0 1 1 {_fmt(cx + r)},{_fmt(cy)} A{_fmt(r)},{_fmt(r)} 0 1 1 {_fmt(cx - r)},{_fmt(cy)} Z'
        if tag == 'ellipse':
            cx, cy, rx, ry = (_num(el.get(k)) for k in ('cx', 'cy', 'rx', 'ry'))
            return f'M{_fmt(cx - rx)},{_fmt(cy)} A{_fmt(rx)},{_fmt(ry)} 0 1 1 {_fmt(cx + rx)},{_fmt(cy)} A{_fmt(rx)},{_fmt(ry)} 0 1 1 {_fmt(cx - rx)},{_fmt(cy)} Z'
        if tag == 'rect':
            x, y, w, h = (_num(el.get(k)) for k in ('x', 'y', 'width', 'height'))
            rx = _num(el.get('rx'))
            rx = min(rx, w / 2, h / 2)
            if rx <= 0:
                return f'M{_fmt(x)},{_fmt(y)} H{_fmt(x + w)} V{_fmt(y + h)} H{_fmt(x)} Z'
            k = rx
            return (f'M{_fmt(x + k)},{_fmt(y)} H{_fmt(x + w - k)} A{_fmt(k)},{_fmt(k)} 0 0 1 {_fmt(x + w)},{_fmt(y + k)} '
                    f'V{_fmt(y + h - k)} A{_fmt(k)},{_fmt(k)} 0 0 1 {_fmt(x + w - k)},{_fmt(y + h)} H{_fmt(x + k)} '
                    f'A{_fmt(k)},{_fmt(k)} 0 0 1 {_fmt(x)},{_fmt(y + h - k)} V{_fmt(y + k)} A{_fmt(k)},{_fmt(k)} 0 0 1 {_fmt(x + k)},{_fmt(y)} Z')
        raise ValueError('unsupported shape ' + tag)

    def _shape(self, el, ind):
        op = _num(el.get('opacity'), 1)
        fill_op = _num(el.get('fill-opacity'), 1)
        stroke_op = _num(el.get('stroke-opacity'), 1)
        fill = el.get('fill', '#000000' if el.get('stroke') in (None, 'none') else 'none')
        attrs = [f'Data="{self._geometry(el)}"']
        fb, extra = self._paint(fill, fill_op) if fill != 'none' else (None, 1)
        if fb is None and fill != 'none':
            fb = '{StaticResource ' + self._ref(fill) + '}'
            op *= fill_op
        if fb:
            attrs.append(f'Fill="{fb}"')
        stroke = el.get('stroke')
        if stroke and stroke != 'none':
            sb, _ = self._paint(stroke, stroke_op)
            if sb is None:
                sb = '{StaticResource ' + self._ref(stroke) + '}'
                op *= stroke_op
            attrs.append(f'Stroke="{sb}" StrokeThickness="{_fmt(_num(el.get("stroke-width"), 1))}"')
            if el.get('stroke-linecap') == 'round':
                attrs.append('StrokeStartLineCap="Round" StrokeEndLineCap="Round"')
            if el.get('stroke-linejoin') == 'round':
                attrs.append('StrokeLineJoin="Round"')
        if op < 0.999:
            attrs.append(f'Opacity="{_fmt(op)}"')
        if el.get('id'):
            attrs.append(f'x:Name="{el.get("id")}"')
            self.names.add(el.get('id'))
        f = self._ref(el.get('filter'))
        if f:
            return ind + f'<Path {" ".join(attrs)}><Path.Effect><BlurEffect Radius="{_fmt(self.blur[f])}" KernelType="Gaussian"/></Path.Effect></Path>\n'
        return ind + f'<Path {" ".join(attrs)}/>\n'

    def _group(self, el, ind):
        gid = el.get('id')
        attrs = []
        out = ''
        if gid:
            attrs.append(f'x:Name="{gid}"')
            self.names.add(gid)
        op = _num(el.get('opacity'), 1)
        if op < 0.999:
            attrs.append(f'Opacity="{_fmt(op)}"')
        if el.get('display') == 'none':
            attrs.append('Visibility="Collapsed"')
        if el.get('data-cache') == '1':
            attrs.append('CacheMode="{StaticResource Cache}"')
        out += ind + f'<Canvas {" ".join(attrs)}>\n'
        clip = self._ref(el.get('clip-path'))
        if clip:
            out += ind + f'  <Canvas.Clip><PathGeometry Figures="{self.clips[clip]}"/></Canvas.Clip>\n'
        if gid:
            px, py = (float(v) for v in (el.get('data-pivot') or '120,150').split(','))
            out += (ind + f'  <Canvas.RenderTransform><TransformGroup>'
                    f'<ScaleTransform x:Name="{gid}_s" CenterX="{_fmt(px)}" CenterY="{_fmt(py)}"/>'
                    f'<RotateTransform x:Name="{gid}_r" CenterX="{_fmt(px)}" CenterY="{_fmt(py)}"/>'
                    f'<TranslateTransform x:Name="{gid}_t"/></TransformGroup></Canvas.RenderTransform>\n')
        for ch in el:
            out += self._node(ch, ind + '  ')
        out += ind + '</Canvas>\n'
        return out

    def _node(self, el, ind):
        tag = el.tag.replace(NS, '')
        if tag in ('defs', 'clipPath', 'title', 'desc'):
            return ''
        if tag == 'g':
            return self._group(el, ind)
        if tag == 'rect' and el.get('data-preview') == '1':
            return ''  # preview backdrop only
        return self._shape(el, ind)

    def convert(self, name):
        body = ''.join(self._node(ch, '  ') for ch in self.root)
        res = '\n'.join('    ' + b for b in self.brushes.values())
        return (f'<!-- Generated by tools/CharacterArt/build.py from the "{name}" art. Do not edit by hand. -->\n'
                '<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
                'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="300">\n'
                '  <Canvas.Resources>\n    <BitmapCache x:Key="Cache" RenderAtScale="1.5" SnapsToDevicePixels="False"/>\n'
                + res + '\n  </Canvas.Resources>\n' + body + '</Canvas>\n')

def svg_to_xaml(svg_text, name):
    root = ET.fromstring(svg_text)
    c = Converter(root)
    return c.convert(name), c.names
