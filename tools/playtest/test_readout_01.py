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




# ---- M6 verdict tests (static fixtures; run only with the Leader's slot word) -----------------------

from unittest import mock

FULL_PORT = "1234abcd" * 5
FULL_MOD = "abcdef1234567890abcdef1234567890abcdef12"
GOOD_BUILD = {"dev": True, "repo": "C:/x", "port_sha": FULL_PORT, "build_mod_commit": FULL_MOD,
              "alloc_b1_present": True}


def timing(seat, module, after10=0, go=0, scope="game", max_ms=1, tick=1):
    return (f"BotModuleTiming player=P tick={tick} mode=x seat={seat} scope={scope} module={module} total_ms=1 "
            f"calls=1 max_ms={max_ms} ge10ms=0 ge5ms=0 ge5ms_after10={after10} alloc_kb=0 alloc_max_kb=0 "
            f"alloc_proc_kb=0 go_calls={go} go_ms=0 go_alloc_kb=0")


def spike(wt, seat, module, ms, sid=7):
    return f"[BOT-MODULE-SPIKE][WT {wt}] seat={seat}#{sid} module={module} = {ms} ms"


def window(n, mean, ticks=300, tick_from=101, actors=800, gen2=0, pause=0.5, bot=None, gc=True,
           players=2, map_cells=100):
    lines = [f"window n={n} tick_from={tick_from} tick_to={tick_from + ticks - 1} world_ticks={ticks} "
             f"wall_ms=900 world_tick_total_ms=1 world_tick_mean_ms={mean} world_tick_max_ms=20.0"]
    if gc:
        lines.append(f"gc gen0=1 gen1=0 gen2={gen2} pause_ms={pause}")
    lines.append(f"scale actors={actors} structures=10 players={players} map_cells={map_cells}")
    if bot is not None:
        lines.append(f"bot_tick_agg ticks=10 overflow_ticks=0 max_us=900 p50_us_le={bot[0]} "
                     f"p95_us_le={bot[1]} p99_us_le={bot[2]}")
    return lines


def verdict(perf=(), debug=(), sim=None, build=GOOD_BUILD, drops=0, **kw):
    """Runs m6_verdict with the git ancestry check stubbed out (it is tested on its own below)."""
    if sim is None:
        sim = window(2, 10.0) + window(3, 11.0, tick_from=401)
    kw.setdefault("allow_window_gen2", True)  # the gate path is tested in M6GateGc2Test
    with mock.patch.object(ro, "m6_check_required", return_value=[]):
        return ro.m6_verdict(list(perf), list(debug), list(sim), build, drops, **kw)


def write_file(folder, name, lines):
    path = os.path.join(folder, name)
    with open(path, "w", encoding="utf-8") as handle:
        handle.write("\n".join(lines) + "\n")
    return path


