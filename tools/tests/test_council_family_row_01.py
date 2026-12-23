"""COUNCIL-FAMILY-ROW-01: join_records reads the read-proof summary row of a knob family (M904-SUMMARY-ROW-01, kind "family").

The unit builder reads one knob per listed unit type. A type that was read with the neutral value and is not in the snapshot has no row of its own;
the family row stands for it. Run: python -I tools/tests/test_council_family_row_01.py
"""
import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import fit_learn_all as fla  # noqa: E402
import learn_council_resp as lcr  # noqa: E402

PREFIX = "ub.roll.fraction."
QUIET, OWN, OTHER = PREFIX + "e1", PREFIX + "mtnk", "crawl.parity_floor_pct"


def records(seat="seat_2"):
    return [{"game_id": "g1", "seq": 5, "seat": seat, "personality": "rush", "own_faction": "f0", "main_target": "f1", "main_target_style": None,
             "enemies": [{"faction": "f1", "weight": 1}],
             "knobs": [{"knob": k, "signal": 0.5, "events": {"up": 1, "down": 0}} for k in (QUIET, OWN, OTHER)]}]


def row(kind, seat="seat_2", phase="end", **fields):
    return dict({"schema": "cameo-learn-read", "version": 1, "kind": kind, "phase": phase, "game_id": "g1", "tick": 9000, "seat": seat}, **fields)


def seat_row(**fields):
    return row("seat", **dict({"read_overflow": 0}, **fields))


def family(seat="seat_2", phase="end", **fields):
    base = {"key": PREFIX + "*", "types": 1475, "passes": 60, "reads": 88500, "in_table_types": 1, "differing_types": 1, "own_rows": 1,
            "own_rows_dropped": 0, "first_tick": 800, "last_tick": 15000}
    return row("family", seat, phase, **dict(base, **fields))


OWN_ROW = row("knob", key=OWN, read=True, value=1041, value_changed=False, clamp_hit=False)


def joined(rows, knob):
    seat, = lcr.join_records(records(), rows)[knob]
    return (seat.read, seat.value, seat.value_changed, seat.clamp_hit)


class CouncilFamilyRow(unittest.TestCase):
    def test_a_type_without_a_row_of_its_own_was_read_with_the_neutral_value(self):
        self.assertEqual(joined([seat_row(), family(), OWN_ROW], QUIET), (True, fla.ONE, False, False))

    def test_the_row_of_its_own_wins_and_the_order_of_the_rows_does_not_matter(self):
        for rows in ([seat_row(), family(), OWN_ROW], [OWN_ROW, family(), seat_row()]):
            self.assertEqual(joined(rows, OWN), (True, 1041, False, False))

    def test_a_knob_outside_the_family_is_still_not_read(self):
        self.assertEqual(joined([seat_row(), family()], OTHER), (False, None, None, None))
        self.assertEqual(lcr.family_read([(PREFIX, family())], PREFIX, 0), (False, None, None, None), "the bare prefix is no type")

    def test_dropped_rows_make_a_missing_type_unknown_not_neutral(self):
        """After OwnRowCap a held or changed type has no row either, so a type without a row may have been played with another value."""
        rows = [seat_row(), family(own_rows=256, own_rows_dropped=3), OWN_ROW]
        self.assertEqual(joined(rows, QUIET), (None, None, None, None))
        self.assertEqual(joined(rows, OWN), (True, 1041, False, False), "a type with its own row stays proven")

    def test_a_full_note_table_makes_a_missing_type_unknown_too(self):
        """The common note table (512 keys) can refuse the own row of a held type; the family has counted it as own, so own_rows_dropped stays 0."""
        for seat in (seat_row(read_overflow=3), seat_row(read_overflow=None), seat_row(read_overflow=False), row("seat")):
            self.assertEqual(joined([seat, family(), OWN_ROW], QUIET), (None, None, None, None), seat)
            self.assertEqual(joined([seat, family(), OWN_ROW], OWN), (True, 1041, False, False), "a type with its own row stays proven")
            self.assertEqual(joined([seat, family()], OTHER), (False, None, None, None), "a knob outside the family keeps the old answer")
        self.assertEqual(joined([OWN_ROW, family()], QUIET), (None, None, None, None), "the seat proven by a knob row only")

    def test_a_damaged_family_row_proves_nothing(self):
        for bad in ({"reads": None}, {"reads": True}, {"own_rows_dropped": None}, {"own_rows_dropped": -1}, {"reads": "88500"}):
            self.assertEqual(joined([seat_row(), family(**bad)], QUIET), (None, None, None, None), bad)
        self.assertEqual(joined([seat_row(), family(reads=0)], QUIET), (False, None, None, None))
        self.assertEqual(joined([seat_row(), family(key=PREFIX)], QUIET), (False, None, None, None), "a key without the star is no family")

    def test_another_seat_another_phase_and_no_seat_proof(self):
        self.assertEqual(joined([seat_row(), family(seat="seat_3")], QUIET), (False, None, None, None))
        self.assertEqual(joined([seat_row(), family(phase="load")], QUIET), (False, None, None, None))
        self.assertEqual(joined([family()], QUIET), (None, None, None, None), "the family row alone is no proof of the seat, as before")

    def test_a_neutral_type_makes_a_row_for_the_slope_with_no_value_mismatch(self):
        """The recorded value equals what the fitter resolves for a knob the table does not hold."""
        seat, = lcr.join_records(records(), [seat_row(), family()])[QUIET]
        self.assertEqual(lcr.fitter_value(fla.Table(), QUIET, seat), seat.value)


if __name__ == "__main__":
    unittest.main(verbosity=2)
