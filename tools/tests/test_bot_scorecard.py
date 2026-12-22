"""bot_scorecard (SC-1 BOT MODULE SCORECARD) tests: band maths, partial rule, min(S_out, S_perf), perf tick skip,
regression flags, baseline re-score on a config change, silent modules, engineer ZERO_ACTIVITY, NO_DECISION_LOG (only
with --include-no-dlog, never in a baseline), ENGDROP per-seat attempts with a shared client index.
Tiny synthetic fixtures written to a temp dir; no game, no real logs."""
import contextlib
import hashlib
import io
import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import bot_scorecard as bs  # noqa: E402

CFG = bs.load_config(bs.DEFAULT_CONFIG)

class EconomyPerGameTests(unittest.TestCase):
    def test_uid_matched_game_rows_override_legacy_and_are_manifested(self):
        with tempfile.TemporaryDirectory() as temp:
            logs = pathlib.Path(temp)
            legacy = logs / "cameo-ai-economy-health.jsonl"
            legacy.write_text(json.dumps({"game_uid": "g", "player": "p", "tick": 1}) + "\n" +
                              json.dumps({"game_uid": "old", "player": "p", "tick": 2}) + "\n", encoding="utf-8")
            directory = logs / "economy" / "g"
            directory.mkdir(parents=True)
            game = directory / legacy.name
            game.write_text(json.dumps({"game_uid": "g", "player": "p", "tick": 3}) + "\n", encoding="utf-8")
            rows = bs.read_logs_dir(logs)["econ"]
            self.assertEqual([r["tick"] for r in rows[("g", "p")]], [3])
            self.assertEqual([r["tick"] for r in rows[("old", "p")]], [2])
            truth = logs / "cameo-ai-truth-test.jsonl"
            truth.write_text("{}\n", encoding="utf-8")
            manifest = logs / "manifest.sha256"
            manifest.write_text("".join(hashlib.sha256(path.read_bytes()).hexdigest() + "  " +
                                path.relative_to(logs).as_posix() + "\n" for path in (legacy, game, truth)), encoding="utf-8")
            self.assertEqual(len(bs.verify_receipt_manifest([logs], manifest)), 64)
            game.write_text(game.read_text(encoding="utf-8") + " ", encoding="utf-8")
            with self.assertRaises(ValueError):
                bs.verify_receipt_manifest([logs], manifest)



def _write_jsonl(path: pathlib.Path, rows: list[dict]):
    path.write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")


def _write_no_dlog_game(logs: pathlib.Path):
    """An old game in the cumulative matches file (uid g2, two bots, no decision log) plus its perf.log block."""
    _write_jsonl(logs / "cameo-ai-matches.jsonl", [
        {"game_uid": "g2", "map_title": "Other Map", "duration_ticks": 9000, "player": {"seat": f"seat_{n}", "bot_type": "hard"}}
        for n in (2, 3)])
    (logs / "perf.log").write_text("".join(
        f"BotModuleTiming player=0 tick=9000 mode=n1 seat=Multi{i} scope=game module=UnitBuilderBotModuleCA@0 "
        f"total_ms=10.0 calls=10 max_ms={mx} ge10ms=0\n" for i, mx in ((0, "3.50"), (1, "1.00"))), encoding="utf-8")


