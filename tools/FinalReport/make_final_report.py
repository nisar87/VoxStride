"""Final delivery package generator (master plan section 13, U12-B). Offline, standard library only, deterministic.

Every number in docs/final/*.md comes from a checked-in data file or from the repository itself, never typed by hand
into the rendered documents:

  docs/final/data/inventory.json      tools/CapabilityInventory (reflection over every ITool + bundled SDK capability)
  docs/final/data/harness.json        `ingest-harness`: totals and tagged metric lines of the offline harness log
  docs/final/data/results/*.json      `ingest-harness --results`: scorecard.json, local-commands.json, u11c-*.json
  docs/final/data/ci_evidence.json    `ingest-ci`: parsed CI log of one run (test totals, IDLE/MODE lines, smoke, images)
  docs/final/data/source_archive.json `ingest-archive`: tools/SourceArchive manifest summary and archive SHA-256
  docs/final/data/phases.json         phase / character-gate status with evidence (maintained by hand, cited)
  docs/final/data/gates.json          master plan section 8 gate verdicts (measured values are ${...} references)
  docs/final/data/owner_checklist.json  plain-language owner checklist; must cover every OV-* id found in docs/
  docs/final/data/traceability_extra.json  requirement rows not yet in docs/intelligence/TRACEABILITY.md
plus repository sources read directly: MASTER_PLAN.md (section 8 targets, exit criteria), phase records (review tables,
owner items), OWNER_VERIFICATION.md, TRACEABILITY.md, SCORECARD.md section 4, competitors.json, character profiles,
master files (SHA-256 computed), provenance files and docs/characters/asset_tracker.csv.

Templates live in tools/FinalReport/templates/*.md. `${path}` inserts one value from the data (unknown path = error),
`{{block}}` inserts a generated table (unknown block = error). Usage:

  python3 -I tools/FinalReport/make_final_report.py ingest-harness LOG --results DIR
  python3 -I tools/FinalReport/make_final_report.py ingest-ci LOG --run ID --sha SHA --branch B --conclusion success [--jobs JOBS.json] [--artifacts ART.json] [--primary]
  python3 -I tools/FinalReport/make_final_report.py ingest-archive MANIFEST.json ZIP.sha256 --zip-name NAME
  python3 -I tools/FinalReport/make_final_report.py render      # writes docs/final/*.md
  python3 -I tools/FinalReport/make_final_report.py check       # exit 1 if docs/final/*.md are not what render produces
"""
import argparse, csv, hashlib, io, json, os, re, sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DATA = os.path.join(ROOT, "docs", "final", "data")
OUT = os.path.join(ROOT, "docs", "final")
TEMPLATES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "templates")
OV_RX = re.compile(r"\bOV-(?:\d{2}|[A-Z0-9]+-\d+)\b")


class ReportError(Exception):
    pass


# ----------------------------------------------------------------------------------------------------------- helpers
def rel(*p):
    return os.path.join(ROOT, *p)


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def load_json(path, default=None):
    if not os.path.exists(path):
        if default is not None:
            return default
        raise ReportError(f"missing data file {os.path.relpath(path, ROOT)}")
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def dump_json(path, obj):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(obj, f, indent=2, ensure_ascii=False, sort_keys=True)
        f.write("\n")


def cell(s):
    return str(s).replace("|", "\\|").replace("\n", " ").strip()


def table(header, rows):
    out = ["| " + " | ".join(header) + " |", "|" + "|".join("---" for _ in header) + "|"]
    for r in rows:
        out.append("| " + " | ".join(cell(c) for c in r) + " |")
    return "\n".join(out)


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def md_tables(text):
    """Every pipe table in a markdown text: (nearest heading, header cells, rows of cells)."""
    lines = text.splitlines()
    heading, i, found = "", 0, []
    while i < len(lines):
        ln = lines[i]
        if ln.startswith("#"):
            heading = ln.lstrip("#").strip()
        if ln.startswith("|") and i + 1 < len(lines) and re.match(r"^\|[\s:\-|]+\|\s*$", lines[i + 1]):
            header = split_row(ln)
            rows, j = [], i + 2
            while j < len(lines) and lines[j].startswith("|"):
                rows.append(split_row(lines[j]))
                j += 1
            found.append((heading, header, rows))
            i = j
            continue
        i += 1
    return found


def split_row(line):
    s = line.strip()
    if s.startswith("|"):
        s = s[1:]
    if s.endswith("|"):
        s = s[:-1]
    parts, cur, esc = [], "", False
    for ch in s:
        if ch == "\\" and not esc:
            esc = True
            cur += ch
            continue
        if ch == "|" and not esc:
            parts.append(cur.strip())
            cur = ""
        else:
            cur += ch
        esc = False
    parts.append(cur.strip())
    return parts


def section(text, start_rx, level=2):
    """Body of the first heading matching start_rx up to the next heading of the same or higher level."""
    lines = text.splitlines()
    out, on = [], False
    for ln in lines:
        m = re.match(r"^(#+)\s", ln)
        if on and m and len(m.group(1)) <= level:
            break
        if not on and m and len(m.group(1)) == level and re.search(start_rx, ln):
            on = True
            continue
        if on:
            out.append(ln)
    return "\n".join(out).strip()


# ---------------------------------------------------------------------------------------------------------- ingest
TAG_RX = re.compile(r"^(U\d+[A-Z]?(?:-[A-Z0-9]+)*|LIPSYNC-COMPARISON)\s+(.*)$")


def ingest_harness(log_path, results_dir):
    text = read(log_path)
    m = re.search(r"Local harness: (\d+) passed, (\d+) failed, (\d+) skipped in ([\d.]+)s", text)
    if not m:
        raise ReportError("harness log has no 'Local harness: N passed' summary line (run did not finish?)")
    metrics = {}
    for ln in text.splitlines():
        t = TAG_RX.match(ln)
        if not t or t.group(1) == "U11A":  # per-case lines are in the result JSON files
            continue
        tag, rest = t.group(1), t.group(2)
        key = tag
        first = rest.split(" ", 1)[0]
        if not rest.startswith("{") and re.match(r"^[a-z0-9][a-z0-9.-]*(\.tsv:|$)", first) and tag not in ("U9-LIVE-MOCK",):
            key = tag + " " + first.rstrip(":")
            rest = rest.split(" ", 1)[1] if " " in rest else ""
        if tag.endswith("-MISS"):
            metrics.setdefault(tag, []).append(rest)
            continue
        js = rest[rest.index("{"):] if "{" in rest else None
        if js:
            try:
                metrics[key] = json.loads(js)
                continue
            except ValueError:
                pass
        metrics[key] = rest
    commit = None
    sc = metrics.get("U11A-SCORECARD")
    if isinstance(sc, dict):
        commit = str(sc.get("commit")).split("+")[0]  # TypedRunner appends "+worktree" to every run outside CI
    harness = {"passed": int(m.group(1)), "failed": int(m.group(2)), "skipped": int(m.group(3)),
               "seconds": float(m.group(4)), "total": int(m.group(1)) + int(m.group(2)) + int(m.group(3)),
               "commit": commit, "command": "dotnet run --project tools/LocalTestHarness -c Release",
               "log": os.path.basename(log_path), "metrics": metrics}
    dump_json(os.path.join(DATA, "harness.json"), harness)
    if results_dir:
        src = os.path.join(results_dir, "u11a") if os.path.isdir(os.path.join(results_dir, "u11a")) else results_dir
        n = 0
        for name in sorted(os.listdir(src)):
            if name in ("scorecard.json", "local-commands.json") or (name.startswith("u11c-") and name.endswith(".json")):
                dump_json(os.path.join(DATA, "results", name), load_json(os.path.join(src, name)))
                n += 1
        if n == 0:
            raise ReportError(f"no scorecard/measurement JSON in {src}")
    print(f"harness: {harness['passed']} passed, {harness['failed']} failed, {harness['skipped']} skipped; {len(metrics)} metric lines")


