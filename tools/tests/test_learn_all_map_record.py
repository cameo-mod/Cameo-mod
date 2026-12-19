"""MAPFEAT-LOG-01 (plan L3b step 3): the fitter reads only the keys it knows. A record with map_features,
feature_contract and events is accepted and gives the same snapshot as the same record without them."""
import copy
import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import fit_learn_all as f  # noqa: E402

MAP_FIELDS = 57  # ContextFeatureVector Map schema, contract version 1 (IBotMapFeatures.cs)
KNOB = "army.engage_line_permille"


def seat_record(seat_id, personality, own, enemy, main, style, signal):
    return {
        "game_id": "g_map_1",
        "seq": 1,
        "seat": seat_id,
        "personality": personality,
        "own_faction": own,
        "enemies": [{"faction": enemy, "weight": 1}],
        "main_target": main,
        "main_target_style": style,
        "knobs": [{"knob": KNOB, "signal": signal}],
    }


def game(with_map, with_events=True):
    rows = [
        ("s0", "ours", "f1", "f2", "f2", "rush", 0.5),
        ("s1", "theirs", "f2", "f1", "f1", "turtle", -0.25),
    ]
    records = []
    for row in rows:
        rec = seat_record(*row)
        if with_events:
            rec["knobs"][0]["events"] = {"up": 2, "down": 1}
        if with_map:
            rec["map_features"] = [{"value": i * 10, "present": i % 3 != 0} for i in range(MAP_FIELDS)]
            rec["feature_contract"] = {"version": 1, "sha256": "ab" * 32}
        records.append(rec)
    return records


def snapshot(records):
    game_id, seq, error = f.check_records(records)
    if error is not None:
        raise AssertionError(error)
    table = f.Table()
    f.apply_records(table, game_id, records)
    return f.write_text(table)


class MapRecordFitterTests(unittest.TestCase):
    def test_a_record_without_map_keys_is_still_accepted(self):
        records = game(with_map=False, with_events=False)
        game_id, seq, error = f.check_records(records)
        self.assertIsNone(error)
        self.assertEqual((game_id, seq), ("g_map_1", 1))
        self.assertIn("Version: 1", snapshot(records))

    def test_map_keys_and_events_do_not_change_the_snapshot(self):
        self.assertEqual(snapshot(game(with_map=True)), snapshot(game(with_map=False, with_events=False)))

    def test_the_feature_contract_content_is_not_read(self):
        records = game(with_map=True)
        changed = copy.deepcopy(records)
        for rec in changed:
            rec["feature_contract"] = {"version": 9, "sha256": "00" * 32}
            rec["map_features"] = "not a list"
        self.assertEqual(snapshot(records), snapshot(changed))

    def test_events_alone_do_not_change_the_snapshot(self):
        self.assertEqual(snapshot(game(with_map=False, with_events=True)),
                         snapshot(game(with_map=False, with_events=False)))


if __name__ == "__main__":
    unittest.main()
