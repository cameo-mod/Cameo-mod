"""PHI contract guard, offline only; synthetic inputs, no frozen contract."""
import unittest

from test_learn_council_r import CONTRACT1, CONTRACT2, CONTEXTS, KNOB, Run, mk_seat
import test_learn_council_resp as tlr
import fit_learn_all as fla
import learn_council_resp as lcr
import learn_council_r as lr
import learn_council_load as load


class PhiContractGuardTests(unittest.TestCase):
    def test_explicit_matching_version_is_required_when_expected(self):
        expected = lcr.contract_identity({"version": 3, "sha256": "aabb"})
        for recorded in (None, "aabb", {"sha256": "aabb"},
                         {"version": 4, "sha256": "aabb"},
                         {"version": 3, "sha256": "ccdd"}):
            self.assertFalse(lcr.contract_matches(expected, lcr.contract_identity(recorded)))
        self.assertFalse(lcr.contract_matches((None, "aabb"), (3, "aabb")))
        self.assertTrue(lcr.contract_matches(expected, (3, "aabb")))
        self.assertTrue(lcr.contract_matches(None, None))  # A-only, no expected contract

    def test_all_absent_is_not_a_measured_zero(self):
        contract = (("field", 0, 1000, 0),)
        self.assertIsNone(lcr.phi_of([], contract))
        self.assertIsNone(lcr.phi_of([{"present": False, "value": 99}], contract))
        self.assertEqual(lcr.phi_of([{"present": True, "value": 0}], contract), (0,))
        self.assertEqual(lcr.phi_of(None, ()), ())
        mixed = (("a", 0, 1000, 0), ("b", 0, 1000, 1))
        self.assertEqual(lcr.phi_of([{"present": True, "value": 1000}], mixed), (1000, 0))

    def test_absence_holds_mapw_and_never_adds_a_distinct_map(self):
        run = Run(17, CONTRACT1)
        run.game([mk_seat(CONTEXTS[0], 300, (1000,))], 1000)
        before = run.mapw_state()
        maps = set(run.rstate.entry(KNOB, "any").maps)
        steps = run.total("steps")
        seat = mk_seat(CONTEXTS[0], 300, (0,))
        seat.map_features = [{"present": False, "value": -1}]
        run.game([seat], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertEqual(run.rstate.entry(KNOB, "any").maps, maps)
        self.assertEqual(run.total("steps"), steps)
        self.assertGreater(run.total("hold_no_phi"), 0)

    def test_versionless_record_holds_weighted_contract(self):
        state = lcr.CouncilState(CONTRACT1, {"version": 3, "sha256": "aabb"})
        run = Run(18, CONTRACT1)
        run.cstate, run.rstate = state, lr.RState.for_council(state)
        run.game([mk_seat(CONTEXTS[0], 300, (1000,), fc={"version": 3, "sha256": "aabb"})], 1000)
        before = run.mapw_state()
        self.assertTrue(run.w())
        run.game([mk_seat(CONTEXTS[0], 300, (1000,), fc="aabb")], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertGreater(run.total("hold_no_phi"), 0)

    def test_real_record_shape_successor_keeps_other_assertions(self):
        # Successor for Records.test_the_real_record_shape_and_the_feature_contract.
        fixture = tlr.Records()
        contract = (("open", 500, 200, 3), ("lanes", 4, 1, 40))
        for sha, version, expect in (("AB12", 3, 2), ("ab12", None, 0),
                                     ("ffff", 3, 0), ("ab12", 4, 0)):
            fx = tlr.Fixture("duel", 14, sd=300)
            fx.state = lcr.CouncilState(contract, {"version": 3, "sha256": "ab12"})
            fx.run(5)
            recs = fixture.real_records("c1", 200, [0.3, -0.2], [(2, 1), (1, 2)], fc_sha=sha, fc_version=version)
            seats = lcr.join_records(recs, fixture.read_rows(fx.table, recs))[KNOB]
            self.assertEqual(lcr.phi_of(seats[0].map_features, fx.state.contract), (1000, 1000))
            trace = []
            lcr.apply_game_council(fx.state, fx.table, "c1", KNOB, seats, trace=trace)
            self.assertEqual(len([e for e in trace if e[0] == "row"]), expect, (sha, version))
        text = lcr.state_to_text(fx.state)
        self.assertIn('"contract_sha256": "ab12"', text)
        self.assertEqual(lcr.state_to_text(lcr.state_from_text(text)), text)
        fx = tlr.Fixture("duel", 15, sd=300)
        fx.run(5)
        recs = fixture.real_records("o1", 300, [0.3, -0.2], [None, None])
        trace = []
        lcr.apply_game_council(fx.state, fx.table, "o1", KNOB,
                               lcr.join_records(recs, fixture.read_rows(fx.table, recs))[KNOB], trace=trace)
        self.assertEqual([e for e in trace if e[0] == "row"], [])


    def test_seat_raw_values_and_masks_must_agree_before_projection(self):
        run = Run(21, CONTRACT2)
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        before, steps = run.mapw_state(), run.total("steps")
        maps = set(run.rstate.entry(KNOB, "any").maps)
        a = mk_seat(CONTEXTS[0], 300, (4000, 0), seat_id="one")
        b = mk_seat(CONTEXTS[1], 300, (5000, 0), seat_id="two")
        self.assertEqual(lcr.phi_of(a.map_features, CONTRACT2), lcr.phi_of(b.map_features, CONTRACT2))
        self.assertIsNone(lr.game_phi([a, b], run.cstate))  # equal clamped phi, unequal raw
        run.game([a, b], 1000)
        c = mk_seat(CONTEXTS[1], 300, (4000, 0), seat_id="two")
        c.map_features[1] = {"present": False, "value": -1}
        self.assertIsNone(lr.game_phi([a, c], run.cstate))  # observed zero versus missing
        run.game([a, c], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertEqual(run.total("steps"), steps)
        self.assertEqual(run.rstate.entry(KNOB, "any").maps, maps)

    def test_loader_refuses_missing_or_versionless_expected_identity(self):
        for expected in (None, "aabb", {"sha256": "aabb"}):
            with self.subTest(expected=expected):
                with self.assertRaises(load.CouncilLoadError) as ctx:
                    load.load_council("state", "r", "bc", contract=CONTRACT1, contract_hash=expected)
                self.assertEqual(ctx.exception.exit_code, load.REFUSE_EXIT_CODE)
                self.assertIn("requires a versioned expected identity", str(ctx.exception))

if __name__ == "__main__":
    unittest.main()
