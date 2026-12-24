import importlib.util
import json
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("human_role_shadow", Path(__file__).resolve().parents[1] / "ai/human_role_shadow.py")
shadow = importlib.util.module_from_spec(spec)
spec.loader.exec_module(shadow)


def match_row(roles, arsenal, bot_type=None):
    return {
        "schema": 3,
        "game_uid": "game-1",
        "map_uid": "private-map-id",
        "map_title": "Private Map Title",
        "player": {"seat": "seat_1", "name": "Private Player Name", "bot_type": bot_type,
                   "faction": "gdi", "outcome": "won"},
        "opponents": [{"seat": "seat_2", "faction": "nod", "home": "1,2"}],
        "arsenal": arsenal,
        "arsenal_roles": roles,
    }


class HumanRoleShadowTests(unittest.TestCase):
    def test_role_signals_use_the_seat_average_and_existing_bounds(self):
        row = match_row(
            {"fast": {"role": "frontline", "cost": 1000, "armed": True},
             "weak": {"role": "support", "cost": 1000, "armed": True}},
            [{"type": "fast", "created": 4, "killed_value": 8000},
             {"type": "weak", "created": 4, "killed_value": 0}],
        )
        records, skipped = shadow.records_for_game([json.dumps(row)], "game-1")
        self.assertEqual(skipped, 0)
        self.assertEqual(records[0]["roles"]["frontline"]["signal"], 1.0)
        self.assertEqual(records[0]["roles"]["support"]["signal"], -1.0)

    def test_either_existing_evidence_floor_leaves_signal_null(self):
        row = match_row(
            {"low_credit": {"role": "frontline", "cost": 999, "armed": True},
             "low_count": {"role": "support", "cost": 2000, "armed": True}},
            [{"type": "low_credit", "created": 4, "killed_value": 5000},
             {"type": "low_count", "created": 2, "killed_value": 2000}],
        )
        records, _ = shadow.records_for_game([json.dumps(row)], "game-1")
        self.assertIsNone(records[0]["roles"]["frontline"]["signal"])
        self.assertIsNone(records[0]["roles"]["support"]["signal"])

    def test_unarmed_and_roleless_types_are_unscored(self):
        row = match_row(
            {"worker": {"role": "worker", "cost": 100, "armed": False},
             "blank": {"role": "", "cost": 100, "armed": True}},
            [{"type": "worker", "created": 3, "killed_value": 1000},
             {"type": "blank", "created": 2, "killed_value": 0}],
        )
        records, _ = shadow.records_for_game([json.dumps(row)], "game-1")
        self.assertEqual(records[0]["roles"], {})
        self.assertEqual(records[0]["unscored"], {"types": 2, "created": 5})

    def test_missing_role_map_is_skipped_and_counted(self):
        row = match_row({}, [])
        del row["arsenal_roles"]
        records, skipped = shadow.records_for_game([json.dumps(row)], "game-1")
        self.assertEqual(records, [])
        self.assertEqual(skipped, 1)

    def test_output_does_not_copy_player_or_map_identity(self):
        row = match_row({"tank": {"role": "frontline", "cost": 1000, "armed": True}},
                        [{"type": "tank", "created": 4, "killed_value": 4000}])
        records, _ = shadow.records_for_game([json.dumps(row)], "game-1")
        text = json.dumps(records[0])
        self.assertIn("game_uid", text)
        self.assertNotIn("Private Player Name", text)
        self.assertNotIn("private-map-id", text)
        self.assertNotIn("Private Map Title", text)

    def test_report_contains_only_faction_and_role_summaries(self):
        rows = [
            {"human": True, "own_faction": "gdi", "name": "Private A",
             "roles": {"frontline": {"signal": 0.5}}},
            {"human": True, "own_faction": "gdi", "name": "Private B",
             "roles": {"frontline": {"signal": -0.5}}},
            {"human": False, "own_faction": "gdi", "roles": {"frontline": {"signal": 0.25}}},
        ]
        report = shadow.summarize(rows)
        text = json.dumps(report)
        self.assertEqual(report[0]["human_same_sign_share"], 0.5)
        self.assertEqual(report[0]["human_signal_spread"], 1.0)
        self.assertNotIn("Private A", text)
        self.assertNotIn("Private B", text)

    def test_fit_does_not_consume_shadow_output(self):
        repository = Path(__file__).resolve().parents[2]
        fit = (repository / "tools/ai/fit_learn_all.py").read_text(encoding="utf-8")
        self.assertNotIn("human_role_shadow", fit)
        self.assertNotIn("arsenal_roles", fit)


if __name__ == "__main__":
    unittest.main()
