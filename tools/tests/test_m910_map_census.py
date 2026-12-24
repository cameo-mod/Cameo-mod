"""FIFTH-SCOPE-SHADOW-01 (a): tools/ai/m910_map_census.py. Fixture rows only; no game file is read.
Run: python -I -B tools/tests/test_m910_map_census.py
"""
import contextlib
import io
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import m910_map_census as c  # noqa: E402

SHA = "ab" * 32
WIDTH = 4


def seat(game_id, values, version=2, sha=SHA):
    """values: one int (present) or None (missing) per field."""
    features = [{"value": -1 if v is None else v, "present": v is not None} for v in values]
    return {"game_id": game_id, "seat": "s0", "map_features": features, "feature_contract": {"version": version, "sha256": sha}}


def by_index(fields):
    return {row["index"]: row for row in fields}


class MapCensusTests(unittest.TestCase):
    def test_seats_that_agree_make_a_game_level_field(self):
        records = [seat("g1", [10, 0, None, 7]), seat("g1", [10, 0, None, 7]), seat("g2", [30, 0, None, 9]), seat("g2", [30, 0, None, 9])]
        summary, fields = c.census(records)
        self.assertEqual((summary["rows"], summary["games"], summary["fields"]), (4, 2, WIDTH))
        f = by_index(fields)
        self.assertEqual((f[0]["agree_games"], f[0]["present_games"], f[0]["distinct"], f[0]["game_level"]), (2, 2, 2, 1))
        self.assertEqual((f[0]["min"], f[0]["max"], f[0]["spread"]), (10, 30, 1))

    def test_one_different_seat_value_is_not_game_level(self):
        records = [seat("g1", [10, 0, None, 7]), seat("g1", [10, 0, None, 8]), seat("g2", [30, 0, None, 9])]
        f = by_index(c.census(records)[1])
        self.assertEqual((f[3]["agree_games"], f[3]["game_level"], f[3]["distinct"]), (1, 0, 1))
        self.assertEqual(f[0]["game_level"], 1)

    def test_missing_is_not_zero(self):
        # One seat measured zero, the other has no value: the game does not agree on the field.
        f = by_index(c.census([seat("g1", [0, 0, 0, 0]), seat("g1", [None, 0, 0, 0])])[1])
        self.assertEqual((f[0]["agree_games"], f[0]["game_level"]), (0, 0))
        # A field missing for every seat agrees and holds no value; its stored -1 is never read as a number.
        f = by_index(c.census([seat("g1", [1, 0, None, 7]), seat("g1", [1, 0, None, 7])])[1])
        self.assertEqual((f[2]["agree_games"], f[2]["present_games"], f[2]["distinct"], f[2]["min"], f[2]["spread"]), (1, 0, 0, "", 0))
        # A measured zero is a value.
        self.assertEqual((f[1]["present_games"], f[1]["distinct"], f[1]["min"]), (1, 1, 0))

    def test_quantiles_count_each_distinct_value_once(self):
        records = [seat("g%d" % i, [5, 0, 0, 0]) for i in range(20)] + [seat("h%d" % v, [v, 0, 0, 0]) for v in (1, 2, 3, 4, 6, 7, 8, 9, 10)]
        f = by_index(c.census(records)[1])
        self.assertEqual((f[0]["distinct"], f[0]["q10"], f[0]["q50"], f[0]["q90"]), (10, 1, 5, 9))
        self.assertEqual(f[1]["spread"], 0)

    def test_rows_without_a_usable_vector_are_counted_not_read(self):
        bare = {"game_id": "g1", "seat": "s1"}
        broken = seat("g1", [1, 2, 3, 4])
        broken["map_features"][1] = {"value": "x", "present": True}
        short = seat("g1", [1, 2, 3])
        summary, fields = c.census([seat("g1", [1, 2, 3, 4]), bare, broken, short])
        self.assertEqual((summary["rows"], summary["rows_without_map"], summary["rows_bad_length"], summary["games"]), (4, 2, 1, 1))
        self.assertEqual(len(fields), WIDTH)

    def test_two_contracts_are_refused(self):
        with self.assertRaises(c.CensusError) as caught:
            c.census([seat("g1", [1, 2, 3, 4]), seat("g2", [1, 2, 3, 4], version=1)])
        self.assertEqual(caught.exception.code, c.EXIT_MIXED)

    def test_the_report_names_no_game(self):
        summary, fields = c.census([seat("secret_game_uid", [1, 2, 3, 4])])
        text = c.report(summary, fields)
        self.assertNotIn("secret_game_uid", text)
        lines = text.splitlines()
        self.assertTrue(lines[0].startswith("# m910_map_census rows=1 "))
        self.assertEqual(lines[1].split("\t"), list(c.COLUMNS))
        self.assertEqual(len(lines), 2 + WIDTH)
        self.assertEqual(lines[2].split("\t")[:2], ["0", "field_0"])  # four fields are not the 57-field schema, so no schema name is used

    def test_the_schema_names_label_a_full_vector(self):
        names = c.SCHEMAS.get("map_features", ())
        self.assertEqual(len(names), 57)
        fields = c.census([seat("g1", list(range(57)))])[1]
        self.assertEqual([row["name"] for row in fields], list(names))

    def test_main_reads_files_and_refuses_bad_lines(self):
        with tempfile.TemporaryDirectory() as folder:
            good = os.path.join(folder, "good.jsonl")
            with open(good, "w", encoding="utf-8", newline="\n") as handle:
                handle.write(json.dumps(seat("g1", [1, 2, 3, 4])) + "\n\n" + json.dumps(seat("g1", [1, 2, 3, 4])) + "\n")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(c.main([good]), c.EXIT_OK)
            self.assertIn("games=1", out.getvalue())

            bad = os.path.join(folder, "bad.jsonl")
            with open(bad, "w", encoding="utf-8", newline="\n") as handle:
                handle.write("[1, 2]\n")
            err = io.StringIO()
            with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(c.main([bad]), c.EXIT_INPUT)
                self.assertEqual(c.main([os.path.join(folder, "absent.jsonl")]), c.EXIT_INPUT)
            self.assertNotIn(folder, err.getvalue())


if __name__ == "__main__":
    unittest.main()
