"""Builds the companion characters.

  python3 build.py            -> writes src/VoxStride.Desktop/Characters/<id>.xaml (what the app loads)
  python3 build.py --preview  -> also writes preview PNGs (expressions and gestures) to /tmp/character-previews
"""
import math, os, subprocess, sys
import xml.etree.ElementTree as ET
from art import character, VISEMES, HANDS, SH_L, SH_R, SH_Y
from characters import ALL
from svgxaml import svg_to_xaml

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
OUT = os.path.join(ROOT, 'src', 'VoxStride.Desktop', 'Characters')
NS = '{http://www.w3.org/2000/svg}'
ET.register_namespace('', 'http://www.w3.org/2000/svg')

REQUIRED = {'head', 'hairBack', 'faceBase', 'eyeL', 'eyeR', 'irisL', 'irisR', 'eyeOpenL', 'eyeOpenR', 'eyeHappyL', 'eyeHappyR',
            'eyeClosedL', 'eyeClosedR', 'browL', 'browR', 'mouth', 'armL', 'armR', 'foreL', 'foreR', 'blushL', 'blushR', 'fringe'}
REQUIRED |= {f'mouth_{v}' for v in VISEMES} | {f'hand{s}_{h}' for s in 'LR' for h in HANDS}

UPPER, FORE = 34, 32

def solve(sx, sy, hx, hy, out):
    dx, dy = hx - sx, hy - sy
    d = max(abs(UPPER - FORE) + 0.5, min(math.hypot(dx, dy), UPPER + FORE - 0.01))
    to = math.atan2(-dx, dy)
    inner = math.acos(max(-1, min(1, (UPPER**2 + d*d - FORE**2) / (2 * UPPER * d))))
    best = None
    for sign in (-1, 1):
        up = to + sign * inner
        ex, ey = sx - math.sin(up) * UPPER, sy + math.cos(up) * UPPER
        score = (ex - sx) * out + ey * 0.01
        if best is None or score > best[0]:
            best = (score, up, math.atan2(-(hx - ex), hy - ey) - up)
    return math.degrees(best[1]), math.degrees(best[2])

def pose_svg(svg, pose):
    """pose: {'show': [...ids], 'hide': [...], 'rot': {id: deg}, 'move': {id: (x,y)}, 'scale': {id: (sx,sy)}, 'handL': (x,y), 'handR': (x,y)}"""
    root = ET.fromstring(svg)
    by = {el.get('id'): el for el in root.iter() if el.get('id')}
    p = dict(pose)
    rot = dict(p.get('rot', {}))
    p.setdefault('handL', (79, 287)); p.setdefault('handR', (161, 287))   # CompanionMotion's resting hands
    for side, sx, out in (('L', SH_L, -1), ('R', SH_R, 1)):
        if 'hand' + side in p:
            s, e = solve(sx, SH_Y, *p['hand' + side], out)
            rot['arm' + side], rot['fore' + side] = s, e
    for i in p.get('hide', []):
        by[i].set('display', 'none')
    for i in p.get('show', []):
        by[i].attrib.pop('display', None)
    ids = set(rot) | set(p.get('move', {})) | set(p.get('scale', {}))
    for i in ids:
        el = by[i]
        px, py = (float(v) for v in (el.get('data-pivot') or '120,150').split(','))
        t = ''
        if i in p.get('move', {}):
            t += 'translate({},{}) '.format(*p['move'][i])
        if i in rot:
            t += f'rotate({rot[i]} {px} {py}) '
        if i in p.get('scale', {}):
            sx_, sy_ = p['scale'][i]
            t += f'translate({px},{py}) scale({sx_},{sy_}) translate({-px},{-py})'
        el.set('transform', t.strip())
    return ET.tostring(root, encoding='unicode')