class M6GateGc2Test(unittest.TestCase):
    """The gate needs batch 0 gc2 rows. Without them the run is invalid; the window fallback is non-gate only."""

    def gc2_row(self):
        return {"kind": "gc2", "gc_kind": "gen2", "gc_pause1_us": 1000, "gc_pause2_us": 0}

    def gate(self, **kw):
        with mock.patch.object(ro, "m6_check_required", return_value=[]):
            return ro.m6_verdict([timing("SeatA", "base_builder")], [], window(2, 10.0) + window(3, 11.0, tick_from=401),
                                 GOOD_BUILD, 0, **kw)

    def test_gate_without_gc2_rows_is_invalid(self):
        r = self.gate()
        self.assertEqual(r["rc"], 2)
        self.assertFalse(r["gc2_rows_present"])
        self.assertTrue(any("gc_config" in p for p in r["preconditions"]))

    def test_empty_gc2_list_is_absent_on_the_gate(self):
        r = self.gate(gc2_rows=[])
        self.assertEqual(r["rc"], 2)
        self.assertFalse(r["gc2_rows_present"])

    def test_gate_with_gc2_rows_passes_and_flags_present(self):
        r = self.gate(gc2_rows=[self.gc2_row()], writer_proof=True)
        self.assertEqual(r["rc"], 0)
        self.assertTrue(r["gc2_rows_present"])
        self.assertEqual(r["gen2_source"], "gc2 rows")

    def test_window_fallback_only_with_the_non_gate_flag(self):
        r = self.gate(allow_window_gen2=True)
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertEqual(goal["source"], "window fallback")
        self.assertFalse(r["gc2_rows_present"])
        self.assertEqual(r["rc"], 0)

    def test_writer_proof_with_zero_gen2_is_valid(self):
        r = self.gate(writer_proof=True)
        self.assertEqual(r["rc"], 0)
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertEqual(goal["value"], 0.0)
        self.assertIs(goal["met"], True)
        self.assertEqual(goal["source"], "gc_config proof")

    def test_non_gate_header_says_non_gate_never_pass(self):
        md = ro.m6_markdown(self.gate(allow_window_gen2=True))
        self.assertTrue(md.startswith("# NON-GATE"))
        self.assertNotIn("PASS", md)

    def test_main_gate_with_writer_proof_and_zero_gen2_passes(self):
        d = tempfile.mkdtemp()
        sim = write_file(d, "sim.log", ["start window_ticks=600 top_rows=40 timestamp_frequency=10000000"]
                         + window(2, 10.0))
        debug = write_file(d, "debug.log", [])
        perf = write_file(d, "perf.log", [timing("SeatA", "base_builder")])
        build = write_file(d, "build.json", [json.dumps(GOOD_BUILD)])
        dec = write_file(d, "dec.jsonl", [json.dumps({"kind": "gc_config"})])
        with mock.patch.object(ro, "m6_check_required", return_value=[]):
            rc = ro.main(["--verdict", "--sim-agg", sim, "--debug-log", debug, "--perf-log", perf,
                          "--build-json", build, "--expected-bots", "1", "--min-actors", "0",
                          "--decision-jsonl", dec])
        self.assertEqual(rc, 0)

    def test_main_gate_without_decision_jsonl_is_rc2(self):
        d = tempfile.mkdtemp()
        sim = write_file(d, "sim.log", window(2, 10.0))
        debug = write_file(d, "debug.log", [])
        perf = write_file(d, "perf.log", [timing("SeatA", "base_builder")])
        build = write_file(d, "build.json", [json.dumps(GOOD_BUILD)])
        with mock.patch.object(ro, "m6_check_required", return_value=[]):
            rc = ro.main(["--verdict", "--sim-agg", sim, "--debug-log", debug, "--perf-log", perf,
                          "--build-json", build, "--expected-bots", "1", "--min-actors", "0"])
        self.assertEqual(rc, 2)


