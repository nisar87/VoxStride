"""Artwork-request ZIPs for an image generator (ChatGPT): one folder per requested image with a copy-paste prompt, an
annotated guide, a magnified "before" crop and the acceptance checks. Instructions come from
docs/characters/OUTSTANDING_ARTWORK_REQUESTS.md, pixel areas from the character profile (the same areas kit_check uses).

    python3 -I tools/AvatarArt/make_request_batches.py <out-dir> [--profile nova]
"""
import argparse, hashlib, io, os, re, sys, zipfile
from PIL import Image, ImageDraw, ImageFont, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, HERE)
import kit_spec, composite

BATCHES = {
    "A_Facial_Artwork": ["mouth_A", "mouth_O", "mouth_E", "mouth_FV", "mouth_smile_open", "eyes_wide", "concerned"],
    "B_Body_Artwork": ["arms_removed", "hair_back", "wave", "thumbs_up", "talk_hand", "pendant_removed"],
}
REFS_B = ["13_Hand_Gestures_Detail.jpg", "04_Expressions_Gestures_and_Key_Poses.jpg", "14_Character_States_Detail.jpg"]
REFS_A = ["12_Facial_Expressions_Detail.jpg"]
KIND_RULES = {
    "face": "Transparency must stay exactly the master's. Only the edit area may change. The pipeline's composite step keeps the master's own pixels everywhere outside the area, so small drift elsewhere in ChatGPT's image is harmless; drift INSIDE the area (face shape, skin tone, lighting) is not.",
    "body-pose": "Deliver a TRANSPARENT PNG. Inside the edit area the silhouette may change (the moved arm and hand); outside it nothing may change. No background, no extra hands or fingers, nothing cropped at the canvas edge.",
    "body-layer": "Deliver a TRANSPARENT PNG. Inside the edit area pixels may only be repainted or become transparent - never added where the master is transparent. Outside the area nothing changes.",
    "separate-layer": "Deliver a TRANSPARENT PNG on the same 1024x1536 canvas containing ONLY the requested layer (no face, body, accessories or background).",
}
CHECKS = {
    "face": ["1024 x 1536 PNG, same framing as the master (no crop, zoom or shift beyond a few pixels)",
             "only the named feature changed; face identity, skin, hair, headphones, pendant, lighting identical",
             "`composite.py` + `charkit.py check` report OK (exact composite, area really changed)",
             "in the animated recording: no second lip outline, no dark jagged edges, colours match the neutral face"],
    "body-pose": ["1024 x 1536 transparent PNG, same framing", "five anatomically correct fingers, correct wrist/elbow/shoulder",
                  "sleeve, cuff and jacket trim match the master", "raised hand fully inside the canvas",
                  "`charkit.py check` reports OK (silhouette changes only inside the area)",
                  "in the animated recording: the arm moves smoothly from rest into this pose without the body changing"],
    "body-layer": ["1024 x 1536 transparent PNG, same framing", "removed parts leave believable, consistent clothing/skin behind them",
                   "no pixels added where the master is transparent", "`charkit.py check` reports OK"],
    "separate-layer": ["1024 x 1536 transparent PNG", "only the back hair, at the master's position, scale, colour and lighting",
                       "no face, neck, body, headphones or background", "in the recording: hair moves behind the head without gaps"],
}


def font(n):
    p = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
    return ImageFont.truetype(p, n) if os.path.exists(p) else ImageFont.load_default()


def parse_requests(doc, prefix):
    """{suffix: (area text, instruction)} and the shared face/body instructions from the requests document."""
    text = open(doc, encoding="utf-8").read(); rows = {}
    for m in re.finditer(r"^\| `" + re.escape(prefix) + r"_([A-Za-z_]+)\.png` \| ([^|]+) \| (.+?) \|\s*$", text, re.M):
        rows[m.group(1)] = (m.group(2).strip(), m.group(3).strip())
    def section(title):
        i = text.index(title); j = text.index("\n\n", i + len(title) + 2); return text[i + len(title):j].strip()
    return rows, section("### Face edits — shared instruction"), section("### Body kit — shared instruction")


