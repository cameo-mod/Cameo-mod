"""M9.05 exposure compatibility fixtures; synthetic contracts, not a freeze.

These exercise existing offline APIs. Run only on a Leader-authorized slot.
They do not prove a real game, feature producer, or runtime fifth-scope read.
"""
import unittest

from test_learn_council_r import CONTRACT1, CONTEXTS, KNOB, Run, mk_seat
import fit_learn_all as fla
import learn_council_resp as lcr
import learn_council_r as lr


class ExposureContractCompatibility(unittest.TestCase):
    def test_hash_and_version_drift_require_explicit_version(self):
        expected = lcr.contract_identity({"version": 3, "sha256": "aabb"})
        for recorded, result in (
                ({"version": 3, "sha256": "AABB"}, True),
                ({"version": 4, "sha256": "aabb"}, False),
                ({"version": 3, "sha256": "ccdd"}, False),
                (None, False),
                ({"version": True, "sha256": "aabb"}, False),
                ("aabb", False)):
            with self.subTest(recorded=recorded):
                self.assertEqual(lcr.contract_matches(
                    expected, lcr.contract_identity(recorded)), result)
        # A hash without a version is held under PHI_CONTRACT_GUARD.

    def test_bad_vector_does_not_become_a_positive_measurement(self):
        contract = (("field", 0, 1000, 0),)
        for bad in (None, "not-a-list", [True],
                    [{"name": "wrong", "present": True, "value": 10}],
                    [{"present": True, "value": True}],
                    [{"present": True, "value": "10"}]):
            with self.subTest(value=bad):
                self.assertIsNone(lcr.phi_of(bad, contract))
        self.assertIsNone(lcr.phi_of([], contract))
        self.assertIsNone(lcr.phi_of([{"present": False, "value": 999}], contract))
        self.assertEqual(lcr.phi_of([{"present": True, "value": 0}], contract), (0,))
        # A measured zero is usable; an all-missing vector is not.

    def test_mismatched_hash_or_schema_holds_existing_map_weights(self):
        for bad in ({"version": 4, "sha256": "aabb"},
                    {"version": 3, "sha256": "ccdd"}, None):
            state = lcr.CouncilState(CONTRACT1, {"version": 3, "sha256": "aabb"})
            run = Run(4, CONTRACT1)
            run.cstate = state
            run.rstate = lr.RState.for_council(state)
            good = mk_seat(CONTEXTS[0], 300, (1000,), fc={"version": 3, "sha256": "aabb"})
            run.game([good], 1000)
            self.assertTrue(run.w())
            before = run.mapw_state()
            run.game([mk_seat(CONTEXTS[0], 300, (1000,), fc=bad)], 1000)
            self.assertEqual(run.mapw_state(), before)
            self.assertGreater(run.total("hold_no_phi"), 0)

    def test_legacy_a_only_records_keep_a_arithmetic(self):
        record = {"game_id": "legacy-one", "seq": 1, "seat": "0",
                  "personality": None, "own_faction": "gdi", "main_target": "nod",
                  "main_target_style": None,
                  "enemies": [{"faction": "nod", "weight": 1}],
                  "knobs": [{"knob": KNOB, "signal": 0.25}]}
        seats = lcr.join_records([record], [])[KNOB]
        legacy, shadow = fla.Table(), fla.Table()
        state = lcr.CouncilState()
        fla.apply_game(legacy, "legacy-one", KNOB, seats)
        lcr.apply_game_council(state, shadow, "legacy-one", KNOB, seats)
        self.assertEqual(fla.write_text(shadow), fla.write_text(legacy))
        self.assertEqual(state.knob(KNOB).points, 0)


if __name__ == "__main__":
    unittest.main()
