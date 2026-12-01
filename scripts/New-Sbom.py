"""Build an SPDX 2.3 JSON SBOM from `dotnet list package --include-transitive --format json` output.

Kept for the existing release asset (VoxStride-<v>.spdx.json: every solution package, NOASSERTION licences).
The authoritative SBOM for licence and distribution review is the CycloneDX one from tools/Sbom/make_sbom.py
(shipped vs excluded scope, licences, bundled Node.js/runtime, assets, provenance). This script also writes it next to
the SPDX file as <name>.cdx.json, using the same resolved package list; a failure there is reported, never fatal.
"""
import json, os, subprocess, sys, uuid, datetime
src, version, out = sys.argv[1], sys.argv[2], sys.argv[3]
data = json.load(open(src, encoding="utf-8-sig"))
pkgs = {}
for proj in data.get("projects", []):
    for fw in proj.get("frameworks", []):
        for kind in ("topLevelPackages", "transitivePackages"):
            for p in fw.get(kind, []):
                v = p.get("resolvedVersion") or p.get("requestedVersion")
                pkgs[(p["id"], v)] = None
root = "SPDXRef-VoxStride"
doc = {
    "spdxVersion": "SPDX-2.3", "dataLicense": "CC0-1.0", "SPDXID": "SPDXRef-DOCUMENT",
    "name": f"VoxStride-{version}",
    "documentNamespace": f"https://github.com/nisar87/VoxStride/sbom/{version}-{uuid.uuid4()}",
    "creationInfo": {"created": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "creators": ["Tool: VoxStride New-Sbom.py"]},
    "packages": [{"name": "VoxStride", "SPDXID": root, "versionInfo": version, "downloadLocation": "https://github.com/nisar87/VoxStride",
                  "filesAnalyzed": False, "licenseConcluded": "LicenseRef-VoxStride-Proprietary", "licenseDeclared": "LicenseRef-VoxStride-Proprietary", "copyrightText": "Copyright (c) 2026 nisar87"}],
    "relationships": [{"spdxElementId": "SPDXRef-DOCUMENT", "relationshipType": "DESCRIBES", "relatedSpdxElement": root}],
    "hasExtractedLicensingInfos": [{"licenseId": "LicenseRef-VoxStride-Proprietary", "extractedText": "See LICENSE", "name": "VoxStride proprietary"}],
}
for i, (name, v) in enumerate(sorted(pkgs, key=lambda k: (k[0].lower(), k[1] or ""))):
    sid = f"SPDXRef-Package-{i}"
    doc["packages"].append({"name": name, "SPDXID": sid, "versionInfo": v, "downloadLocation": f"https://www.nuget.org/packages/{name}/{v}",
        "filesAnalyzed": False, "licenseConcluded": "NOASSERTION", "licenseDeclared": "NOASSERTION", "copyrightText": "NOASSERTION",
        "externalRefs": [{"referenceCategory": "PACKAGE-MANAGER", "referenceType": "purl", "referenceLocator": f"pkg:nuget/{name}@{v}"}]})
    doc["relationships"].append({"spdxElementId": root, "relationshipType": "DEPENDS_ON", "relatedSpdxElement": sid})
json.dump(doc, open(out, "w", encoding="utf-8"), indent=1)
print(f"SBOM: {len(pkgs)} packages -> {out}")

cdx = out[: -len(".spdx.json")] + ".cdx.json" if out.endswith(".spdx.json") else out + ".cdx.json"
repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
try:
    r = subprocess.run([sys.executable, "-I", os.path.join(repo, "tools", "Sbom", "make_sbom.py"), "--repo", repo,
                        "--dotnet-list", src, "--out", cdx], capture_output=True, text=True, timeout=300)
    print(r.stdout.strip() or r.stderr.strip())
    if r.returncode != 0:
        print(f"WARNING: CycloneDX SBOM generation exited {r.returncode}: {r.stderr.strip()[:500]}")
except Exception as ex:  # the SPDX file above is already written; never fail the build here
    print(f"WARNING: CycloneDX SBOM not generated: {ex}")