def guide(master, box, label):
    W, H = master.size; base = Image.new("RGBA", master.size, (205, 205, 210, 255)); base.alpha_composite(master)
    dim = Image.new("RGBA", master.size, (0, 0, 0, 140)); x0, y0, x1, y1 = box
    hole = Image.new("L", master.size, 255); ImageDraw.Draw(hole).rectangle([x0, y0, x1, y1], fill=0); dim.putalpha(hole.point(lambda v: 140 if v else 0))
    base.alpha_composite(dim); d = ImageDraw.Draw(base)
    d.rectangle([x0, y0, x1, y1], outline=(255, 40, 60, 255), width=4)
    d.rectangle([0, 0, W, 54], fill=(20, 16, 30, 230)); d.text((14, 12), label, fill=(255, 255, 255), font=font(26))
    d.text((x0 + 6, max(58, y0 - 30)), f"edit area x {x0}-{x1}, y {y0}-{y1}", fill=(255, 220, 90), font=font(20))
    return base.convert("RGB")


def before_crop(master, box, scale=3):
    x0, y0, x1, y1 = box; pad = 20; c = (max(0, x0 - pad), max(0, y0 - pad), min(master.width, x1 + pad), min(master.height, y1 + pad))
    b = Image.new("RGBA", master.size, (205, 205, 210, 255)); b.alpha_composite(master); im = b.crop(c)
    if im.width * scale <= 1600: im = im.resize((im.width * scale, im.height * scale), Image.LANCZOS)
    return im.convert("RGB")


def png(im):
    bio = io.BytesIO(); im.save(bio, "PNG", optimize=True); return bio.getvalue()


def build(out_dir, profile="nova"):
    prof = kit_spec.load_profile(profile); name = prof.data.get("displayName", prof.id.title())
    master_path = os.path.join(ROOT, "art", "characters", prof.id, "master", prof.master)
    master_bytes = open(master_path, "rb").read(); master = Image.open(io.BytesIO(master_bytes)).convert("RGBA")
    sha = hashlib.sha256(master_bytes).hexdigest()
    rows, face_shared, body_shared = parse_requests(os.path.join(ROOT, "docs", "characters", "OUTSTANDING_ARTWORK_REQUESTS.md"), prof.prefix)
    os.makedirs(out_dir, exist_ok=True); made = []
    for batch, suffixes in BATCHES.items():
        zpath = os.path.join(out_dir, f"{name}_Batch_{batch}.zip")
        with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr(f"master/{prof.master}", master_bytes)
            z.writestr("master/SHA256.txt", f"{sha}  {prof.master}\n")
            idx = []
            for n, suffix in enumerate(suffixes, 1):
                if suffix not in rows: raise SystemExit(f"no request row for {prof.prefix}_{suffix}.png in OUTSTANDING_ARTWORK_REQUESTS.md")
                area_text, instr = rows[suffix]; kind = prof.kind(suffix); fn = f"{prof.prefix}_{suffix}.png"
                box = composite.area_box(prof, suffix, *master.size); folder = f"requests/{n:02d}_{fn[:-4]}/"
                shared = face_shared if kind == "face" else body_shared
                prompt = (f"Attach ONLY the file master/{prof.master} (the approved {name} master) and send this text.\n\n"
                          f"{shared}\n\nThe change for this image ({fn}): {instr}\n\n"
                          f"Only the area x {box[0]}-{box[2]}, y {box[1]}-{box[3]} (pixels on the 1024x1536 canvas) may change"
                          + (" (the whole canvas is the new layer)" if box == (0, 0, *master.size) else "") + ". "
                          "Output: one PNG, 1024 x 1536, the same framing as the attached image"
                          + (", transparent background." if kind != "face" else ".") + "\n")
                z.writestr(folder + "PROMPT.txt", prompt)
                z.writestr(folder + "guide.png", png(guide(master, box, f"{n:02d}  {fn}  ({kind})")))
                if box != (0, 0, *master.size): z.writestr(folder + "area_before_x3.png", png(before_crop(master, box)))
                cand = os.path.join(ROOT, "art", "characters", prof.id, "kit", fn)
                if os.path.exists(cand):
                    z.write(cand, folder + "current_development_version_" + fn)
                checks = "\n".join(f"- [ ] {c}" for c in CHECKS[kind])
                z.writestr(folder + "EXPECTED.md", f"# {fn}\n\nKind: **{kind}**. Edit area: x {box[0]}-{box[2]}, y {box[1]}-{box[3]} ({area_text}).\n\n"
                           f"## Expected result\n{instr}\n\n## Layer and transparency\n{KIND_RULES[kind]}\n\n## Acceptance checks\n{checks}\n"
                           + ("\n`current_development_version_*` is the mouth in use today (development asset). It is shown only so you can see what must improve; do not edit it, always edit the master.\n" if os.path.exists(cand) else ""))
                idx.append(f"| {n:02d} | `{fn}` | {kind} | x {box[0]}-{box[2]}, y {box[1]}-{box[3]} |")
            refs = REFS_A if batch.startswith("A") else REFS_B
            for r in refs:
                p = next((os.path.join(dp, f) for dp, _, fs in os.walk(os.path.join(ROOT, "docs", "design-references")) for f in fs if f == r), None)
                if p: z.write(p, "references/" + r)
            z.writestr("00_READ_ME_FIRST.md", readme(name, prof, batch, sha, idx, refs))
        made.append(zpath); print("wrote", zpath, os.path.getsize(zpath), "bytes")
    return made


