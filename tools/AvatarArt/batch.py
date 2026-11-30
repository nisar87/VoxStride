"""One command for an artwork batch, any character: delivered files in -> checked, built, verified, tested and recorded
review pack out. Uses only the existing pipeline (kit_check, kit_build, ArtisticQa, kit_qa); no new animation code.

    python3 -I tools/AvatarArt/batch.py <batch.zip|folder> --profile <id> [--out <dir>] [--voices female,male]
                                        [--install] [--force] [--skip-qa]

Steps (each writes into <out>, default /tmp/vxbatch-<id>):
 1. unpack the delivery into a fresh folder (untrusted: only .png files whose names match the profile's kit are used
    as images; provenance and notes files (.txt .md .json .pdf .csv .rtf .docx) are kept, checksummed and never
    processed; anything else is listed and ignored);
 2. assemble the kit: the repo's master and current kit (art/characters/<id>/master, kit/) with the delivered files on
    top; the master's checksum is verified against master/SHA256SUMS.txt (a delivered master replaces it only for a
    character that has none yet);
 3. kit_check with the per-kind rules (face edits keep transparency and every pixel outside their area; body poses may
    change the silhouette inside their area only; ...). Problems in delivered files stop the batch unless --force;
 4. landmarks: art/characters/<id>/landmarks.json, or a DRAFT derived from Nova's measured landmarks mapped onto this
    profile's guides (written to <out>/landmarks.draft.json; confirm on the magnified grid before installing);
 5. kit_build -> <out>/<id>.vxart, then a fidelity check: each delivered face edit rendered fully on must equal the art;
 6. ArtisticQa for each synthetic voice (speech, pauses, laughter, interruption, rapid/slow/quiet/loud) -> metrics;
 7. recordings: companion size (window height 640) and enlarged (960), face close-up, magnified mouth, diagnostic per
    voice; contact sheets of every shape at companion scale and magnified;
 8. <out>/<id>_batch_review.zip with the recordings, sheets, check report and summary.md.
 --install copies the accepted files into art/characters/<id>/ (kit + SHA256SUMS.txt), stores the batch's provenance
 records with a BATCH_MANIFEST.json (checksums, date, check/QA results) in art/characters/<id>/provenance/<date>_<name>/, and rebuilds
 art/characters/<id>/build/<id>_review.vxart (Nova keeps nova_review.vxart). It never commits: commit, CI and merge are
 done separately.
"""
import argparse, hashlib, json, os, re, shutil, subprocess, sys, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, HERE)
from kit_spec import load_profile  # noqa: E402

PY = [sys.executable, "-I"]


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sh(cmd, log, cwd=REPO, timeout=1800):
    with open(log, "a") as f:
        f.write("$ " + " ".join(cmd) + "\n")
        f.flush()
        r = subprocess.run(cmd, cwd=cwd, stdout=f, stderr=subprocess.STDOUT, timeout=timeout)
    return r.returncode


RECORD_EXT = (".txt", ".md", ".json", ".pdf", ".csv", ".rtf", ".docx")   # provenance and notes: kept, never processed


def keep_record(name, data_or_path, dest):
    """Stores a provenance/notes file from the delivery under dest/_provenance (flat, safe name)."""
    pd = os.path.join(dest, "_provenance"); os.makedirs(pd, exist_ok=True)
    safe = re.sub(r"[^A-Za-z0-9._-]+", "_", name.replace("/", "__"))[-120:]
    target = os.path.join(pd, safe)
    if isinstance(data_or_path, str):
        shutil.copyfile(data_or_path, target)
    else:
        with open(target, "wb") as fo:
            shutil.copyfileobj(data_or_path, fo)
    return safe


