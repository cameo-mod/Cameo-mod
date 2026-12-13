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




# ---- M6 verdict (addendum 57c4367c rules 2, 2b, 3; section 4 goals). Static fixtures; no game, no build.

from unittest import mock


def timing(seat, module, after10=0, go=0, scope="game", dup_of=None):
    return (f"BotModuleTiming player=P tick=1 mode=x seat={seat} scope={scope} module={module} total_ms=1 "
            f"calls=1 max_ms=1 ge10ms=0 ge5ms=0 ge5ms_after10={after10} alloc_kb=0 alloc_max_kb=0 "
            f"alloc_proc_kb=0 go_calls={go} go_ms=0 go_alloc_kb=0")


def spike(wt, seat, module, ms, sid=7):
    return f"[BOT-MODULE-SPIKE][WT {wt}] seat={seat}#{sid} module={module} = {ms} ms"


def window(n, mean, ticks=300, tick_from=101, actors=800, gen2=0, pause=0.5, bot=None):
    lines = [f"window n={n} tick_from={tick_from} tick_to={tick_from + ticks - 1} world_ticks={ticks} "
             f"wall_ms=900 world_tick_total_ms=1 world_tick_mean_ms={mean} world_tick_max_ms=20.0",
             f"gc gen0=1 gen1=0 gen2={gen2} pause_ms={pause}",
             f"scale actors={actors} structures=10"]
    if bot is not None:
        lines.append(f"bot_tick_agg ticks=10 overflow_ticks=0 max_us=900 p50_us_le={bot[0]} p95_us_le={bot[1]} p99_us_le={bot[2]}")
    return lines


GOOD_BUILD = {"dev": True, "mod_sha": "abcdef12", "port_sha": "1234abcd", "repo": "C:/x",
              "alloc_b1_present": True, "build_mod_commit": "abcdef1234567890abcdef1234567890abcdef12"}


def verdict(perf=(), debug=(), sim=None, build=GOOD_BUILD, drops=0, **kw):
    if sim is None:
        sim = window(2, 10.0) + window(3, 11.0, tick_from=401)
    with mock.patch.object(ro, "m6_port", return_value=(True, "stub: port is an ancestor")), \
            mock.patch.object(ro, "m6_batch1", return_value=(True, "stub: batch 1 is an ancestor")):
        return ro.m6_verdict(list(perf), list(debug), list(sim), build, drops, **kw)


class M6Batch1Test(unittest.TestCase):
    def test_recorded_true_without_repo_passes(self):
        ok, note = ro.m6_batch1({"alloc_b1_present": True, "build_mod_commit": "abcdef1234567"})
        self.assertTrue(ok)
        self.assertIn("9088041a", note)

    def test_recorded_false_fails(self):
        ok, _ = ro.m6_batch1({"alloc_b1_present": False, "build_mod_commit": "abcdef1234567"})
        self.assertFalse(ok)

    def test_missing_bool_fails(self):
        ok, _ = ro.m6_batch1({"build_mod_commit": "abcdef1234567"})
        self.assertFalse(ok)

    def test_bool_must_be_true_not_truthy(self):
        ok, _ = ro.m6_batch1({"alloc_b1_present": "yes", "build_mod_commit": "abcdef1234567"})
        self.assertFalse(ok)

    def test_missing_build_commit_fails_as_not_reproducible(self):
        ok, note = ro.m6_batch1({"alloc_b1_present": True})
        self.assertFalse(ok)
        self.assertIn("build_mod_commit", note)

    def test_verdict_is_invalid_without_batch1(self):
        build = dict(GOOD_BUILD)
        build.pop("alloc_b1_present")
        with mock.patch.object(ro, "m6_port", return_value=(True, "stub")):
            r = ro.m6_verdict([timing("SeatA", "base_builder")], [], window(2, 10.0), build, 0)
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("batch 1" in p for p in r["preconditions"]))


