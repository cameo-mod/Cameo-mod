"""M9.10 shadow acceptance: synthetic inputs, no frozen production contract.

These tests exercise existing offline R only. They neither wire nor authorize a
runtime fifth-scope reader. Run only on a separately authorized slot.
"""
import unittest

from test_learn_council_r import CONTRACT1, CONTRACT2, CONTEXTS, KNOB, Run, mk_seat
import fit_learn_all as fla
import learn_council_resp as lcr
import learn_council_r as lr


class FifthScopeShadowAcceptance(unittest.TestCase):
    def test_game_level_vector_is_seat_order_independent(self):
        state = lcr.CouncilState(CONTRACT2)
        a = mk_seat(CONTEXTS[0], 300, (1000, -500), seat_id="one")
        b = mk_seat(CONTEXTS[1], 300, (1000, -500), seat_id="two")
        self.assertEqual(lr.game_phi([a, b], state), (1000, -500))
        self.assertEqual(lr.game_phi([b, a], state), (1000, -500))

    def test_disagreeing_or_missing_vectors_hold_r(self):
        run = Run(1, CONTRACT2)
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        self.assertTrue(run.w())
        primed_steps = run.total("steps")
        first = mk_seat(CONTEXTS[0], 300, (1000, 0), seat_id="one")
        second = mk_seat(CONTEXTS[1], 300, (0, 1000), seat_id="two")
        self.assertIsNone(lr.game_phi([first, second], run.cstate))
        before = run.mapw_state()
        run.game([first, second], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertGreater(run.total("hold_no_phi"), 0)
        run.game([mk_seat(CONTEXTS[0], 300, None)], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertEqual(run.total("steps"), primed_steps)
        self.assertEqual(lr.a5_value(1375, 1000, 4), 1375)

    def test_foreign_weighted_contract_is_held_without_erasure(self):
        run = Run(2, CONTRACT1)
        run.game([mk_seat(CONTEXTS[0], 300, (1000,))], 1000)
        self.assertTrue(run.table.has_mapw())
        run.table.feature_contract = "0123456789abcdef"
        before = run.mapw_state()
        run.game([mk_seat(CONTEXTS[0], 300, (1000,))], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertGreater(run.total("hold_contract"), 0)

    def test_synthetic_single_step_is_bounded_and_replay_is_idempotent(self):
        run = Run(3, CONTRACT1)
        seat = mk_seat(CONTEXTS[0], 1000, (1000,))
        lr.apply_game_r(run.rstate, run.cstate, run.table, "game-one", KNOB,
                        [seat], seq=1, kappa_used=1000)
        first = run.w().get("f1", 0)
        self.assertGreater(first, 0)
        # At |phi|=1000 and default EPS=1000000, max one-game increment is 20000 at rate 40.
        self.assertLessEqual(first, 20000)
        before = fla.write_text(run.table)
        lr.apply_game_r(run.rstate, run.cstate, run.table, "game-one", KNOB,
                        [seat], seq=1, kappa_used=1000)
        self.assertEqual(fla.write_text(run.table), before)


if __name__ == "__main__":
    unittest.main()
