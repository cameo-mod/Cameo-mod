"""Fixture test for readout_01.py. Stdlib unittest; no game, no build.

Run (only with the Leader's slot word): python -m unittest tools/playtest/test_readout_01.py
"""

import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import readout_01 as ro  # noqa: E402


def row(**fields):
    return json.dumps(fields)


FIXTURE_ROWS = [
    row(v=1, kind="header", t=0, module="x"),
    row(v=1, kind="slow", t=5, module="early_mod", us=9000, seat=1),        # early: excluded
    row(v=1, kind="slow", t=20, module="base_builder", us=4999, seat=1),     # under 5 ms: excluded
    row(v=1, kind="slow", t=30, module="base_builder", us=6000, seat=1),
    row(v=1, kind="slow", t=400, module="base_builder", us=12000, seat=1),  # worst for base_builder
    row(v=1, kind="slow", t=500, module="harvester", us=5000, seat=1),
    row(v=1, kind="slow_cap", t=600, module="modular_bot", cap=32, small_cap=16, big_cap=16, window_ticks=300),
    row(v=1, kind="gap", t=700, module="decision_log", refused_batches=2, refused_lines=9),
    row(v=1, kind="end", t=900, module="decision_log", refused_batches=1, refused_lines=3,
        refused_batches_total=5, refused_lines_total=20, queue_stats=True,
        queue_dropped=2, queue_failed=1, queue_peak_pending=7),
    row(v=1, kind="frame", t=600, module="frame_probe", sim_sum_ms=2000, win_ticks=300),
    row(v=1, kind="decision", t=450, module="expansion", topic="crawl", expansion_appetite=3),
    row(v=1, kind="decision", t=520, module="refinery", refinery_lost=1),
    row(v=1, kind="decision", t=880, module="expansion", expansion_appetite=4),
    row(v=1, kind="state", t=100, module="expansion", wanted_prerequisite="x", refinery_wanted=True, anchors=2),
    row(v=1, kind="decision", t=460, module="crawl", decision="crawl_pick"),
    row(v=1, kind="order", t=470, module="crawl", order="crawl_place"),
    row(v=1, kind="decision", t=480, module="crawl", decision="crawl_pick"),
]

FIXTURE_TEXT = "\n".join([
    "debug: [LOG-IO-DROP] writer=decision_log chars=100 reason=full",
    "debug: [LOG-IO-DROP] writer=decision_log chars=50 reason=full",
    "debug: [LOG-IO-DROP] writer=dev_frame chars=10 reason=full",
    "debug: [LOG-IO-END] dropped=3 failed=0",
    "debug: [LOG-IO-FLUSH-TIMEOUT] unwritten=4 dropped=1",
])


class ReadoutFixtureTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.folder = self.tmp.name
        os.makedirs(os.path.join(self.folder, "Logs"))
        with open(os.path.join(self.folder, "Logs", "cameo-bot-decision-1.jsonl"), "w", encoding="utf-8") as f:
            f.write("\n".join(FIXTURE_ROWS) + "\nnot json\n")
        with open(os.path.join(self.folder, "engine.log"), "w", encoding="utf-8") as f:
            f.write(FIXTURE_TEXT + "\n")

    def tearDown(self):
        self.tmp.cleanup()

    def test_calls_keep_only_five_ms_after_tick_ten(self):
        s = ro.summarize(self.folder)
        c = s["calls"]
        self.assertEqual(c["early_excluded"], 1)
        self.assertEqual(c["hot_total"], 3)  # 6000@30, 12000@400, 5000@500
        self.assertEqual(c["per_module"]["base_builder"],
                         {"count": 2, "max_us": 12000, "worst_tick": 400})
        self.assertEqual(c["per_module"]["harvester"]["count"], 1)
        self.assertNotIn("early_mod", c["per_module"])

    def test_slow_cap_rows_are_reported_as_lower_bound(self):
        s = ro.summarize(self.folder)
        self.assertEqual(s["calls"]["caps"], [{"cap": 32, "small_cap": 16, "big_cap": 16, "window_ticks": 300}])
        self.assertIn("LOWER BOUND", ro.render(s))

    def test_loss_counts_from_rows_and_text(self):
        lo = ro.summarize(self.folder)["loss"]
        self.assertEqual(lo["gap_refused_batches"], 2)
        self.assertEqual(lo["end"]["last_flush_batches"], 1)
        self.assertEqual(lo["end"]["last_flush_lines"], 3)
        self.assertEqual(lo["end"]["totals"], {"refused_batches_total": 5, "refused_lines_total": 20,
                                               "queue_dropped": 2, "queue_failed": 1, "queue_peak_pending": 7})
        self.assertEqual(lo["drop_by_writer"], {"decision_log": 2, "dev_frame": 1})
        self.assertEqual(lo["log_io_end"], [(3, 0)])
        self.assertEqual(lo["flush_timeouts"], [(4, 1)])
        self.assertIn("whole game (end row): refused batches 5, refused lines 20, queue dropped 2, queue failed 1, peak pending 7",
                      ro.render(ro.summarize(self.folder)))

    def test_end_row_without_totals_falls_back_to_last_flush(self):
        end = ro.end_summary({"kind": "end", "refused_batches": 1, "refused_lines": 3})
        self.assertIsNone(end["totals"])
        self.assertEqual(end["last_flush_batches"], 1)
        self.assertIsNone(ro.end_summary(None))

    def test_crawl_values_and_expansion_state_rows(self):
        s = ro.summarize(self.folder)
        self.assertEqual(s["crawl"], {"crawl_pick": {"rows": 2, "first_tick": 460},
                                      "crawl_place": {"rows": 1, "first_tick": 470}})
        self.assertEqual(s["expansion_state_rows"], 1)
        text = ro.render(s)
        self.assertIn("crawl_pick 2 (first tick 460)", text)
        self.assertIn("expansion state rows (wanted_prerequisite): 1", text)

    def test_engineer_rows_absent_in_this_build(self):
        eng = ro.summarize(self.folder)["engineer"]
        for kind in ro.ENG_KINDS:
            self.assertEqual(eng[kind]["rows"], 0)
        self.assertIn("not present in this build", ro.render(ro.summarize(self.folder)))

    def test_key_rows_and_first_ticks(self):
        keys = ro.summarize(self.folder)["keys"]
        self.assertEqual(keys["expansion_appetite"], {"rows": 2, "first_tick": 450})
        self.assertEqual(keys["refinery_lost"], {"rows": 1, "first_tick": 520})
        self.assertNotIn("topic", keys)

    def test_length_and_bot_share(self):
        ln = ro.summarize(self.folder)["length"]
        self.assertEqual(ln["last_tick"], 900)
        self.assertEqual(ln["frame_sim_ms"], 2000)
        self.assertEqual(ln["hot_us"], 6000 + 12000 + 5000)
        self.assertAlmostEqual(ln["bot_share"], 23000 / 2000000.0)

    def test_tick_ms_gives_minutes_only_when_passed(self):
        self.assertIn("pass --tick-ms", ro.render(ro.summarize(self.folder)))
        s = ro.summarize(self.folder, tick_ms=40)
        self.assertIn("min at 40 ms/tick", ro.render(s))

    def test_empty_folder_reports_missing_log(self):
        with tempfile.TemporaryDirectory() as empty:
            text = ro.render(ro.summarize(empty))
            self.assertIn("no cameo-bot-decision", text)
            self.assertIn("bot share: n/a", text)


if __name__ == "__main__":
    unittest.main()
