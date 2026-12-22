"""Unrun Game-1 join and fitter fixtures for the pinned Council compose."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ai"))

import fit_learn_all as fitter
import learn_all_game_validity as matches
import learn_council_r as r
import learn_council_resp as council
import m905_game1_exposure as exposure
import write_learn_all_receipt as receipt


GAME = "game-one"
SEQ = int(matches.parse_utc("2026-12-20T07:00:00Z").timestamp())
SESSION = "2026-12-20T08:00:00Z"
KNOB = "k"
FEATURE = {"version": 2, "sha256": "3410ee970d56252b5a9ef99d61ae02e4adf4aae433b3b934dc968a191be5ff6f"}
# Opposed signals with the same axis context average to zero at the neutral prior.
A_BYTES = (b"BotLearnAll:\n\tVersion: 1\n\tApplied:\n\t\tgame-one|any|k:\n"
           b"\tKnob@any__k:\n\t\tGlobal: 1000\n")


def write_lines(path, rows):
    path.write_text("".join(json.dumps(row) + "\n" for row in rows), encoding="utf-8")


class Game1ExposureTest(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        root = Path(scratch.name)
        self.matches = root / matches.MATCHES_NAME
        self.receipt = root / receipt.RECEIPT
        players = [{"seat": "seat_3", "outcome": "won", "bot_type": "generic"},
                   {"seat": "seat_6", "outcome": "lost", "bot_type": "generic"}]
        write_lines(self.matches, [
            {"schema": 3, "record_id": str(i), "game_uid": GAME, "mod_version": "fixture",
             "recorded_utc": SESSION, "player": player, "opponents": [players[1 - i]]}
            for i, player in enumerate(players)])
        self.records = [
            {"game_id": GAME, "seq": SEQ, "seat": f"seat_{seat}", "knobs": [
                {"knob": KNOB, "signal": signal, "events": {"up": up, "down": down}}],
             "feature_contract": dict(FEATURE),
             "map_features": [{"present": True, "value": 1000}]
             + [{"present": False, "value": -1} for _ in range(56)]}
            for seat, signal, up, down in ((5, -0.5, 1, 3), (2, 0.5, 3, 1))]
        write_lines(root / f"learn_all_exposure_{GAME}.jsonl", self.records)
        code, message = receipt.write_receipt(root, (GAME, SESSION))
        self.assertEqual(code, 0, message)

    def join(self, required=(0,), terminal=(GAME, SEQ, SESSION)):
        return exposure.join_game1(self.receipt, self.matches, terminal, (2, 5), self.records, required)

    def test_receipt_join_preserves_seat_order_vector_and_events(self):
        joined, status = self.join()
        self.assertEqual(status, "MEASURED")
        self.assertEqual([row["seat"] for row in joined], ["seat_2", "seat_5"])
        self.assertEqual([row["knobs"][0]["events"] for row in joined],
                         [{"up": 3, "down": 1}, {"up": 1, "down": 3}])
        state = council.CouncilState((("aspect_permille", 0, 100, 0),), FEATURE)
        self.assertEqual(r.game_phi(council.join_records(joined)[KNOB], state), (3000,))

    def test_wrong_game_load_session_or_seat_refuses_before_fit(self):
        for terminal in (None, (), ([], SEQ, SESSION), (GAME, True, SESSION),
                         (GAME, SEQ, None), ("other", SEQ, SESSION),
                         (GAME, SEQ + 1, SESSION), (GAME, SEQ, "2026-12-20T09:00:00Z")):
            with self.subTest(terminal=terminal), self.assertRaises(exposure.Refused):
                self.join(terminal=terminal)
        original = self.records
        for changes in ({"game_id": "other"}, {"seq": SEQ + 1}, {"seat": "seat_2"}, {"seat": "seat_3"}):
            self.records = [dict(original[0], **changes), original[1]]
            with self.subTest(changes=changes), self.assertRaises(exposure.Refused):
                self.join()
        self.records = original[:1]
        with self.assertRaises(exposure.Refused):
            self.join()

    def test_start_relative_feature_can_differ_across_seats(self):
        first, second = self.records
        vector = list(first["map_features"])
        vector[30] = {"present": True, "value": 2}  # own_start_degree, outside the contract
        self.records = [dict(first, map_features=vector), second]
        joined, status = self.join()
        self.assertEqual(status, "MEASURED")
        self.assertEqual([row["map_features"][30]["value"] for row in joined], [-1, 2])

    def test_raw_required_feature_disagreement_holds_even_if_phi_clips_equal(self):
        first, second = self.records
        vector = list(first["map_features"])
        vector[0] = {"present": True, "value": 999}
        self.records = [dict(first, map_features=vector), second]
        self.assert_a_and_z(self.join())

    def test_chosen_session_before_exposure_load_is_refused(self):
        early = "2026-12-20T06:00:00Z"
        terminal = [json.loads(row) for row in self.matches.read_text(encoding="utf-8").splitlines()]
        write_lines(self.matches, [dict(row, recorded_utc=early) for row in terminal])
        with self.assertRaisesRegex(exposure.Refused, "load interval"):
            self.join(terminal=(GAME, SEQ, early))

    def test_intervening_session_with_same_uid_is_refused(self):
        intervening = "2026-12-20T07:30:00Z"
        terminal = [json.loads(row) for row in self.matches.read_text(encoding="utf-8").splitlines()]
        write_lines(self.matches, [dict(row, recorded_utc=intervening) for row in terminal] + terminal)
        with self.assertRaisesRegex(exposure.Refused, "load interval"):
            self.join()

    def test_invalid_nonempty_feature_contract_keeps_exact_a_and_z(self):
        first, second = self.records
        vector = first["map_features"]
        for changes in ({"map_features": None}, {"map_features": vector[:-1]},
                        {"map_features": [{"present": True, "value": False}] + vector[1:]},
                        {"map_features": [{"present": True, "value": 2 ** 31}] + vector[1:]},
                        {"map_features": [{"present": True, "value": -(2 ** 31) - 1}] + vector[1:]},
                        {"map_features": [{"present": False, "value": -1}] + vector[1:]},
                        {"map_features": [{"present": True, "value": 999}] + vector[1:]},
                        {"feature_contract": dict(FEATURE, version=1)},
                        {"feature_contract": dict(FEATURE, sha256="0" * 64)},
                        {"feature_contract": FEATURE["sha256"]}):
            with self.subTest(changes=changes):
                self.records = [dict(first, **changes), second]
                self.assert_a_and_z(self.join())
        self.records = [{key: value for key, value in row.items()
                         if key not in ("feature_contract", "map_features")} for row in (first, second)]
        self.assert_a_and_z(self.join())

    def assert_a_and_z(self, result):
        joined, status = result
        self.assertEqual(status, "HOLD_FEATURE")
        state = council.CouncilState((("aspect_permille", 0, 100, 0),), FEATURE)
        r_state = r.RState.for_council(state)
        proof = [{"game_id": GAME, "seat": row["seat"], "phase": "end",
                  "kind": "knob", "key": KNOB, "read": True, "value": 1000} for row in joined]
        table = fitter.Table()
        trace = []
        self.assertTrue(r.apply_game_r(r_state, state, table, GAME, KNOB,
                                       council.join_records(joined, proof)[KNOB], seq=SEQ, trace=trace))
        self.assertEqual(fitter.write_text(table).encode("utf-8"), A_BYTES)
        totals = state.knob(KNOB).table("any")
        self.assertEqual((totals.games, totals.all), (1, {("G",): 0}))
        self.assertFalse(any(row[0] in ("row", "point") for row in trace))
        self.assertEqual(r_state.entry(KNOB, "any").counters["hold_no_phi"], 1)

    def test_empty_contract_does_not_claim_phi(self):
        joined, status = self.join(required=())
        self.assertEqual(status, "EMPTY")
        self.assertIsNone(r.game_phi(council.join_records(joined)[KNOB], council.CouncilState()))
