"""One entry point for the character art pipeline (any character, driven by tools/AvatarArt/characters/<id>.json).

    python3 -I tools/AvatarArt/charkit.py new-profile <id> [--from nova] [--name "Display Name"]
    python3 -I tools/AvatarArt/charkit.py guide  [--profile <id>] [out.png]
    python3 -I tools/AvatarArt/charkit.py check  <kit-folder> [--profile <id>] [--key-background]
    python3 -I tools/AvatarArt/charkit.py build  <kit-folder> <landmarks.json> <out.vxart> [--profile <id>] [--preview <dir>]
    python3 -I tools/AvatarArt/charkit.py mouths <master.png> <landmarks.json> <out-dir> [--profile <id>]   (review-candidate speech mouths)
    python3 -I tools/AvatarArt/charkit.py qa     <package.vxart> <frames.jsonl> <out-dir> [--audio speech.wav]
    python3 -I tools/AvatarArt/charkit.py batch  <batch.zip|folder> [--profile <id>] [--install]   (check, build, verify, QA, recordings, review zip)
    python3 -I tools/AvatarArt/charkit.py selftest

The same steps for every character: profile -> guide -> owner delivers the kit -> check -> landmarks -> build -> QA.
"""
import json, os, re, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)


def run(script, args):
    return subprocess.call([sys.executable, "-I", os.path.join(HERE, script)] + args)


def new_profile(args):
    import argparse
    ap = argparse.ArgumentParser(prog="charkit new-profile"); ap.add_argument("id"); ap.add_argument("--from", dest="src", default="nova"); ap.add_argument("--name")
    a = ap.parse_args(args)
    if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,31}", a.id):
        print("id: lower-case letters, digits and '-' only"); return 2
    out = os.path.join(HERE, "characters", a.id + ".json")
    if os.path.exists(out):
        print(f"{out} already exists"); return 2
    with open(os.path.join(HERE, "characters", a.src + ".json")) as f:
        data = json.load(f)
    data["id"] = a.id; data["filePrefix"] = a.id; data["displayName"] = a.name or a.id.capitalize()
    data["notes"] = f"Copied from {a.src}: adjust guides (face position, margins) and the kit list to this character's design."
    with open(out, "w") as f:
        json.dump(data, f, indent=1)
    print(out); return 0


def main():
    if len(sys.argv) < 2 or sys.argv[1] in ("-h", "--help"):
        print(__doc__); return 0
    cmd, rest = sys.argv[1], sys.argv[2:]
    if cmd == "new-profile": return new_profile(rest)
    if cmd == "guide": return run("make_guide.py", rest)
    if cmd == "check": return run("kit_check.py", rest)
    if cmd == "build": return run("kit_build.py", rest)
    if cmd == "qa": return run("kit_qa.py", rest)
    if cmd == "mouths": return run("mouth_shapes.py", rest)
    if cmd == "batch": return run("batch.py", rest)
    if cmd == "selftest":
        for t in ("test_kit_check.py", "test_batch_gate.py", "test_body_pipeline.py"):
            if run(t, []):
                return 1
        return run("test_kit_pipeline.py", rest)
    print(f"unknown command {cmd}"); print(__doc__); return 2


if __name__ == "__main__":
    sys.exit(main())