class M6RequiredTest(unittest.TestCase):
    def test_required_list_is_the_single_source(self):
        self.assertEqual(ro.m6_required(GOOD_BUILD),
                         [("gap31_port", FULL_PORT), ("alloc_batch0", ro.M6_BATCH0_SHA),
                          ("alloc_batch1", ro.M6_BATCH1_SHA)])
        self.assertEqual(ro.M6_BATCH0_SHA, "6d23282be11ce0a9bdb48dd37013daf79c1b6783")
        self.assertTrue(ro.FULL_SHA_RE.fullmatch(ro.M6_BATCH0_SHA))
        self.assertEqual(len(ro.M6_BATCH1_SHA), 40)
        self.assertTrue(ro.FULL_SHA_RE.fullmatch(ro.M6_BATCH1_SHA))

    def test_missing_repo_is_a_problem(self):
        problems = ro.m6_check_required(dict(GOOD_BUILD, repo=None))
        self.assertTrue(any("repo" in p for p in problems))

    def test_short_build_commit_is_a_problem(self):
        problems = ro.m6_check_required(dict(GOOD_BUILD, build_mod_commit="abcdef12"))
        self.assertTrue(any("40-hex" in p for p in problems))

    def test_short_port_sha_is_a_problem(self):
        with mock.patch.object(ro.subprocess, "run", return_value=mock.Mock(returncode=0, stderr="")) as run:
            problems = ro.m6_check_required(dict(GOOD_BUILD, port_sha="1234abcd"))
        self.assertTrue(any("gap31_port" in p for p in problems))
        self.assertEqual(run.call_count, 2)  # batch 0 and batch 1 ancestry run; the short port never reaches git

    def test_alloc_flag_missing_is_a_problem(self):
        build = dict(GOOD_BUILD)
        build.pop("alloc_b1_present")
        with mock.patch.object(ro.subprocess, "run", return_value=mock.Mock(returncode=0, stderr="")):
            problems = ro.m6_check_required(build)
        self.assertEqual(problems, ["alloc_b1_present is not recorded as true"])

    def test_alloc_flag_false_is_a_problem(self):
        with mock.patch.object(ro.subprocess, "run", return_value=mock.Mock(returncode=0, stderr="")):
            problems = ro.m6_check_required(dict(GOOD_BUILD, alloc_b1_present=False))
        self.assertEqual(len(problems), 1)

    def test_ancestry_runs_with_timeout_and_no_console(self):
        with mock.patch.object(ro.subprocess, "run", return_value=mock.Mock(returncode=0, stderr="")) as run:
            problems = ro.m6_check_required(GOOD_BUILD)
        self.assertEqual(problems, [])
        self.assertEqual(run.call_count, 3)  # gap31_port, alloc_batch0, alloc_batch1
        for call in run.call_args_list:
            self.assertEqual(call.kwargs["timeout"], 60)
            self.assertIn("creationflags", call.kwargs)

    def test_not_an_ancestor_is_a_problem_for_each_commit(self):
        with mock.patch.object(ro.subprocess, "run", return_value=mock.Mock(returncode=1, stderr="")):
            problems = ro.m6_check_required(GOOD_BUILD)
        self.assertEqual(len(problems), 3)

    def test_git_error_is_a_problem(self):
        with mock.patch.object(ro.subprocess, "run", return_value=mock.Mock(returncode=128, stderr="fatal")):
            problems = ro.m6_check_required(GOOD_BUILD)
        self.assertTrue(all("git merge-base failed" in p for p in problems))

    def test_git_timeout_is_a_problem_not_a_crash(self):
        with mock.patch.object(ro.subprocess, "run", side_effect=ro.subprocess.TimeoutExpired("git", 60)):
            problems = ro.m6_check_required(GOOD_BUILD)
        self.assertTrue(all("git could not run" in p for p in problems))

    def test_verdict_is_invalid_when_the_required_check_fails(self):
        with mock.patch.object(ro, "m6_check_required", return_value=["gap31_port: no full 40-hex commit"]):
            r = ro.m6_verdict([timing("SeatA", "base_builder")], [], window(2, 10.0), GOOD_BUILD, 0)
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("gap31_port" in p for p in r["preconditions"]))


