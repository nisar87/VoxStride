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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("package"); ap.add_argument("frames"); ap.add_argument("out")
    ap.add_argument("--audio"); ap.add_argument("--height", type=int, default=720)
    a = ap.parse_args(); os.makedirs(a.out, exist_ok=True)
    manifest, atlas = rigkit.load_package(a.package)
    W, H = manifest["canvas"]["width"], manifest["canvas"]["height"]
    oh = a.height - a.height % 2; ow = int(round(oh * W / H)); ow += ow % 2
    panel = 300
    r = Renderer2D(manifest, atlas, ow, oh)
    lines = open(a.frames).read().splitlines()
    head = json.loads(lines[0]); names = head["channels"]; fps = head["fps"]
    try:
        font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", 16)
    except OSError:
        font = ImageFont.load_default()
    cmd = ["ffmpeg", "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{ow + panel}x{oh}", "-r", str(fps), "-i", "-"]
    if a.audio:
        cmd += ["-itsoffset", str(head.get("speechStart", 0)), "-i", a.audio, "-c:a", "aac", "-b:a", "96k"]
    cmd += ["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-shortest" if False else "-y", os.path.join(a.out, "qa.mp4")]
    cmd = [c for c in cmd if c != "-y"] ; cmd.insert(1, "-y")
    ff = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    keep, sheet_at = [], set()
    frames = [json.loads(l) for l in lines[1:]]
    prev = (None, None)
    for i, f in enumerate(frames):
        if (f["state"], f["gesture"]) != prev: sheet_at.add(min(len(frames) - 1, i + int(fps * 0.4)))
        prev = (f["state"], f["gesture"])
    for i, f in enumerate(frames):
        vals = dict(zip(names, f["v"]))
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
        ff.stdin.write(np.asarray(canvas).tobytes())
        if i in sheet_at and len(keep) < 12: keep.append((f, canvas.copy()))
    ff.stdin.close(); ff.wait()
    if keep:
        tw, th = (ow + panel) // 2, oh // 2
        sheet = Image.new("RGB", (tw * 4, th * ((len(keep) + 3) // 4)), (20, 20, 28))
        for k, (f, c) in enumerate(keep): sheet.paste(c.resize((tw, th)), ((k % 4) * tw, (k // 4) * th))
        sheet.save(os.path.join(a.out, "qa-sheet.png"))
    print(os.path.join(a.out, "qa.mp4"), "frames", len(frames))


if __name__ == "__main__":
    main()
