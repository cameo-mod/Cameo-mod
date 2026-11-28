"""IDLE-TELEM-01 pins: the privacy audit accepts the classic 9-column and the DEV 10-column stats timeline.

Pure functions only; no log file is read.
"""
import importlib.util
import pathlib
import unittest

AUDIT = pathlib.Path(__file__).resolve().parents[1] / "audit" / "audit_no_player_names.py"
spec = importlib.util.spec_from_file_location("audit_no_player_names", AUDIT)
audit = importlib.util.module_from_spec(spec)
spec.loader.exec_module(audit)

CLASSIC = "tick,earned,spent,army_value,assets_value,kills_cost,deaths_cost,banked,idle_queues"
DEV = CLASSIC + ",idle_queues_net"


def stats(fields, rows):
    return {"stats_timeline_fields": fields, "stats_timeline": rows}


class AuditStatsTimelineTests(unittest.TestCase):
    def test_classic_nine_column_timeline_passes(self):
        self.assertTrue(audit.object_ok(stats(CLASSIC, [[750, 0, 0, 4000, 0, 0, 0, 0, 0]]), "match.stats"))

    def test_dev_ten_column_timeline_passes(self):
        self.assertTrue(audit.object_ok(stats(DEV, [[750, 0, 0, 4000, 0, 0, 0, 0, 0, 0]]), "match.stats"))

    def test_row_lengths_other_than_nine_or_ten_are_rejected(self):
        for row in ([750, 0, 0, 4000, 0, 0, 0, 0], [750, 0, 0, 4000, 0, 0, 0, 0, 0, 0, 0]):
            self.assertFalse(audit.object_ok(stats(DEV, [row]), "match.stats"), row)

    def test_non_integer_cell_in_ten_column_row_is_rejected(self):
        self.assertFalse(audit.object_ok(stats(DEV, [[750, 0, 0, 4000, 0, 0, 0, 0, 0, 0.5]]), "match.stats"))

    def test_unknown_field_set_is_rejected(self):
        self.assertFalse(audit.object_ok(stats(DEV + ",extra", [[750, 0, 0, 4000, 0, 0, 0, 0, 0, 0]]), "match.stats"))


if __name__ == "__main__":
    unittest.main()
