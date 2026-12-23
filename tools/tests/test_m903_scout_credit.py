import json
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import m903_scout_credit as scout  # noqa: E402


class ScoutTraceTests(unittest.TestCase):
    def setUp(self):
        self.game = scout.judge.Game("start", [
            dict(schema=3, record_id=str(i), game_uid="g1", mod_version="DEV",
                 player=dict(seat=f"seat_{i+1}", bot_type="hard", outcome=outcome))
            for i, outcome in [(1, "won"), (2, "lost")]], None)
        self.rows = [dict(v=1, kind="header", t=0, game_uid="g1", seat_count=3),
                     dict(v=1, kind="seat", t=0, index=1, non_combatant=False)]
        self.end = dict(v=1, kind="end", t=5000, module="decision_log", queue_stats=True,
                        refused_lines_total=0, refused_batches_total=0, queue_dropped=0, queue_failed=0)
        self.common = dict(v=1, kind="decision", module="scout", seat=1, region=7)
        self.start(100, 0)

    def start(self, tick, assigned):
        self.rows.append(dict(self.common, decision="scout_region_cooloff", t=tick,
                              assigned_tick=assigned, cooloff_ticks=750))

    def vote(self, start, assigned, tick, seen=-1):
        self.rows.append(dict(self.common, decision="scout_cooloff_signal", t=tick,
                              assigned_tick=assigned, cooloff_start=start, cooloff_end=start + 750,
                              knob=scout.KNOB, first_seen=seen, dir="up" if seen < 0 else "down"))

    def check(self, up, down, value):
        knob = dict(knob=scout.KNOB, events=dict(up=up, down=down), signal=value)
        exposure = dict(game_id="g1", seq=20, seat="seat_1", knobs=[knob])
        return scout.check(self.game, "g1", 20, 5000, 1, map(json.dumps, self.rows + [self.end]),
                           [json.dumps(exposure)], 800)

    def test_chain_and_early_service(self):
        self.vote(100, 1600, 1700)
        self.start(1700, 1600)
        self.vote(1700, 2450, 2600)
        self.start(2600, 2450)
        self.assertEqual(self.check(2, 0, None), (2, 0, None))
        self.vote(2600, 2700, 3000, 2800)
        self.assertEqual(self.check(2, 1, 1 / 3), (2, 1, 1 / 3))
        self.assertRaises(ValueError, self.check, 2, 1, 0)

    def test_no_reuse_or_late_first_sighting(self):
        self.vote(100, 900, 1100, 850)
        self.assertRaises(ValueError, self.check, 0, 1, None)
        self.rows[-1]["first_seen"] = 849
        self.assertEqual(self.check(0, 1, None), (0, 1, None))
        self.rows.append(self.rows[-1])
        self.assertRaises(ValueError, self.check, 0, 2, None)

    def test_missing_replacement_and_failed_delivery(self):
        self.vote(100, 850, 1000)
        self.assertRaises(ValueError, self.check, 1, 0, None)
        self.start(1000, 850)
        self.end["queue_failed"] = 1
        self.assertRaises(ValueError, self.check, 1, 0, None)

    def test_late_retarget_is_logged_but_is_no_vote(self):
        # window [100, 850); assigned at 900 and retargeted 801 ticks later: past the collector's deadline of 750 + 50
        self.vote(100, 900, 1701)
        self.start(1701, 900)
        self.assertEqual(self.check(0, 0, None), (0, 0, None))
        self.assertRaises(ValueError, self.check, 1, 0, None)
        # one tick earlier it is the collector's vote
        self.rows[-2]["t"] = self.rows[-1]["t"] = 1700
        self.assertEqual(self.check(1, 0, None), (1, 0, None))
