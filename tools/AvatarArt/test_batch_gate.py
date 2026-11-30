"""batch.py installs a delivery only when animation QA ran for every voice and passed all 8 checks."""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from batch import qa_gate

def checks(n_pass, n=8): return [{"pass": i < n_pass} for i in range(n)]

def main():
    ok = {"female": {"passed": True, "checks": checks(8)}, "male": {"passed": True, "checks": checks(8)}}
    assert qa_gate(ok, ["female", "male"]) == [], "all 8 checks on both voices must install"
    assert qa_gate("skipped", ["female"]) == ["female: animation QA did not run"], "skipped QA must block"
    assert qa_gate({"female": ok["female"]}, ["female", "male"]) == ["male: animation QA did not run"], "a missing voice must block"
    one_fail = {"female": {"passed": True, "checks": checks(7)}}
    assert qa_gate(one_fail, ["female"]), "7/8 must block even if the summary says passed"
    short = {"female": {"passed": True, "checks": checks(6, 6)}}
    assert qa_gate(short, ["female"]), "fewer than 8 checks must block"
    flagged = {"female": {"passed": False, "checks": checks(8)}}
    assert qa_gate(flagged, ["female"]), "a failed overall verdict must block"
    print("PASSED"); return 0

if __name__ == "__main__":
    sys.exit(main())
