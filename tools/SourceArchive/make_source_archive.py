"""Sanitized, deterministic source archive of the tracked tree at one commit, with a SHA-256 manifest.

Reads only what git tracks at --commit (never the working tree, so untracked or ignored local files cannot leak in).
Policy (version 2):
  * secret-like names (keys, certificates, .env, secrets*.json, local settings) are excluded;
  * runtime and personal data (databases, logs, audio, screenshots folders, test results) are excluded;
  * caches (__pycache__, *.pyc, bin/, obj/) and symlinks/submodules are excluded;
  * CI screenshots and recordings under docs/images/ are excluded (CLAUDE.md: no screenshots);
  * binary files larger than --max-binary-bytes (default 1 MiB) are excluded (character masters, .vrm, .vxart);
    their path, size and SHA-256 stay in the manifest so the owner can match them to the repository;
  * binary files are included only for allow-listed image types (BINARY_ALLOWED);
  * every included file is scanned for key/token patterns (raw bytes and UTF-16/32 decodings); any hit outside the
    paths allow-listed in .gitleaks.toml (whole-path match) stops the build (exit 2) without printing the secret.
The zip is byte-for-byte reproducible: sorted entries, the commit time as every entry's time, fixed permissions.
MANIFEST.json (inside the zip and next to it) lists every included file with size and SHA-256 and every excluded
file with its reason; <zip>.sha256 holds the archive's own hash.

  python3 -I tools/SourceArchive/make_source_archive.py --repo . --commit HEAD --out ../VoxStride-source.zip
"""
import argparse, datetime, fnmatch, hashlib, json, os, re, subprocess, sys, zipfile

POLICY_VERSION = 2
SECRET_NAMES = ["*.env", ".env*", "secrets*.json", "appsettings.Local.json", "*.pfx", "*.p12", "*.snk", "*.pem", "*.key",
                "id_rsa*", "id_ed25519*", "*apikey*", "*api-key*", "*.publishsettings", "credentials*.json", "settings.local.json"]
DATA_NAMES = ["*.db", "*.db-shm", "*.db-wal", "*.sqlite", "*.log", "*.trx", "*.dmp",
              # audio and video (CLAUDE.md: no audio or recordings)
              "*.wav", "*.mp3", "*.pcm", "*.m4a", "*.ogg", "*.oga", "*.flac", "*.opus", "*.aac", "*.wma", "*.aif", "*.aiff",
              "*.webm", "*.mp4", "*.m4v", "*.mov", "*.avi", "*.mkv", "*.wmv"]
