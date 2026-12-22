"""Static successor fixtures for cross-configuration SC-1 baseline handling."""
import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import bot_scorecard as bs  # noqa: E402


def config(good):
    metrics = {"a": {"band": [0, good], "w": 1}}
    return {"perf": {}, "modules": {"base_builder": {"metrics": metrics}, "other": {"metrics": metrics}},
            "receipt_outcomes": {"base_builder": {"placement_band": [0, good]}}}


class PlacementBaselineTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.path = pathlib.Path(tmp.name) / "baseline.json"
        self.original = config(1)
        self.changed = config(0.5)

    def save(self, coverage="COVERED", denominator=2, verified=True):
        receipt = {"coverage": coverage, "numerator": int(denominator > 0), "denominator": denominator}
        builder = {"raw": {"a": 0.5}, "placement_receipts": {"yard": receipt}}
        records = [{"game": "g", "seat": 1, "team": False,
                    "modules": {"base_builder": builder, "other": {"raw": {"a": 0.5}}}}]
        if verified:
            bs.verified_placement_outcomes(records, self.original)
        bs.score_records(records, self.original)
        payload = bs.baseline_payload("T", records, bs.aggregate(records), self.original, "fixture")
        self.path.write_text(json.dumps(payload), encoding="utf-8")

    def test_equal_config_keeps_verified_outcome(self):
        self.save()
        stored, note = bs.load_baseline(self.path, self.original)
        self.assertEqual(stored["base_builder"]["S_out"], 50)
        self.assertIsNone(stored["base_builder"]["S"])
        self.assertNotIn("withheld", note)

    def test_changed_band_withholds_only_placement(self):
        self.save()
        before = self.path.read_bytes()
        moved, note = bs.load_baseline(self.path, self.changed)
        builder = moved["base_builder"]
        self.assertIsNone(builder["S_out"])
        self.assertIsNone(builder["S"])
        self.assertNotIn("placement_rate", builder["subs"])
        self.assertEqual(builder["notes"]["PLACEMENT_REVERIFY_REQUIRED"], 1)
        self.assertIn("placement withheld", note)
        self.assertEqual(moved["other"]["S_out"], 100)
        self.assertEqual(self.path.read_bytes(), before)

    def test_receipts_without_verified_score_cannot_restore_an_ordinary_headline(self):
        self.save(verified=False)
        moved, _ = bs.load_baseline(self.path, self.changed)
        self.assertIsNone(moved["base_builder"]["S"])
        self.assertIsNone(moved["base_builder"]["S_out"])

    def test_censored_and_empty_remain_unavailable(self):
        for coverage, denominator in (("CENSORED", 2), ("NO_OPPORTUNITY", 0)):
            with self.subTest(coverage=coverage):
                self.save(coverage, denominator)
                moved, _ = bs.load_baseline(self.path, self.changed)
                self.assertIsNone(moved["base_builder"]["S_out"])
                self.assertIsNone(moved["base_builder"]["S"])

    def test_independent_rederivation_uses_new_band(self):
        self.save()
        # Simulate the separately verified path on synthetic raw scopes.
        games = json.loads(self.path.read_text(encoding="utf-8"))["games"]
        bs.verified_placement_outcomes(games, self.changed)
        bs.score_records(games, self.changed)
        result = bs.aggregate(games)["base_builder"]
        self.assertEqual(result["S_out"], 100)
        self.assertIsNone(result["S"])


if __name__ == "__main__":
    unittest.main()
