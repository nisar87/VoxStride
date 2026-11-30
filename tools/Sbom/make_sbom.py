"""VoxStride CycloneDX 1.5 SBOM generator (offline, deterministic).

Reads the build files (Directory.Packages.props, every *.csproj), the curated facts in tools/Sbom/components.json and,
optionally, two pieces of CI evidence:
  --dotnet-list FILE    output of `dotnet list VoxStride.sln package --include-transitive --format json` (resolved
                        versions and transitive packages; needs NuGet, so CI only)
  --shipped-files FILE  list of files in the installer payload (default: the newest tools/Sbom/evidence/shipped-files-*.txt)

Shipped scope = the project-reference closure of src/VoxStride.Desktop plus bundled non-NuGet parts and shipped repo
assets. Everything else (tests, probes, art sources) is listed with scope "excluded". Each component carries its
evidence, licence class (compatible / review / incompatible / unknown) and provenance. Findings (unknown licence,
unknown provenance, unresolved version of a shipped part, payload files no component explains) are printed and stored
in metadata properties. `--strict` exits 1 when a shipped component has a finding.

Deterministic: no wall clock and no random ids. The timestamp is --timestamp, else SOURCE_DATE_EPOCH, else the commit
time of HEAD (omitted outside git); serialNumber is a UUID derived from the content.

  python3 -I tools/Sbom/make_sbom.py [--repo .] [--out docs/release/sbom.json] [--dotnet-list deps.json] [--strict]
"""
import argparse, datetime, fnmatch, hashlib, json, os, re, subprocess, sys, uuid
import xml.etree.ElementTree as ET


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def tracked_files(repo):
    """Files git tracks in the working tree (never untracked or ignored local files). Raises when not a git checkout."""
    out = subprocess.run(["git", "-C", repo, "ls-files", "-z"], capture_output=True, check=True).stdout
    return sorted(f.decode("utf-8") for f in out.split(b"\0") if f)


def sha256_tree(repo, rel_dir, tracked):
    """Hash of a tracked directory: SHA-256 over sorted 'relative-path\\0file-hash\\n' lines of its tracked files."""
    prefix = rel_dir.rstrip("/") + "/"
    lines = [f"{f[len(prefix):]}\0{sha256_file(os.path.join(repo, f))}\n" for f in tracked
             if f.startswith(prefix) and os.path.isfile(os.path.join(repo, f))]
    return hashlib.sha256("".join(sorted(lines)).encode()).hexdigest()


def local(tag):
    return tag.rsplit("}", 1)[-1]


def read_props(repo):
    versions = {}
    root = ET.parse(os.path.join(repo, "Directory.Packages.props")).getroot()
    for el in root.iter():
        if local(el.tag) == "PackageVersion":
            versions[el.get("Include")] = el.get("Version")
    return versions


def read_projects(repo, tracked):
    projects = {}
    for rel in (f for f in tracked if f.endswith(".csproj")):
        path = os.path.join(repo, rel)
        root = ET.parse(path).getroot()
        pkgs, refs = [], []
        for el in root.iter():
            if local(el.tag) == "PackageReference" and el.get("Include"):
                pkgs.append(el.get("Include"))
            elif local(el.tag) == "ProjectReference" and el.get("Include"):
                target = os.path.normpath(os.path.join(os.path.dirname(path), el.get("Include").replace("\\", "/")))
                refs.append(os.path.relpath(target, repo).replace(os.sep, "/"))
        projects[rel] = {"packages": sorted(pkgs), "refs": sorted(refs)}
    return projects


def closure(projects, start):
    seen, todo = set(), [start]
    while todo:
        p = todo.pop()
        if p in seen or p not in projects:
            continue
        seen.add(p)
        todo.extend(projects[p]["refs"])
    return seen


def build_version(repo):
    m = re.search(r"<Version>([^<]+)</Version>", open(os.path.join(repo, "Directory.Build.props"), encoding="utf-8").read())
    return m.group(1) if m else "0.0.0"


def git(repo, *args):
    try:
        return subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True, check=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        return None


