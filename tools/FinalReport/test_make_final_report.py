"""Tests for the final-package generator (offline, standard library).

  python3 -I tools/FinalReport/test_make_final_report.py
"""
import copy, os, sys, unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import make_final_report as g  # noqa: E402


class GeneratorTests(unittest.TestCase):
    def test_render_is_deterministic_and_committed_docs_are_current(self):
        a, b = g.render_all(), g.render_all()
        self.assertEqual(a, b)
        for name, text in a.items():
            path = os.path.join(g.OUT, name)
            self.assertTrue(os.path.exists(path), name)
            self.assertEqual(g.read(path), text, f"{name} is stale: run make_final_report.py render")

    def test_unknown_value_or_block_is_an_error_not_a_blank(self):
        m = g.Model()
        with self.assertRaises(g.ReportError):
            m.value("sc.noSuchKey")
        with self.assertRaises(g.ReportError):
            m.block("no_such_block")

    def test_every_ov_id_must_be_covered_by_the_checklist(self):
        m = g.Model()
        m.check_checklist()  # current data passes
        m.checklist = copy.deepcopy(m.checklist)
        for grp in m.checklist["groups"]:
            for it in grp["items"]:
                it["covers"] = [c for c in it.get("covers", []) if c != "OV-07"]
        with self.assertRaises(g.ReportError):
            m.check_checklist()

    def test_owner_items_can_never_be_marked_passed(self):
        m = g.Model()
        m.checklist = copy.deepcopy(m.checklist)
        m.checklist["groups"][0]["items"][0]["status"] = "passed"
        with self.assertRaises(g.ReportError):
            m.check_checklist()

    def test_gate_table_must_match_master_plan_section_8(self):
        m = g.Model()
        m.gates = copy.deepcopy(m.gates)
        m.gates["gates"] = m.gates["gates"][1:]
        with self.assertRaises(g.ReportError):
            m.b_gate_table()
        m = g.Model()
        m.gates = copy.deepcopy(m.gates)
        m.gates["gates"][0]["status"] = "passed"
        with self.assertRaises(g.ReportError):
            m.b_gate_table()

    def test_nova_master_hash_change_stops_the_render(self):
        m = g.Model()
        m.phases = copy.deepcopy(m.phases)
        m.phases["novaMasterSha256"] = "0" * 64
        with self.assertRaises(g.ReportError):
            m.b_nova_master()

    def test_open_flag_reads_the_resolution_column(self):
        self.assertTrue(g.is_open("Recorded (B16 v02/v03, B17)"))
        self.assertTrue(g.is_open("needs an owner decision"))
        self.assertFalse(g.is_open("**Fixed.** now verified"))
        self.assertFalse(g.is_open("Scope resolution failed open is now closed by `unscoped`"))

    def test_startup_series_lines_are_parsed_from_a_ci_log(self):
        import tempfile
        log = ("startup-series\tInterleaved\t2026-12-01T15:00:00.0Z STARTUP-SERIES baseline n=24 failed=0 p50=301.2 ms p95=355.9 ms min=280.1 max=360.2 (installed smoke startup, cold process each)\n"
               "startup-series\tInterleaved\t2026-12-01T15:00:00.0Z DIRECT-COMMAND-SERIES baseline n=24 per-run p95: median=12.1 ms p95=19.5 ms; per-run p50 median=9.1 ms (30 commands per run)\n"
               "startup-series\tInterleaved\t2026-12-01T15:00:00.0Z STARTUP-SERIES current n=23 failed=1 p50=310 ms p95=370.5 ms min=290 max=371 (installed smoke startup, cold process each)\n"
               "startup-series\tInterleaved\t2026-12-01T15:00:00.0Z DIRECT-COMMAND-SERIES current n=23 per-run p95: median=12.5 ms p95=20.1 ms; per-run p50 median=9.3 ms (30 commands per run)\n"
               "startup-series\tInterleaved\t2026-12-01T15:00:00.0Z STARTUP-SPLIT current median ms: logger=10.45 host=54.17 catalog=130.38\n"
               "startup-series\tInterleaved\t2026-12-01T15:00:00.0Z STARTUP-PHASES current median ms: logger=10.45 host:tasks-workflows=4.26 app-catalog=130.38\n"
               "startup-series\tInterleaved\t2026-12-01T15:00:00.0Z STARTUP-MATCHED current vs baseline: startup p95 +4.1 %, p50 +2.9 %; direct per-run p95 (p95 of runs) +3.1 % (section 8 target: <= +10 % p95)\n")
        with tempfile.TemporaryDirectory() as d:
            lp = os.path.join(d, "ci.log")
            with open(lp, "w", encoding="utf-8") as f:
                f.write(log)
            old = g.DATA
            g.DATA = d
            try:
                g.ingest_ci(lp, 1, "abc", "b", "success", None, None, False, "")
                e = g.load_json(os.path.join(d, "ci_evidence.json"))["runs"][0]["startupSeries"]
            finally:
                g.DATA = old
        self.assertEqual(e["baseline"]["n"], 24)
        self.assertEqual(e["current"]["startupP95Ms"], 370.5)
        self.assertEqual(e["current"]["failed"], 1)
        self.assertEqual(e["baseline"]["directP95P95Ms"], 19.5)
        self.assertEqual(e["current"]["splitMedianMs"], {"loggerMs": 10.45, "hostMs": 54.17, "catalogMs": 130.38})
        self.assertEqual(e["current"]["phaseMedianMs"]["host:tasks-workflows"], 4.26)
        self.assertEqual(e["matched"], {"current": "current", "baseline": "baseline", "startupP95ChangePct": 4.1, "startupP50ChangePct": 2.9, "directP95ChangePct": 3.1})


if __name__ == "__main__":
    unittest.main()
