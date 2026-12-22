"""Synthetic DEV evidence only. No engine, launcher or captured games."""
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

with patch.object(sys, "path", [str(Path(__file__).resolve().parents[1] / "ai"), *sys.path]):
    import score_estimators as scorer


def estimate(tick, value, age=0):
    return dict(kind="decision", module="fog_memory", topic="enemy_estimate", seat=1,
                enemy_seat=2, t=tick, estimate=value, age=age, restart=0,
                seen_now=0, core_stale=0, rows_capped=0)


def match(index, enemy, points):
    fields = "tick,earned,spent,army_value,assets_value,kills_cost,deaths_cost,banked,idle_queues"
    return dict(schema=3, game_uid="g", record_id=f"g|seat_{index}", duration_ticks=1501,
                map_uid="map", player=dict(seat=f"seat_{index}", personality="offline-only"),
                opponents=[dict(seat=f"seat_{enemy}")],
                stats=dict(stats_timeline_fields=fields,
                           stats_timeline=[[t, 0, 0, v, 0, 0, 0, 0, 0] for t, v in points]))


class EstimatorTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.log = [
            dict(kind="header", game_uid="g", map_uid="map", seat_count=3),
            dict(kind="seat", index=0, non_combatant=True),
            dict(kind="seat", index=1, non_combatant=False),
            dict(kind="seat", index=2, non_combatant=False),
            estimate(600, 110, -1), estimate(751, 999), estimate(1500, 180, 400),
            dict(kind="decision", module="fog_memory", topic="estimate_final", t=1501,
                 seat=1, passes=10, published=1, rows_capped=0),
            dict(kind="end", module="decision_log", t=1501, queue_stats=True, queue_dropped=0,
                 queue_failed=0, refused_lines_total=0, refused_batches_total=0),
        ]
        self.matches = [match(2, 3, [(750, 900)]), match(3, 2, [(750, 100), (1500, 200)])]

    def write(self, name, rows):
        data = "".join(json.dumps(r) + "\n" for r in rows).encode("utf-8")
        path = self.root / name
        path.write_bytes(data)
        return path, hashlib.sha256(data).hexdigest().upper()

    def inputs(self):
        log = [dict({"seq": i, "v": 1, "module": "", "t": 1}, **row)
               for i, row in enumerate(self.log, 1)]
        return (*self.write("decisions", log), *self.write("matches", self.matches))

    def result(self):
        return scorer.score(*self.inputs())

    def test_identity_asof_age_and_bias(self):
        self.matches.append(dict(self.matches[1], game_uid="other"))
        result = self.result()
        self.assertEqual(result["status"], "observed")
        self.assertTrue(result["proxy_only"])
        self.assertEqual([r["lag"] for r in result["rows"]], [150, 0])
        self.assertEqual([r["error"] for r in result["rows"]], [10, -20])
        self.assertEqual([r["age_bucket"] for r in result["rows"]], ["never_seen", "151_750"])
        self.assertEqual(result["overall"]["mae_credits"], 15)
        self.assertEqual(result["overall"]["bias_credits"], -5)
        self.assertAlmostEqual(result["overall"]["mean_absolute_relative_error"], 0.1)
        self.assertEqual(len(result["groups"]), 2)
        self.assertNotIn("offline-only", json.dumps(result))
        self.assertEqual(result, self.result())

    def test_zero_reference_is_not_a_relative_hit(self):
        self.matches[1]["stats"]["stats_timeline"][0][3] = 0
        stats = self.result()["overall"]
        self.assertEqual((stats["zero_truth"], stats["relative_n"]), (1, 1))
        self.assertEqual(stats["mae_credits"], 65)
        self.assertAlmostEqual(stats["relative_bias"], -0.1)

    def test_gaps_and_cap(self):
        self.matches[1]["stats"]["stats_timeline"].pop()
        self.log[-2]["rows_capped"] = 2
        result = self.result()
        self.assertEqual(result["coverage"][0]["missing_truth"], 1)
        self.assertEqual(result["capped_changes_by_viewer"], {"seat_2": 2})
        self.assertEqual(result["status"], "partial")

    def test_no_future_or_stale_fallback(self):
        self.log[4:7] = [estimate(751, 100)]
        result = self.result()
        self.assertEqual(result["status"], "no_data")
        self.assertIsNone(result["overall"]["mae_credits"])
        self.assertEqual(result["coverage"][0]["no_previous"], 1)
        self.assertEqual(result["coverage"][0]["stale"], 1)

    def test_missing_stream_boundaries(self):
        for i in (0, 2, -2, -1):
            saved = self.log
            self.log = self.log.copy()
            del self.log[i]
            with self.subTest(i=i), self.assertRaises(ValueError):
                self.result()
            self.log = saved

    def test_loss_invalid_counts_restart_and_seat(self):
        for i, field, value in [(-1, "queue_dropped", 1), (-1, "queue_stats", False),
                                (-1, "refused_batches_total", 1), (-2, "published", 0),
                                (4, "seq", 7), (4, "estimate", True), (4, "restart", 1),
                                (4, "enemy_seat", 0), (4, "age", 601), (5, "t", 600)]:
            saved = self.log[i]
            self.log[i] = dict(saved, **{field: value})
            with self.subTest(field=field), self.assertRaises(ValueError):
                self.result()
            self.log[i] = saved

    def test_conflicting_truth(self):
        original = self.matches[1]
        for changes in (dict(takeover={}), dict(game_uid="other"), dict(record_id="g|seat_2"),
                        dict(opponents=[]), dict(map_uid="other"), dict(duration_ticks=1600),
                        dict(stats=dict(original["stats"], stats_timeline_fields="unknown"))):
            self.matches[1] = dict(original, **changes)
            with self.subTest(fields=list(changes)), self.assertRaises(ValueError):
                self.result()
        self.matches[1] = original
        self.matches.append(original)
        with self.assertRaises(ValueError):
            self.result()

    def test_repeated_or_malformed_samples(self):
        points = self.matches[1]["stats"]["stats_timeline"]
        for invalid in (points[0], [1], [True] * 9, [1501] * 9):
            old = points[1]
            points[1] = invalid
            with self.subTest(point=invalid), self.assertRaises(ValueError):
                self.result()
            points[1] = old

    def test_public_player_stream_preserves_order_and_duplicates(self):
        contract = scorer.INPUT_SCHEMA["players"]
        sample = dict(schema="cameo-player-sample", game_uid="g", record_id="one", seat="seat_2", tick=750)
        event = dict(sample, schema=contract["style_schema"], record_id="two", kind="style_obs",
                     row_version=2, enemy="seat_3")
        rows = [sample, event, event]
        path, digest = self.write("players", rows)
        self.assertEqual(list(scorer.read_pinned_jsonl(path, digest, "players")), rows)
        self.assertEqual(scorer.INPUT_SCHEMA["matches"]["schema"], 3)
        with self.assertRaisesRegex(ValueError, "hash mismatch"):
            list(scorer.read_pinned_jsonl(path, "0" * 64, "players"))

    def test_public_envelope(self):
        for stream, row in (("players", dict(game_uid="g")), ("invalid", {}),
                            ("matches", dict(self.matches[0], schema=2))):
            path, digest = self.write("bad", [row])
            with self.subTest(stream=stream), self.assertRaises(ValueError):
                list(scorer.read_pinned_jsonl(path, digest, stream))

    def test_pin_mismatch(self):
        for i in (1, 3):
            args = list(self.inputs())
            args[i] = "0" * 64
            with self.subTest(i=i), self.assertRaisesRegex(ValueError, "hash mismatch"):
                scorer.score(*args)


if __name__ == "__main__":
    unittest.main()