def timestamp(repo, explicit):
    if explicit:
        return explicit
    if os.environ.get("SOURCE_DATE_EPOCH"):
        return datetime.datetime.fromtimestamp(int(os.environ["SOURCE_DATE_EPOCH"]), datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    t = git(repo, "log", "-1", "--format=%ct")
    return datetime.datetime.fromtimestamp(int(t), datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ") if t else None


def licence_class(lic, policy):
    if lic in policy["compatible"]:
        return "compatible"
    if lic in policy["review"]:
        return "review"
    if lic in policy["incompatible"]:
        return "incompatible"
    return "unknown"


def licence_json(lic):
    spdx = re.fullmatch(r"[A-Za-z0-9.\-+]+", lic or "") and not (lic or "").startswith("LicenseRef-")
    return [{"license": {"id": lic}}] if spdx else [{"license": {"name": lic or "NOASSERTION"}}]


def props(d):
    return [{"name": "voxstride:" + k, "value": str(v)} for k, v in sorted(d.items()) if v not in (None, "", [])]


def read_dotnet_list(path, shipped_projects):
    """Resolved versions from `dotnet list package --format json`, split by whether the project is shipped."""
    data = json.load(open(path, encoding="utf-8-sig"))
    found = {}
    for proj in data.get("projects", []):
        p = proj.get("path", "").replace("\\", "/")
        is_shipped = any(p.endswith(s) for s in shipped_projects)
        for fw in proj.get("frameworks", []):
            for kind in ("topLevelPackages", "transitivePackages"):
                for pkg in fw.get(kind, []):
                    v = pkg.get("resolvedVersion") or pkg.get("requestedVersion")
                    key = pkg["id"]
                    prev = found.get(key)
                    found[key] = {"version": v, "shipped": is_shipped or (prev or {}).get("shipped", False), "transitive": kind == "transitivePackages"}
    return found


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--repo", default=".")
    ap.add_argument("--out", default=None)
    ap.add_argument("--dotnet-list", default=None)
    ap.add_argument("--shipped-files", default=None)
    ap.add_argument("--timestamp", default=None)
    ap.add_argument("--strict", action="store_true")
    a = ap.parse_args()
    repo = os.path.abspath(a.repo)
    out = a.out or os.path.join(repo, "docs", "release", "sbom.json")
    facts = json.load(open(os.path.join(repo, "tools", "Sbom", "components.json"), encoding="utf-8"))
    policy = facts["licencePolicy"]
    versions = read_props(repo)
    tracked = tracked_files(repo)
    projects = read_projects(repo, tracked)
    app = "src/VoxStride.Desktop/VoxStride.Desktop.csproj"
    shipped_projects = closure(projects, app)

    direct_shipped = sorted({p for proj in shipped_projects for p in projects[proj]["packages"]})
    direct_other = sorted({p for proj, d in projects.items() if proj not in shipped_projects for p in d["packages"]} - set(direct_shipped))
    resolved = read_dotnet_list(a.dotnet_list, shipped_projects) if a.dotnet_list else {}

    components, deps, findings = [], {}, []

    def nuget_component(pid, scope, version, extra):
        meta = facts["nuget"].get(pid, {})
        lic = meta.get("licence")
        cls = licence_class(lic, policy) if lic else "unknown"
        ref = f"pkg:nuget/{pid}@{version}" if version else f"nuget:{pid}"
        comp = {"type": "library", "bom-ref": ref, "name": pid, "version": version or "unresolved", "scope": scope,
                "licenses": licence_json(lic or "NOASSERTION"),
                "properties": props({"evidence": meta.get("evidence") or extra.get("evidence"), "licenceClass": cls,
                                     "transitiveOf": meta.get("transitiveOf"), "devOnly": meta.get("devOnly"), "source": extra.get("source")})}
        if version:
            comp["purl"] = f"pkg:nuget/{pid}@{version}"
        components.append(comp)
        if scope == "required":
            if cls != "compatible":
                findings.append(f"{pid}: licence {lic or 'unknown'} ({cls})")
            if not version:
                findings.append(f"{pid}: version not resolved offline (run with --dotnet-list from CI)")
        return ref

    refs = {}
    for pid in direct_shipped:
        v = (resolved.get(pid) or {}).get("version") or versions.get(pid)
        refs[pid] = nuget_component(pid, "required", v, {"source": "direct PackageReference in the app closure"})
    for pid, meta in sorted(facts["nuget"].items()):
        if "transitiveOf" in meta and pid not in refs:
            root = meta["transitiveOf"]
            if root in refs or any(m.get("transitiveOf") == root for m in facts["nuget"].values()):
                v = (resolved.get(pid) or {}).get("version") or meta.get("version")
                refs[pid] = nuget_component(pid, "required", v, {"source": "transitive"})
    for pid, info in sorted(resolved.items()):  # anything CI resolved that the curated list does not know yet
        if pid not in refs and info["shipped"]:
            refs[pid] = nuget_component(pid, "required", info["version"], {"source": "dotnet list (CI)", "evidence": "dotnet list package --include-transitive"})
    for pid in direct_other:
        nuget_component(pid, "excluded", versions.get(pid), {"source": "referenced only by tests/tools (not in the app closure)"})
    for pid, meta in sorted(facts["nuget"].items()):
        if "transitiveOf" in meta:
            deps.setdefault(refs.get(meta["transitiveOf"], "nuget:" + meta["transitiveOf"]), []).append(refs.get(pid, "nuget:" + pid))

    patterns = []  # (glob, bom-ref) for the payload cross-check
    for pid, ref in refs.items():
        patterns.append((pid + ".dll", ref))
    patterns.append(("SQLitePCLRaw.batteries_v2.dll", refs.get("SQLitePCLRaw.bundle_e_sqlite3", "")))

    for b in facts["bundled"]:
        cls = licence_class(b["licence"], policy)
        components.append({"type": "application" if b["ref"] in ("nodejs", "inno-setup") else "framework" if b["ref"] == "dotnet-runtime" else "library",
                           "bom-ref": b["ref"], "name": b["name"], "version": b.get("version") or "unresolved", "scope": "required",
                           "supplier": {"name": b["supplier"]}, "licenses": licence_json(b["licence"]),
                           "properties": props({"evidence": b["evidence"], "licenceClass": cls, "note": b.get("note")})})
        if cls != "compatible":
            findings.append(f"{b['name']}: licence {b['licence']} ({cls})")
        if not b.get("version"):
            findings.append(f"{b['name']}: version not resolvable offline")
        patterns.extend((g, b["ref"]) for g in b.get("files", []))

    for asset in facts["repoAssets"]:
        hashes = []
        for rel in [asset.get("path")] + asset.get("extraHash", []):
            if not rel:
                continue
            full = os.path.join(repo, rel)
            if rel in tracked:
                hashes.append({"alg": "SHA-256", "content": sha256_file(full)})
            elif rel.endswith("/") and any(f.startswith(rel) for f in tracked):
                hashes.append({"alg": "SHA-256", "content": sha256_tree(repo, rel, tracked)})
        lic = asset["licence"]
        cls = licence_class(lic, policy)
        comp = {"type": "file" if asset.get("path") and not asset["path"].endswith("/") else "data", "bom-ref": asset["ref"],
                "name": asset["name"], "scope": "required" if asset["shipped"] else "excluded", "licenses": licence_json(lic),
                "properties": props({"path": asset.get("path"), "provenance": asset["provenance"], "status": asset.get("status"),
                                     "evidence": asset.get("evidence"), "licenceClass": cls, "note": asset.get("note")})}
        if hashes:
            comp["hashes"] = hashes
        components.append(comp)
        if asset["shipped"] and (cls != "compatible" or asset["provenance"] == "unknown"):
            findings.append(f"{asset['name']}: shipped with licence {lic} ({cls}), provenance {asset['provenance']}")
        patterns.extend((g, asset["ref"]) for g in asset.get("files", []))

    # payload cross-check
    evidence = [os.path.join(repo, f) for f in tracked if f.startswith("tools/Sbom/evidence/shipped-files-") and f.endswith(".txt")]
    shipped_list = a.shipped_files or (sorted(evidence) or [None])[-1]
    unexplained, payload_count, evidence_name = [], 0, None
    if shipped_list:
        evidence_name = os.path.relpath(shipped_list, repo).replace(os.sep, "/")
        for line in open(shipped_list, encoding="utf-8"):
            f = line.strip()
            if not f or f.startswith("#"):
                continue
            payload_count += 1
            if not any(fnmatch.fnmatchcase(f, g) for g, _ in patterns):
                unexplained.append(f)
        for f in unexplained:
            findings.append(f"payload file not explained by any component: {f}")

    for d in facts["devOnlyTools"]:
        components.append({"type": "application", "bom-ref": "dev:" + hashlib.sha256(d["name"].encode()).hexdigest()[:12], "name": d["name"],
                           "scope": "excluded", "licenses": [{"license": {"name": d["licence"]}}], "properties": props({"evidence": d["evidence"], "devOnly": "yes"})})

    scope_order = {"required": 0, "excluded": 1}
    components.sort(key=lambda c: (scope_order[c["scope"]], c["name"].lower(), c.get("version", "")))
    version = build_version(repo)
    commit = git(repo, "rev-parse", "HEAD")
    bom = {
        "bomFormat": "CycloneDX", "specVersion": "1.5", "version": 1,
        "metadata": {
            "tools": [{"vendor": "VoxStride", "name": "tools/Sbom/make_sbom.py", "version": "1"}],
            "component": {"type": "application", "bom-ref": "voxstride", "name": "VoxStride", "version": version,
                          "licenses": [{"license": {"name": "LicenseRef-VoxStride-Proprietary"}}]},
            "properties": props({"sourceCommit": commit, "shippedProjects": ", ".join(sorted(shipped_projects)),
                                 "payloadEvidence": evidence_name, "payloadFiles": payload_count, "dotnetList": "provided" if a.dotnet_list else "not provided (offline)",
                                 "findingCount": len(findings)}) + [{"name": "voxstride:finding", "value": f} for f in findings],
        },
        "components": components,
        "dependencies": [{"ref": "voxstride", "dependsOn": sorted(r for r in refs.values() if r) + sorted(b["ref"] for b in facts["bundled"])}]
                        + [{"ref": k, "dependsOn": sorted(v)} for k, v in sorted(deps.items())],
    }
    ts = timestamp(repo, a.timestamp)
    if ts:
        bom["metadata"]["timestamp"] = ts
    canonical = json.dumps(bom, sort_keys=True, separators=(",", ":")).encode()
    bom["serialNumber"] = "urn:uuid:" + str(uuid.UUID(bytes=hashlib.sha256(canonical).digest()[:16], version=5))
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(bom, f, indent=1, sort_keys=False, ensure_ascii=False)
        f.write("\n")
    req = sum(1 for c in components if c["scope"] == "required")
    print(f"SBOM: {len(components)} components ({req} shipped) -> {out}")
    print(f"payload: {payload_count} files from {evidence_name}, {len(unexplained)} unexplained")
    for f in findings:
        print("FINDING", f)
    return 1 if (a.strict and findings) else 0


if __name__ == "__main__":
    sys.exit(main())