class M6SegmentTest(unittest.TestCase):
    START = "start window_ticks=600 top_rows=40 timestamp_frequency=10000000"

    def two_game_log(self):
        game1 = [self.START] + window(1, 9.0, tick_from=1, actors=800) + window(2, 10.0, actors=800)
        game2 = [self.START] + window(1, 20.0, tick_from=1, actors=1290) + window(2, 30.0, actors=1290,
                                                                                tick_from=401)
        return game1 + game2

    def test_two_game_log_splits_at_start_lines(self):
        segs = ro.m6_segments(self.two_game_log())
        self.assertEqual(len(segs), 2)
        self.assertTrue(segs[1][0].startswith("start window_ticks="))
        self.assertEqual(len(ro.m6_blocks(segs[1])), 2)

    def test_one_start_line_or_none_is_one_segment(self):
        self.assertEqual(len(ro.m6_segments([self.START] + window(2, 10.0))), 1)
        self.assertEqual(len(ro.m6_segments(window(2, 10.0))), 1)

    def test_two_games_without_a_selector_is_an_error(self):
        segs = ro.m6_segments(self.two_game_log())
        seg, err = ro.m6_pick(segs, None)
        self.assertIsNone(seg)
        self.assertIn("--game", err)

    def test_selector_out_of_range_is_an_error(self):
        segs = ro.m6_segments(self.two_game_log())
        seg, err = ro.m6_pick(segs, 3)
        self.assertIsNone(seg)
        self.assertIn("out of range", err)

    def test_selector_picks_the_named_game(self):
        segs = ro.m6_segments(self.two_game_log())
        seg, err = ro.m6_pick(segs, 2)
        self.assertIsNone(err)
        self.assertIs(seg, segs[1])

    def test_single_game_needs_no_selector(self):
        segs = ro.m6_segments([self.START] + window(2, 10.0))
        seg, err = ro.m6_pick(segs, None)
        self.assertIsNone(err)
        self.assertIs(seg, segs[0])

    def test_game_info_reports_players_cells_and_max_actors(self):
        seg = [self.START] + window(2, 10.0, actors=910, players=5, map_cells=7344) + \
            window(3, 10.0, actors=700, players=5, map_cells=7344, tick_from=401)
        info = ro.m6_segment_info(seg)
        self.assertEqual(info, {"players": 5, "map_cells": 7344, "max_actors": 910})

    def test_buckets_never_mix_games(self):
        segs = ro.m6_segments(self.two_game_log())
        buckets = ro.m6_buckets(ro.m6_blocks(segs[1]))
        self.assertEqual(list(buckets), ["1200"])
        self.assertAlmostEqual(buckets["1200"]["mean_ms"], 25.0)

    def test_perf_rows_split_into_runs_on_a_repeated_key(self):
        lines = [timing("SeatA", "base_builder"), timing("SeatB", "harvester"),
                 timing("SeatA", "base_builder"), timing("SeatB", "harvester")]
        runs = ro.m6_perf_runs(lines)
        self.assertEqual(len(runs), 2)
        self.assertEqual(len(runs[0]), 2)
        self.assertEqual(len(runs[1]), 2)

    def test_tick_reset_splits_perf_runs_without_a_repeated_key(self):
        lines = [timing("SeatA", "base_builder", tick=900), timing("SeatB", "harvester", tick=900),
                 timing("SeatA", "harvester", tick=10), timing("SeatB", "base_builder", tick=10)]
        self.assertEqual(len(ro.m6_perf_runs(lines)), 2)

    def test_later_tick_starts_a_new_run_even_when_the_first_key_is_new(self):
        # game 1 ends at tick 900; game 2 ends LATER at 1500, its first key (SeatC) is new, and its heavy row
        # (after10=3) would land in run 1 under the old backwards-only split
        lines = [timing("SeatA", "base_builder", tick=900), timing("SeatB", "harvester", tick=900),
                 timing("SeatC", "base_builder", after10=3, tick=1500), timing("SeatD", "harvester", tick=1500)]
        runs = ro.m6_perf_runs(lines)
        self.assertEqual(len(runs), 2)
        self.assertTrue(any("ge5ms_after10=3" in line for line in runs[1]))
        self.assertFalse(any("ge5ms_after10=3" in line for line in runs[0]))

    def test_gate_refuses_a_segment_without_a_start_line(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], allow_window_gen2=False, writer_proof=True,
                    segment_started=False)
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("start line" in p for p in r["preconditions"]))

    def test_run_count_must_match_game_count(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], structure=(1, 2))
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("one game per launch" in p for p in r["preconditions"]))

    def test_multi_game_debug_log_is_marked_not_split(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], structure=(2, 2))
        self.assertFalse(r["cross_check"]["debug_log_split"])
        self.assertIn("superset", r["cross_check"]["note"])