def _decision_rows(uid="g1", end=30000) -> list[dict]:
    def row(kind, t, module="", **kw):
        return {"v": 1, "kind": kind, "t": t, "module": module, **kw}

    def state(t, seat, label, frm, us_max, us_total=1000):
        return row("state", t, "modular_bot", seat=seat, bot_module=label, module_state="running", window_from_tick=frm,
                   calls=10, us_total=us_total, us_max=us_max, orders=0)

    return [
        row("header", 0, game_uid=uid, map_title="Test Map", seat_count=3),
        row("seat", 0, index=0, name="Neutral", faction="allies", non_combatant=True),
        row("seat", 0, index=1, name="Bot A", faction="allies", non_combatant=False),
        row("seat", 0, index=2, name="Bot B", faction="soviet", non_combatant=False),
        # unit builder: an early spike (window from tick 0 and a slow row at tick 5) that must not count, then a 3 ms slow row
        state(300, 1, "UnitBuilderBotModuleCA@0", 0, 50000, 60000),
        row("slow", 5, "UnitBuilderBotModuleCA@0", seat=1, us=50000, early=True),
        row("slow", 500, "UnitBuilderBotModuleCA@0", seat=1, us=3000, early=False),
        state(600, 1, "UnitBuilderBotModuleCA@0", 300, 1500, 3000),
        state(600, 1, "TacticalMapBotModule@0", 300, 800, 2000),  # a silent module: timing rows only
        state(600, 2, "UnitBuilderBotModuleCA@0", 300, 900, 1000),
        row("state", 600, "unit_builder", seat=1, queue="Vehicle", pick_counts="queued=8;refused_cash=2"),
        # engineer: capturable targets were considered (refused) but nothing was ever assigned or sent
        row("decision", 700, "engineer", seat=1, topic="capture", decision="refused", reason="route_refused"),
        row("series", 300, "modular_bot", seat=1, cash=500, resources=0, income_since_last=300, harvesters=2, us=100),
        row("series", 600, "modular_bot", seat=1, cash=12000, resources=0, income_since_last=300, harvesters=2, us=100),
        row("series", 900, "modular_bot", seat=1, cash=800, resources=0, income_since_last=300, harvesters=2, us=100),
        row("final_state", end, "unit_builder", state_tick=600, dump_id=9, rows=1),
        row("state", 600, "unit_builder", seat=1, queue="Vehicle", pick_counts="queued=8;refused_cash=2"),  # cached copy
        row("end", end, "decision_log"),
    ]


class BandMaths(unittest.TestCase):
    def test_normal_band(self):
        self.assertAlmostEqual(bs.sub_score(0.6, [0.3, 0.9]), 50.0)
        self.assertEqual(bs.sub_score(0.1, [0.3, 0.9]), 0.0)
        self.assertEqual(bs.sub_score(2.0, [0.3, 0.9]), 100.0)

    def test_reversed_band_lower_is_better(self):
        self.assertAlmostEqual(bs.sub_score(0.16, [0.30, 0.02]), 50.0)
        self.assertEqual(bs.sub_score(0.0, [0.30, 0.02]), 100.0)
        self.assertEqual(bs.sub_score(0.5, [0.30, 0.02]), 0.0)
        self.assertEqual(bs.sub_score(3.5, [5, 2]), 50.0)

    def test_missing_value_is_no_data(self):
        self.assertIsNone(bs.sub_score(None, [0, 1]))


class ModuleScore(unittest.TestCase):
    METRICS = {"big": {"band": [0, 1], "w": 3}, "small": {"band": [0, 1], "w": 1}, "info": {"band": [0, 1], "w": 0}}

    def test_partial_when_under_half_the_weight_has_data(self):
        score, partial, _ = bs.weighted(self.METRICS, {"small": 0.5, "info": 1.0}, False)
        self.assertEqual((score, partial), (50.0, True))
        score, partial, _ = bs.weighted(self.METRICS, {"big": 1.0}, False)
        self.assertEqual((score, partial), (100.0, False))
        self.assertEqual(bs.weighted(self.METRICS, {"info": 1.0}, False)[0], None)  # w 0 never scores

    def test_team_band(self):
        metrics = {"fields": {"band": [0, 3], "band_team": [0, 2], "w": 1}}
        self.assertAlmostEqual(bs.weighted(metrics, {"fields": 2}, False)[0], 200 / 3)
        self.assertEqual(bs.weighted(metrics, {"fields": 2}, True)[0], 100.0)

    def test_headline_is_min_of_outcome_and_perf(self):
        mcfg = {"metrics": {"a": {"band": [0, 1], "w": 1}}}
        perf = {"max_ms_after_t10": {"band": [5, 2], "w": 1}}
        s = bs.score_module(mcfg, perf, {"raw": {"a": 0.8, "max_ms_after_t10": 3.8}, "flags": []}, False)
        self.assertAlmostEqual(s["S_out"], 80.0)
        self.assertAlmostEqual(s["S_perf"], 40.0)
        self.assertAlmostEqual(s["S"], 40.0)


