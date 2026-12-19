"""Static fixtures for scorecard placement receipt pairing and coverage."""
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
            admission(4, episode=2), row("terminal", 5, 45, episode=2, outcome="unserved", service_covered=True), seal(6),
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
            self.assertEqual(result["issues"], {"uncovered_outcome": 1})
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
            row("terminal", 4, 45, outcome="unserved", service_covered=True), seal(5),
        ], limit=1)
        self.assertEqual(result["issues"], {"open_cap": 1, "unpaired_terminal": 1})
        self.assertEqual((result["numerator"], result["denominator"], result["coverage"]), (0, 1, "CENSORED"))

    def test_absent_seal_and_wrong_game_are_censored(self):
        result = self.reduce([dict(admission(), started_utc="other match")])
        self.assertEqual(result["issues"], {"game_mismatch": 1, "missing_seal": 1})
        self.assertEqual(result["coverage"], "CENSORED")

    def test_unserved_requires_coverage_and_elapsed_window(self):
        terminal = row("terminal", 2, 39, outcome="unserved", service_covered=True)
        result = self.reduce([admission(), terminal, seal(3)])
        self.assertEqual(result["issues"], {"uncovered_outcome": 1})
        self.assertEqual(result["denominator"], 0)

    def test_decision_reader_publishes_raw_receipts_without_affecting_timing(self):
        rows = [
            {"kind": "header", "t": 0, "game_uid": "match", "started_utc": "2026-12-19T13:00:00Z"},
            {"kind": "series", "t": 15, "seat": 2, "us": 200},
            admission(), row("terminal", 2, 30, outcome="placed", confirmed_own=True,
                             observation_source="own_world_placement"), seal(3),
            {"kind": "end", "t": 52}, row("terminal", 4, 900, outcome="placed", confirmed_own=True),
        ]
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "decision.jsonl"
            path.write_text("".join(json.dumps(item) + "\n" for item in rows), encoding="utf-8")
            game = bs.read_decision_log(path, 10)
            records = bs.bot_records(game, bs.read_logs_dir(path.parent), bs.load_config(bs.DEFAULT_CONFIG), {})
        self.assertEqual(game["end"], 52)
        result = records[0]["modules"]["base_builder"]["placement_receipts"]["yard"]
        self.assertEqual((result["numerator"], result["denominator"]), (1, 1))
        self.assertNotIn("placement_receipts", records[0]["modules"]["unit_builder"])

    def test_runtime_dependency_spec_and_legacy_config(self):
        dependency = bs.load_config(bs.DEFAULT_CONFIG)["runtime_dependencies"]["bot_decision_log"]
        self.assertEqual(dependency, {"ablation": "bot_decision_log", "dev_launch_arg": "Cameo.BotDecisionLog=True",
                                      "enabled_sink_required": True})
        self.assertEqual(bs.parse_yaml("version: 1\nskip_ticks: 10\n"), {"version": 1, "skip_ticks": 10})
