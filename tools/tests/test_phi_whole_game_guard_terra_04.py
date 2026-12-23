"""Whole-game phi agreement: council evidence held, A unchanged. Static fixture."""
import unittest

from test_learn_council_r import CONTRACT2, CONTEXTS, KNOB, mk_seat
import fit_learn_all as fla
import learn_council_resp as lcr
import learn_council_r as lr
import learn_council_bc as bc


class WholeGamePhiGuardTests(unittest.TestCase):
    def test_conflict_holds_all_council_arms_but_a_steps_once(self):
        for kind in ("raw", "mask", "missing"):
            with self.subTest(kind=kind):
                cstate = lcr.CouncilState(CONTRACT2)
                rstate = lr.RState.for_council(cstate)
                bstate = bc.BCState.for_council(cstate)
                a = mk_seat(CONTEXTS[0], 300, (4000, 0), seat_id="one", value=1000)
                b = mk_seat(CONTEXTS[1], 300, (4000, 0), seat_id="two", value=1000)
                if kind == "raw":
                    b.map_features[0]["value"] = 5000  # same clamped phi, different raw
                elif kind == "mask":
                    b.map_features[1] = {"present": False, "value": -1}
                else:
                    b.map_features = None
                self.assertIsNone(lcr.agreed_game_phi([a, b], cstate))
                table, expected = fla.Table(), fla.Table()
                # Disagreement keeps A and the response instrument's Z totals aligned.
                before_bc = bc.bc_state_to_text(bstate)
                fla.apply_game(expected, "g1", KNOB, [a, b])
                bc.apply_game_bc(bstate, cstate, table, "g1", KNOB, [a, b], seq=1,
                    step=lambda: lr.apply_game_r(rstate, cstate, table, "g1", KNOB, [a, b], seq=1, kappa_used=1000))
                self.assertEqual(fla.write_text(table), fla.write_text(expected))
                ks = cstate.knob(KNOB)
                self.assertEqual(ks.points, 0)
                self.assertEqual(ks.seat_rows, 0)
                self.assertEqual(ks.table(fla.ANY).games, 1)
                self.assertTrue(ks.table(fla.ANY).all)
                self.assertTrue(ks.table(fla.ANY).own)
                self.assertEqual(bc.bc_state_to_text(bstate), before_bc)
                entry = rstate.entry(KNOB, "any")
                self.assertEqual(entry.counters["evidence_games"], 0)
                self.assertEqual(entry.counters["steps"], 0)
                self.assertEqual(entry.maps, set())
                self.assertGreater(entry.counters["hold_no_phi"], 0)

    def test_matching_measurements_survive_seat_reordering(self):
        state = lcr.CouncilState(CONTRACT2)
        a = mk_seat(CONTEXTS[0], 300, (1000, 0), seat_id="one")
        b = mk_seat(CONTEXTS[1], 300, (1000, 0), seat_id="two")
        self.assertEqual(lcr.agreed_game_phi([a, b], state), (1000, 0))
        self.assertEqual(lcr.agreed_game_phi([b, a], state), (1000, 0))


if __name__ == "__main__":
    unittest.main()