class M6Gen2Test(unittest.TestCase):
    def gc2(self, pause1=0, pause2=0):
        return {"kind": "gc2", "gc_kind": "gen2", "gc_idx": 1, "gc_gen": 2, "gc_pause1_us": pause1,
                "gc_pause2_us": pause2}

    def test_gc2_rows_drive_the_goal_not_the_window_total(self):
        # the window says 50 ms total pause, but the gc2 row says the gen2 pause was 12 ms
        r = verdict(perf=[timing("SeatA", "base_builder")],
                    sim=window(2, 10.0, gen2=1, pause=50.0) + window(3, 10.0, tick_from=401),
                    gc2_rows=[self.gc2(pause1=12000, pause2=3000)])
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertEqual(goal["source"], "gc2 rows")
        self.assertAlmostEqual(goal["value"], 12.0)
        self.assertIs(goal["met"], True)

    def test_gc2_pause_at_or_over_forty_is_missed(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], gc2_rows=[self.gc2(pause2=41000)])
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertIs(goal["met"], False)

    def test_unmatched_gc2_rows_are_not_a_clean_met(self):
        rows = [{"kind": "gc2", "gc_kind": "unmatched", "missing": 2, "lag_ticks": 5, "run_ms": 3}]
        r = verdict(perf=[timing("SeatA", "base_builder")], gc2_rows=rows)
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertIsNone(goal["value"])
        self.assertIsNone(goal["met"])
        self.assertEqual(goal["unmatched"], 2)

    def test_empty_gc2_list_falls_back_to_the_windows(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 10.0, gen2=1, pause=50.0),
                    gc2_rows=[])
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertEqual(goal["source"], "window fallback")
        self.assertIs(goal["met"], False)

    def test_window_pause_with_no_gen2_is_not_a_pause(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 10.0, gen2=0, pause=50.0))
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertEqual(goal["value"], 0.0)
        self.assertIs(goal["met"], True)

    def gate_with_gc2(self, text):
        """A gc2 row written as JSON text (so NaN is parsed the way the reader really sees it)."""
        row = json.loads(text)
        return verdict(perf=[timing("SeatA", "base_builder")], allow_window_gen2=False, writer_proof=True,
                       gc2_rows=[row])

    def test_nan_pause_is_a_named_rc2_on_the_gate(self):
        r = self.gate_with_gc2('{"kind":"gc2","gc_kind":"gen2","gc_pause1_us":NaN,"gc_pause2_us":0}')
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("gc_pause1_us" in p for p in r["preconditions"]))

    def test_string_pause_is_a_named_rc2_on_the_gate(self):
        r = self.gate_with_gc2('{"kind":"gc2","gc_kind":"gen2","gc_pause1_us":"12000","gc_pause2_us":0}')
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("gc_pause1_us" in p for p in r["preconditions"]))

    def test_missing_pause2_is_a_named_rc2_on_the_gate(self):
        # the writer always emits both pauses, so a missing one is a broken row, not a zero
        r = self.gate_with_gc2('{"kind":"gc2","gc_kind":"gen2","gc_pause1_us":5000}')
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("gc_pause1_us / gc_pause2_us" in p for p in r["preconditions"]))

    def test_bad_pause_is_not_a_met_on_a_non_gate_read(self):
        row = json.loads('{"kind":"gc2","gc_kind":"gen2","gc_pause1_us":NaN,"gc_pause2_us":0}')
        r = verdict(perf=[timing("SeatA", "base_builder")], gc2_rows=[row])
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertIsNone(goal["met"])
        self.assertIsNone(goal["value"])

    def test_unmatched_row_with_nan_missing_is_a_named_rc2_on_the_gate(self):
        r = self.gate_with_gc2('{"kind":"gc2","gc_kind":"unmatched","missing":NaN,"lag_ticks":5,"run_ms":3}')
        self.assertEqual(r["rc"], 2)
        self.assertTrue(any("unreadable" in p for p in r["preconditions"]))

    def test_unmatched_row_with_zero_missing_counts_as_one_lost_gen2(self):
        row = json.loads('{"kind":"gc2","gc_kind":"unmatched","missing":0,"lag_ticks":5,"run_ms":3}')
        r = verdict(perf=[timing("SeatA", "base_builder")], gc2_rows=[row])
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertEqual(goal["unmatched"], 1)
        self.assertIsNone(goal["met"])

    def test_no_gc_lines_at_all_is_not_measurable(self):
        r = verdict(perf=[timing("SeatA", "base_builder")], sim=window(2, 10.0, gc=False))
        goal = next(g for g in r["goals"] if g["goal"].startswith("gen2 pause"))
        self.assertIsNone(goal["value"])
        self.assertIsNone(goal["met"])


class M6MainTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.sim = write_file(self.dir, "sim.log", window(2, 10.0))
        self.debug = write_file(self.dir, "debug.log", [])
        self.perf = write_file(self.dir, "perf.log", [timing("SeatA", "base_builder")])
        self.build = write_file(self.dir, "build.json", [json.dumps(GOOD_BUILD)])

    def test_verdict_missing_build_json_is_rc2(self):
        rc = ro.main(["--verdict", "--sim-agg", self.sim, "--debug-log", self.debug, "--perf-log", self.perf,
                      "--expected-bots", "1", "--min-actors", "0"])
        self.assertEqual(rc, 2)

    def test_verdict_missing_expected_bots_is_rc2(self):
        rc = ro.main(["--verdict", "--sim-agg", self.sim, "--debug-log", self.debug, "--perf-log", self.perf,
                      "--build-json", self.build, "--min-actors", "0"])
        self.assertEqual(rc, 2)

    def test_verdict_missing_min_actors_is_rc2(self):
        rc = ro.main(["--verdict", "--sim-agg", self.sim, "--debug-log", self.debug, "--perf-log", self.perf,
                      "--build-json", self.build, "--expected-bots", "1"])
        self.assertEqual(rc, 2)

    def test_verdict_missing_debug_log_is_rc2(self):
        rc = ro.main(["--verdict", "--sim-agg", self.sim, "--perf-log", self.perf,
                      "--build-json", self.build, "--expected-bots", "1", "--min-actors", "0"])
        self.assertEqual(rc, 2)

    def test_before_from_missing_perf_log_is_rc2(self):
        rc = ro.main(["--before-from", "--sim-agg", self.sim, "--debug-log", self.debug])
        self.assertEqual(rc, 2)

    def test_two_games_without_game_flag_is_rc2(self):
        two = write_file(self.dir, "two.log", ["start window_ticks=600 top_rows=40 timestamp_frequency=10000000"]
                         + window(2, 10.0) + ["start window_ticks=600 top_rows=40 timestamp_frequency=10000000"]
                         + window(2, 10.0))
        rc = ro.main(["--verdict", "--sim-agg", two, "--debug-log", self.debug, "--perf-log", self.perf,
                      "--build-json", self.build, "--expected-bots", "1", "--min-actors", "0"])
        self.assertEqual(rc, 2)

    def test_game_flag_out_of_range_is_rc2(self):
        rc = ro.main(["--verdict", "--sim-agg", self.sim, "--debug-log", self.debug, "--perf-log", self.perf,
                      "--build-json", self.build, "--expected-bots", "1", "--min-actors", "0", "--game", "2"])
        self.assertEqual(rc, 2)


