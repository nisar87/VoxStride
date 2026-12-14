"""Fail when the checked-in tool inventory or the README no longer describe the code (external audit F-01).

  python3 -I tools/FinalReport/check_inventory.py GENERATED.json

GENERATED.json is the output of `dotnet run --project tools/CapabilityInventory -- . GENERATED.json`, produced from
the built code in the same CI job. It is compared with docs/final/data/inventory.json on the facts a reader relies on
(which tools exist, their risk tier, whether they change anything, whether the app registers them), and the tool count
in README.md must equal the generated count. Test-file lists are not compared: they change with every test.

To fix a failure: copy the generated file over docs/final/data/inventory.json, run
`python3 -I tools/FinalReport/make_final_report.py render`, and correct the number in README.md.
"""
import json, os, re, sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
FACTS = ("risk", "mutates", "registeredInApp", "family", "parameters")


def facts(inventory):
    return {t["name"]: {k: t.get(k) for k in FACTS} for t in inventory["tools"]}


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 2
    with open(argv[1], encoding="utf-8") as f:
        generated = json.load(f)
    with open(os.path.join(ROOT, "docs", "final", "data", "inventory.json"), encoding="utf-8") as f:
        checked_in = json.load(f)
    problems = []
    new, old = facts(generated), facts(checked_in)
    for name in sorted(set(new) - set(old)):
        problems.append(f"tool {name} exists in the code but is missing from docs/final/data/inventory.json")
    for name in sorted(set(old) - set(new)):
        problems.append(f"tool {name} is in docs/final/data/inventory.json but no longer exists in the code")
    for name in sorted(set(new) & set(old)):
        for key in FACTS:
            if new[name][key] != old[name][key]:
                problems.append(f"tool {name}: {key} is {new[name][key]!r} in the code, {old[name][key]!r} in the inventory")
    if generated.get("toolCount") != checked_in.get("toolCount"):
        problems.append(f"toolCount is {generated.get('toolCount')} in the code, {checked_in.get('toolCount')} in the inventory")

    with open(os.path.join(ROOT, "README.md"), encoding="utf-8") as f:
        readme = f.read()
    stated = re.search(r"full list of the (\d+) tools", readme)
    if not stated:
        problems.append("README.md no longer states the tool count ('full list of the N tools')")
    elif int(stated.group(1)) != generated.get("toolCount"):
        problems.append(f"README.md says {stated.group(1)} tools; the code has {generated.get('toolCount')}")

    for p in problems:
        print("DRIFT: " + p)
    if problems:
        # The generated file, so it can be copied from the log where artifacts cannot be downloaded:
        #   sed -n '/BEGIN INVENTORY/,/END INVENTORY/p' log | grep -v INVENTORY | base64 -d | gunzip > inventory.json
        import base64, gzip
        with open(argv[1], "rb") as f:
            packed = base64.b64encode(gzip.compress(f.read(), mtime=0)).decode("ascii")
        print("-----BEGIN INVENTORY-----")
        for i in range(0, len(packed), 120):
            print(packed[i:i + 120])
        print("-----END INVENTORY-----")
    print(f"{generated.get('toolCount')} tools in the code; {len(problems)} difference(s) from the documents")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
