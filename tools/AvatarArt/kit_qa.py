"""Renders an animation QA run (frames.jsonl from tools/ArtisticQa) into a reviewable video with the speech audio,
plus a contact sheet of key moments. Uses the same rig evaluation as the runtime (rigkit.evaluate mirrors ArtisticPose).

    python3 -I tools/AvatarArt/kit_qa.py <package.vxart> <frames.jsonl> <out-dir> [--audio speech.wav] [--height 720]
Outputs qa.mp4 (H.264 + AAC; needs ffmpeg) and qa-sheet.png. Each frame is labelled with time, state, gesture, mouth
shape and measured speech class, so reviewers can match what they see to what the motion code decided."""
import argparse, json, os, subprocess, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rigkit  # noqa: E402
from preview2d import Renderer2D  # noqa: E402


# the companion's arm geometry (CompanionMotion: shoulders, segment lengths, angle convention of HandAt)
SHOULDERS = ((74, 222), (166, 222)); UPPER, FORE = 34, 32
HANDS = ["relaxed", "open", "thumb", "point", "fist"]


def arm_points(shoulder, sdeg, edeg):
    import math
    u = math.radians(sdeg); f = math.radians(sdeg + edeg)
    ex, ey = shoulder[0] - math.sin(u) * UPPER, shoulder[1] + math.cos(u) * UPPER
    return (ex, ey), (ex - math.sin(f) * FORE, ey + math.cos(f) * FORE)


def draw_arms(d, vals, x0, y0, gesture):
    """The solved arms the body art will follow: a figure in drawing units, so gestures can be judged before the arm art exists."""
    k = 1.25; ox, oy = x0 - 40 * k, y0 - 145 * k
    P = lambda p: (ox + p[0] * k, oy + p[1] * k)
    d.ellipse([P((95, 150))[0], P((95, 150))[1], P((145, 200))[0], P((145, 200))[1]], outline=(150, 140, 190), width=2)      # head
    d.line([P((120, 200)), P((120, 215))], fill=(150, 140, 190), width=2)
    d.line([P(SHOULDERS[0]), P(SHOULDERS[1])], fill=(150, 140, 190), width=3)
    d.rectangle([P((84, 222))[0], P((84, 222))[1], P((156, 300))[0], P((156, 300))[1]], outline=(110, 100, 150), width=2)  # torso
    for side, sh in (("L", SHOULDERS[0]), ("R", SHOULDERS[1])):
        el, hand = arm_points(sh, vals.get("shoulder" + side, 0), vals.get("elbow" + side, 0))
        d.line([P(sh), P(el)], fill=(255, 200, 90), width=5); d.line([P(el), P(hand)], fill=(255, 160, 60), width=5)
        shape = max(HANDS, key=lambda h: vals.get(f"hand{side}.{h}", 0))
        hx, hy = P(hand); d.ellipse([hx - 7, hy - 7, hx + 7, hy + 7], fill=(255, 120, 160) if shape != "relaxed" else (220, 200, 210))
        if shape != "relaxed": d.text((hx + 9, hy - 8), shape, fill=(255, 220, 240))
    d.text((x0, y0 + 170 * k), f"arms: {gesture}", fill=(255, 220, 160))