def readme(name, prof, batch, sha, idx, refs):
    body = batch.startswith("B")
    return f"""# {name} - Batch {batch.replace('_', ' ')}

Approved master: `master/{prof.master}` (SHA-256 `{sha}`). It is never modified; every request edits a copy of it.

## How to generate each image (ChatGPT)
1. Start a **new** image chat for every request (a chat that has seen another edit drifts).
2. Attach only `master/{prof.master}`. Paste the whole `PROMPT.txt` of that request.
3. `guide.png` shows the edit area in red. If your editor lets you select an area, select exactly that box. Do **not** attach the guide to the chat (the model may copy the red box).
4. Save the result with the exact file name of the request ({prof.prefix}_....png). If a result changes the face, identity or framing, regenerate; do not fix it by hand.
{'5. Body files must be **transparent PNGs** (no background). If ChatGPT returns an opaque image, ask it again for a transparent background.' if body else '5. Face files may come back with an opaque background; that is fine - the composite step keeps the master transparency.'}

## Requests
| # | File | Kind | Edit area (px) |
|---|---|---|---|
""" + "\n".join(idx) + f"""

## Delivery
Put all files of this batch in one ZIP (names exactly as above) and send it. On our side:
`python3 -I tools/AvatarArt/composite.py <raw.png> <file name> --profile {prof.id}` (aligns and keeps only the edit area), then
`python3 -I tools/AvatarArt/charkit.py batch <zip> --profile {prof.id}` (checks, builds the 2.5D package, animation QA, recordings).
Nothing is accepted from a still image alone: each file is judged in the animated recording of the installed app.

## References (style and intent only, not to be copied or attached)
""" + "\n".join(f"- `references/{r}`" for r in refs) + ("""

## Layering (why these files exist)
- `arms_removed` becomes the torso behind separately moving arms; `wave`, `thumbs_up`, `talk_hand` give the drawn poses the arms move into.
- `hair_back` is its own layer behind the head, so hair moves independently of the face.
- `pendant_removed` repaints the skin and neckline behind the pendant, so the pendant (cut from the master) can swing on its own with no painted copy left behind.
""" if body else "") + "\n"


if __name__ == "__main__":
    ap = argparse.ArgumentParser(); ap.add_argument("out"); ap.add_argument("--profile", default="nova"); a = ap.parse_args()
    build(a.out, a.profile)