def unpack(src, dest, prof):
    """Copies kit-named PNGs out of the delivery, and keeps provenance/notes files (text, PDF, ...) under
    dest/_provenance without processing them. Returns ({kit file: path}, [ignored names], [kept records])."""
    os.makedirs(dest, exist_ok=True)
    wanted = {f.lower(): f for f, *_ in prof.kit}
    found, ignored, records = {}, [], []
    if os.path.isdir(src):
        items = [(os.path.relpath(os.path.join(r, n), src), os.path.join(r, n)) for r, _, ns in os.walk(src) for n in ns]
        for rel, full in items:
            base = os.path.basename(rel)
            if base.lower() in wanted:
                shutil.copyfile(full, os.path.join(dest, wanted[base.lower()])); found[wanted[base.lower()]] = os.path.join(dest, wanted[base.lower()])
            elif base.lower().endswith(RECORD_EXT) and os.path.getsize(full) < 8 << 20:
                records.append(keep_record(rel, full, dest))
            else:
                ignored.append(rel)
        return found, ignored, records
    with zipfile.ZipFile(src) as z:
        for info in z.infolist():
            base = os.path.basename(info.filename)
            if info.is_dir() or not base:
                continue
            if base.lower() in wanted and info.file_size < 64 << 20:
                with z.open(info) as fi, open(os.path.join(dest, wanted[base.lower()]), "wb") as fo:
                    shutil.copyfileobj(fi, fo)
                found[wanted[base.lower()]] = os.path.join(dest, wanted[base.lower()])
            elif base.lower().endswith(RECORD_EXT) and info.file_size < 8 << 20:
                with z.open(info) as fi:
                    records.append(keep_record(info.filename, fi, dest))
            else:
                ignored.append(info.filename)
    return found, ignored, records


def draft_landmarks(prof, path):
    """Nova's measured landmarks mapped onto this profile's guides (eye line, pupils, mouth, chin, shoulders)."""
    nova = load_profile("nova")
    lm = json.load(open(os.path.join(REPO, "art", "characters", "nova", "landmarks.json")))
    W = prof.data["canvas"].get("width", 1024); H = prof.data["canvas"].get("height", 1536)
    gn, gp = nova.guides, prof.guides
    sx = (gp["pupil_right_x"] - gp["pupil_left_x"]) / (gn["pupil_right_x"] - gn["pupil_left_x"])
    cxn = (gn["pupil_left_x"] + gn["pupil_right_x"]) / 2 * W; cxp = (gp["pupil_left_x"] + gp["pupil_right_x"]) / 2 * W

    def y_map(y):                                        # piecewise-linear through eye line, mouth, chin, shoulders
        keys = [("eye_line_y", "eye_line_y"), ("mouth_y", "mouth_y"), ("chin_y", "chin_y"), ("shoulder_y", "shoulder_y")]
        src = [gn[a] * H for a, _ in keys]; dst = [gp[b] * H for _, b in keys]
        import numpy as np
        return float(np.interp(y, src, dst, left=None, right=None) if src[0] <= y <= src[-1] else
                     (dst[0] + (y - src[0]) * sx if y < src[0] else dst[-1] + (y - src[-1])))

    def P(p):
        return [round(cxp + (p[0] - cxn) * sx, 2), round(y_map(p[1]), 2)]

    def B(b):
        a, c = P(b[:2]), P(b[2:]); return [round(a[0]), round(a[1]), round(c[0]), round(c[1])]

    out = {"about": f"DRAFT for {prof.id}: Nova's measured landmarks mapped onto the {prof.id} profile guides. Confirm on a "
                    "magnified grid of the real master before installing (art/characters/<id>/landmarks.json).",
           "face_center": P(lm["face_center"]), "nose": P(lm["nose"]), "head_radius": round(lm["head_radius"] * sx, 1),
           "eyes": {s: {"box": B(lm["eyes"][s]["box"]), "pupil": P(lm["eyes"][s]["pupil"])} for s in ("L", "R")},
           "brows": {s: {"box": B(lm["brows"][s]["box"])} for s in ("L", "R")},
           "mouth": {"box": B(lm["mouth"]["box"]), "corners": [P(c) for c in lm["mouth"]["corners"]], "closedLips": B(lm["mouth"]["closedLips"])},
           "chin_y": round(y_map(lm["chin_y"])), "shoulder_y": round(y_map(lm["shoulder_y"]))}
    json.dump(out, open(path, "w"), indent=1)
    return path


