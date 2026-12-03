"""Interactive 3D desktop recording (VoxStride --interactive-demo): frames/*.png (real screen captures) -> MP4 and a
contact sheet. Each sheet cell is labelled with time, activity and clip from demo.json, so a reviewer can check every
activity on the actual desktop without downloading the video. ffmpeg from PATH or the imageio-ffmpeg package.

    python -I tools/Avatar3D/anim/encode_desktop.py <demo-dir> <out.mp4> <sheet.png> [times...]"""
import glob, json, os, shutil, subprocess, sys
from PIL import Image, ImageDraw


def ffmpeg_exe():
    exe = shutil.which("ffmpeg")
    if exe:
        return exe
    import imageio_ffmpeg
    return imageio_ffmpeg.get_ffmpeg_exe()


def main(demo, out_mp4, out_sheet, times):
    info = json.load(open(os.path.join(demo, "demo.json")))
    fps = float(info.get("fps", 12))
    frames = sorted(glob.glob(os.path.join(demo, "frames", "*.png")))
    if not frames:
        print("no frames"); return 1
    w, h = Image.open(frames[0]).size
    vf = f"scale={w - w % 2}:{h - h % 2}"
    subprocess.run([ffmpeg_exe(), "-y", "-loglevel", "error", "-framerate", str(fps), "-i", os.path.join(demo, "frames", "%05d.png"),
                    "-vf", vf, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "28", "-preset", "veryfast", out_mp4], check=True)
    marks = [e for e in info.get("timeline", []) if "activity" in e]
    def label(t):
        best = min(marks, key=lambda e: abs(e["t"] - t)) if marks else {}
        return f"{t:.1f}s {best.get('activity', '')} {best.get('clip', '')}"
    times = [float(x) for x in times] or [0.5, 3.5, 6, 9, 11.5, 15, 18, 23, 28, 31.5, 34, 38, 41]
    cell_w = 640; cell_h = int(h * cell_w / w)
    cols = 2; rows = (len(times) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * cell_w, rows * (cell_h + 18)), (20, 20, 24)); d = ImageDraw.Draw(sheet)
    for k, t in enumerate(times):
        i = min(len(frames) - 1, int(round(t * fps)))
        im = Image.open(frames[i]).convert("RGB").resize((cell_w, cell_h), Image.LANCZOS)
        x, y = (k % cols) * cell_w, (k // cols) * (cell_h + 18)
        sheet.paste(im, (x, y + 18)); d.text((x + 4, y + 3), label(t), fill=(255, 255, 255))
    sheet.save(out_sheet, optimize=True)
    print(f"mp4 {os.path.getsize(out_mp4)} bytes, sheet {os.path.getsize(out_sheet)} bytes, {len(frames)} frames")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]))