def mix_soundtrack(script_path, duration, out):
    import wave
    sc = json.load(open(script_path)); base = os.path.dirname(os.path.abspath(script_path)); rate = 24000
    track = np.zeros(int(duration * rate) + 1, np.float32)
    cuts = sorted(e["t"] for e in sc.get("events", []) if e.get("interrupt"))
    speech = sc["speech"] if isinstance(sc["speech"], list) else [sc["speech"]]
    for c in speech:
        with wave.open(os.path.join(base, c["wav"])) as w:
            rate = w.getframerate(); x = np.frombuffer(w.readframes(w.getnframes()), "<i2").astype(np.float32) / 32768
        st = c["start"]; end = st + len(x) / rate
        cut = next((t for t in cuts if st <= t < end), end)          # barge-in: the speaker queue is cleared there
        x = x[:int((cut - st) * rate)]
        i0 = int(st * rate); track[i0:i0 + len(x)] += x[:max(0, len(track) - i0)]
    with wave.open(out, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(rate); w.writeframes((np.clip(track, -1, 1) * 32767).astype("<i2").tobytes())
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("package"); ap.add_argument("frames"); ap.add_argument("out")
    ap.add_argument("--audio"); ap.add_argument("--height", type=int, default=720)
    ap.add_argument("--clean", action="store_true", help="only the character, no diagnostics (a desktop-like backdrop)")
    ap.add_argument("--name", default="qa")
    ap.add_argument("--script", help="QA script: builds the soundtrack from its speech clips, cut where it interrupts")
    a = ap.parse_args(); os.makedirs(a.out, exist_ok=True)
    manifest, atlas = rigkit.load_package(a.package)
    W, H = manifest["canvas"]["width"], manifest["canvas"]["height"]
    oh = a.height - a.height % 2; ow = int(round(oh * W / H)); ow += ow % 2
    panel = 0 if a.clean else 470
    r = Renderer2D(manifest, atlas, ow, oh)
    lines = open(a.frames).read().splitlines()
    head = json.loads(lines[0]); names = head["channels"]; fps = head["fps"]
    try:
        font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", 16)
    except OSError:
        font = ImageFont.load_default()
    if a.script:
        a.audio = mix_soundtrack(a.script, head["duration"], os.path.join(a.out, "_soundtrack.wav")); head["speechStart"] = 0
    cmd = ["ffmpeg", "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{ow + panel}x{oh}", "-r", str(fps), "-i", "-"]
    if a.audio:
        cmd += ["-itsoffset", str(head.get("speechStart", 0)), "-i", a.audio, "-c:a", "aac", "-b:a", "96k"]
    cmd += ["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-shortest" if False else "-y", os.path.join(a.out, a.name + ".mp4")]
    cmd = [c for c in cmd if c != "-y"] ; cmd.insert(1, "-y")
    ff = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    keep, sheet_at = [], set()
    frames = [json.loads(l) for l in lines[1:]]
    # a soft desktop-wallpaper backdrop for the clean video (the real window is transparent over the user's desktop)
    gy = np.linspace(0, 1, oh)[:, None, None]; gx = np.linspace(0, 1, ow)[None, :, None]
    bgarr = (np.array([38, 52, 78]) * (1 - gy) + np.array([92, 70, 110]) * gy + 18 * gx).clip(0, 255).astype(np.uint8)
    backdrop = Image.fromarray(np.dstack([np.broadcast_to(bgarr, (oh, ow, 3)), np.full((oh, ow, 1), 255, np.uint8)]), "RGBA")
    prev = (None, None)
    for i, f in enumerate(frames):
        if (f["state"], f["gesture"]) != prev: sheet_at.add(min(len(frames) - 1, i + int(fps * 0.4)))
        prev = (f["state"], f["gesture"])
    for i, f in enumerate(frames):
        vals = dict(zip(names, f["v"]))
        if a.clean:
            img = Image.alpha_composite(backdrop, r.render(vals, scale=oh / H)).convert("RGB")
            ff.stdin.write(np.asarray(img).tobytes())
            if i in sheet_at and len(keep) < 12: keep.append((f, img.copy()))
            continue
        img = r.render(vals, scale=oh / H, bg=(58, 54, 72)).convert("RGB")
        canvas = Image.new("RGB", (ow + panel, oh), (24, 22, 32)); canvas.paste(img, (0, 0))
        d = ImageDraw.Draw(canvas); x0 = ow + 14; y = 14
        for label, val in (("time", f"{f['t']:.2f} s"), ("state", f["state"]), ("gesture", f["gesture"]), ("mouth", f["viseme"]),
                           ("speech class", f["shape"]), ("voice level", f"{f['level']:.2f}"), ("drawn", "yes" if f.get("drawn", True) else "skipped (no visible change)")):
            d.text((x0, y), f"{label}: {val}", fill=(235, 230, 255), font=font); y += 24
        y += 8
        for ch in ("mouthOpen", "mouthA", "mouthE", "mouthO", "mouthF", "mouthSmileOpen", "blink", "gazeX", "headYaw", "headPitch", "breath", "smile", "shoulderR"):
            v = vals.get(ch, 0); v_ = v / 180 if ch.startswith("shoulder") else v
            d.text((x0, y), ch, fill=(170, 165, 200), font=font)
            bx = x0 + 130; d.rectangle([bx, y + 4, bx + 140, y + 14], outline=(90, 85, 120))
            if ch in ("gazeX", "headYaw", "headPitch") or ch.startswith("shoulder"):
                c = bx + 70; d.rectangle([min(c, c + v_ * 70), y + 5, max(c, c + v_ * 70), y + 13], fill=(140, 120, 255))
            else:
                d.rectangle([bx, y + 5, bx + max(0, min(1, v_)) * 140, y + 13], fill=(140, 120, 255))
            y += 22
        draw_arms(d, vals, ow + 240, 30, f["gesture"])
        ff.stdin.write(np.asarray(canvas).tobytes())
        if i in sheet_at and len(keep) < 12: keep.append((f, canvas.copy()))
    ff.stdin.close(); ff.wait()
    if keep:
        tw, th = (ow + panel) // 2, oh // 2
        sheet = Image.new("RGB", (tw * 4, th * ((len(keep) + 3) // 4)), (20, 20, 28))
        for k, (f, c) in enumerate(keep): sheet.paste(c.resize((tw, th)), ((k % 4) * tw, (k // 4) * th))
        sheet.save(os.path.join(a.out, a.name + "-sheet.png"))
    print(os.path.join(a.out, a.name + ".mp4"), "frames", len(frames))


if __name__ == "__main__":
    main()
