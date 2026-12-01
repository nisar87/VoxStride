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


if __name__ == "__main__":
    unittest.main()