def fidelity(pkg, kit, prof, delivered, lm):
    """Each delivered face edit, rendered fully on (mouth open, jaw closed), must equal the delivered art."""
    import numpy as np
    from PIL import Image
    import rigkit
    from preview2d import Renderer2D
    m, a = rigkit.load_package(pkg)
    W, H = m["canvas"]["width"], m["canvas"]["height"]
    crop = prof.data["canvas"].get("runtimeCrop") or [0, 0, W, H]
    r = Renderer2D(m, a, W, H)
    params = {p["name"] for p in m["parameters"]}
    res = {}
    for fname, part, param, feats, order in prof.variants:
        if fname not in delivered or prof.kind(fname) != "face" or param not in params:
            continue
        v = {param: 1.0}
        if part.startswith("mouth.") and "mouthOpen" in params:
            v["mouthOpen"] = 1.0
        img = np.asarray(r.render(v)).astype(np.float32)
        art = np.asarray(Image.open(os.path.join(kit, fname)).convert("RGBA")).astype(np.float32)[crop[1]:crop[1] + H, crop[0]:crop[0] + W]
        reg = next(rg for f, st, rg, w in prof.kit if f == fname)
        full_w, full_h = crop[2] - crop[0] if crop[2] else W, None
        CW, CH = Image.open(os.path.join(kit, prof.master)).size
        x0, y0, x1, y1 = int(reg[0] * CW) - crop[0], int(reg[1] * CH) - crop[1], int(reg[2] * CW) - crop[0], int(reg[3] * CH) - crop[1]
        pm = lambda x: np.dstack([x[..., :3] * x[..., 3:] / 255, x[..., 3:]])
        d = np.abs(pm(img) - pm(art)).max(-1)[max(0, y0):y1, max(0, x0):x1]
        if part.startswith("mouth."):                      # the chin below the lips deliberately comes from the master
            lips_bottom = lm["mouth"]["box"][3] + 6 - crop[1]
            d = d[: max(1, lips_bottom - max(0, y0))]
        res[fname] = {"p99": round(float(np.percentile(d, 99)), 1), "max": round(float(d.max()), 1)}
    return res


