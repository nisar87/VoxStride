"""Contact sheets: variants side by side on the reference lavender background, with labels (Pillow)."""
import sys, os
from PIL import Image, ImageDraw, ImageFont

def font(sz):
    for f in ('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf',):
        if os.path.exists(f): return ImageFont.truetype(f, sz)
    return ImageFont.load_default()

def compose(rows, out, cell=(300, 375), bg_top=(58, 40, 96), bg_bottom=(150, 120, 200)):
    """rows: [(row label, [(caption, path or None), ...]), ...]"""
    cols = max(len(r[1]) for r in rows); W = 140 + cols * (cell[0] + 8); H = len(rows) * (cell[1] + 34) + 10
    img = Image.new('RGB', (W, H), (20, 16, 30)); d = ImageDraw.Draw(img); f, fs = font(15), font(13)
    for ri, (label, items) in enumerate(rows):
        y = 10 + ri * (cell[1] + 34); d.text((10, y + cell[1] // 2), label, fill=(230, 220, 255), font=f)
        for ci, (cap, path) in enumerate(items):
            x = 140 + ci * (cell[0] + 8)
            g = Image.new('RGB', cell)
            gd = ImageDraw.Draw(g)
            for yy in range(cell[1]):
                t = yy / cell[1]; gd.line([(0, yy), (cell[0], yy)], fill=tuple(int(bg_top[k] * (1 - t) + bg_bottom[k] * t) for k in range(3)))
            if path and os.path.exists(path):
                p = Image.open(path).convert('RGBA'); p.thumbnail(cell)
                g.paste(p, ((cell[0] - p.width) // 2, (cell[1] - p.height) // 2), p)
            img.paste(g, (x, y)); d.text((x + 4, y + cell[1] + 4), cap, fill=(220, 210, 245), font=fs)
    img.save(out); return out
