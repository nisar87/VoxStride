"""Builds tests/fixtures/intelligence/evidence/b48-firstrun-ci.json from the CI log of one run (B48 first-run walkthrough).

The walkthrough driver (tests/VoxStride.FirstRunUia) prints every predicate as
  B48-UI <variant> PASS|FAIL <predicate>: <detail>
and a final "B48-UI <variant> VERDICT pass|fail (...)" line; the same data is in the run's artifact
(TestResults/b48-firstrun/*.json). This script keeps only those lines, so the evidence can be rebuilt from the public log
when the artifact store is not reachable. The required predicate list is read from the driver source at the same commit.

  gh run view RUN --repo nisar87/VoxStride --log > run.log
  python3 -I scripts/ingest_b48_evidence.py run.log --run RUN --sha SHA
"""
import argparse, json, os, re, sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
OUT = os.path.join(ROOT, "tests", "fixtures", "intelligence", "evidence", "b48-firstrun-ci.json")
DRIVER = os.path.join(ROOT, "tests", "VoxStride.FirstRunUia", "Program.cs")
LINE = re.compile(r"B48-UI (v0[1-9]) (PASS|FAIL) ([a-z0-9-]+): (.*)$")
VERDICT = re.compile(r"B48-UI (v0[1-9]) VERDICT (pass|fail) \((\d+)/(\d+) predicates\)")
HOOK = re.compile(r"B48-UI (v0[1-9]) installer-has-no-test-hook: (.*)$")
NETWORK = {"v01": "online to the provider host only (tunnel), everything else refused",
           "v02": "offline: the proxy refuses every connection",
           "v03": "online to the provider host only (tunnel), everything else refused"}
PROVIDER = {"v01": "Claude", "v02": "Gemini", "v03": "OpenAI"}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("log")
    ap.add_argument("--run", required=True)
    ap.add_argument("--sha", required=True)
    a = ap.parse_args()
    src = open(DRIVER, encoding="utf-8").read()
    m = re.search(r"string\[\] required = \[(.*?)\];", src, re.S)
    if not m:
        sys.exit("required predicate list not found in the driver")
    required = re.findall(r'"([a-z0-9-]+)"', m.group(1))
    variants = {}
    for raw in open(a.log, encoding="utf-8", errors="replace"):
        line = raw.rstrip("\n")
        if (x := LINE.search(line)):
            v = variants.setdefault(x.group(1), {"predicates": {}})
            v["predicates"][x.group(3)] = {"ok": x.group(2) == "PASS", "detail": x.group(4)}
        elif (x := VERDICT.search(line)):
            variants.setdefault(x.group(1), {"predicates": {}})["verdict"] = x.group(2)
        elif (x := HOOK.search(line)):
            variants.setdefault(x.group(1), {"predicates": {}})["installerHasNoTestHook"] = x.group(2)
    if not variants:
        sys.exit("no B48-UI lines in the log")
    out = {"_about": "B48 first-run wizard walkthrough on clean Windows CI installs (tests/VoxStride.FirstRunUia, "
                     "scripts/Test-FirstRun.ps1). Rebuilt from the B48-UI lines of the CI log by scripts/ingest_b48_evidence.py; "
                     "the typed acceptance case re-checks every required predicate. Real-key parts are BLOCKED-owner.",
           "runId": str(a.run), "sha": a.sha, "url": f"https://github.com/nisar87/VoxStride/actions/runs/{a.run}",
           "blockedOwner": ["a successful connection test with a real key (provider becomes active)", "a real AI request after setup",
                            "a fresh-user walkthrough by a person who doesn't know what an API key is"],
           "variants": {}}
    for vid, v in sorted(variants.items()):
        out["variants"][vid] = {"provider": PROVIDER.get(vid, "?"), "network": NETWORK.get(vid, "?"), "verdict": v.get("verdict", "missing"),
                                "runId": str(a.run), "requiredPredicates": required, "predicates": v["predicates"],
                                "installerHasNoTestHook": v.get("installerHasNoTestHook", "not reported")}
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, indent=2, ensure_ascii=False, sort_keys=True)
        f.write("\n")
    for vid, v in sorted(out["variants"].items()):
        bad = [r for r in required if not v["predicates"].get(r, {}).get("ok")]
        print(f"{vid} {v['verdict']} {len(required) - len(bad)}/{len(required)} {bad}")


if __name__ == "__main__":
    main()