EXPRESSIONS = {
    'neutral': {},
    'smile': {'hide': ['mouth_rest'], 'show': ['mouth_smile']},
    'talk A': {'hide': ['mouth_rest'], 'show': ['mouth_a'], 'rot': {'head': -3}},
    'talk E': {'hide': ['mouth_rest'], 'show': ['mouth_e']},
    'talk O': {'hide': ['mouth_rest'], 'show': ['mouth_o'], 'move': {'browL': (0, -2), 'browR': (0, -2)}},
    'laugh': {'hide': ['mouth_rest', 'eyeOpenL', 'eyeOpenR'], 'show': ['mouth_laugh', 'eyeHappyL', 'eyeHappyR'], 'rot': {'head': 4}},
    'sad': {'hide': ['mouth_rest'], 'show': ['mouth_sad'], 'rot': {'browL': -8, 'browR': 8, 'head': -3}, 'move': {'browL': (0, 1), 'browR': (0, 1), 'irisL': (0, 2), 'irisR': (0, 2)}},
    'surprised': {'hide': ['mouth_rest'], 'show': ['mouth_o'], 'move': {'browL': (0, -5), 'browR': (0, -5)}, 'scale': {'eyeOpenL': (1.05, 1.12), 'eyeOpenR': (1.05, 1.12)}},
    'asleep': {'hide': ['eyeOpenL', 'eyeOpenR'], 'show': ['eyeClosedL', 'eyeClosedR'], 'rot': {'head': 7}},
    'wave': {'hide': ['mouth_rest', 'handR_relaxed'], 'show': ['mouth_big', 'handR_open'], 'handR': (192, 166), 'rot': {'head': -4}},
    'thinking': {'hide': ['handR_relaxed'], 'show': ['handR_point'], 'handR': (176, 194), 'move': {'irisL': (2, -3.5), 'irisR': (2, -3.5)}, 'rot': {'head': 5, 'browR': -6}},
    'thumbs up': {'hide': ['mouth_rest', 'handR_relaxed'], 'show': ['mouth_smile', 'handR_thumb'], 'handR': (190, 204)},
}

def main():
    os.makedirs(OUT, exist_ok=True)
    preview = '--preview' in sys.argv
    pdir = '/tmp/character-previews'
    os.makedirs(pdir, exist_ok=True)
    for L in ALL:
        svg = character(L, preview_bg=False)
        xaml, names = svg_to_xaml(svg, L.id)
        missing = REQUIRED - names
        if missing:
            raise SystemExit(f'{L.id}: missing layers {sorted(missing)}')
        with open(os.path.join(OUT, f'{L.id}.xaml'), 'w', encoding='utf-8') as f:
            f.write(xaml)
        print(f'{L.id}: {len(xaml)//1024} KB XAML, {len(names)} named layers')
        if preview:
            full = character(L, preview_bg=True)
            for name, pose in EXPRESSIONS.items():
                fn = os.path.join(pdir, f'{L.id}-{name.replace(" ", "_")}.svg')
                open(fn, 'w').write(pose_svg(full, pose))
                subprocess.run(['rsvg-convert', '-w', '360', fn, '-o', fn[:-4] + '.png'], check=True)

def premium_all():
    """Premium illustrated mode: same rig, richer art (tools/CharacterArt/premium.py). Nova has her own premium design;
    the others get the premium face, eyes, lips and shading on their own hair and outfits."""
    import premium
    pout = os.path.join(OUT, 'Premium'); os.makedirs(pout, exist_ok=True)
    for L in ALL:
        PL = premium.NOVA if L.id == 'nova' else L
        xaml, names = svg_to_xaml(premium.character(PL, preview_bg=False), 'p' + L.id)
        missing = REQUIRED - names
        if missing:
            raise SystemExit(f'premium {L.id}: missing layers {sorted(missing)}')
        with open(os.path.join(pout, f'{L.id}.xaml'), 'w', encoding='utf-8') as f:
            f.write(xaml)
        print(f'premium {L.id}: {len(xaml)//1024} KB XAML')
        if '--preview' in sys.argv:
            fn = f'/tmp/character-previews/premium-{L.id}.svg'
            open(fn, 'w').write(premium.character(PL, preview_bg=True))
            subprocess.run(['rsvg-convert', '-w', '360', fn, '-o', fn[:-4] + '.png'], check=True)

if __name__ == '__main__':
    main()
    premium_all()
