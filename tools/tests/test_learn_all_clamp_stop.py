"""LEARN-CLAMP-STOP-01: the fitter does not step a value further in a direction its knob's own clamp already holds."""
import contextlib
import io
import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "ai"))
import fit_learn_all as f  # noqa: E402

KNOB = "crawl.parity_floor_pct"


def record(seat, signal):
    return {"game_id": "g1", "seq": 1, "seat": seat, "personality": "rush", "own_faction": "gdi", "main_target": "nod",
            "enemies": [{"faction": "nod", "weight": 1}], "knobs": [{"knob": KNOB, "signal": signal}]}


def row(seat, resolved, low=20, high=150, **changes):
    values = {"phase": "end", "kind": "knob", "resolved_by_seam": True, "game_id": "g1", "seat": seat, "key": KNOB,
              "resolved": resolved, "min": low, "max": high}
    values.update(changes)
    return values


def signals(records):
    return [r["knobs"][0]["signal"] for r in records]


class ClampStopTest(unittest.TestCase):
    def test_only_the_held_direction_is_dropped(self):
        records = [record("seat_1", 1), record("seat_2", -1), record("seat_3", 1), record("seat_4", -1), record("seat_5", 1)]
        rows = [row("seat_1", 150), row("seat_2", 150), row("seat_3", 20), row("seat_4", 20), row("seat_5", 149)]
        out, held = f.clamp_hold(records, rows)
        self.assertEqual(signals(out), [None, -1, 1, None, 1])
        self.assertEqual(held, [("seat_1", KNOB), ("seat_4", KNOB)])
        self.assertEqual(signals(records), [1, -1, 1, -1, 1], "the input records are not changed")

    def test_without_a_usable_row_nothing_is_held(self):
        records = [record("seat_1", 1)]
        for rows in ([], [row("seat_1", 150, resolved_by_seam=False)], [row("seat_1", 150, phase="load")], [row("seat_1", 5, low=5, high=5)],
                     [row("seat_2", 150)], [row("seat_1", None)]):
            self.assertEqual(f.clamp_hold(records, rows)[1], [], rows)

    def test_a_held_signal_leaves_the_stored_value_alone(self):
        table = f.Table()
        f.apply_records(table, "g1", f.clamp_hold([record("seat_1", 1)], [row("seat_1", 150)])[0])
        self.assertEqual(f.stored_values(table), f.stored_values(f.Table()))
        f.apply_records(table, "g1", f.clamp_hold([record("seat_1", -1)], [row("seat_1", 150)])[0])
        self.assertLess(f.stored_values(table)[("any", KNOB, "Global")], f.ONE)

    def test_a_seat_without_a_knobs_key_counts_as_no_knobs(self):
        bare = record("seat_1", 1)
        del bare["knobs"]
        out, held = f.clamp_hold([bare], [row("seat_1", 150)])
        self.assertEqual(held, [])
        f.apply_records(f.Table(), "g1", out)

    def test_an_unreadable_proof_holds_nothing_and_says_so(self):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "proof.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("not json\n")
            with contextlib.redirect_stderr(io.StringIO()) as err:
                self.assertEqual(f.clamp_rows(path), [])
            self.assertIn("no signal is held", err.getvalue())
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(json.dumps(row("seat_1", 150)) + "\n")
            self.assertEqual(f.clamp_rows(path), [row("seat_1", 150)])
            self.assertEqual(f.clamp_rows(None), [])


if __name__ == "__main__":
    unittest.main()