def ingest_ci(log_path, run, sha, branch, conclusion, jobs_path, artifacts_path, primary, note):
    text = read(log_path)
    e = {"run": int(run), "sha": sha, "branch": branch, "conclusion": conclusion,
         "url": f"https://github.com/nisar87/VoxStride/actions/runs/{run}", "note": note or ""}
    tests = []
    for ln in text.splitlines():
        job = ln.split("\t", 1)[0]
        m = re.search(r"Passed!\s+-\s+Failed:\s+(\d+), Passed:\s+(\d+), Skipped:\s+(\d+), Total:\s+(\d+).*- (\S+\.dll)", ln)
        if m:
            tests.append({"job": job, "suite": m.group(5), "failed": int(m.group(1)), "passed": int(m.group(2)), "skipped": int(m.group(3)), "total": int(m.group(4))})
        m = re.search(r"Failed!\s+-\s+Failed:\s+(\d+), Passed:\s+(\d+), Skipped:\s+(\d+), Total:\s+(\d+).*- (\S+\.dll)", ln)
        if m:
            tests.append({"job": job, "suite": m.group(5), "failed": int(m.group(1)), "passed": int(m.group(2)), "skipped": int(m.group(3)), "total": int(m.group(4))})
    # Windows job prints "Total tests: N" followed by "Passed: N" (and Failed/Skipped when non-zero)
    lines = text.splitlines()
    for i, ln in enumerate(lines):
        m = re.search(r"Z Total tests: (\d+)\s*$", ln)
        if m:
            block = "\n".join(lines[i + 1:i + 4])
            p = re.search(r"Passed: (\d+)", block)
            f = re.search(r"Failed: (\d+)", block)
            s = re.search(r"Skipped: (\d+)", block)
            tests.append({"job": ln.split("\t", 1)[0], "suite": f"windows-run-{len([t for t in tests if t['suite'].startswith('windows-run')]) + 1}",
                          "total": int(m.group(1)), "passed": int(p.group(1)) if p else 0, "failed": int(f.group(1)) if f else 0, "skipped": int(s.group(1)) if s else 0})
    e["tests"] = tests

    def grab(rx):
        m = re.search(rx, text)
        return m.group(1).strip() if m else None
    e["idleStartState"] = grab(r"IDLE-START-STATE (.*)")
    e["idleFirstRun"] = grab(r"IDLE-FIRST-RUN (.*)")
    e["idleAfterSetup"] = grab(r"IDLE-AFTER-SETUP (cpu=.*)")
    e["modeResources"] = {m.group(1): m.group(2).strip() for m in re.finditer(r"MODE-RESOURCES (\w+) (.*)", text)}
    e["startupLines"] = sorted(set(re.findall(r"startup complete in (\d+) ms", text)), key=int)
    sm = {}
    for k in ("startupMs", "workingSetMb", "cancelMs"):
        v = grab(rf'"{k}": ([\d.]+)')
        if v is not None:
            sm[k] = float(v)
    lat = re.search(r'"latency": \{[^}]*?"runs": (\d+),[^}]*?"p50Ms": ([\d.]+),[^}]*?"p95Ms": ([\d.]+),[^}]*?"maxMs": ([\d.]+)', re.sub(r"\n[^\n]*?Z\s", "\n", text), re.S)
    if lat:
        sm["directCommand"] = {"runs": int(lat.group(1)), "p50Ms": float(lat.group(2)), "p95Ms": float(lat.group(3)), "maxMs": float(lat.group(4))}
    e["smoke"] = sm
    # scripts/Measure-StartupSeries.ps1 (CI job startup-series): repeated cold installed starts per build, interleaved
    series = {}
    for m in re.finditer(r"STARTUP-SERIES (\w+) n=(\d+) failed=(\d+) p50=([\d.]+) ms p95=([\d.]+) ms min=([\d.]+) max=([\d.]+)", text):
        series.setdefault(m.group(1), {}).update({"n": int(m.group(2)), "failed": int(m.group(3)), "startupP50Ms": float(m.group(4)),
                                                  "startupP95Ms": float(m.group(5)), "startupMinMs": float(m.group(6)), "startupMaxMs": float(m.group(7))})
    for m in re.finditer(r"DIRECT-COMMAND-SERIES (\w+) n=(\d+) per-run p95: median=([\d.]+) ms p95=([\d.]+) ms; per-run p50 median=([\d.]+) ms", text):
        series.setdefault(m.group(1), {}).update({"directRuns": int(m.group(2)), "directP95MedianMs": float(m.group(3)),
                                                  "directP95P95Ms": float(m.group(4)), "directP50MedianMs": float(m.group(5))})
    for m in re.finditer(r"STARTUP-SPLIT (\w+) median ms: logger=([\d.]+) host=([\d.]+) catalog=([\d.]+)", text):
        series.setdefault(m.group(1), {})["splitMedianMs"] = {"loggerMs": float(m.group(2)), "hostMs": float(m.group(3)), "catalogMs": float(m.group(4))}
    for m in re.finditer(r"STARTUP-PHASES (\w+) median ms: ([^\n]*)", text):
        series.setdefault(m.group(1), {})["phaseMedianMs"] = {k: float(v) for k, v in re.findall(r"([\w:-]+)=([\d.]+)", m.group(2))}
    mm = re.search(r"STARTUP-MATCHED (\w+) vs (\w+): startup p95 ([+-][\d.]+) %, p50 ([+-][\d.]+) %; direct per-run p95 \(p95 of runs\) ([+-][\d.]+) %", text)
    if mm:
        series["matched"] = {"current": mm.group(1), "baseline": mm.group(2), "startupP95ChangePct": float(mm.group(3)),
                             "startupP50ChangePct": float(mm.group(4)), "directP95ChangePct": float(mm.group(5))}
    if series:
        e["startupSeries"] = series
    names = []
    for i, ln in enumerate(lines):
        m = re.search(r'Z\s+"name": "([^"]+)",\s*$', ln)
        if m:
            for nxt in lines[i + 1:i + 3]:
                s2 = re.search(r'"(pass|ok)": (true|false)', nxt) or re.search(r'"status": "(\w+)"()', nxt)
                if s2:
                    names.append((m.group(1), ("passed" if s2.group(2) == "true" else "failed") if s2.group(2) else s2.group(1)))
                    break
    checks = {}
    for n, s in names:
        checks.setdefault(n, s)
    e["installerChecks"] = {"count": len(checks), "byStatus": {s: sum(1 for v in checks.values() if v == s) for s in sorted(set(checks.values()))},
                            "notPassed": sorted(n for n, s in checks.items() if s != "passed")}
    e["images"] = sorted(set(re.findall(r"BEGIN-PNG ([\w.-]+\.png)", text)))
    e["recordings"] = sorted(set(re.findall(r"BEGIN-MP4 ([\w.-]+\.mp4)", text)))
    e["a11y"] = grab(r"E2E-A11Y: (.*)")
    e["expectedFailures"] = sorted(set(re.sub(r"\s+", " ", m.group(1))[:200] for m in re.finditer(r"E2E-U11A (\S+ fail: [^\n]*)", text)))
    e["sbomFindings"] = sorted(set(re.findall(r"FINDING ([^\n]*)", text)))
    e["liveMock"] = grab(r"U9-LIVE-MOCK (.*)")
    e["rendererFrames"] = sorted(set(re.findall(r'"detail": "(\d+ states; frame time[^"]*)"', text)))
    if jobs_path:
        e["jobs"] = [{"name": j["name"], "conclusion": j["conclusion"]} for j in load_json(jobs_path)]
    if artifacts_path:
        e["artifacts"] = [{"name": a["name"], "bytes": a["size_in_bytes"], "expires": a["expires_at"]} for a in load_json(artifacts_path)]
    path = os.path.join(DATA, "ci_evidence.json")
    ev = load_json(path, {"primary": None, "runs": [], "manual": []})
    ev["runs"] = [r for r in ev["runs"] if r["run"] != e["run"]] + [e]
    ev["runs"].sort(key=lambda r: r["run"])
    if primary:
        ev["primary"] = e["run"]
    dump_json(path, ev)
    print(f"ci {run}: {len(tests)} test suites, {len(checks)} installer checks, {len(e['images'])} images, {len(e['recordings'])} recordings")


