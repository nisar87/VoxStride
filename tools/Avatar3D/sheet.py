"""Renders a PoseDump JSON as a labelled contact sheet."""
import sys, json
sys.path.insert(0, __file__.rsplit('/', 1)[0])
from vrm import Glb, Model, pose_from_dump
from preview import Renderer, over
from PIL import Image, ImageDraw
model_path, dump, out = sys.argv[1], sys.argv[2], sys.argv[3]
cols = int(sys.argv[4]) if len(sys.argv) > 4 else 6
m = Model(Glb(model_path)); d = json.load(open(dump))
r = Renderer(m, 300, 380)
hy = float(m.world()[m.bones['head']][1, 3])
cam = dict(eye=(0, hy - 0.16, 1.55), at=(0, hy - 0.18, 0), fov=34)
tiles = []
for f, lab in zip(d['frames'], d['labels']):
    img = over(r.render(pose_from_dump(m, f['w'], f['m']), **cam), (92, 104, 150, 255))
    ImageDraw.Draw(img).text((8, 6), f"{lab} {f['g'] if f['g'] != 'None' else ''}", fill=(255, 255, 255))
    tiles.append(img)
rows = (len(tiles) + cols - 1) // cols
sheet = Image.new('RGBA', (cols * 300, rows * 380), (60, 60, 80, 255))
for i, t in enumerate(tiles): sheet.paste(t, ((i % cols) * 300, (i // cols) * 380))
sheet.save(out); print(out, sheet.size)
