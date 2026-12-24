"""Tests for the paired DEV duel evidence check."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "balance"))
from paired_duels import check_series, verdict


def pair(seed):
    setup = dict(rules_hash="test", cameo_commit="rev", bot="hard", time_limit=1, map="winter")
    games = []
    for i in range(2):
        records = []
        for side, faction in enumerate(("scrin", "td_gdi")):
            player = dict(faction=faction, bot_type="hard", handicap=0, team=0,
                          home=("1,1", "9,9")[side ^ i], outcome=("won", "lost")[side ^ i])
            records.append(dict(game_uid=f"{seed}-{i}", map_uid=f"variant-{i}", duration_ticks=3000,
                                timestep=1, player=player, stats=dict(resources_spent=100)))
        games.append((seed, dict(status="ok", exit_code=0, crash_logs={}, records=records)))
    return setup, games


class PairedDuelsTest(unittest.TestCase):
    def test_thresholds(self):
        _, games = check_series(pair(i) for i in range(15))
        self.assertEqual(verdict(games), "inside")
        self.assertEqual(verdict(games[:-2]), "incomplete")
        for wins, expected in [(11, "outside"), (12, "inside"), (18, "inside"), (19, "outside")]:
            self.assertEqual(verdict([("m", "h", "won")] * wins + [("m", "h", "lost")] * (30 - wins)), expected)

    def test_inconclusive_game(self):
        setup, games = pair(15)
        games[0][1]["records"][0]["player"]["outcome"] = "lost"
        _, results = check_series([pair(i) for i in range(15)] + [(setup, games)])
        self.assertEqual(verdict(results), "incomplete")

    def test_mixed_or_duplicate_evidence(self):
        with self.assertRaisesRegex(ValueError, "Repeated seed"):
            check_series([pair(1), pair(1)])
        for field in ("rules_hash", "cameo_commit", "time_limit"):
            setup, games = pair(2)
            setup[field] = "other"
            with self.assertRaisesRegex(ValueError, "Mixed"):
                check_series([pair(1), (setup, games)])
        for key, value in [("map_uid", "different"), ("game_uid", "1-0")]:
            setup, games = pair(2)
            for r in games[0][1]["records"]:
                r[key] = value
            with self.assertRaises(ValueError):
                check_series([pair(1), (setup, games)])

    def test_invalid_pair(self):
        setup, games = pair(1)
        with self.assertRaisesRegex(ValueError, "Different server seeds"):
            check_series([(setup, [games[0], (2, games[1][1])])])
        records = games[1][1]["records"]
        records[0]["stats"]["resources_spent"] = 0
        with self.assertRaisesRegex(ValueError, "Inactive"):
            check_series([(setup, games)])
        records[0]["stats"]["resources_spent"] = 100
        for i, r in enumerate(records):
            r["player"]["home"] = str(i)
        with self.assertRaisesRegex(ValueError, "swapped"):
            check_series([(setup, games)])


if __name__ == "__main__":
    unittest.main()