class M6VerdictTest(unittest.TestCase):
    def test_clean_run_passes(self):
        r = verdict(perf=[timing("SeatA", "base_builder")])
        self.assertEqual(r["rc"], 0)
        self.assertEqual(r["gate"]["ge5ms_after10_total"], 0)

    def test_any_call_after_tick_ten_fails_the_gate(self):
        r = verdict(perf=[timing("SeatA", "base_builder", after10=2, max_ms=7), timing("SeatB", "harvester")])
        self.assertEqual(r["rc"], 1)
        self.assertEqual(r["gate"]["ge5ms_after10_total"], 2)
        self.assertEqual(r["gate"]["nonzero_rows"],
                         [{"seat": "SeatA", "module": "base_builder", "ge5ms_after10": 2, "max_ms": 7.0}])

    def test_markdown_shows_max_ms_on_gate_rows(self):
        r = verdict(perf=[timing("SeatA", "base_builder", after10=2, max_ms=7)])
        self.assertIn("(max_ms 7.00)", ro.m6_markdown(r))

    def test_game_line_in_markdown_when_info_given(self):
        info = {"players": 5, "map_cells": 7344, "max_actors": 910, "game": 1, "of": 2}
        md = ro.m6_markdown(verdict(perf=[timing("SeatA", "base_builder")], info=info))
        self.assertIn("Game 1 of 2: players 5, map_cells 7344, max actors 910", md)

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
        self.assertEqual(r["cross_check"]["mismatches"],
                         [{"seat": "SeatA", "module": "base_builder", "spike_lines": 2, "allowed": 0}])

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

    def test_bot_percentiles_are_upper_bounds(self):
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
        self.assertIn("| 800-899 |", ro.m6_markdown(r))

    def test_before_delta_is_the_mean_minus_the_baseline(self):
        before = {"buckets": {"800": 9.0}}
        r = verdict(perf=[timing("SeatA", "base_builder")], before=before)
        # two windows of 10.0 and 11.0 ms, 300 ticks each, both in bucket 800 -> weighted mean 10.5
        self.assertAlmostEqual(r["buckets"]["800"]["mean_ms"], 10.5)
        self.assertAlmostEqual(r["buckets"]["800"]["delta_ms"], 1.5)

    def test_before_from_marks_floor_when_logs_dropped(self):
        before = ro.m6_before_from(window(2, 10.0, actors=800), drops=3, source="sim.log")
        self.assertTrue(before["floor"])
        self.assertTrue(before["window_1_dropped"])
        self.assertAlmostEqual(before["buckets"]["800"], 10.0)

    def test_markdown_header_names_the_result(self):
        gate = dict(allow_window_gen2=False, writer_proof=True)
        self.assertTrue(ro.m6_markdown(verdict(perf=[timing("SeatA", "base_builder")], **gate))
                        .startswith("# M6 verdict: rc 0 (PASS)"))
        self.assertIn("rc 2 (INVALID)", ro.m6_markdown(verdict(perf=[], **gate)))


if __name__ == "__main__":
    unittest.main()
