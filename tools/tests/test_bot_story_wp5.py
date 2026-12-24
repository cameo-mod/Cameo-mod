"""BOT-DECISION-LOG-01 WP5: detector arithmetic for tools/ai/bot_story.py on synthetic records (observation only, stdlib, no game)."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("bot_story", ROOT / "tools" / "ai" / "bot_story.py")
bot_story = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(bot_story)


def seat(index, non_combatant=False):
    return {"v": 1, "kind": "seat", "t": 1, "index": index, "name": "bot_ai.hard", "faction": "td_nod", "non_combatant": non_combatant}


class DetectorTests(unittest.TestCase):
    def test_crawl_stall_counts_gap_after_threshold(self):
        rows = [seat(3)] + [
            {"v": 1, "kind": "state", "t": t, "module": "crawl", "seat": 3, "module_enabled": True, "has_target": True, "last_pick_tick": -1}
            for t in (300, 600, 3900)]
        stall = bot_story.crawl_stall(rows)
        # first active tick 300; the 3900 sample is 3600 ticks past it (> STALL_TICKS); the gap before it is 3900 - 600
        self.assertEqual(stall[3]["stalled_ticks"], 3300)
        self.assertEqual(stall[3]["longest_pick_age"], 3600)

    def test_queue_idle_share_is_buildable_empty_over_observed(self):
        rows = [seat(3),
                {"v": 1, "kind": "unit_queue_busy", "t": 300, "seat": 3, "ticks_empty_buildable": 100, "ticks_observed": 400},
                {"v": 1, "kind": "unit_queue_busy", "t": 600, "seat": 3, "ticks_empty_buildable": 0, "ticks_observed": 100}]
        metrics = bot_story.metrics(rows)
        self.assertAlmostEqual(metrics["queue_idle_buildable_pct"], 20.0)

    def test_econ_reason_is_the_first_key_and_starved_share_is_time_in_state(self):
        lines = [
            '{"v":1,"kind":"decision","t":100,"seat":3,"topic":"econ_state","reason":"Balanced>Starved","reason":"income_low"}',
            '{"v":1,"kind":"decision","t":500,"seat":3,"topic":"econ_state","reason":"Starved>Balanced","reason":"queue_busy"}',
            '{"v":1,"kind":"tick","t":1000,"seat":3}',
        ]
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "log.jsonl"
            path.write_text("\n".join(lines) + "\n", encoding="utf-8")
            records, bad = bot_story.read_records(path)
        self.assertEqual(bad, 0)
        self.assertEqual(records[0]["reason"], "Balanced>Starved")
        starved = bot_story.econ_starved([seat(3)] + records)
        self.assertAlmostEqual(starved[3], 0.4)  # Starved from 100 to 500 over a span of 1000

    def test_refusals_and_reasons_are_counted_per_seat(self):
        rows = [seat(3),
                {"v": 1, "kind": "outcome", "t": 287, "seat": 3, "module": "crawl", "result": "refused", "reason": "no_building_after_timeout"},
                {"v": 1, "kind": "outcome", "t": 288, "seat": 3, "module": "crawl", "result": "accepted", "reason": "building_stands_on_cell"},
                {"v": 1, "kind": "decision", "t": 70, "seat": 3, "module": "garrison_contest", "topic": "garrison", "reason": "no_capable"}]
        self.assertEqual(sum(bot_story.refusals(rows)[3].values()), 1)
        self.assertEqual(bot_story.reason_histogram(rows)[3]["garrison:no_capable"], 1)

    def test_unknown_kinds_are_kept_and_mcv_deploy_absence_is_reported_as_not_logged(self):
        rows = [seat(3), {"v": 1, "kind": "frame", "t": 5, "seat": 3}]
        self.assertFalse(bot_story.mcv_deploy_logged(rows))
        self.assertEqual(bot_story.playing_seats(rows), [3])

    def test_seats_that_do_not_play_are_excluded(self):
        rows = [seat(0, non_combatant=True), seat(3)]
        self.assertEqual(bot_story.playing_seats(rows), [3])

    def test_compare_reports_the_change_in_stall_share(self):
        base = [seat(3), {"v": 1, "kind": "tick", "t": 6000, "seat": 3}]
        stalled = [seat(3),
                   {"v": 1, "kind": "state", "t": 300, "module": "crawl", "seat": 3, "module_enabled": True, "has_target": True, "last_pick_tick": -1},
                   {"v": 1, "kind": "state", "t": 4000, "module": "crawl", "seat": 3, "module_enabled": True, "has_target": True, "last_pick_tick": -1}]
        a = bot_story.metrics(base)
        b = bot_story.metrics(stalled)
        self.assertEqual(a["crawl_stalled_pct"], None)
        self.assertGreater(b["crawl_stalled_pct"], 0.0)


if __name__ == "__main__":
    unittest.main()
