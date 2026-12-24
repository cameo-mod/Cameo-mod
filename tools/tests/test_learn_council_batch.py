import hashlib
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ai"))

import fit_learn_all as fitter
import learn_council_resp as council


KNOB = "army.engage_line_permille"


def seats_from(played, factions):
    seats = []
    for own, enemy in (factions, factions[::-1]):
        seat = council.CouncilSeat("rush", own, [(enemy, 1)], enemy, None, 1,
                                   events=1, read=True, value_changed=False, clamp_hit=False)
        seat.value = council.fitter_value(played, KNOB, seat)
        seats.append(seat)
    return seats


class CouncilBatchTest(unittest.TestCase):
    def test_batch_keeps_played_value_and_z_across_reload_without_changing_a(self):
        table = fitter.Table()
        state = council.CouncilState()
        first_factions = ("alpha", "beta")
        second_factions = ("delta", "gamma")
        council.apply_game_council(state, table, "warm", KNOB, seats_from(table, first_factions), seq=1)
        table.games["warm"] = table.last_seq = 1  # main() records the sequence per game; the strict parser wants it
        origin = fitter.write_text(table)
        raw_hash = hashlib.sha256(origin.replace("\n", "\r\n").encode("utf-8")).hexdigest()
        played = fitter.parse_text_strict(origin)
        serial = fitter.parse_text_strict(origin)
        first = seats_from(played, first_factions)
        second = seats_from(played, second_factions)

        state.before_game(("round", 1, 3, raw_hash), 1770000007, origin, raw_hash)
        totals = state.knob(KNOB).tables["rush"]
        earlier_all = dict(totals.all)
        self.assertTrue(council.apply_game_council(state, table, "first", KNOB, first, seq=1770000007))
        state.after_game()
        self.assertEqual(totals.all, earlier_all)
        self.assertEqual(totals.games, 1)
        self.assertEqual(totals.pending.games, 1)
        self.assertNotEqual(council.fitter_value(table, KNOB, second[0]), second[0].value)

        stored = council.state_to_text(state)
        state = council.state_from_text(stored)
        self.assertEqual(council.state_to_text(state), stored)
        wrong_hash = "f" * 64
        with self.assertRaises(council.StateRefused):
            state.before_game(("round", 3, 3, wrong_hash), 1770000021, None, None)
        state.before_game(("round", 3, 3, raw_hash), 1770000021, None, None)
        self.assertEqual(state.batch.first_seq, 1770000007)
        trace = []
        self.assertTrue(council.apply_game_council(state, table, "second", KNOB, second, seq=1770000021, trace=trace))
        self.assertTrue(any(row[0] == "row" for row in trace))
        totals = state.knob(KNOB).tables["rush"]
        self.assertEqual(totals.pending.games, 2)
        self.assertEqual(totals.all, earlier_all)
        state.after_game()
        self.assertIsNone(state.batch)
        self.assertIsNone(totals.pending)
        self.assertEqual(totals.games, 3)
        self.assertNotEqual(totals.all, earlier_all)
        self.assertTrue(all(t.v_mismatch == 0 for t in state.knob(KNOB).tables.values()))

        fitter.apply_game(serial, "first", KNOB, first)
        fitter.apply_game(serial, "second", KNOB, second)
        self.assertEqual(fitter.write_text(table), fitter.write_text(serial))

    def test_skipped_slots_and_size_one(self):
        table = fitter.Table()
        origin = fitter.write_text(table)
        raw_hash = hashlib.sha256(origin.encode("utf-8")).hexdigest()
        state = council.CouncilState()
        state.before_game(("round", 2, 4, raw_hash), 1770000007, origin, raw_hash)
        council.apply_game_council(state, table, "second", KNOB, seats_from(table, ("alpha", "beta")), seq=1770000007)
        state.after_game()
        tables = state.knob(KNOB).tables

        with self.assertRaises(council.StateRefused):
            state.before_game(("round", 2, 4, raw_hash), 1770000013, None, None)

        state.before_game(("single", 1, 1, raw_hash), 1770000013, None, None)
        self.assertIsNone(state.batch)
        self.assertTrue(all(t.games == 1 and t.pending is None for t in tables.values()))

    def test_refuses_to_guess_origin_and_to_read_previous_format(self):
        state = council.CouncilState()
        origin = fitter.write_text(fitter.Table())
        with self.assertRaises(council.StateRefused):
            state.before_game(("round", 2, 4, "0" * 64), 1770000013, origin, "1" * 64)
        self.assertIsNone(state.batch)
        previous = council.state_to_text(state).replace('"version": 4', '"version": 3')
        with self.assertRaises(council.StateRefused):
            council.state_from_text(previous)


if __name__ == "__main__":
    unittest.main()
