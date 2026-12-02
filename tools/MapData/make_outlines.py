"""Builds src/VoxStride.Core/Creative/Data/outlines-ne50m.txt.gz from Natural Earth 1:50m (public domain).

Input: ne_50m_admin_0_countries.geojson and ne_50m_admin_0_breakaway_disputed_areas.geojson from
https://github.com/nvkelso/natural-earth-vector (geojson/). Run:
    python3 -I tools/MapData/make_outlines.py <geojson dir> <out file>
Format (UTF-8 text, gzip): one record per line, tab separated:
    C|D  code  name  alt-names(;)  label-lon,label-lat  note  rings
rings: ring;ring;... each ring 'x,y x,y ...' in hundredths of a degree, first point absolute, then deltas.
Outer rings only (NE 50m country holes are negligible at this scale). Douglas-Peucker at 0.02 degrees.
"""
import gzip, json, os, sys

TOL = 0.02

def dp(pts, tol):
    if len(pts) < 4: return pts
    keep = [False] * len(pts); keep[0] = keep[-1] = True
    stack = [(0, len(pts) - 1)]
    while stack:
        a, b = stack.pop()
        (x1, y1), (x2, y2) = pts[a], pts[b]
        dx, dy = x2 - x1, y2 - y1; n = (dx * dx + dy * dy) ** 0.5
        best, idx = -1, -1
        for i in range(a + 1, b):
            x, y = pts[i]
            d = abs(dy * (x - x1) - dx * (y - y1)) / n if n else ((x - x1) ** 2 + (y - y1) ** 2) ** 0.5
            if d > best: best, idx = d, i
        if best > tol: keep[idx] = True; stack += [(a, idx), (idx, b)]
    return [p for p, k in zip(pts, keep) if k]

def enc(ring):
    q = [(round(x * 100), round(y * 100)) for x, y in dp(ring, TOL)]
    out = []
    for p in q:
        if not out or p != out[-1]: out.append(p)
    if len(out) < 4: return None
    s = [f"{out[0][0]},{out[0][1]}"] + [f"{b[0]-a[0]},{b[1]-a[1]}" for a, b in zip(out, out[1:])]
    return " ".join(s)

def rings(g):
    polys = g["coordinates"] if g["type"] == "MultiPolygon" else [g["coordinates"]]
    return [p[0] for p in polys]

def clean(s): return (s or "").replace("\t", " ").replace("\n", " ").replace(";", ",")

def main(src, dst):
    lines = []
    for kind, fn in (("C", "ne_50m_admin_0_countries.geojson"), ("D", "ne_50m_admin_0_breakaway_disputed_areas.geojson")):
        for f in json.load(open(os.path.join(src, fn), encoding="utf-8"))["features"]:
            p = f["properties"]
            rs = [r for r in (enc(x) for x in rings(f["geometry"])) if r]
            if not rs: continue
            code = p.get("ADM0_A3") or ""
            alts = sorted({clean(p.get(k)) for k in ("NAME_LONG", "FORMAL_EN", "ISO_A3", "ADMIN", "NAME_EN", "BRK_NAME") if p.get(k) and p.get(k) != "-99"})
            lx, ly = p.get("LABEL_X"), p.get("LABEL_Y")
            label = f"{lx:.3f},{ly:.3f}" if isinstance(lx, (int, float)) and isinstance(ly, (int, float)) else ""
            note = clean(p.get("NOTE_BRK") or "") if kind == "D" else ""
            name = clean(p.get("BRK_NAME") if kind == "D" else p.get("NAME"))
            lines.append("\t".join([kind, code, name, ";".join(alts), label, note, ";".join(rs)]))
    data = ("# Natural Earth 1:50m admin-0 countries and breakaway/disputed areas, public domain (naturalearthdata.com).\n"
            "# De facto lines as published by Natural Earth; simplified to 0.02 degrees. Built by tools/MapData/make_outlines.py.\n"
            + "\n".join(lines) + "\n").encode("utf-8")
    with gzip.GzipFile(dst, "wb", compresslevel=9, mtime=0) as g: g.write(data)
    print(f"{len(lines)} records, {len(data)} bytes raw, {os.path.getsize(dst)} bytes gz")

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