DATA_DIRS = ["logs/", "screenshots/", "recordings/", "captures/", "testresults/", "test-output/", "evidence-local/", "playwright-profile/"]
CACHE = ["*.pyc", "*.pyo"]
CACHE_DIRS = ["__pycache__/", "bin/", "obj/", ".vs/"]
# Binary files are included only when their type is listed here (and they are small); everything else binary is
# excluded, because a binary format can hide text the secret scan cannot see (compressed streams).
BINARY_ALLOWED = ["*.png", "*.ico", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp"]
SCREENSHOT_PREFIXES = ["docs/images/"]
SECRET_PATTERNS = [
    ("anthropic-key", r"sk-ant-[A-Za-z0-9_\-]{20,}"),
    ("openai-key", r"\bsk-(?:proj-)?[A-Za-z0-9_\-]{32,}"),
    ("google-api-key", r"AIza[0-9A-Za-z_\-]{35}"),
    ("github-token", r"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36}\b|github_pat_[A-Za-z0-9_]{50,}"),
    ("aws-access-key", r"\bAKIA[0-9A-Z]{16}\b"),
    ("private-key", r"-----BEGIN (?:RSA |EC |OPENSSH |DSA |ENCRYPTED )?PRIVATE KEY-----"),
    ("slack-token", r"\bxox[baprs]-[A-Za-z0-9-]{10,}"),
]


def git(repo, *args, binary=False):
    r = subprocess.run(["git", "-C", repo, *args], capture_output=True, check=True)
    return r.stdout if binary else r.stdout.decode("utf-8", "replace").strip()


def gitleaks_allowlist(repo, commit):
    """Paths allow-listed in .gitleaks.toml at the same commit (regexes in the `paths = [...]` line)."""
    try:
        text = git(repo, "show", f"{commit}:.gitleaks.toml")
    except subprocess.CalledProcessError:
        return []
    m = re.search(r"^paths\s*=\s*\[(.*)\]\s*$", text, re.M)
    return [re.compile(p) for p in re.findall(r"'''(.*?)'''", m.group(1))] if m else []


def scan_views(data):
    """The bytes as stored plus UTF-16/UTF-32 decodings (re-encoded as UTF-8), so a key written in a wide encoding
    or embedded in a binary is still seen. Every included file is scanned, text or binary."""
    views = [("raw", data)]
    for enc in ("utf-16-le", "utf-16-be", "utf-32-le", "utf-32-be"):
        for start in (0, 1, 2, 3) if enc.startswith("utf-32") else (0, 1):
            try:
                t = data[start:].decode(enc, errors="ignore").encode("utf-8", errors="ignore")
            except (UnicodeError, ValueError):
                continue
            views.append((enc if start == 0 else f"{enc}+{start}", t))
    return views


def classify(path, size, is_binary, max_binary):
    name = path.rsplit("/", 1)[-1]
    segs = [s.lower() + "/" for s in path.split("/")[:-1]]
    if any(fnmatch.fnmatch(name.lower(), p.lower()) for p in SECRET_NAMES):
        return "secret-like name"
    if any(fnmatch.fnmatch(name.lower(), p.lower()) for p in DATA_NAMES) or any(s in DATA_DIRS for s in segs):
        return "runtime/personal data type"
    if any(fnmatch.fnmatch(name.lower(), p) for p in CACHE) or any(s in CACHE_DIRS for s in segs):
        return "cache/build output"
    if any(path.lower().startswith(p) for p in SCREENSHOT_PREFIXES):
        return "screenshot/recording (CI evidence image)"
    if is_binary and size > max_binary:
        return f"binary larger than {max_binary} bytes"
    if is_binary and not any(fnmatch.fnmatch(name.lower(), p) for p in BINARY_ALLOWED):
        return "binary type not allow-listed"
    return None


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--repo", default=".")
    ap.add_argument("--commit", default="HEAD")
    ap.add_argument("--out", required=True)
    ap.add_argument("--max-binary-bytes", type=int, default=1 << 20)
    a = ap.parse_args()
    repo = os.path.abspath(a.repo)
    commit = git(repo, "rev-parse", "--verify", a.commit + "^{commit}")
    tree = git(repo, "rev-parse", commit + "^{tree}")
    ctime = int(git(repo, "log", "-1", "--format=%ct", commit))
    dt = datetime.datetime.fromtimestamp(max(ctime, 315532800), datetime.timezone.utc)
    zip_time = (dt.year, dt.month, dt.day, dt.hour, dt.minute, dt.second - dt.second % 2)
    allow = gitleaks_allowlist(repo, commit)
    patterns = [(n, re.compile(p.encode())) for n, p in SECRET_PATTERNS]

    entries = []
    for rec in git(repo, "ls-tree", "-r", "-z", "--long", "--full-tree", commit, binary=True).split(b"\0"):
        if not rec:
            continue
        meta, path = rec.split(b"\t", 1)
        mode, kind, sha, size = meta.decode().split()
        entries.append((path.decode("utf-8"), mode, kind, sha, 0 if size == "-" else int(size)))
    entries.sort(key=lambda e: e[0])

    included, excluded, hits = [], [], []
    blobs = {}
    for path, mode, kind, sha, size in entries:
        if kind != "blob" or mode == "120000":
            excluded.append({"path": path, "size": size, "reason": "symlink or submodule"})
            continue
        data = git(repo, "cat-file", "blob", sha, binary=True)
        # UTF-16/32 text (with a byte-order mark) contains NULs but is text: included and scanned in its decoding
        wide_text = data.startswith((b"\xff\xfe", b"\xfe\xff", b"\x00\x00\xfe\xff"))
        is_binary = b"\0" in data[:8192] and not wide_text
        digest = hashlib.sha256(data).hexdigest()
        reason = classify(path, size, is_binary, a.max_binary_bytes)
        if reason:
            excluded.append({"path": path, "size": size, "sha256": digest, "reason": reason})
            continue
        # gitleaks semantics: an allow-list path regex must match the whole path (fullmatch, not search)
        if not any(r.fullmatch(path) for r in allow):
            for view, text in scan_views(data):
                for name, rx in patterns:
                    for m in rx.finditer(text):
                        line = text.count(b"\n", 0, m.start()) + 1
                        hits.append(f"{path}:{line} ({name}{'' if view == 'raw' else ', ' + view})")
        included.append({"path": path, "size": size, "sha256": digest, "mode": mode})
        blobs[path] = data

    if hits:
        print("STOP: possible secrets in files that would be archived (values not shown):", file=sys.stderr)
        for h in hits:
            print("  " + h, file=sys.stderr)
        return 2

    manifest = {
        "archive": "VoxStride sanitized source", "policyVersion": POLICY_VERSION, "commit": commit, "tree": tree,
        "commitTime": dt.strftime("%Y-%m-%dT%H:%M:%SZ"), "maxBinaryBytes": a.max_binary_bytes,
        "includedCount": len(included), "includedBytes": sum(f["size"] for f in included),
        "excludedCount": len(excluded), "excludedBytes": sum(f["size"] for f in excluded),
        "files": included, "excluded": excluded,
        "note": "Pattern-based secret scan only; it does not detect personal data in prose. The full history is scanned by gitleaks in CI.",
    }
    manifest_bytes = (json.dumps(manifest, indent=1, ensure_ascii=False) + "\n").encode("utf-8")
    prefix = f"VoxStride-{commit[:12]}/"
    out = os.path.abspath(a.out)
    os.makedirs(os.path.dirname(out), exist_ok=True)
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        def add(name, data, exe=False):
            zi = zipfile.ZipInfo(prefix + name, zip_time)
            zi.compress_type = zipfile.ZIP_DEFLATED
            zi.create_system = 3
            zi.external_attr = ((0o100755 if exe else 0o100644) << 16)
            z.writestr(zi, data, compresslevel=9)
        add("MANIFEST.json", manifest_bytes)
        for f in included:
            add(f["path"], blobs[f["path"]], f["mode"] == "100755")
    with open(os.path.splitext(out)[0] + ".MANIFEST.json", "wb") as f:
        f.write(manifest_bytes)
    zsha = hashlib.sha256(open(out, "rb").read()).hexdigest()
    with open(out + ".sha256", "w", encoding="ascii", newline="\n") as f:
        f.write(f"{zsha}  {os.path.basename(out)}\n")
    print(f"archive {out}: {len(included)} files ({manifest['includedBytes']} bytes) included, {len(excluded)} excluded "
          f"({manifest['excludedBytes']} bytes); commit {commit[:12]}; sha256 {zsha}")
    reasons = {}
    for e in excluded:
        reasons[e["reason"]] = reasons.get(e["reason"], 0) + 1
    for r, n in sorted(reasons.items()):
        print(f"  excluded {n:4d}  {r}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