def sheets(pkg, prof, lm, out):
    """Every shape at companion scale (window height 640, 4x enlarged) and magnified at full resolution."""
    import numpy as np
    from PIL import Image, ImageDraw
    import rigkit
    from preview2d import Renderer2D
    m, a = rigkit.load_package(pkg)
    W, H = m["canvas"]["width"], m["canvas"]["height"]
    crop = prof.data["canvas"].get("runtimeCrop") or [0, 0, W, H]
    params = {p["name"] for p in m["parameters"]}
    cases = [("closed", {})]
    for fname, part, param, feats, order in prof.variants:
        if param in params:
            v = {param: 1.0}
            if part.startswith("mouth."):
                v.update({"mouthOpen": 1.0, "jawOpen": 1.0} if "jawOpen" in params else {"mouthOpen": 1.0})
            cases.append((fname[len(prof.prefix) + 1:-4], v))
    fx, fy, hr = lm["face_center"][0] - crop[0], lm["face_center"][1] - crop[1], lm["head_radius"]
    paths = []
    for label, scale, k in (("companion_scale_4x", 640 / H, 4), ("magnified_2x", 1.0, 2)):
        r = Renderer2D(m, a, int(W * scale) // 2 * 2, int(H * scale) // 2 * 2)
        bx = [int((fx - 1.35 * hr) * scale), int((fy - 1.2 * hr) * scale), int((fx + 1.35 * hr) * scale), int((fy + 1.45 * hr) * scale)]
        tw, th = (bx[2] - bx[0]) * k, (bx[3] - bx[1]) * k
        cols = 4; rows = (len(cases) + cols - 1) // cols
        sheet = Image.new("RGB", (tw * cols, th * rows), (30, 30, 40))
        for i, (lbl, v) in enumerate(cases):
            t = r.render(v, scale=scale, bg=(40, 40, 60)).convert("RGB").crop(bx).resize((tw, th), Image.LANCZOS)
            ImageDraw.Draw(t).text((5, 5), lbl, fill=(255, 255, 0)); sheet.paste(t, ((i % cols) * tw, (i // cols) * th))
        p = os.path.join(out, f"shapes_{label}.png"); sheet.save(p); paths.append(p)
    return paths


QA_CHECKS = 8   # ArtisticQa: speech onset, silence closed, no flicker, shape accuracy, interruption, blink rate, gestures, smooth head


def qa_gate(qa, voices, expected=QA_CHECKS):
    """Reasons a batch may NOT be installed: every requested voice must have run ArtisticQa and passed all checks."""
    problems = []
    for v in voices:
        q = qa.get(v) if isinstance(qa, dict) else None
        if not q:
            problems.append(f"{v}: animation QA did not run"); continue
        checks = q.get("checks") or []
        ok = sum(1 for c in checks if c.get("pass"))
        if not q.get("passed") or len(checks) < expected or ok != len(checks):
            problems.append(f"{v}: {ok}/{len(checks)} animation checks passed (all {expected} required)")
    return problems


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("delivery"); ap.add_argument("--profile", default="nova"); ap.add_argument("--out")
    ap.add_argument("--voices", default="female,male"); ap.add_argument("--install", action="store_true")
    ap.add_argument("--force", action="store_true"); ap.add_argument("--skip-qa", action="store_true")
    a = ap.parse_args()
    prof = load_profile(a.profile)
    out = os.path.abspath(a.out or f"/tmp/vxbatch-{prof.id}")
    if os.path.exists(out):
        shutil.rmtree(out)
    os.makedirs(out)
    log = os.path.join(out, "batch.log")
    summary = {"profile": prof.id, "delivery": os.path.basename(a.delivery), "steps": {}}

    # 1-2: unpack and assemble
    delivered, ignored, records = unpack(os.path.abspath(a.delivery), os.path.join(out, "delivery"), prof)
    summary["delivered"] = sorted(delivered); summary["ignored"] = ignored; summary["provenanceRecords"] = records
    # the batch record: what arrived, with checksums, kept whether or not the images are accepted
    import datetime
    summary["receivedUtc"] = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    summary["deliverySha256"] = sha256(os.path.abspath(a.delivery)) if os.path.isfile(a.delivery) else None
    summary["files"] = {f: sha256(p) for f, p in delivered.items()}
    if not delivered:
        print("no files in the delivery match the profile's kit names:", ", ".join(f for f, *_ in prof.kit)); return 2
    art = os.path.join(REPO, "art", "characters", prof.id)
    kit = os.path.join(out, "kit"); os.makedirs(kit)
    master_repo = os.path.join(art, "master", prof.master)
    if os.path.exists(master_repo):
        sums = open(os.path.join(art, "master", "SHA256SUMS.txt")).read()
        ok = sha256(master_repo) in sums
        summary["masterChecksum"] = "verified" if ok else "MISMATCH"
        if not ok:
            print("the repo master does not match master/SHA256SUMS.txt: stop"); return 2
        shutil.copyfile(master_repo, os.path.join(kit, prof.master))
        if prof.master in delivered:
            summary["note"] = "the delivery contains a master; the approved repo master was kept"
            delivered.pop(prof.master)
    elif prof.master not in delivered:
        print(f"{prof.id} has no master yet and the delivery has none ({prof.master})"); return 2
    if os.path.isdir(os.path.join(art, "kit")):
        for n in os.listdir(os.path.join(art, "kit")):
            if n.endswith(".png"):
                shutil.copyfile(os.path.join(art, "kit", n), os.path.join(kit, n))
    for f, p in delivered.items():
        shutil.copyfile(p, os.path.join(kit, f))

    # 3: check
    sh(PY + [os.path.join(HERE, "kit_check.py"), kit, "--profile", prof.id, "--out", os.path.join(out, "check")], log)
    rep = json.load(open(os.path.join(out, "check", "report.json")))
    problems = {f: rep["files"][f].get("issues", []) for f in delivered if rep["files"].get(f, {}).get("issues")}
    summary["steps"]["check"] = {"delivered": {f: rep["files"][f].get("status") for f in delivered}, "problems": problems,
                                 "exactComposites": {f: rep["files"][f].get("exactComposite") for f in delivered if f != prof.master}}
    if problems and not a.force:
        json.dump(summary, open(os.path.join(out, "summary.json"), "w"), indent=1)   # includes the provenance record list
        print(open(os.path.join(out, "check", "report.md")).read())
        print("Stopped: the delivered files above need correction (or rerun with --force)."); return 1

    # 4: landmarks
    lm_path = os.path.join(art, "landmarks.json")
    if not os.path.exists(lm_path):
        lm_path = draft_landmarks(prof, os.path.join(out, "landmarks.draft.json")); summary["landmarks"] = "DRAFT (confirm)"
    else:
        summary["landmarks"] = "measured"
    lm = json.load(open(lm_path))

    # 5: build + fidelity
    pkg = os.path.join(out, f"{prof.id}.vxart")
    if sh(PY + [os.path.join(HERE, "kit_build.py"), kit, lm_path, pkg, "--profile", prof.id], log):
        print("build failed; see", log); return 1
    summary["steps"]["fidelity"] = fidelity(pkg, kit, prof, delivered, lm)

    # 6: QA
    import shutil as _s
    qa = {}
    if not a.skip_qa and _s.which("dotnet"):
        for v in a.voices.split(","):
            sd = os.path.join(out, "qa", "script_" + v)
            sh(PY + [os.path.join(HERE, "qa_speech.py"), sd, "--voice", v], log)
            od = os.path.join(out, "qa", v)
            sh(["dotnet", "run", "-c", "Release", "--project", os.path.join(REPO, "tools", "ArtisticQa"), "--",
                os.path.join(sd, "script.json"), od, "--package", pkg], log)
            mp = os.path.join(od, "metrics.json")
            if os.path.exists(mp):
                mt = json.load(open(mp))
                qa[v] = {"checks": mt.get("checks", mt.get("results")), "passed": mt.get("passed")}
    summary["steps"]["qa"] = qa or "skipped"

    # 7: recordings + sheets
    rec = os.path.join(out, "recordings"); os.makedirs(rec)
    first = a.voices.split(",")[0]
    frames = os.path.join(out, "qa", first, "frames.jsonl"); script = os.path.join(out, "qa", "script_" + first, "script.json")
    if os.path.exists(frames):
        for name, height, extra in (("companion_size", 640, ["--clean"]), ("companion_enlarged", 960, ["--clean"]), ("full_res", None, ["--clean"])):
            h = height or prof.data["canvas"].get("runtimeHeight", 1306)
            sh(PY + [os.path.join(HERE, "kit_qa.py"), pkg, frames, os.path.join(rec, "_" + name), "--script", script,
                     "--height", str(h), "--name", name] + extra, log)
        for v in a.voices.split(","):
            fr = os.path.join(out, "qa", v, "frames.jsonl")
            if os.path.exists(fr):
                sh(PY + [os.path.join(HERE, "kit_qa.py"), pkg, fr, os.path.join(rec, "_diag_" + v), "--script",
                         os.path.join(out, "qa", "script_" + v, "script.json"), "--height", "720", "--name", "diagnostic_" + v], log)
        full = os.path.join(rec, "_full_res", "full_res.mp4")
        crop = prof.data["canvas"].get("runtimeCrop") or [0, 0, 0, 0]
        if os.path.exists(full) and _s.which("ffmpeg"):
            fx, fy, hr = lm["face_center"][0] - crop[0], lm["face_center"][1] - crop[1], lm["head_radius"]
            s = int(hr * 2.9) // 2 * 2
            sh(["ffmpeg", "-y", "-loglevel", "error", "-i", full, "-vf", f"crop={s}:{s}:{int(fx - s / 2)}:{int(fy - s * 0.45)},scale=720:720:flags=lanczos",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "copy", os.path.join(rec, "face_closeup.mp4")], log)
            mb = lm["mouth"]["box"]; mw = int((mb[2] - mb[0]) * 1.9) // 2 * 2; mh = int(mw * 0.65) // 2 * 2
            mcx, mcy = (mb[0] + mb[2]) / 2 - crop[0], (mb[1] + mb[3]) / 2 - crop[1]
            sh(["ffmpeg", "-y", "-loglevel", "error", "-i", full, "-vf", f"crop={mw}:{mh}:{int(mcx - mw / 2)}:{int(mcy - mh / 2)},scale=800:-2:flags=lanczos",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-c:a", "copy", os.path.join(rec, "mouth_magnified.mp4")], log)
        for d in os.listdir(rec):
            if d.startswith("_"):
                for f in os.listdir(os.path.join(rec, d)):
                    if f.endswith(".mp4") and f != "full_res.mp4":
                        shutil.move(os.path.join(rec, d, f), os.path.join(rec, f))
    summary["sheets"] = [os.path.basename(p) for p in sheets(pkg, prof, lm, rec)]

    # summary + zip
    lines = [f"# {prof.data.get('displayName', prof.id)} artwork batch: {summary['delivery']}", "",
             f"- Delivered: {', '.join(summary['delivered'])}", f"- Provenance records kept (not processed): {', '.join(records) or 'NONE - please include the provenance record'}",
             f"- Ignored: {', '.join(ignored) or 'none'}",
             f"- Master checksum: {summary.get('masterChecksum', 'new master')}; landmarks: {summary['landmarks']}", "", "## Check (per-kind rules)"]
    for f, st in summary["steps"]["check"]["delivered"].items():
        lines.append(f"- {f}: {st.upper() if st else '?'} ({prof.kind(f)}, exact composite: {summary['steps']['check']['exactComposites'].get(f)})")
        for i in problems.get(f, []):
            lines.append(f"  - {i}")
    lines += ["", "## Render equals the delivered art (face edits fully on; /255)"]
    lines += [f"- {f}: p99 {v['p99']}, max {v['max']}" for f, v in summary["steps"]["fidelity"].items()] or ["- (no face edits)"]
    lines += ["", "## Animation QA (synthetic voices)"]
    if isinstance(qa, dict) and qa:
        for v, q in qa.items():
            ok = sum(1 for c in q["checks"] or [] if c.get("pass"))
            lines.append(f"- {v}: {'PASS' if q['passed'] else 'FAIL'} ({ok}/{len(q['checks'] or [])} checks)")
            lines += [f"  - {'ok  ' if c.get('pass') else 'FAIL'} {c['check']}: {c['detail']}" for c in q["checks"] or []]
    else:
        lines.append("- skipped")
    lines += ["", "## Recordings", *[f"- {f}" for f in sorted(os.listdir(rec)) if not f.startswith("_")]]
    open(os.path.join(out, "summary.md"), "w").write("\n".join(lines) + "\n")
    json.dump(summary, open(os.path.join(out, "summary.json"), "w"), indent=1)
    zp = os.path.join(out, f"{prof.id}_batch_review.zip")
    with zipfile.ZipFile(zp, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(os.path.join(out, "summary.md"), "summary.md")
        z.write(os.path.join(out, "check", "report.md"), "check_report.md")
        for r in records:
            z.write(os.path.join(out, "delivery", "_provenance", r), "provenance/" + r)
        for f in sorted(os.listdir(rec)):
            if not f.startswith("_"):
                z.write(os.path.join(rec, f), f)
    print("\n".join(lines)); print("\nreview pack:", zp)

    # install: only a batch that passed animation QA for every voice (all 8 checks) goes into the repository
    if a.install:
        gate = qa_gate(qa, a.voices.split(","))
        if gate and not a.force:
            print("Not installed: " + "; ".join(gate) + ". Fix the artwork or rerun with --force (recorded in the manifest).")
            return 1
        os.makedirs(os.path.join(art, "kit"), exist_ok=True)
        for f in delivered:
            if f == prof.master:
                os.makedirs(os.path.join(art, "master"), exist_ok=True)
                shutil.copyfile(os.path.join(kit, f), os.path.join(art, "master", f))
                open(os.path.join(art, "master", "SHA256SUMS.txt"), "w").write(f"{sha256(os.path.join(art, 'master', f))}  {f}\n")
            else:
                shutil.copyfile(os.path.join(kit, f), os.path.join(art, "kit", f))
        names = sorted(n for n in os.listdir(os.path.join(art, "kit")) if n.endswith(".png"))
        open(os.path.join(art, "kit", "SHA256SUMS.txt"), "w").write("".join(f"{sha256(os.path.join(art, 'kit', n))}  {n}\n" for n in names))
        # provenance: one folder per batch with the delivery's own records and a manifest (checksums, date, status)
        stem = re.sub(r"[^A-Za-z0-9._-]+", "_", os.path.splitext(os.path.basename(a.delivery.rstrip("/")))[0])
        pv = os.path.join(art, "provenance", summary["receivedUtc"][:10] + "_" + stem)
        os.makedirs(pv, exist_ok=True)
        for r in records:
            shutil.copyfile(os.path.join(out, "delivery", "_provenance", r), os.path.join(pv, r))
        manifest = {k: summary.get(k) for k in ("profile", "delivery", "receivedUtc", "deliverySha256", "files", "provenanceRecords", "ignored", "landmarks")}
        manifest["check"] = summary["steps"]["check"]; manifest["fidelity"] = summary["steps"]["fidelity"]
        manifest["qaPassed"] = {v: q["passed"] for v, q in qa.items()} if isinstance(qa, dict) else None
        manifest["qaGate"] = qa_gate(qa, a.voices.split(",")) or "passed"
        manifest["forced"] = bool(a.force)
        json.dump(manifest, open(os.path.join(pv, "BATCH_MANIFEST.json"), "w"), indent=1)
        os.makedirs(os.path.join(art, "build"), exist_ok=True)
        target = os.path.join(art, "build", ("nova_review" if prof.id == "nova" else f"{prof.id}_review") + ".vxart")
        shutil.copyfile(pkg, target)
        print("installed into", art, "and", target, "(not committed)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
