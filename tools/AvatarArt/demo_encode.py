"""Turns a real-window demo recording (VoxStride --companion-demo: frames/*.png + script.json + speech WAVs) into the
"desktop" video: the transparent companion window over a desktop-like backdrop, with the soundtrack (cut where the
script interrupts). Uses ffmpeg from PATH, or the one bundled with the imageio-ffmpeg package.

    python3 -I tools/AvatarArt/demo_encode.py <demo-dir> <out.mp4> [--crf 24]"""
import argparse, glob, os, shutil, subprocess, sys
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))


def ffmpeg_exe():
    exe = shutil.which("ffmpeg")
    if exe:
        return exe
    import imageio_ffmpeg
    return imageio_ffmpeg.get_ffmpeg_exe()


def main():
    ap = argparse.ArgumentParser(); ap.add_argument("demo"); ap.add_argument("out"); ap.add_argument("--crf", default="24")
    a = ap.parse_args()
    import json
    info = json.load(open(os.path.join(a.demo, "demo.json")))
    frames = sorted(glob.glob(os.path.join(a.demo, "frames", "*.png")))
    first = Image.open(frames[0]); w, h = first.size; W, H = w + 120 + (w % 2), h + 80 + (h % 2)
    gy = np.linspace(0, 1, H)[:, None, None]; gx = np.linspace(0, 1, W)[None, :, None]
    bg = (np.array([34, 48, 74]) * (1 - gy) + np.array([88, 66, 106]) * gy + 20 * gx).clip(0, 255).astype(np.uint8)
    backdrop = Image.fromarray(np.ascontiguousarray(np.broadcast_to(bg, (H, W, 3)))).convert("RGBA")
    from qa_audio import mix_soundtrack
    script = os.path.join(a.demo, "script.json")
    audio = mix_soundtrack(script, len(frames) / info["fps"], os.path.join(a.demo, "_soundtrack.wav")) if os.path.exists(script) else None
    cmd = [ffmpeg_exe(), "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}", "-r", str(info["fps"]), "-i", "-"]
    if audio:
        cmd += ["-i", audio, "-c:a", "aac", "-b:a", "64k"]
    cmd += ["-c:v", "libx264", "-preset", "veryfast", "-crf", a.crf, "-pix_fmt", "yuv420p", "-movflags", "+faststart", a.out]
    ff = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    for f in frames:
        im = backdrop.copy(); im.alpha_composite(Image.open(f).convert("RGBA"), (60, 40))
        ff.stdin.write(np.asarray(im.convert("RGB")).tobytes())
    ff.stdin.close(); ff.wait()
    print(a.out, os.path.getsize(a.out), "bytes", len(frames), "frames")


if __name__ == "__main__":
    main()