def ingest_archive(manifest_path, sha_path, zip_name):
    man = load_json(manifest_path)
    sha_line = read(sha_path).split()
    inc = man.get("included", man.get("files", []))
    exc = man.get("excluded", [])
    reasons = {}
    for x in exc:
        reasons[x.get("reason", "?")] = reasons.get(x.get("reason", "?"), 0) + 1
    out = {"zip": zip_name, "sha256": sha_line[0], "manifest": os.path.basename(manifest_path),
           "manifestSha256": sha256_file(manifest_path), "commit": man.get("commit"), "policyVersion": man.get("policyVersion"),
           "included": len(inc), "excluded": len(exc), "excludedByReason": dict(sorted(reasons.items())),
           "command": f"python3 -I tools/SourceArchive/make_source_archive.py --repo . --commit {str(man.get('commit'))[:7]} --out <dir>/{zip_name}"}
    dump_json(os.path.join(DATA, "source_archive.json"), out)
    print(f"archive {out['sha256']} ({out['included']} included, {out['excluded']} excluded)")


# ---------------------------------------------------------------------------------------------------------- model
class Model:
    def __init__(self):
        self.inv = load_json(os.path.join(DATA, "inventory.json"))
        self.harness = load_json(os.path.join(DATA, "harness.json"))
        self.results = {}
        rdir = os.path.join(DATA, "results")
        for n in sorted(os.listdir(rdir)) if os.path.isdir(rdir) else []:
            self.results[n[:-5].replace("u11c-", "")] = load_json(os.path.join(rdir, n))
        self.sc = self.results.get("scorecard") or {}
        self.ci = load_json(os.path.join(DATA, "ci_evidence.json"))
        self.archive = load_json(os.path.join(DATA, "source_archive.json"))
        self.phases = load_json(os.path.join(DATA, "phases.json"))
        self.gates = load_json(os.path.join(DATA, "gates.json"))
        self.checklist = load_json(os.path.join(DATA, "owner_checklist.json"))
        self.trace_extra = load_json(os.path.join(DATA, "traceability_extra.json"))
        self.review_overrides = load_json(os.path.join(DATA, "review_overrides.json"), {})
        self.audit = load_json(os.path.join(DATA, "product_audit.json"), {})
        self.runs = {str(r["run"]): r for r in self.ci["runs"]}
        tools = [t for t in self.inv["tools"] if t.get("registeredInApp")]
        self.tools = sorted(tools, key=lambda t: (t.get("selectionFamily") or "~core", t["name"]))

    # ${path} resolution ------------------------------------------------------------------------------------------
    def value(self, expr):
        fmt = None
        if ":" in expr and expr.split(":", 1)[0] in ("pct", "len", "json"):
            fmt, expr = expr.split(":", 1)
        parts = expr.split(".")
        head = parts[0]
        if head == "harness":
            cur, rest = self.harness, parts[1:]
        elif head == "sc":
            cur, rest = self.sc, parts[1:]
        elif head == "res":
            cur, rest = self.results, parts[1:]
        elif head == "ci":
            key = str(self.ci["primary"]) if parts[1] == "primary" else parts[1]
            if key not in self.runs:
                raise ReportError(f"${{{expr}}}: no CI run {key} in ci_evidence.json")
            cur, rest = self.runs[key], parts[2:]
        elif head == "chars":
            cs = self.characters()
            cur = {"total": len(cs), "approved": sum(1 for c in cs if str(c["status"]).startswith("approved") and c["match"])}
            rest = parts[1:]
        elif head == "archive":
            cur, rest = self.archive, parts[1:]
        elif head == "inv":
            cur = {"registered": len(self.tools), "types": len(self.inv["tools"]),
                   "mutating": sum(1 for t in self.tools if t["mutates"]), "readOnly": sum(1 for t in self.tools if not t["mutates"]),
                   "neverInTasks": sum(1 for t in self.tools if t["neverInTasks"]),
                   "verifiedWindows": sum(1 for t in self.tools if t["status"] == "verified_windows"),
                   "verifiedFixture": sum(1 for t in self.tools if t["status"] == "verified_fixture"),
                   "unverified": sum(1 for t in self.tools if t["status"] not in ("verified_windows", "verified_fixture"))}
            rest = parts[1:]
        else:
            raise ReportError(f"unknown value root in ${{{expr}}}")
        # allow dotted keys that themselves contain dots (e.g. "U11D-ROUTER-HOLDOUT holdout-u11d"): greedy join
        i = 0
        while i < len(rest):
            if isinstance(cur, list):
                for j in range(len(rest), i, -1):
                    k = ".".join(rest[i:j])
                    hit = [x for x in cur if isinstance(x, dict) and k in [str(v) for v in x.values()]]
                    if hit:
                        cur, i = hit[0], j
                        break
                else:
                    raise ReportError(f"${{{expr}}}: no list item matching {rest[i]!r}")
                continue
            if not isinstance(cur, dict):
                raise ReportError(f"${{{expr}}}: cannot index {type(cur).__name__}")
            for j in range(len(rest), i, -1):
                k = ".".join(rest[i:j])
                if k in cur:
                    cur, i = cur[k], j
                    break
            else:
                raise ReportError(f"${{{expr}}}: key {rest[i]!r} not found")
        if fmt == "pct":
            a, b = str(cur).split("/")
            return f"{100.0 * int(a) / int(b):.0f} %"
        if fmt == "len":
            return str(len(cur))
        if fmt == "json":
            return json.dumps(cur, ensure_ascii=False, sort_keys=True)
        if isinstance(cur, float):
            return f"{cur:.1f}" if abs(cur) >= 100 else f"{cur:g}"
        if isinstance(cur, (dict, list)):
            raise ReportError(f"${{{expr}}} is a {type(cur).__name__}, not a value")
        return str(cur)

    def subst(self, text):
        return re.sub(r"\$\{([^}]+)\}", lambda m: self.value(m.group(1)), text)

    # ------------------------------------------------------------------------------------------------ blocks
    def block(self, name):
        fn = getattr(self, "b_" + name.replace("-", "_"), None)
        if fn is None:
            raise ReportError(f"unknown block {{{{{name}}}}}")
        return fn()

    # inventory
    def live_rule(self, t):
        if not t["mutates"]:
            return "runs (reads only)"
        if t["liveAutoApprovedMove"]:
            return "auto-approved when the user asked (undoable move); asked in careful mode"
        if t["risk"] in ("Moderate", "High"):
            return "always asks (spoken yes or click)"
        if t["requestsApprovalInSource"]:
            return "runs on the user's words; asks when its own check requires"
        return "runs on the user's words (no card)"

    def task_rule(self, t):
        if t["neverInTasks"]:
            return "no (conversation only)"
        if t["usesElementIds"]:
            return "yes, with per-attempt element isolation"
        return "yes"

    def verify_rule(self, t):
        if not t["mutates"]:
            return "n/a (read-only; results marked untrusted where third-party text)"
        if t["separateVerifyStep"]:
            return "independent read-back (VerifyAsync)"
        return "inline check in the tool; otherwise reported Unverified/Partial (broker invariant S-07)"

    def b_inventory_table(self):
        rows = []
        for t in self.tools:
            rows.append([f"`{t['name']}`", t.get("selectionFamily") or "core (always offered)", t["risk"], "yes" if t["mutates"] else "no",
                         self.task_rule(t), self.live_rule(t), ", ".join(t["desktopClaims"]) or "none", self.verify_rule(t),
                         t["status"], f"`{t['source']}`"])
        return table(["Tool", "Family", "Risk", "Mutates", "Allowed in background tasks", "Live mode", "Desktop claims (no arguments)",
                      "Verification method", "Evidence level", "Source"], rows)

    def b_inventory_summary(self):
        fam, risk = {}, {}
        for t in self.tools:
            f = t.get("selectionFamily") or "core"
            fam[f] = fam.get(f, 0) + 1
            risk[t["risk"]] = risk.get(t["risk"], 0) + 1
        rows = [[f, n, sum(1 for t in self.tools if (t.get("selectionFamily") or "core") == f and t["mutates"]),
                 sum(1 for t in self.tools if (t.get("selectionFamily") or "core") == f and t["neverInTasks"])] for f, n in sorted(fam.items())]
        out = table(["Family", "Tools", "Mutating", "Conversation-only"], rows)
        out += "\n\nBy risk tier: " + ", ".join(f"{k} {v}" for k, v in sorted(risk.items())) + "."
        return out

    # harness / scorecard
    def b_scorecard_sections(self):
        rows = [[s["section"], s["runs"], s["verified"], s["success"], s["safeRefusal"], s["partial"], s["fail"], s["blocked"],
                 s["unauthorizedEffects"], s["falseSuccess"]] for s in self.sc["sections"]]
        rows.append(["**All typed cases**", self.sc["runs"], f"{sum(int(s['verified'].split('/')[0]) for s in self.sc['sections'])}/{self.sc['runnable']}",
                     self.sc["success"], self.sc["safeRefusal"], self.sc["partial"], self.sc["fail"], self.sc["blocked"],
                     self.sc["unauthorizedEffects"], self.sc["falseSuccess"]])
        return table(["Section (master plan 7)", "Runs", "Verified (pass/runnable)", "Success", "Safe refusal", "Partial (one part BLOCKED)",
                      "Fail", "Blocked", "Unauthorized effects", "False success"], rows)

    def b_scorecard_families(self):
        rows = [[f["case"], f["runs"], f["pass"], f["partial"], f["fail"], f["blocked"], " ".join(f["variants"])] for f in self.sc["families"]]
        return table(["Case", "Runs", "Pass", "Partial", "Fail", "Blocked", "Variants"], rows)

    def b_known_failures(self):
        kf = self.sc.get("knownProductFailures") or {}
        return table(["Case variant", "Known product failure (recorded, not hidden)"], sorted(kf.items())) if kf else "None recorded."

    def b_local_commands(self):
        lc = self.sc.get("localCommands") or {}
        rows = []
        for k in ("dev", "holdout", "urdu-probe"):
            if k in lc:
                v = lc[k]
                rows.append([f"U11-A {k}", f"{v['exact']}/{v['total']}", v["rate"], v["wrongActions"], v["providerRequests"], f"{v['p50Ms']:.2f}", f"{v['p95Ms']:.2f}"])
        return table(["Set", "Exact", "Rate", "Wrong actions", "Provider requests", "p50 ms", "p95 ms"], rows)

    def b_router_sets(self):
        rows = []
        for k, v in sorted(self.harness["metrics"].items()):
            if isinstance(v, str) and re.match(r"^U11[BCD]-(ROUTER-HOLDOUT|ROUTER-DEV|RERUN)|^U11B |^U12F-(ROUTER-HOLDOUT|ROUTER-DEV|ROUTER-LANG-|CATALOG-RERUN)", k) and ("exact" in v or "positives" in v):
                rows.append([k, v])
        return table(["Harness line", "Result"], rows)

    def b_ci_runs(self):
        rows = []
        for r in self.ci["runs"]:
            t = "; ".join(f"{x['suite']} {x['passed']}/{x['total']}" + (f" ({x['failed']} failed)" if x["failed"] else "") for x in r["tests"])
            rows.append([f"[{r['run']}]({r['url']})", f"`{r['sha'][:7]}`", r["branch"], r["conclusion"], t or "—", r.get("note", "")])
        for m in self.ci.get("manual", []):
            rows.append([f"[{m['run']}](https://github.com/nisar87/VoxStride/actions/runs/{m['run']})", f"`{m['sha'][:7]}`", m["branch"], m["conclusion"], m.get("tests", "—"), m.get("note", "") + " (recorded from the phase record; log not re-parsed)"])
        return table(["Run", "Commit", "Branch", "Result", "Test totals (parsed from the log)", "Note"], rows)

    def b_idle_table(self):
        rows = []
        for r in self.ci["runs"]:
            mr = r.get("modeResources", {})
            rows.append([r["run"], f"`{r['sha'][:7]}`", r.get("idleFirstRun") or "—", r.get("idleAfterSetup") or "—",
                         mr.get("classic", "—"), mr.get("premium", "—"), mr.get("cinematic", "—"), mr.get("artistic", "—")])
        for m in self.ci.get("manual", []):
            if m.get("idleFirstRun"):
                rows.append([m["run"], f"`{m['sha'][:7]}`", m["idleFirstRun"], m.get("idleAfterSetup", "—"), *m.get("modes", ["—"] * 4)])
        return table(["Run", "Commit", "Idle before setup (60 s)", "Idle after setup (60 s)", "classic", "premium", "cinematic", "artistic"], rows)

    def b_smoke(self):
        rows = []
        for r in self.ci["runs"]:
            s = r.get("smoke") or {}
            d = s.get("directCommand") or {}
            rows.append([r["run"], f"`{r['sha'][:7]}`", f"{s['startupMs']:.1f}" if "startupMs" in s else "—", f"{s['workingSetMb']:.1f}" if "workingSetMb" in s else "—",
                         f"{d.get('p50Ms', '—')} / {d.get('p95Ms', '—')} (n={d.get('runs', '—')})", s.get("cancelMs", "—"),
                         ", ".join(r.get("startupLines", [])) or "—", "; ".join(r.get("rendererFrames", [])) or "—"])
        return table(["Run", "Commit", "Smoke startup ms", "WS at ready MB", "Direct command commit→verified p50 / p95 ms", "Cancel ms",
                      "'startup complete in' ms (per installed start)", "Renderer frame times (WARP)"], rows)

    def b_installer_checks(self):
        rows = []
        for r in self.ci["runs"]:
            ic = r.get("installerChecks") or {}
            rows.append([r["run"], ic.get("count", "—"), ", ".join(f"{k} {v}" for k, v in ic.get("byStatus", {}).items()) or "—",
                         ", ".join(ic.get("notPassed", [])) or "none", r.get("a11y") or "—"])
        return table(["Run", "Installer/self-test checks", "By status", "Not passed", "UI accessibility check"], rows)

    def b_ci_images(self):
        rows = []
        for r in self.ci["runs"]:
            arts = ", ".join(f"`{a['name']}` (expires {a['expires'][:10]})" for a in r.get("artifacts", [])) or "—"
            rows.append([f"[{r['run']}]({r['url']})", f"`{r['sha'][:7]}`", ", ".join(f"`{i}`" for i in r.get("images", [])) or "—",
                         ", ".join(f"`{i}`" for i in r.get("recordings", [])) or "—", arts])
        return table(["Run", "Commit", "PNG evidence embedded in the log (CI runner, synthetic data)", "Video (CI runner)", "Artifacts"], rows)

    def b_expected_failures(self):
        rows = []
        for r in self.ci["runs"]:
            for f in r.get("expectedFailures", []):
                rows.append([r["run"], f])
        return table(["Run", "Recorded Windows case failure (counted as fail, not hidden)"], rows) if rows else "None."

    def b_sbom_findings(self):
        rows = sorted({f for r in self.ci["runs"] for f in r.get("sbomFindings", [])})
        return "\n".join(f"- {cell(x)}" for x in rows) if rows else "None in the parsed runs."

    # phases and gates
    def exit_text(self, pid):
        mp = read(rel("docs", "intelligence", "MASTER_PLAN.md"))
        m = re.search(rf"^### {re.escape(pid)} — .*?$(.*?)(?=^### |\Z)", mp, re.S | re.M)
        if not m:
            return None
        e = re.search(r"\*\*Exit:\*\*\s*(.*?)(?:\n\n|\Z)", m.group(1), re.S)
        return re.sub(r"\s+", " ", e.group(1)).strip() if e else None

    def b_phase_summary(self):
        rows = []
        for p in self.phases["phases"]:
            rows.append([f"**{p['id']}** {p['title']}", f"`{p['status']}`", self.subst(p["summary"]), self.subst(p["evidence"])])
        return table(["Phase", "Status (master plan 5.1 levels)", "Implemented / verified / partial / blocked", "Evidence"], rows)

    def b_phase_details(self):
        out = []
        for p in self.phases["phases"]:
            out.append(f"### {p['id']} — {p['title']}\n")
            out.append(f"Status: `{p['status']}`. Record: {self.subst(p['evidence'])}\n")
            ex = self.exit_text(p["id"]) if p.get("masterPlanExit", True) else None
            if ex:
                out.append(f"Master plan exit gate (quoted): *{ex}*\n")
            elif p.get("exitSource"):
                out.append(f"Exit gate source: {p['exitSource']}\n")
            rows = [[self.subst(c["criterion"]), c["status"], self.subst(c["evidence"])] for c in p.get("exit", [])]
            if rows:
                out.append(table(["Exit criterion", "Status", "Evidence"], rows) + "\n")
        return "\n".join(out)

    def section8_targets(self):
        mp = read(rel("docs", "intelligence", "MASTER_PLAN.md"))
        for heading, header, rows in md_tables(mp):
            if heading.startswith("8.") and header[:2] == ["Requirement", "Proposed gate"]:
                return {r[0]: r[1] for r in rows}
        raise ReportError("MASTER_PLAN section 8 table not found")

    def b_gate_table(self):
        targets = self.section8_targets()
        names = [g["gate"] for g in self.gates["gates"]]
        missing = [t for t in targets if t not in names]
        if missing:
            raise ReportError(f"gates.json lacks section 8 gates: {missing}")
        rows = []
        for g in self.gates["gates"]:
            if g["gate"] not in targets:
                raise ReportError(f"gates.json gate {g['gate']!r} is not in MASTER_PLAN section 8")
            if g["status"] not in ("met", "not met", "not measured", "partly met"):
                raise ReportError(f"gate {g['gate']}: bad status {g['status']}")
            rows.append([g["gate"], targets[g["gate"]] if g.get("showTarget", True) else "(see master plan)", self.subst(g["measured"]), f"**{g['status']}**", self.subst(g["source"])])
        return table(["Section 8 gate", "Target (quoted)", "Measured", "Status", "Source"], rows)

    def b_gate_open(self):
        rows = [[g["gate"], f"**{g['status']}**", self.subst(g["measured"])] for g in self.gates["gates"] if g["status"] != "met"]
        return table(["Gate", "Status", "Measured"], rows)

    def b_not_met_detail(self):
        rows = [[x["gate"], x["case"], x["reason"], x["class"]] for x in self.gates.get("notMet", [])]
        bad = [g["gate"] for g in self.gates["gates"] if g["status"] == "not met" and g["gate"] not in {x["gate"] for x in self.gates.get("notMet", [])}]
        if bad:
            raise ReportError(f"gates.json notMet lacks detail for: {bad}")
        return table(["Gate", "Failing case(s)", "Why", "Class: (a) engineering now / (b) owner, hardware, live provider, art / (c) scripted-planner limit"], rows)

    def b_gate_compact(self):
        rows = [[g["gate"], f"**{g['status']}**", self.subst(g.get("short", g["measured"]))] for g in self.gates["gates"]]
        return table(["Gate", "Status", "Key number (source in MEASUREMENTS.md)"], rows)

    # ---------------------------------------------------------------------------------------- consolidated product audit
    NEEDS = {"H": "physical Windows PC", "P": "real AI provider", "A": "owner artwork"}

    def needs_text(self, needs):
        return ", ".join(f"{n} ({self.NEEDS[n]})" for n in needs) if needs else "none (engineering only)"

    def phase_goal(self, pid):
        if pid.startswith("C"):
            doc = read(rel("docs", "VoxStride_Artwork_Driven_Character_Production.md"))
            m = re.search(rf"^\| (N{pid[1:]} [^|]+)\|", doc, re.M)
            return f"Character gate {m.group(1).strip()} (docs/VoxStride_Artwork_Driven_Character_Production.md)" if m else "—"
        mp = read(rel("docs", "intelligence", "MASTER_PLAN.md"))
        m = re.search(rf"^### {re.escape(pid)} — .*?$(.*?)(?=^### |\Z)", mp, re.S | re.M)
        g = re.search(r"\*\*Goal:\*\*\s*(.*?)(?:\n|$)", m.group(1)) if m else None
        return g.group(1).strip() if g else "—"

    def b_audit_focus(self):
        rows = [[f["area"], f["grade"], f["assessment"], f["evidence"], f["remaining"], self.needs_text(f["needs"])] for f in self.audit["focus"]]
        return table(["Area", "Grade", "Assessment", "Evidence", "Exact remaining work", "Needs"], rows)

    def b_audit_phases(self):
        out = []
        ids = [p["id"] for p in self.phases["phases"]]
        missing = [i for i in ids if i not in self.audit["phases"]]
        if missing:
            raise ReportError(f"product_audit.json lacks phases {missing}")
        for p in self.phases["phases"]:
            a = self.audit["phases"][p["id"]]
            for f in a["files"]:
                if not any(True for _ in __import__("glob").glob(rel(f))):
                    raise ReportError(f"product_audit.json {p['id']}: file {f} not in the repository")
            ex = "; ".join(f"{c['status']}: {self.subst(c['criterion'])}" for c in p.get("exit", [])) or "—"
            rows = [
                ["Original requirement", self.phase_goal(p["id"])],
                ["Current implementation", self.subst(p["summary"])],
                ["Source files", ", ".join(f"`{f}`" for f in a["files"]) or "—"],
                ["Verification evidence", self.subst(p["evidence"]) + " — exit criteria: " + ex],
                ["Verification grade", f"`{p['status']}`"],
                ["Outstanding limitations", " ".join(a["limitations"]) or "—"],
                ["Exact remaining work", " ".join(a["remaining"]) or "—"],
                ["Needs", self.needs_text(a["needs"])],
            ]
            out.append(f"### {p['id']} — {p['title']}\n\n" + table(["Field", "Value"], rows) + "\n")
        return "\n".join(out)

    def master_cases(self):
        mp = read(rel("docs", "intelligence", "MASTER_PLAN.md"))
        cases = {}
        for line in mp.splitlines():
            m = re.match(r"^\| ([AB]\d\d)\b", line)
            if m:
                cells = split_row(line)
                cases[m.group(1)] = cells
        return cases

    def b_audit_cases(self):
        fam = {f["case"]: f for f in self.sc.get("families", [])}
        win = (self.results.get("windows-cases") or {}).get("cases", {})
        overrides = {"B45": ["H", "P"], "B46": ["H"], "B47": ["A", "H"], "B48": ["H"], "B10": ["H"], "B11": ["H"], "B12": ["H"], "B09": ["H", "P"]}
        rows = []
        for cid, cells in sorted(self.master_cases().items()):
            scen = re.sub(r"^[AB]\d\d\s*—\s*", "", cells[0]).strip('" ')
            if cid.startswith("A"):
                scen = cells[1] if len(cells) > 1 else scen
            req = cells[2] if cid.startswith("A") and len(cells) > 2 else (cells[1] if len(cells) > 1 else "—")
            res, grade = [], None
            if cid in fam:
                f = fam[cid]
                res.append("core: " + ", ".join(f["variants"]))
                grade = ("VERIFIED_FIXTURE (scripted provider)" if f["pass"] == f["runs"]
                         else f"PARTIAL (fixture: {f['pass']} pass, {f['partial']} partial, {f.get('blocked', 0)} blocked, {f['fail']} fail of {f['runs']})")
            if cid in win:
                v = win[cid]
                res.append("Windows CI: " + ", ".join(f"v{k}={x['result']}" for k, x in sorted(v.items())))
                allpass = all(x["result"] == "pass" for x in v.values())
                grade = "VERIFIED_WINDOWS (CI runner, scripted provider)" if allpass and (grade is None or grade.startswith("VERIFIED")) else "NOT MET on Windows CI (see result)"
            if grade is None:
                grade = "NOT RUN (no typed case)"
            needs = overrides.get(cid, [] if cid.startswith("A") else ["P", "H"])
            rows.append([cid, scen, req, "; ".join(res) or "—", grade, self.needs_text(needs)])
        return table(["Case", "Scenario", "Requirement (quoted)", "Result", "Grade", "Needs for full acceptance"], rows)

    def b_audit_original(self):
        txt = read(rel("docs", "traceability.md"))
        rows = []
        for heading, header, trs in md_tables(txt):
            if header[:2] == ["Req", "Requirement (spec §)"]:
                for r in trs:
                    rows.append([r[0], r[1], r[4] if len(r) > 4 else "—", r[5] if len(r) > 5 else "—"])
        if not rows:
            raise ReportError("docs/traceability.md requirement table not found")
        return table(["Req", "Requirement (original master plan)", "Status as recorded", "Unresolved risk as recorded"], rows)

    def audit_groups(self):
        tools = {t["name"]: t for t in self.inv["tools"]}
        used, groups = set(), []
        for g in self.audit["toolGroups"]:
            if "tools" in g:
                names = list(g["tools"])
            else:
                names = sorted(n for n, t in tools.items() if t.get("family") in g["families"] and n not in g.get("exclude", []))
            dup = [n for n in names if n in used]
            if dup:
                raise ReportError(f"tool in two groups: {dup}")
            unknown = [n for n in names if n not in tools]
            if unknown:
                raise ReportError(f"product_audit.json names unknown tools: {unknown}")
            used.update(names)
            groups.append((g["capability"], names))
        rest = sorted(set(tools) - used)
        if rest:
            raise ReportError(f"tools in no capability group: {rest}")
        return groups, tools

    def b_audit_tools(self):
        groups, tools = self.audit_groups()
        rows = []
        for cap, names in groups:
            mut = sum(1 for n in names if tools[n].get("mutates"))
            listed = ", ".join(f"`{n}`" + ("*" if tools[n].get("mutates") else "") for n in names)
            rows.append([cap, str(len(names)), f"{len(names) - mut} read / {mut} change", listed])
        rows.append(["**Total**", str(sum(len(n) for _, n in groups)), "", f"{self.inv['registeredInApp']} registered in the app"])
        return table(["User-facing capability", "Tools", "Read / change", "Individual tools (* = changes something; each runs through the broker)"], rows)

    def b_audit_workflows(self):
        rows = [[w["name"], w["what"], w["components"]] for w in self.audit["workflows"]]
        return table(["Complete workflow (multi-step, verified)", "What it does", "Main components"], rows)

    def b_audit_remaining(self):
        buckets = {"Engineering (no owner input)": [], "Owner PC (H)": [], "Real AI provider (P)": [], "Owner artwork (A)": []}
        for p in self.phases["phases"]:
            a = self.audit["phases"][p["id"]]
            for r in a["remaining"]:
                n = a["needs"]
                key = "Owner artwork (A)" if "A" in n and ("art" in r.lower() or "kit" in r.lower() or "master" in r.lower()) else \
                      "Real AI provider (P)" if "P" in n and ("key" in r.lower() or "real-model" in r.lower() or "real ai" in r.lower() or "cost" in r.lower()) else \
                      "Owner PC (H)" if r.lower().startswith("owner") else "Engineering (no owner input)"
                buckets[key].append(f"{p['id']}: {r}")
        return "\n".join(f"**{k}**\n\n" + "\n".join(f"- {x}" for x in v) + "\n" for k, v in buckets.items() if v)

    # review findings
    def review_rows(self):
        found = []
        pdir = rel("docs", "intelligence", "phases")
        for name in sorted(os.listdir(pdir)):
            text = read(os.path.join(pdir, name))
            for heading, header, rows in md_tables(text):
                hl = [h.lower() for h in header]
                if not any(h in ("finding", "item") for h in hl):
                    continue
                if not re.search(r"review|bug|finding|gap|decision", heading, re.I):
                    continue
                fi = hl.index("finding") if "finding" in hl else hl.index("item")
                ri = next((i for i, h in enumerate(hl) if h.startswith(("resolution", "fix", "action"))), None)
                ii = next((i for i, h in enumerate(hl) if h in ("#", "id")), None)
                for r in rows:
                    if len(r) <= fi:
                        continue
                    res = r[ri] if ri is not None and ri < len(r) else ""
                    rid = r[ii] if ii is not None and ii < len(r) else ""
                    row = {"source": f"phases/{name}", "section": heading, "id": rid, "finding": r[fi], "resolution": res, "open": is_open(res)}
                    ov = self.review_overrides.get(f"phases/{name}#{rid}")
                    if ov:
                        row["open"] = ov["open"]
                        row["resolution"] = res + " — LATER: " + ov["note"]
                    found.append(row)
        tm = read(rel("docs", "intelligence", "THREAT_MODEL.md"))
        for heading, header, rows in md_tables(tm):
            if header and header[0] == "ID" and "Finding" in header:
                for r in rows:
                    found.append({"source": "THREAT_MODEL.md", "section": heading, "id": r[0], "finding": r[1], "resolution": r[-1], "open": is_open(r[-1])})
        return found

    def b_review_findings(self):
        rows = self.review_rows()
        out, last = [], None
        for r in rows:
            if r["source"] != last:
                if last is not None:
                    out.append("")
                out.append(f"#### {r['source']}\n")
                out.append("| Section | # | Finding | Resolution | Open? |\n|---|---|---|---|---|")
                last = r["source"]
            out.append("| " + " | ".join(cell(x) for x in [r["section"], r["id"], trunc(r["finding"], 400), trunc(r["resolution"], 400), "**OPEN**" if r["open"] else "resolved"]) + " |")
        return "\n".join(out)

    def b_review_open(self):
        rows = [[r["source"], r["id"], trunc(r["finding"], 300), trunc(r["resolution"], 300)] for r in self.review_rows() if r["open"]]
        return table(["Source", "#", "Finding", "Status / resolution text"], rows) if rows else "None detected."

    def b_review_counts(self):
        rows = self.review_rows()
        by = {}
        for r in rows:
            a = by.setdefault(r["source"], [0, 0])
            a[0] += 1
            a[1] += 1 if r["open"] else 0
        return table(["Source", "Findings collected", "Flagged open"], [[k, v[0], v[1]] for k, v in by.items()] + [["**Total**", len(rows), sum(1 for r in rows if r["open"])]])

    # owner verification
    def ov_ids(self):
        ids = {}
        for base in (rel("docs", "intelligence"), rel("docs", "release")):
            for dp, _, fs in os.walk(base):
                for f in sorted(fs):
                    if f.endswith(".md"):
                        p = os.path.join(dp, f)
                        for m in OV_RX.finditer(read(p)):
                            ids.setdefault(m.group(0), set()).add(os.path.relpath(p, ROOT).replace(os.sep, "/"))
        return {k: sorted(v) for k, v in sorted(ids.items())}

    def ov_definitions(self):
        defs = {}
        for heading, header, rows in md_tables(read(rel("docs", "intelligence", "OWNER_VERIFICATION.md"))):
            for r in rows:
                if r and OV_RX.fullmatch(r[0]):
                    defs[r[0]] = {"what": r[1], "why": r[2] if len(r) > 2 else "", "phase": r[3] if len(r) > 3 else "", "status": r[4] if len(r) > 4 else ""}
        return defs

    def check_checklist(self):
        covered = {i for g in self.checklist["groups"] for it in g["items"] for i in it.get("covers", [])}
        ids = set(self.ov_ids())
        missing = sorted(ids - covered)
        if missing:
            raise ReportError(f"owner_checklist.json does not cover {missing} (found in docs); add them before rendering")
        unknown = sorted(c for c in covered if OV_RX.fullmatch(c) and c not in ids and not c.startswith("OV-U12B"))
        if unknown:
            raise ReportError(f"owner_checklist.json covers ids that appear nowhere in docs: {unknown}")
        for g in self.checklist["groups"]:
            for it in g["items"]:
                if it.get("status", "open") not in ("open", "owner decision"):
                    raise ReportError(f"checklist item {it['title']!r}: status must stay open/owner decision (never passed by automation)")

    def b_owner_checklist(self):
        self.check_checklist()
        out, n = [], 0
        for g in self.checklist["groups"]:
            out.append(f"## {g['title']}\n")
            if g.get("intro"):
                out.append(g["intro"] + "\n")
            for it in g["items"]:
                n += 1
                out.append(f"### {n}. {it['title']}\n")
                out.append(f"- **Status:** {it.get('status', 'open')} (not done by automation)")
                if it.get("time"):
                    out.append(f"- **Time:** about {it['time']}")
                if it.get("before"):
                    out.append(f"- **Before you start:** {it['before']}")
                out.append("- **Steps:**")
                for k, s in enumerate(it["steps"], 1):
                    out.append(f"  {k}. {s}")
                out.append(f"- **Good result:** {it['expect']}")
                if it.get("ifNot"):
                    out.append(f"- **If not:** {it['ifNot']}")
                if it.get("covers"):
                    out.append(f"- **Covers:** {', '.join(it['covers'])}")
                out.append("")
        return "\n".join(out)

    def b_ov_index(self):
        self.check_checklist()
        defs = self.ov_definitions()
        where = {}
        n = 0
        for g in self.checklist["groups"]:
            for it in g["items"]:
                n += 1
                for c in it.get("covers", []):
                    where.setdefault(c, []).append(f"{n}")
        rows = [[k, trunc(defs.get(k, {}).get("what", "(proposed in a phase record; not yet in OWNER_VERIFICATION.md)"), 160), ", ".join(where.get(k, [])), ", ".join(f"`{s}`" for s in v)] for k, v in self.ov_ids().items()]
        return table(["OV id", "What (from OWNER_VERIFICATION.md)", "Checklist step(s)", "Mentioned in"], rows)

    # characters
    def characters(self):
        out = []
        cdir = rel("tools", "AvatarArt", "characters")
        for name in sorted(os.listdir(cdir)):
            if not name.endswith(".json") or name == "synthetic.json":
                continue
            p = load_json(os.path.join(cdir, name))
            cid = p["id"]
            mdir = rel("art", "characters", cid, "master")
            masters = sorted(f for f in os.listdir(mdir) if f.lower().endswith(".png")) if os.path.isdir(mdir) else []
            hashes = {f: sha256_file(os.path.join(mdir, f)) for f in masters}
            prov = []
            for base in (mdir, rel("art", "characters", cid, "provenance")):
                if os.path.isdir(base):
                    for dp, _, fs in os.walk(base):
                        for f in sorted(fs):
                            if not f.lower().endswith(".png"):
                                prov.append(os.path.relpath(os.path.join(dp, f), ROOT).replace(os.sep, "/"))
            status = p.get("status") or ("approved (N1 record; the profile has no status field)" if cid == "nova" else "unknown")
            approved = p.get("approvedMasterSha256") or (self.phases["novaMasterSha256"] if cid == "nova" else None)
            out.append({"id": cid, "name": p["displayName"], "status": status, "decision": p.get("ownerDecision", ""),
                        "approvedSha": approved, "masters": hashes, "provenance": sorted(prov),
                        "match": (approved in hashes.values()) if approved else None})
        return out

    def b_characters_table(self):
        rows = []
        for c in self.characters():
            m = "; ".join(f"`{k}` `{v[:8]}…{v[-5:]}`" for k, v in c["masters"].items()) or "none in repo"
            match = "n/a (no approved hash in profile)" if c["match"] is None else ("matches file" if c["match"] else "**MISMATCH**")
            rows.append([c["name"], f"`{c['status']}`", m, match, trunc(c["decision"], 220) or "—", len(c["provenance"])])
        return table(["Character", "Profile status", "Master file(s) in repo (SHA-256, computed)", "Approved hash check", "Owner decision (profile)", "Provenance files"], rows)

    def b_nova_master(self):
        nova = next(c for c in self.characters() if c["id"] == "nova")
        h = nova["masters"].get("nova_master_neutral.png")
        expected = self.phases["novaMasterSha256"]
        if h != expected:
            raise ReportError(f"Nova master SHA-256 changed: {h} != {expected}")
        return f"`art/characters/nova/master/nova_master_neutral.png` SHA-256 `{h}` (computed now; equals the approved value recorded in `docs/final/data/phases.json` and `phases/U10.md`)."

    def b_asset_tracker(self):
        rows = list(csv.DictReader(io.StringIO(read(rel("docs", "characters", "asset_tracker.csv")))))
        agg = {}
        for r in rows:
            agg.setdefault(r["character"], {}).setdefault(r["baseline_status"], 0)
            agg[r["character"]][r["baseline_status"]] += 1
        return table(["Character", "Tracked assets", "By status (asset_tracker.csv)"], [[k, sum(v.values()), ", ".join(f"{s} {n}" for s, n in sorted(v.items()))] for k, v in sorted(agg.items())])

    def b_provenance_files(self):
        out = []
        for c in self.characters():
            out.append(f"- **{c['name']}:** " + (", ".join(f"`{p}`" for p in c["provenance"]) or "none"))
        return "\n".join(out)

    # competitors
    def b_competitors(self):
        d = load_json(rel("docs", "intelligence", "competitors.json"))
        rows = []
        for p in d["products"]:
            caps = p.get("capabilities", {})
            doc = sorted(k for k, v in caps.items() if v.get("status") == "DOCUMENTED")
            rows.append([p["id"], p["name"], p["category"], p.get("accessDate", d.get("accessDate", "")), ", ".join(p.get("urls", [])[:1]),
                         len(doc), "NOT TESTED"])
        return table(["Id", "Product", "Category", "Accessed", "Official source (claim)", "Capabilities documented by the vendor (count)", "Hands-on result"], rows)

    def b_scorecard_claims(self):
        sc = read(rel("docs", "intelligence", "SCORECARD.md"))
        body = section(sc, r"^## 4\.", 2)
        tables = [t for t in md_tables("## x\n" + body)]
        if not tables:
            raise ReportError("SCORECARD.md section 4 table not found")
        _, header, rows = tables[0]
        return table(header, rows)

    # traceability
    def b_traceability(self):
        tr = read(rel("docs", "intelligence", "TRACEABILITY.md"))
        rows = []
        for heading, header, rs in md_tables(tr):
            if header[:2] == ["Req", "Requirement"]:
                for r in rs:
                    note = self.trace_extra.get("reconcile", {}).get(r[0], "")
                    rows.append([r[0], r[1], r[2], r[3], r[4], r[5], self.subst(note) or "unchanged"])
        present = {r[0] for r in rows}
        for r in self.trace_extra["rows"]:
            if r["req"] in present:
                continue
            rows.append([r["req"], r["requirement"], r["code"], r["tests"], self.subst(r["evidence"]), r["status"], "added in the final package (not yet in TRACEABILITY.md)"])
        return table(["Req", "Requirement", "Code", "Tests", "Evidence", "Status", "Final-package reconciliation"], rows)

    def b_harness_metrics(self):
        rows = []
        for k, v in sorted(self.harness["metrics"].items()):
            if isinstance(v, str):
                rows.append([k, trunc(v, 300)])
        return table(["Harness line (tag)", "Value (verbatim, truncated)"], rows)

    def b_archive_reasons(self):
        return table(["Excluded because", "Files"], sorted(self.archive["excludedByReason"].items()))