class Perf(unittest.TestCase):
    def test_ticks_0_to_10_are_skipped(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "cameo-bot-decision-x.jsonl"
            _write_jsonl(path, _decision_rows())
            g = bs.read_decision_log(path, 10)
        raw = bs.perf_raw(g["perf"][(1, "UnitBuilderBotModuleCA")], g["end"] - 10, 1)
        self.assertEqual(raw["max_ms_after_t10"], 3.0)  # not the 50 ms early spike
        self.assertEqual(raw["ge5ms_count_after_t10"], 0)
        self.assertAlmostEqual(raw["slow_rows_per_10k_ticks"], 10000 / (30000 - 10))

    def test_cached_final_state_rows_are_not_counted_twice(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "cameo-bot-decision-x.jsonl"
            _write_jsonl(path, _decision_rows())
            g = bs.read_decision_log(path, 10)
        self.assertEqual(g["acc"][1]["picks"], {"queued": 8, "refused_cash": 2})
        self.assertEqual(g["end"], 30000)
        self.assertEqual(sorted(g["bots"]), [1, 2])


class Records(unittest.TestCase):
    def _records(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "cameo-bot-decision-x.jsonl"
            _write_jsonl(path, _decision_rows())
            g = bs.read_decision_log(path, 10)
            records = bs.bot_records(g, bs.read_logs_dir(pathlib.Path(tmp)), CFG, {})
        return {r["seat"]: r for r in bs.score_records(records, CFG)}

    def test_silent_module_reads_na_not_100(self):
        rec = self._records()[1]
        tactical = rec["scores"]["tactical_map"]
        self.assertIsNone(tactical["S_out"])
        self.assertEqual(tactical["out_note"], bs.NA)
        self.assertEqual(tactical["S"], tactical["S_perf"])
        scout = rec["scores"]["scout"]  # no timing rows and no source on master
        self.assertIsNone(scout["S"])
        self.assertEqual(scout["out_note"], bs.NA)

    def test_engineer_zero_activity_floor(self):
        rec = self._records()[1]
        self.assertIn("ZERO_ACTIVITY", rec["modules"]["engineer"]["flags"])
        self.assertEqual(rec["scores"]["engineer"]["S_out"], 0.0)
        self.assertEqual(rec["scores"]["engineer"]["S"], 0.0)
        self.assertNotIn("ZERO_ACTIVITY", self._records()[2]["modules"]["engineer"]["flags"])  # never saw a target

    def test_outcome_metrics_from_the_decision_log(self):
        raw = self._records()[1]["modules"]
        self.assertAlmostEqual(raw["unit_builder"]["raw"]["refused_share"], 0.2)
        self.assertAlmostEqual(raw["base_builder"]["raw"]["float_share"], 1 / 3)
        self.assertIsNone(raw["base_builder"]["raw"]["power_deficit_share"])  # no source on master
        self.assertIsNone(raw["raid"]["raw"]["lane_entropy"])

    def test_no_decision_log_retains_perf_without_ranking(self):
        with tempfile.TemporaryDirectory() as tmp:
            logs = pathlib.Path(tmp)
            _write_no_dlog_game(logs)
            games, records = bs.collect([logs], CFG, include_no_dlog=True)
        self.assertEqual([g["uid"] for g in games], ["g2"])
        rec = {r["seat"]: r for r in bs.score_records(records, CFG)}[1]
        s = rec["scores"]["unit_builder"]
        self.assertIn("NO_DECISION_LOG", s["flags"])
        self.assertIsNone(s["S_out"])
        self.assertEqual(s["out_note"], "NO_DECISION_LOG")
        self.assertEqual(s["S_perf"], 50.0)
        self.assertTrue(s["perf_partial"])
        self.assertIsNone(s["S"])
        self.assertEqual(bs.aggregate([rec])["unit_builder"]["n"], 0)

    def test_no_decision_log_games_are_skipped_by_default(self):
        # F1: cameo-ai-matches.jsonl is cumulative; without the flag a matches-only game is not scored at all.
        with tempfile.TemporaryDirectory() as tmp:
            logs = pathlib.Path(tmp)
            _write_no_dlog_game(logs)
            _write_jsonl(logs / "cameo-bot-decision-x.jsonl", _decision_rows())
            games, records = bs.collect([logs], CFG)
        self.assertEqual([g["uid"] for g in games], ["g1"])
        self.assertEqual({r["game"] for r in records}, {"g1"})
        self.assertTrue(all(r["dlog"] for r in records))


class EngdropSeats(unittest.TestCase):
    """F2/F3/N3: the ENGDROP index is a client index, not in seat order and possibly shared by a host's bots; it maps to a
    seat only through the debug.log seat lines. "Seen" = own capture rows or tries, never scans."""

    @staticmethod
    def _team_game(tmp, passive=False):
        if passive:  # InternalName -> seat by rank: Multi0 -> 1, Multi1 -> 2, Multi2 -> 3 (file suffixes deliberately unrelated)
            for i, suffix in ((0, 8), (1, 3), (2, 5)):
                _write_jsonl(pathlib.Path(tmp) / f"cameo-ai-botpassive-t1-Multi{i}-{suffix}.jsonl", [
                    {"record": "health", "game_uid": "t1", "seat": f"Multi{i}", "tick": 100, "combat_units": 0,
                     "idle_combat_units": 0, "stuck_squads": 0}])

        def row(kind, t, module="", **kw):
            return {"v": 1, "kind": kind, "t": t, "module": module, **kw}

        rows = [row("header", 0, game_uid="t1", map_title="Team Map", seat_count=4),
                row("seat", 0, index=0, name="Neutral", faction="allies", non_combatant=True)]
        rows += [row("seat", 0, index=i, name=f"Bot {i}", faction="allies", non_combatant=False) for i in (1, 2, 3)]
        rows += [row("series", 300, "modular_bot", seat=i, cash=500, resources=0, us=100) for i in (1, 2, 3)]
        rows += [row("slow", 600, "EngineerBotModule", seat=3, us=3000)]
        rows += [row("decision", 700, "engineer", seat=1, topic="capture", decision="assigned"),  # seat 1 tried
                 row("decision", 700, "engineer", seat=2, topic="capture", decision="refused", reason="route_refused"),
                 row("end", 30000, "decision_log")]  # seat 3: no capture row at all
        path = pathlib.Path(tmp) / "cameo-bot-decision-t.jsonl"
        _write_jsonl(path, rows)
        return bs.read_decision_log(path, 10)

    def _records(self, segment, passive=False):
        with tempfile.TemporaryDirectory() as tmp:
            g = self._team_game(tmp, passive)
            records = bs.bot_records(g, bs.read_logs_dir(pathlib.Path(tmp)), CFG, {"t1": segment})
        return g, {r["seat"]: r for r in bs.score_records(records, CFG)}

    @staticmethod
    def _eng(recs, seat):
        return recs[seat]["modules"]["engineer"]

    def test_shared_index_uses_own_attempts_per_seat(self):
        # One index for three bots: A + B = 1 belongs to some bot of the host, not to every seat.
        g, recs = self._records({2: {"ab": 1, "tries": 3, "last": 29000, "names": {"Multi0"}}}, passive=True)
        self.assertTrue(g["team"])
        self.assertIn("ENGDROP_SHARED_INDEX", g["notes"])
        self.assertNotIn("ZERO_ACTIVITY", self._eng(recs, 1)["flags"])
        self.assertEqual(self._eng(recs, 1)["raw"]["capture_attempts"], 1)
        for seat in (2, 3):  # seat 3 is "seen" only through the game-level tries
            self.assertIn("ZERO_ACTIVITY", self._eng(recs, seat)["flags"], seat)
            self.assertEqual(self._eng(recs, seat)["raw"]["capture_attempts"], 0)
            self.assertEqual(recs[seat]["scores"]["engineer"]["S_out"], 0.0)

    def test_scans_alone_are_not_targets_seen(self):
        # d699fd55 N3, Orchestrator ruling: scans without a target receipt are explicitly unobserved (NO_DATA).
        for tries in (0, None):  # None = an older log line with no tries fields
            g, recs = self._records({2: {"ab": 0, "tries": tries, "scans": 30, "last": 29000}})
            self.assertIn("ENGDROP_SHARED_INDEX", g["notes"])
            self.assertIn("ENGINEER_TARGETS_UNOBSERVED", self._eng(recs, 3)["flags"])
            self.assertNotIn("ZERO_ACTIVITY", self._eng(recs, 3)["flags"])
            self.assertIsNone(self._eng(recs, 3)["raw"]["capture_attempts"])
            self.assertIsNone(recs[3]["scores"]["engineer"]["S_out"])
            self.assertEqual(recs[3]["scores"]["engineer"]["out_note"], "NO_DATA")
            self.assertIsNotNone(recs[3]["scores"]["engineer"]["S_perf"])
            self.assertIsNone(recs[3]["scores"]["engineer"]["S"])
            self.assertEqual(bs.aggregate([recs[3]])["engineer"]["n"], 0)
            self.assertNotIn("ENGINEER_TARGETS_UNOBSERVED", self._eng(recs, 2)["flags"])
            self.assertIn("ZERO_ACTIVITY", self._eng(recs, 2)["flags"])  # its own refused row names a target

    def test_index_order_differs_from_seat_order(self):
        # F3 (12-12 6v6 shape): AI 1 = Multi1, AI 2 = Multi0. Rank pairing would hand AI 1's drops to seat 1.
        g, recs = self._records({1: {"ab": 2, "tries": 2, "last": 29000, "names": {"Multi1"}},
                                 2: {"ab": 0, "tries": 0, "last": 29000, "names": {"Multi0"}},
                                 3: {"ab": 0, "tries": 4, "last": 29000, "names": {"Multi2"}}}, passive=True)
        self.assertNotIn("ENGDROP_SHARED_INDEX", g["notes"])
        self.assertEqual(self._eng(recs, 2)["raw"]["capture_attempts"], 2)  # seat 2 = Multi1 = AI 1
        self.assertNotIn("ZERO_ACTIVITY", self._eng(recs, 2)["flags"])
        self.assertEqual(self._eng(recs, 1)["raw"]["capture_attempts"], 1)  # its own assigned row, AI 2 has no drops
        self.assertIn("ZERO_ACTIVITY", self._eng(recs, 3)["flags"])  # tried 4 targets, never attempted
        self.assertEqual(self._eng(recs, 3)["raw"]["capture_attempts"], 0)

    def test_index_without_seat_line_falls_back_to_shared(self):
        g, recs = self._records({1: {"ab": 2, "tries": 2, "last": 29000, "names": {"Multi1"}},
                                 2: {"ab": 0, "tries": 0, "last": 29000, "names": {"Multi0"}},
                                 3: {"ab": 0, "tries": 0, "last": 29000, "names": set()}}, passive=True)
        self.assertIn("ENGDROP_SHARED_INDEX", g["notes"])
        self.assertIn("ZERO_ACTIVITY", self._eng(recs, 2)["flags"])  # AI 1's drops are not given to any seat
        self.assertEqual(self._eng(recs, 2)["raw"]["capture_attempts"], 0)

    def test_debug_log_seat_lines_per_segment(self):
        lines = ["AI (2): ENGDROP summary A=0 B=0 aborts=0 scans=0 tries_A=0 tries_B=0 (tick 1)",
                 "AI (1): ENGDROP summary A=0 B=0 aborts=0 scans=0 tries_A=0 tries_B=0 (tick 1)",
                 "AI (1): seat=Multi1 CRAWL-SWITCHES law on, tick 26",
                 "AI (2): seat=Multi0 G-REF-2 flush_pass 9967us at tick 250",
                 "AI (2): ENGDROP summary A=0 B=1 aborts=0 scans=30 tries_A=1 tries_B=2 (tick 751)",
                 "AI (1): ENGDROP summary A=0 B=0 aborts=0 scans=30 tries_A=0 tries_B=0 (tick 751)",
                 "AI (3): ENGDROP summary A=0 B=0 aborts=0 scans=5 (tick 760)",
                 "AI (1): seat=Multi0 between two games: ambiguous, dropped",
                 "AI (1): ENGDROP summary A=0 B=0 aborts=0 scans=0 tries_A=0 tries_B=0 (tick 1)",
                 "AI (1): seat=Multi0 EX-1 BaseCrawl at tick 5",
                 "AI (1): ENGDROP summary A=0 B=0 aborts=0 scans=30 tries_A=0 tries_B=0 (tick 751)"]
        with tempfile.TemporaryDirectory() as tmp:
            (pathlib.Path(tmp) / "debug.log").write_text("\n".join(lines) + "\n", encoding="utf-8")
            segs = bs.read_logs_dir(pathlib.Path(tmp))["engdrop"]
        self.assertEqual(len(segs), 2)
        self.assertEqual((segs[0][1]["names"], segs[0][2]["names"], segs[0][3]["names"]), ({"Multi1"}, {"Multi0"}, set()))
        self.assertEqual((segs[0][2]["ab"], segs[0][2]["tries"], segs[0][2]["scans"]), (1, 3, 30))
        self.assertIsNone(segs[0][3]["tries"])
        self.assertEqual(segs[1][1]["names"], {"Multi0"})


class Regression(unittest.TestCase):
    BASE = {"S": 80.0, "mad": 2.0, "n_games": 5, "subs": {"a": 80.0, "b": 50.0, "c": 70.0, "d": 10.0}}

    def _new(self, s):
        return {"S": s, "subs": {"a": 40.0, "b": 55.0, "c": 70.0, "d": 30.0}}

    def test_thresholds(self):
        self.assertEqual(bs.compare(self._new(65.0), self.BASE)[0], "REGRESSION")
        self.assertEqual(bs.compare(self._new(55.0), self.BASE)[0], "SEVERE")
        self.assertEqual(bs.compare(self._new(75.0), self.BASE)[0], "SAME")
        self.assertEqual(bs.compare(self._new(90.0), self.BASE)[0], "IMPROVED")
        noisy = dict(self.BASE, mad=5.0)  # threshold max(10, 15) = 15
        self.assertEqual(bs.compare(self._new(66.0), noisy)[0], "SAME")
        self.assertEqual(bs.compare(self._new(64.0), noisy)[0], "REGRESSION")

    def test_thin_baseline_and_top_movers(self):
        flag, movers = bs.compare(self._new(10.0), dict(self.BASE, n_games=2))
        self.assertEqual(flag, "BASELINE_THIN")
        self.assertEqual(movers, ["a -40", "d +20", "b +5"])
        self.assertEqual(bs.compare({"S": None, "subs": {}}, self.BASE)[0], "NO_DATA")
        self.assertEqual(bs.compare(self._new(50.0), None)[0], "NO_BASELINE")


class Baseline(unittest.TestCase):
    @staticmethod
    def _cfg(good):
        return {"perf": {}, "modules": {"m": {"metrics": {"a": {"band": [0, good], "w": 1}}}}}

    def test_rescored_from_raw_values_when_the_config_hash_changes(self):
        records = [{"game": f"g{i}", "seat": 1, "team": False, "modules": {"m": {"raw": {"a": v}, "flags": []}}}
                   for i, v in enumerate([0.5, 0.6, 0.7])]
        cfg_a, cfg_b = self._cfg(1), self._cfg(2)
        bs.score_records(records, cfg_a)
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "T.json"
            bs.write_baseline(path, bs.baseline_payload("T", records, bs.aggregate(records), cfg_a, "abc12345"))
            same, note_same = bs.load_baseline(path, cfg_a)
            moved, note_moved = bs.load_baseline(path, cfg_b)
            bs.write_baseline(path, bs.baseline_payload("T", records, bs.aggregate(records), cfg_a, "abc12345"))
            kept = list(pathlib.Path(tmp).glob("T.prev-*.json"))
        self.assertAlmostEqual(same["m"]["S"], 60.0)
        self.assertEqual(same["m"]["n_games"], 3)
        self.assertNotIn("re-scored", note_same)
        self.assertAlmostEqual(moved["m"]["S"], 30.0)
        self.assertIn("re-scored", note_moved)
        self.assertEqual(len(kept), 1)  # the earlier baseline is kept, never overwritten in place

    def test_end_to_end_write_then_compare(self):
        with tempfile.TemporaryDirectory() as tmp:
            logs, bdir = pathlib.Path(tmp) / "Logs", pathlib.Path(tmp) / "baselines"
            logs.mkdir()
            _write_jsonl(logs / "cameo-bot-decision-x.jsonl", _decision_rows())
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(bs.main([tmp, "--baseline", str(bdir), "--write-baseline", "--sha", "deadbeef"]), 0)
            self.assertTrue((bdir / "Test_Map.json").is_file())
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(bs.main([tmp, "--baseline", str(bdir), "--json"]), 0)
        report = json.loads(out.getvalue())["maps"]["Test_Map"]
        self.assertEqual(report["modules"]["unit_builder"]["flag"], "BASELINE_THIN")
        self.assertEqual(report["modules"]["scout"]["flag"], "NO_DATA")

    def test_no_decision_log_games_never_enter_a_baseline(self):
        # F1: even with --include-no-dlog, a written baseline holds only decision-log games, and an old map tag with
        # only matches-only games gets no baseline file.
        with tempfile.TemporaryDirectory() as tmp:
            logs, bdir = pathlib.Path(tmp) / "Logs", pathlib.Path(tmp) / "baselines"
            logs.mkdir()
            _write_jsonl(logs / "cameo-bot-decision-x.jsonl", _decision_rows())
            _write_no_dlog_game(logs)
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(bs.main([tmp, "--baseline", str(bdir), "--write-baseline"]), 0)
                self.assertFalse((bdir / "Other_Map.json").exists())  # default: the old game is not even scored
                self.assertEqual(bs.main([tmp, "--baseline", str(bdir), "--write-baseline", "--include-no-dlog"]), 0)
            self.assertTrue((bdir / "Test_Map.json").is_file())
            self.assertFalse((bdir / "Other_Map.json").exists())
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(bs.main([tmp, "--baseline", str(bdir), "--write-baseline", "--include-no-dlog",
                                          "--map-tag", "Mixed", "--json"]), 0)
            stored = json.loads((bdir / "Mixed.json").read_text(encoding="utf-8"))
            default = io.StringIO()
            with contextlib.redirect_stdout(default):
                self.assertEqual(bs.main([tmp, "--baseline", str(bdir), "--json"]), 0)
        mixed = json.loads(out.getvalue())["maps"]["Mixed"]
        self.assertEqual(mixed["games"], ["g1", "g2"])  # scored with the flag ...
        self.assertEqual({g["game"] for g in stored["games"]}, {"g1"})  # ... but never stored
        self.assertFalse(any("NO_DECISION_LOG" in m["flags"] for g in stored["games"] for m in g["modules"].values()))
        self.assertEqual(stored["modules"]["unit_builder"]["n_games"], 1)
        self.assertEqual(list(json.loads(default.getvalue())["maps"]), ["Test_Map"])


class Config(unittest.TestCase):
    def test_repo_yaml_parses_into_the_fixed_shape(self):
        self.assertEqual(CFG["skip_ticks"], 10)
        self.assertEqual(CFG["perf"]["max_ms_after_t10"]["band"], [5, 2])
        self.assertEqual(CFG["perf"]["us_total_share"]["w"], 0)
        self.assertEqual(CFG["modules"]["engineer"]["floor"], "zero_activity")
        self.assertEqual(CFG["modules"]["unit_builder"]["metrics"]["idle_queue_share_rich"]["band"], [0.3, 0.02])
        for name, module in CFG["modules"].items():
            for metric, mc in (module.get("metrics") or {}).items():
                self.assertEqual(len(mc["band"]), 2, f"{name}.{metric}")


if __name__ == "__main__":
    unittest.main()
