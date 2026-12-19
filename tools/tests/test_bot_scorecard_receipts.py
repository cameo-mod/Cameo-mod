"""Static fixtures for scorecard placement receipt pairing and coverage."""
import csv
import hashlib
import io
import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import bot_scorecard as bs  # noqa: E402


def row(phase, sequence, tick, *, episode=1, **fields):
    entry = {
        "kind": "scorecard_receipt", "receipt_v": 1, "game_uid": "match",
        "started_utc": "2026-12-19T13:00:00Z", "module": "base_builder",
        "channel": "placement", "seat": 2, "issuer": "yard", "episode": episode,
        "generation": 0, "phase": phase, "receipt_seq": sequence, "t": tick,
    }
    entry.update(fields)
    return entry


def admission(sequence=1, episode=1):
    return row("admit", sequence, 20, episode=episode, window_end=40, enabled=True,
               issuer_owned=True, ready=True, legal=True, safe=True)


def seal(sequence):
    return row("seal", sequence, 50, covered_from=10, complete=True)


class ReceiptPairingTests(unittest.TestCase):
    def reduce(self, rows, limit=bs.RECEIPT_OPEN_LIMIT):
        reader = bs.PlacementReceipts(limit)
        for receipt in rows:
            reader.add(receipt, "match", "2026-12-19T13:00:00Z")
        return reader.reports()[2]["yard"]

    def test_mature_placement_same_issuer_and_id(self):
        admit = admission()
        placed = row("terminal", 2, 30, outcome="placed", confirmed_own=True, observation_source="own_world_placement")
        result = self.reduce([admit, dict(admit, seq=101), placed, seal(3),
                              row("terminal", 4, 51, outcome="unserved")])
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (1, 1, "COVERED"))
        self.assertEqual(result["issues"], {"late": 1})

    def test_conflicting_admission_removes_only_that_episode_from_raw_counts(self):
        result = self.reduce([
            admission(), dict(admission(2), window_end=45),
            row("terminal", 3, 30, outcome="placed", confirmed_own=True, observation_source="own_world_placement"),
            admission(4, episode=2), row("terminal", 5, 45, episode=2, outcome="unserved", service_covered=True,
                                         observation_source="owner_service_receipt", observation_tick=44), seal(6),
        ])
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (0, 1, "CENSORED"))
        self.assertEqual(result["issues"], {"conflicting_duplicate": 1})

    def test_conflicting_terminal_replay_censors_the_episode(self):
        placed = row("terminal", 2, 30, outcome="placed", confirmed_own=True, observation_source="own_world_placement")
        result = self.reduce([admission(), placed, dict(placed, confirmed_own=False), seal(3)])
        self.assertEqual(result["issues"], {"conflicting_duplicate": 1})
        self.assertEqual(result["denominator"], 0)

    def test_admission_without_one_eligibility_fact_stays_unknown(self):
        incomplete = admission()
        del incomplete["issuer_owned"]
        result = self.reduce([incomplete, seal(2)])
        self.assertEqual(result["issues"], {"missing_eligibility": 1})
        self.assertEqual((result["denominator"], result["coverage"]), (0, "CENSORED"))

    def test_fog_observation_needs_own_source_and_tick(self):
        observed = row("terminal", 2, 30, outcome="placed", confirmed_own=True, observation_source="own_observation")
        for fields in ({}, {"observation_tick": 31}, {"observation_source": "enemy_truth", "observation_tick": 29}):
            result = self.reduce([admission(), dict(observed, **fields), seal(3)])
            self.assertEqual(result["issues"], {"unknown_outcome": 1})
            self.assertEqual(result["denominator"], 0)
        result = self.reduce([admission(), dict(observed, observation_tick=29), seal(3)])
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (1, 1, "COVERED"))

    def test_post_seal_admission_and_terminal_do_not_change_mature_counts(self):
        result = self.reduce([seal(1), admission(2), row("terminal", 3, 55, outcome="unserved")])
        self.assertEqual(result["issues"], {"late": 2})
        self.assertEqual((result["denominator"], result["coverage"]), (0, "NO_OPPORTUNITY"))

    def test_cap_refuses_new_episode_and_terminal_cannot_pair(self):
        result = self.reduce([
            admission(), admission(2, episode=2),
            row("terminal", 3, 30, episode=2, outcome="placed", confirmed_own=True),
            row("terminal", 4, 45, outcome="unserved", service_covered=True,
                observation_source="owner_service_receipt", observation_tick=45), seal(5),
        ], limit=1)
        self.assertEqual(result["issues"], {"open_cap": 1, "unpaired_terminal": 1})
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (0, 1, "CENSORED"))

    def test_unknown_closure_does_not_discard_another_mature_placement(self):
        result = self.reduce([
            admission(), row("terminal", 2, 30, outcome="placed", confirmed_own=True,
                             observation_source="own_world_placement"),
            admission(3, episode=2), row("terminal", 4, 41, episode=2, outcome="unknown"), seal(5),
        ])
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (1, 1, "COVERED"))
        self.assertEqual(result["issues"], {"unknown_outcome": 1})

    def test_retries_share_an_intent_while_new_queue_episodes_are_distinct(self):
        result = self.reduce([
            admission(), row("accept", 2, 21, attempt=1),
            row("accept", 3, 25, attempt=2),
            row("terminal", 4, 30, outcome="placed", confirmed_own=True,
                observation_source="own_world_placement"),
            admission(5, episode=2),
            row("terminal", 6, 32, episode=2, outcome="placed", confirmed_own=True,
                observation_source="own_world_placement"), seal(7),
        ])
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (2, 2, "COVERED"))
        self.assertEqual(result["issues"], {})

    def test_seat_status_does_not_infer_absence_of_eligible_opportunities(self):
        reader = bs.PlacementReceipts()
        reader.add(row("no_admissions", 1, 50, issuer="@seat"), "match", "2026-12-19T13:00:00Z")
        report = reader.reports()[2]["@seat"]
        self.assertEqual(report["coverage"], "NO_DATA")
        self.assertEqual(report["issues"], {"no_placement_admissions_observed": 1})

    def test_absent_seal_and_wrong_game_are_censored(self):
        result = self.reduce([dict(admission(), started_utc="other match")])
        self.assertEqual(result["issues"], {"game_mismatch": 1, "missing_seal": 1})
        self.assertEqual(result["coverage"], "CENSORED")

    def test_unserved_requires_coverage_and_elapsed_window(self):
        terminal = row("terminal", 2, 39, outcome="unserved", service_covered=True,
                       observation_source="owner_service_receipt", observation_tick=39)
        result = self.reduce([admission(), terminal, seal(3)])
        self.assertEqual(result["issues"], {"unknown_outcome": 1})
        self.assertEqual((result["denominator"], result["coverage"]), (0, "INSUFFICIENT"))

    def test_decision_reader_publishes_raw_receipts_without_affecting_timing(self):
        rows = [
            {"kind": "header", "t": 0, "game_uid": "match", "started_utc": "2026-12-19T13:00:00Z"},
            {"kind": "seat", "t": 0, "index": 2, "non_combatant": False},
            {"kind": "series", "t": 15, "seat": 2, "us": 200},
            admission(), row("terminal", 2, 30, outcome="placed", confirmed_own=True,
                             observation_source="own_world_placement"), seal(3),
            {"kind": "end", "module": "decision_log", "t": 52, "queue_stats": True,
             "refused_lines_total": 0, "queue_dropped": 0, "queue_failed": 0},
            row("terminal", 4, 900, outcome="placed", confirmed_own=True),
        ]
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "decision.jsonl"
            path.write_text("".join(json.dumps(item) + "\n" for item in rows), encoding="utf-8")
            game = bs.read_decision_log(path, 10)
            records = bs.bot_records(game, bs.read_logs_dir(path.parent), bs.load_config(bs.DEFAULT_CONFIG), {})
        self.assertEqual(game["end"], 52)
        result = records[0]["modules"]["base_builder"]["placement_receipts"]["yard"]
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (1, 1, "COVERED"))
        self.assertNotIn("placement_receipts", records[0]["modules"]["unit_builder"])

    def test_missing_decision_log_completion_censors_raw_receipts(self):
        rows = [
            {"kind": "header", "t": 0, "game_uid": "match", "started_utc": "2026-12-19T13:00:00Z"},
            {"kind": "seat", "t": 0, "index": 2, "non_combatant": False},
            admission(), row("terminal", 2, 30, outcome="placed", confirmed_own=True,
                             observation_source="own_world_placement"), seal(3),
        ]
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "decision.jsonl"
            path.write_text("".join(json.dumps(item) + "\n" for item in rows), encoding="utf-8")
            game = bs.read_decision_log(path, 10)
        receipt = game["placement_receipts"][2]["yard"]
        self.assertEqual(receipt["coverage"], "CENSORED")
        self.assertEqual(receipt["issues"], {"decision_log_unproven": 1})

    def test_verifies_consumed_files_and_rejects_unlisted_side_streams(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            logs = root / "logs"
            logs.mkdir()
            decision = logs / "cameo-bot-decision-m.jsonl"
            decision.write_bytes(b"fixture")
            manifest = root / "SHA256SUMS.txt"
            line = f"{hashlib.sha256(b'fixture').hexdigest()}  logs" + chr(92) + decision.name + "\n"
            manifest.write_bytes(line.encode())
            self.assertEqual(bs.verify_receipt_manifest([logs], manifest), hashlib.sha256(line.encode()).hexdigest())
            decision.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "hash mismatch"):
                bs.verify_receipt_manifest([logs], manifest)
            decision.write_bytes(b"fixture")
            decision.unlink()
            with self.assertRaisesRegex(ValueError, "declared scorecard input is missing"):
                bs.verify_receipt_manifest([logs], manifest)
            decision.write_bytes(b"fixture")
            (logs / "debug.log").write_bytes(b"unlisted")
            with self.assertRaisesRegex(ValueError, "absent from frozen manifest"):
                bs.verify_receipt_manifest([logs], manifest)

    def test_csv_rate_is_deterministic_and_unavailable_for_censored_cohorts(self):
        records = [{"game": "m", "seat": 2, "modules": {"base_builder": {"placement_receipts": {
            "yard-b": {"numerator": 1, "denominator": 2, "coverage": "CENSORED", "issues": {"open_cap": 1}},
            "yard-a": {"numerator": 1, "denominator": 2, "coverage": "COVERED", "issues": {}},
        }}}}]
        first, second = io.StringIO(), io.StringIO()
        bs.write_placement_csv(records, "frozen", first)
        bs.write_placement_csv(records, "frozen", second)
        self.assertEqual(first.getvalue(), second.getvalue())
        first.seek(0)
        covered, censored = list(csv.DictReader(first))
        self.assertEqual((covered["issuer"], covered["placement_rate"]), ("yard-a", "0.5"))
        self.assertEqual((censored["issuer"], censored["placement_rate"]), ("yard-b", ""))

    def test_verified_placement_outcome_keeps_unproven_timing_out_of_headline(self):
        module = {"raw": {"max_ms_after_t10": 3.0}, "flags": [], "placement_receipts": {
            "yard": {"numerator": 1, "denominator": 2, "coverage": "COVERED", "issues": {}},
        }}
        record = {"modules": {"base_builder": module}}
        cfg = bs.load_config(bs.DEFAULT_CONFIG)
        bs.verified_placement_outcomes([record], cfg)
        bs.score_records([record], cfg)
        score = record["scores"]["base_builder"]
        self.assertEqual(score["S_out"], 50.0)
        self.assertIsNotNone(score["S_perf"])
        self.assertIsNone(score["S"])
        self.assertEqual(score["out_note"], "PERF_COVERAGE_UNAVAILABLE")

        module["placement_receipts"]["yard"]["coverage"] = "CENSORED"
        bs.verified_placement_outcomes([record], cfg)
        bs.score_records([record], cfg)
        score = record["scores"]["base_builder"]
        self.assertIsNone(score["S_out"])
        self.assertIsNone(score["S"])
        self.assertEqual(score["out_note"], "CENSORED")

    def test_runtime_dependency_spec_and_legacy_config(self):
        dependency = bs.load_config(bs.DEFAULT_CONFIG)["runtime_dependencies"]["bot_decision_log"]
        self.assertEqual(dependency, {"ablation": "bot_decision_log", "dev_launch_arg": "Cameo.BotDecisionLog=True",
                                      "enabled_sink_required": True})
        self.assertEqual(bs.parse_yaml("version: 1\nskip_ticks: 10\n"), {"version": 1, "skip_ticks": 10})