class M6VerdictTest(unittest.TestCase):
    def test_clean_run_passes(self):
        r = verdict(perf=[timing("SeatA", "base_builder")])
        self.assertEqual(r["rc"], 0)
        self.assertEqual(r["gate"]["ge5ms_after10_total"], 0)

    def test_any_call_after_tick_ten_fails_the_gate(self):
        r = verdict(perf=[timing("SeatA", "base_builder", after10=2), timing("SeatB", "harvester")])
        self.assertEqual(r["rc"], 1)
        self.assertEqual(r["gate"]["ge5ms_after10_total"], 2)
        self.assertEqual(r["gate"]["nonzero_rows"], [{"seat": "SeatA", "module": "base_builder", "ge5ms_after10": 2}])

    def test_spikes_at_or_before_tick_ten_are_not_cross_checked(self):
        r = verdict(perf=[timing("SeatA", "base_builder")],
                    debug=[spike(10, "SeatA", "base_builder", 9.0), spike(5, "SeatA", "base_builder", 7.0)])
        self.assertEqual(r["rc"], 0)
        self.assertEqual(r["cross_check"]["spike_lines"], 0)

    def test_consistent_spike_with_a_row_is_not_a_mismatch(self):
        r = verdict(perf=[timing("SeatA", "base_builder", after10=1)],
                    debug=[spike(50, "SeatA", "base_builder", 6.0)])
        self.assertEqual(r["cross_check"]["mismatches"], [])
        self.assertEqual(r["rc"], 1)  # the gate still fails on the row

    def test_spike_with_no_row_is_an_invalid_run(self):
        r = verdict(perf=[timing("SeatA", "base_builder", after10=0)],
                    debug=[spike(50, "SeatA", "base_builder", 6.0), spike(60, "SeatA", "base_builder", 6.2)])
        self.assertEqual(r["rc"], 2)
        self.assertEqual(r["cross_check"]["mismatches"], [{"seat": "SeatA", "module": "base_builder", "spike_lines": 2, "allowed": 0}])

    def test_rounding_band_below_five_point_one_is_left_out(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], debug=[spike(50, "SeatA", "base_builder", 5.05)])
        self.assertEqual(r["cross_check"]["spike_lines"], 0)
        self.assertEqual(r["rc"], 0)

    def test_game_over_spike_is_covered_by_go_calls(self):
        r = verdict(perf=[timing("SeatA", "base_builder", after10=0, go=1)],
                    debug=[spike(500, "SeatA", "base_builder", 8.0)])
        self.assertEqual(r["cross_check"]["mismatches"], [])
        self.assertEqual(r["rc"], 0)

    def test_no_scope_game_rows_is_invalid(self):
        r = verdict(perf=[timing("SeatA", "base_builder", scope="final")])
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("no scope=game" in p for p in r["preconditions"]))

    def test_duplicate_timing_row_is_invalid(self):
        r = verdict(perf=[timing("SeatA", "base_builder"), timing("SeatA", "base_builder")])
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("duplicate" in p for p in r["preconditions"]))

    def test_missing_seat_block_is_invalid_when_expected(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], expected_bots=2)
        self.assertEqual(r["rc"], 2)

    def test_spike_for_unknown_seat_is_invalid(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], debug=[spike(50, "SeatZ", "base_builder", 6.0)])
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("SeatZ" in p for p in r["preconditions"]))

    def test_non_dev_build_is_invalid(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], build=dict(GOOD_BUILD, dev=False))
        self.assertEqual(r["rc"], 2)

    def test_missing_port_is_invalid_and_bot_percentiles_read_na(self):
        with mock.patch.object(ro, "m6_port", return_value=(False, "port not an ancestor")), \
                mock.patch.object(ro, "m6_batch1", return_value=(True, "stub")):
            r = ro.m6_verdict([timing("SeatA", "base_builder")], [], window(2, 10.0), GOOD_BUILD, 0)
        self.assertEqual(r["rc"], 2)
        self.assertIn("N/A (GAP 3.1)", r["bot_tick"])

    def test_bot_percentiles_are_upper_bounds_when_port_present(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 10.0, bot=(64, 256, 512)))
        self.assertIn("p95 256", r["bot_tick"])
        self.assertIn("p99 512", r["bot_tick"])

    def test_actor_floor_voids_the_run(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 10.0, actors=500), min_actors=1290)
        self.assertEqual(r["rc"], 2)

    def test_window_one_is_dropped_from_every_goal(self):
        sim = window(1, 999.0, tick_from=1) + window(2, 10.0)
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=sim)
        self.assertEqual(r["windows_used"], 1)
        self.assertAlmostEqual(r["mean_ms"], 10.0)

    def test_mean_goal_missed_is_reported_as_missed(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 25.0))
        goal = next(g for g in r["goals"] if g["goal"].startswith("mean world tick"))
        self.assertIs(goal["met"], False)

    def test_pause_goal_at_or_over_forty_is_missed_not_na(self):
        # regression: the first version returned None (n/a) for a pause at or above 40 ms
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 10.0, pause=50.0))
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertIs(goal["met"], False)

    def test_growth_goal_fails_above_fifteen_percent(self):
        sim = window(2, 10.0, actors=800) + window(3, 12.0, actors=900, tick_from=401)
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=sim)
        goal = next(g for g in r["goals"] if g["goal"].startswith("tick growth"))
        self.assertAlmostEqual(goal["value"], 1.2)
        self.assertIs(goal["met"], False)

    def test_p95_p99_are_not_measurable_from_sim_agg(self):
        r = verdict(perf=[timing("SeatA", "base_builder")])
        for g in r["goals"]:
            if g["goal"].startswith(("p95", "p99")):
                self.assertIsNone(g["value"])
                self.assertIsNone(g["met"])

    def test_before_with_none_baseline_does_not_crash_the_markdown(self):
        before = {"buckets": {"800": None}}
        r = verdict(perf=[timing("SeatA", "base_builder")], before=before)
        entry = r["buckets"]["800"]
        self.assertIsNone(entry["delta_ms"])
        md = ro.m6_markdown(r)
        self.assertIn("| 800-899 |", md)

    def test_before_delta_is_the_mean_minus_the_baseline(self):
        before = {"buckets": {"800": 9.0}}
        r = verdict(perf=[timing("SeatA", "base_builder")], before=before)
        # default sim: two windows of 10.0 and 11.0 ms, 300 ticks each, both in bucket 800 -> weighted mean 10.5
        self.assertAlmostEqual(r["buckets"]["800"]["mean_ms"], 10.5)
        self.assertAlmostEqual(r["buckets"]["800"]["delta_ms"], 1.5)

    def test_before_from_marks_floor_when_logs_dropped(self):
        before = ro.m6_before_from(window(2, 10.0, actors=800), drops=3, source="sim.log")
        self.assertTrue(before["floor"])
        self.assertTrue(before["window_1_dropped"])
        self.assertAlmostEqual(before["buckets"]["800"], 10.0)

    def test_markdown_header_names_the_result(self):
        self.assertTrue(ro.m6_markdown(verdict(perf=[timing("SeatA", "base_builder")])).startswith("# M6 verdict: rc 0 (PASS)"))
        self.assertIn("rc 2 (INVALID)", ro.m6_markdown(verdict(perf=[])))


if __name__ == "__main__":
    unittest.main()
