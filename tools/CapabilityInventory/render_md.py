"""Renders docs/intelligence/CAPABILITY_INVENTORY.md: the generated tool table (capabilities.json) plus the hand-audited
non-tool capability families. Run after `dotnet run --project tools/CapabilityInventory`.
    python3 -I tools/CapabilityInventory/render_md.py <repo-root>"""
import json, os, sys
root = sys.argv[1] if len(sys.argv) > 1 else "."
inv = json.load(open(os.path.join(root, "docs/intelligence/capabilities.json")))
fam = json.load(open(os.path.join(root, "docs/intelligence/capability_families.json")))
L = ["# Capability inventory", "",
     f"Generated from the code: {inv['toolCount']} tools found by reflection over `VoxStride.Core` (`tools/CapabilityInventory`), "
     f"{inv['registeredInApp']} registered in `AppHost`. Status legend: {inv['statusLegend']}. "
     "`separate verify step` = the tool implements `VerifyAsync`; many others verify inline (read-back inside execute); "
     "the per-tool false-success audit is a U1 item.", "",
     "| Tool | Family | Risk | Mutates | Separate verify step | Tests | Status | Source |", "|---|---|---|---|---|---|---|---|"]
for t in sorted(inv["tools"], key=lambda t: (t["family"], t["name"])):
    L.append(f"| `{t['name']}` | {t['family']} | {t['risk']} | {'yes' if t['mutates'] else 'no'} | {'yes' if t['separateVerifyStep'] else 'no'} | {len(t['tests'])} | {t['status']} | `{t['source']}` |")
by = {}
for t in inv["tools"]:
    by.setdefault(t["status"], []).append(t["name"])
L += ["", "Totals: " + ", ".join(f"{k} {len(v)}" for k, v in sorted(by.items())) + ".", "",
      "## Capability families beyond the tool registry (audited from source and CI evidence)", "",
      "| Family | What exists (source anchors) | Status | Evidence / gaps |", "|---|---|---|---|"]
for f in fam["families"]:
    L.append(f"| {f['family']} | {f['exists']} | {f['status']} | {f['evidence']} |")
L += ["", "## Unsupported operations (by design or missing)", ""] + [f"- {u}" for u in fam["unsupported"]]
L += ["", "## Documentation vs implementation discrepancies", ""] + [f"- {d}" for d in fam["discrepancies"]]
open(os.path.join(root, "docs/intelligence/CAPABILITY_INVENTORY.md"), "w").write("\n".join(L) + "\n")
print("written", len(inv["tools"]), "tools,", len(fam["families"]), "families")