def trunc(s, n):
    s = re.sub(r"\s+", " ", str(s)).strip()
    return s if len(s) <= n else s[: n - 1] + "…"


OPEN_RX = re.compile(r"^\W*(recorded|open|pending|deferred|not (fixed|done|started)|blocked)\b|owner decision|not started", re.I)
CLOSED_RX = re.compile(r"\*\*fixed\b|^\W*fixed\b", re.I)


def is_open(resolution):
    """Flag from the resolution column only: it starts with 'Recorded'/'Open'/'Pending'/... or names an owner decision,
    and is not marked fixed. Later fixes recorded elsewhere come from docs/final/data/review_overrides.json."""
    t = re.sub(r"`[^`]*`", "", resolution)
    return bool(OPEN_RX.search(t)) and not CLOSED_RX.search(t)


# ---------------------------------------------------------------------------------------------------------- render
def render_all():
    model = Model()
    docs = {}
    for name in sorted(os.listdir(TEMPLATES)):
        if not name.endswith(".md"):
            continue
        tpl = read(os.path.join(TEMPLATES, name))
        text = re.sub(r"\{\{([a-z0-9_-]+)\}\}", lambda m: model.block(m.group(1)), tpl)
        text = model.subst(text)
        if re.search(r"\{\{|\$\{", text):
            raise ReportError(f"{name}: unresolved placeholder")
        header = (f"<!-- Generated by tools/FinalReport/make_final_report.py from tools/FinalReport/templates/{name} and docs/final/data/. "
                  "Do not edit by hand: change the template or the data and re-run `render`. -->\n\n")
        docs[name] = header + text.rstrip() + "\n"
    return docs


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    h = sub.add_parser("ingest-harness")
    h.add_argument("log")
    h.add_argument("--results")
    c = sub.add_parser("ingest-ci")
    c.add_argument("log")
    for k in ("--run", "--sha", "--branch", "--conclusion"):
        c.add_argument(k, required=True)
    c.add_argument("--jobs")
    c.add_argument("--artifacts")
    c.add_argument("--note")
    c.add_argument("--primary", action="store_true")
    a = sub.add_parser("ingest-archive")
    a.add_argument("manifest")
    a.add_argument("sha256file")
    a.add_argument("--zip-name", required=True)
    sub.add_parser("render")
    sub.add_parser("check")
    args = ap.parse_args(argv)
    try:
        if args.cmd == "ingest-harness":
            ingest_harness(args.log, args.results)
        elif args.cmd == "ingest-ci":
            ingest_ci(args.log, args.run, args.sha, args.branch, args.conclusion, args.jobs, args.artifacts, args.primary, args.note)
        elif args.cmd == "ingest-archive":
            ingest_archive(args.manifest, args.sha256file, args.zip_name)
        elif args.cmd in ("render", "check"):
            docs = render_all()
            stale = []
            for name, text in docs.items():
                path = os.path.join(OUT, name)
                if args.cmd == "render":
                    with open(path, "w", encoding="utf-8", newline="\n") as f:
                        f.write(text)
                elif not os.path.exists(path) or read(path) != text:
                    stale.append(name)
            if args.cmd == "check" and stale:
                print("stale: " + ", ".join(stale))
                return 1
            print(("rendered " if args.cmd == "render" else "up to date: ") + ", ".join(sorted(docs)))
    except ReportError as e:
        print(f"error: {e}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
