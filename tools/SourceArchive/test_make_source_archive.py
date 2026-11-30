"""Tests for make_source_archive.py on synthetic git repositories (no real data, fake keys built at run time).

  python3 -I -m unittest discover -s tools/SourceArchive -p "test_*.py"
"""
import json, os, subprocess, sys, tempfile, unittest, zipfile

TOOL = os.path.join(os.path.dirname(os.path.abspath(__file__)), "make_source_archive.py")
FAKE_KEY = "sk-ant-" + "a" * 32          # synthetic, matches the anthropic-key pattern
GITLEAKS = "[allowlist]\npaths = ['''tests/LogTests\\.cs''']\n"


def make_repo(files):
    d = tempfile.mkdtemp(prefix="vs-sa-test-")
    def g(*a):
        subprocess.run(["git", "-C", d, *a], check=True, capture_output=True)
    g("init", "-q")
    g("config", "user.email", "test@example.invalid")
    g("config", "user.name", "test")
    for rel, data in files.items():
        full = os.path.join(d, rel)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "wb") as f:
            f.write(data if isinstance(data, bytes) else data.encode("utf-8"))
    g("add", "-A")
    g("commit", "-q", "-m", "synthetic")
    return d


def run(repo):
    out = os.path.join(tempfile.mkdtemp(prefix="vs-sa-out-"), "src.zip")
    p = subprocess.run([sys.executable, "-I", TOOL, "--repo", repo, "--out", out], capture_output=True, text=True)
    manifest = None
    mpath = os.path.splitext(out)[0] + ".MANIFEST.json"
    if os.path.exists(mpath):
        manifest = json.load(open(mpath, encoding="utf-8"))
    return p, out, manifest


class SourceArchiveTests(unittest.TestCase):
    def test_clean_repo_builds_and_is_reproducible(self):
        repo = make_repo({"a.txt": "hello\n", ".gitleaks.toml": GITLEAKS})
        p1, out1, m = run(repo)
        p2, out2, _ = run(repo)
        self.assertEqual(p1.returncode, 0, p1.stderr)
        self.assertEqual(open(out1, "rb").read(), open(out2, "rb").read())
        self.assertIn("a.txt", [f["path"] for f in m["files"]])

    def test_plain_key_stops(self):
        p, _, _ = run(make_repo({"leak.txt": f"key={FAKE_KEY}\n"}))
        self.assertEqual(p.returncode, 2)
        self.assertNotIn(FAKE_KEY, p.stderr + p.stdout)

    def test_allowlist_is_whole_path_not_substring(self):  # review 1(a)
        repo = make_repo({".gitleaks.toml": GITLEAKS, "tests/LogTests.cs": f"// {FAKE_KEY}\n",
                          "tests/LogTests.cs.bak/leak.txt": f"{FAKE_KEY}\n", "x/tests/LogTests.cs": f"{FAKE_KEY}\n"})
        p, _, _ = run(repo)
        self.assertEqual(p.returncode, 2)
        self.assertIn("tests/LogTests.cs.bak/leak.txt", p.stderr)
        self.assertIn("x/tests/LogTests.cs", p.stderr)
        self.assertNotIn("tests/LogTests.cs:1", p.stderr.replace("x/tests/LogTests.cs:1", ""))

    def test_utf16_key_stops(self):  # review 1(b)
        p, _, _ = run(make_repo({"notes.txt": ("﻿key=" + FAKE_KEY + "\r\n").encode("utf-16-le")}))
        self.assertEqual(p.returncode, 2, p.stdout)
        self.assertIn("notes.txt", p.stderr)
        ok, _, m = run(make_repo({"clean.txt": "\ufeffno secrets here\r\n".encode("utf-16-le")}))
        self.assertEqual(ok.returncode, 0, ok.stderr)
        self.assertIn("clean.txt", [f["path"] for f in m["files"]])  # wide text is kept (and scanned), not dropped

    def test_key_inside_allowed_small_binary_stops(self):  # review 1(b)
        png = b"\x89PNG\r\n\x1a\n\x00\x00\x00\x0dIHDR" + b"\x00" * 20 + b"tEXtComment\x00" + FAKE_KEY.encode()
        p, _, _ = run(make_repo({"img/x.png": png}))
        self.assertEqual(p.returncode, 2)

    def test_unknown_binary_type_is_excluded(self):  # review 1(b)
        p, _, m = run(make_repo({"blob.bin": b"\x00\x01\x02" * 10, "a.txt": "x\n"}))
        self.assertEqual(p.returncode, 0, p.stderr)
        self.assertEqual({e["path"]: e["reason"] for e in m["excluded"]}.get("blob.bin"), "binary type not allow-listed")

    def test_folder_names_are_case_insensitive_and_media_excluded(self):  # review 1(c)
        files = {"Screenshots/s.png": b"\x89PNG\x00", "Docs/Images/c.png": b"\x89PNG\x00", "Logs/run.txt": "x\n",
                 "a.txt": "x\n"}
        for ext in ["ogg", "flac", "opus", "aac", "webm", "mp4", "mov", "MP3"]:
            files[f"media/clip.{ext}"] = b"\x00media"
        p, _, m = run(make_repo(files))
        self.assertEqual(p.returncode, 0, p.stderr)
        kept = [f["path"] for f in m["files"]]
        self.assertEqual(kept, ["a.txt"])


if __name__ == "__main__":
    unittest.main()
