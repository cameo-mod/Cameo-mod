"""M9.06 recorder v2 successor cases. Synthetic DEV bytes only. No process, fitting or disk writes."""

import hashlib
import json
import pathlib
import sys
import unittest
from dataclasses import replace

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/ai"))
import validate_learn_all_receipt_v2 as gate  # noqa: E402

UID = "33333333-4444-4555-8666-777777777777"
RESTART = "88888888-9999-4aaa-bbbb-cccccccccccc"
START = "2026-01-01T00:00:02.0000000Z"
END = "2026-01-01T00:00:03.7500000Z"
LOAD_SEQ = 1767225600
BUILD = "ab" * 32
OLD = "649b343b132002926ead2fc6a64943517480dce182a22b509e3cd897e0353601"
CONTRACT = "3410ee970d56252b5a9ef99d61ae02e4adf4aae433b3b934dc968a191be5ff6f"
VERSION = "{DEV_VERSION}"


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def lines(rows):
    return b"".join((json.dumps(row) + "\n").encode("utf-8") for row in rows)


def duel(uid=UID, loser="lost"):
    # Sparse indices 1 and 4 map to match seats 2 and 5, exposure seats 1 and 4.
    players = [{"seat": "seat_2", "bot_type": "hard", "outcome": "won"},
               {"seat": "seat_5", "bot_type": "hard", "outcome": loser}]
    return [{"schema": 3, "record_id": uid + "|" + player["seat"], "game_uid": uid,
             "mod_version": VERSION, "recorded_utc": (START, END)[i], "duration_ticks": 40,
             "seats": [{"seat": p["seat"]} for p in players],
             "player": player, "allies": [], "opponents": [players[1 - i]]}
            for i, player in enumerate(players)]


def evidence(index, uid=UID):
    return {"seat": "seat_%d" % index, "game_id": uid, "seq": LOAD_SEQ,
            "personality": "steady", "own_faction": "a", "main_target": "b",
            "main_target_style": None, "enemies": [{"faction": "b", "weight": 1}],
            "knobs": [{"knob": "army.engage_line_permille", "signal": 0.5,
                       "events": {"up": 3, "down": 1}}],
            "feature_contract": {"version": 2, "sha256": CONTRACT},
            "map_features": [{"present": True, "value": i} for i in range(57)]}


def sealed(uid=UID):
    plan = gate.Plan(game_uid=uid, load_seq=LOAD_SEQ, bot_indices=(1, 4), build_sha256=BUILD,
                     mod_version=VERSION, feature_version=2, feature_sha256=CONTRACT, naval_basis=True)
    matches = lines(duel(uid))
    exposure = lines([evidence(1, uid), evidence(4, uid)])
    end = gate.Terminal(game_uid=uid, session_start=START, build_sha256=BUILD, flavor="DEV",
                        regular_host=True, replay=False, loaded_save=False, status="ok", exit_code=0,
                        end_reason="natural", diagnostic=False, exception_count=0, discarded_records=0,
                        drained=True, failed=0, dropped=0,
                        matches_sha256=digest(matches), exposure_indices=(1, 4),
                        exposure_sha256=digest(exposure), no_producers=False)
    return dict(plan=plan, end=end, matches=matches, exposure=exposure)


class ReceiptAdmissionTests(unittest.TestCase):
    def setUp(self):
        self.job = sealed()

    def refuse(self, **changes):
        with self.assertRaises(gate.Refused):
            gate.prepare_receipt(**{**self.job, **changes})

    def bad_stream(self, name, raw):
        # Re-seal the malformed stream so rejection has to reach the parser.
        end = replace(self.job["end"], **{name + "_sha256": digest(raw)})
        self.refuse(end=end, **{name: raw})

    def water_job(self, basis, *values):
        rows = [evidence(1), evidence(4)]
        self.assertEqual(len(values), len(rows))
        for row, value in zip(rows, values):
            row["map_features"][55] = {"present": value is not None, "value": -1 if value is None else value}
        rows[1]["map_features"][4]["value"] = 42  # seat-local differences are legal
        raw = lines(rows)
        return {**self.job, "plan": replace(self.job["plan"], naval_basis=basis),
                "end": replace(self.job["end"], exposure_sha256=digest(raw)), "exposure": raw}

    def test_missing_dry_and_wet_are_distinct_with_the_same_v1_envelope(self):
        for basis, value in ((False, None), (True, 0), (True, 1), (True, 1000)):
            with self.subTest(basis=basis, value=value):
                job = self.water_job(basis, value, value)
                receipt = gate.prepare_receipt(**job)
                self.assertEqual(json.loads(receipt)["version"], 1)
                self.assertEqual(gate.validate_pending(**job, receipt=receipt), receipt)
        absent = self.water_job(False, None, None)
        dry = self.water_job(True, 0, 0)
        self.assertNotEqual(absent["end"].exposure_sha256, dry["end"].exposure_sha256)
        with self.assertRaises(gate.Refused):
            gate.validate_pending(**{**absent, "exposure": dry["exposure"]},
                                  receipt=gate.prepare_receipt(**absent))

    def test_no_basis_never_infers_dry_and_no_seat_can_substitute(self):
        for basis, left, right in ((False, 0, 0), (True, None, None), (True, None, 0),
                                   (False, None, 0), (True, 0, None), (True, 0, 1),
                                   (True, -1, -1), (True, 1001, 1001), (True, False, False),
                                   (None, None, None), (1, 0, 0)):
            with self.subTest(basis=basis, left=left, right=right):
                self.refuse(**self.water_job(basis, left, right))
        rows = [evidence(1), evidence(4)]
        for row in rows:
            row["map_features"][55] = {"present": False, "value": 0}
        raw = lines(rows)
        self.refuse(plan=replace(self.job["plan"], naval_basis=False), exposure=raw,
                    end=replace(self.job["end"], exposure_sha256=digest(raw)))

    def test_v1_zero_cannot_be_relabelled_by_only_changing_the_expected_contract(self):
        for stale in ({"version": 1, "sha256": OLD}, {"version": 1, "sha256": CONTRACT},
                      {"version": 2, "sha256": OLD}, {"version": 2.0, "sha256": CONTRACT},
                      {"sha256": CONTRACT}, CONTRACT):
            with self.subTest(stale=stale):
                rows = [evidence(1), evidence(4)]
                for row in rows:
                    row["map_features"][55]["value"] = 0
                rows[1]["feature_contract"] = stale
                self.bad_stream("exposure", lines(rows))
                rows[0]["feature_contract"] = stale
                self.bad_stream("exposure", lines(rows))
        for version, sha in ((None, CONTRACT), (1, OLD), (2, OLD), (True, CONTRACT), (2.0, CONTRACT)):
            self.refuse(plan=replace(self.job["plan"], feature_version=version, feature_sha256=sha))

    def test_exact_v1_repeat_and_pending(self):
        raw = (b'{"receipt": "learn_all_game", "version": 1, "game_id": '
               b'"33333333-4444-4555-8666-777777777777", "seq": 1767225600}' + b"\n")
        self.assertEqual(raw, gate.prepare_receipt(**self.job))
        self.assertEqual(raw, gate.prepare_receipt(**self.job))
        self.assertEqual(raw, gate.validate_pending(**self.job, receipt=raw))
        for bad in (None, raw[:-1], raw.replace(b"\n", b"\r\n"), raw + raw,
                    raw.replace(b'"version": 1', b'"version": true'),
                    raw.replace(b'"version": 1', b'"version": 2, "version": 1'),
                    raw.replace(b"1767225600", b"1767225601"), raw.replace(b"{", b'{"x":0,')):
            with self.subTest(bad=bad), self.assertRaises(gate.Refused):
                gate.validate_pending(**self.job, receipt=bad)

    def test_restart_cannot_consume_predecessor(self):
        next_job = sealed(RESTART)
        old = gate.prepare_receipt(**self.job)
        new = gate.prepare_receipt(**next_job)
        self.assertEqual(json.loads(new)["game_id"], RESTART)
        self.assertNotEqual(old, new)
        self.refuse(end=next_job["end"])
        self.bad_stream("matches", next_job["matches"])
        self.bad_stream("exposure", next_job["exposure"])
        with self.assertRaises(gate.Refused):
            gate.validate_pending(**next_job, receipt=old)

    def test_no_latest_or_reused_uid(self):
        self.refuse(end=replace(self.job["end"], session_start=END))
        self.bad_stream("matches", lines(duel() + duel(RESTART)))
        repeated = duel()
        for row in repeated:
            row["recorded_utc"] = "2026-01-01T00:03:00Z"
        self.bad_stream("matches", lines(duel() + repeated))
        for uid in ("", "latest", "../old", "0" * 32, "00000000-0000-0000-0000-000000000000"):
            with self.subTest(uid=uid), self.assertRaises(gate.Refused):
                gate.prepare_receipt(**sealed(uid))

    def test_no_terminal_shortcuts_even_with_decided_winner(self):
        self.refuse(end=None)
        for key, bad in (("flavor", "Release"), ("regular_host", False), ("replay", True),
                         ("loaded_save", True), ("build_sha256", "00" * 32), ("status", "timeout"),
                         ("status", "stalled"), ("exit_code", 1), ("exit_code", False),
                         ("end_reason", "cap"), ("end_reason", "quit"), ("end_reason", None),
                         ("diagnostic", True), ("exception_count", 1), ("discarded_records", 1),
                         ("drained", 1), ("failed", 1), ("dropped", 1), ("failed", False),
                         ("exposure_indices", (1, 1)), ("exposure_indices", (1, 5)),
                         ("exposure_indices", (1,)), ("no_producers", True)):
            with self.subTest(key=key, bad=bad):
                self.refuse(end=replace(self.job["end"], **{key: bad}))

    def test_censored_with_live_signal_and_invalid_games(self):
        self.bad_stream("matches", lines(duel(loser="undecided")))
        self.bad_stream("matches", lines(duel(loser="invalid")))
        self.bad_stream("matches", lines(duel()[:1]))
        self.bad_stream("matches", lines(duel()[:1] * 2))
        for key, bad in (("schema", 3.0), ("schema", 2), ("record_id", None), ("record_id", UID + "|seat_2"),
                         ("mod_version", "other"), ("seats", []), ("allies", {}), ("opponents", []), ("takeover", {}),
                         ("duration_ticks", 41), ("recorded_utc", "2026-02-31T00:00:00Z"),
                         ("recorded_utc", "2026-01-01T00:00:01Z")):
            with self.subTest(key=key):
                rows = duel()
                rows[1][key] = bad
                self.bad_stream("matches", lines(rows))
        rows = duel()
        rows[0]["opponents"] = [dict(rows[1]["player"], outcome="won")]
        self.bad_stream("matches", lines(rows))

    def test_torn_ambiguous_and_non_finite_json(self):
        for name in ("matches", "exposure"):
            raw = self.job[name]
            for bad in (b"", b"\n", b"[]\n", b"\xff\n", raw[:-1], raw + b"\n",
                        raw.replace(b"{", b'{"x":1,"x":1,', 1),
                        raw.replace(b"{", b'{"x":NaN,', 1), raw.replace(b"{", b'{"x":1e999,', 1)):
                with self.subTest(name=name, length=len(bad)):
                    self.bad_stream(name, bad)

    def test_changed_input_same_receipt_is_not_recoverable(self):
        raw = gate.prepare_receipt(**self.job)
        for key in ("matches", "exposure"):
            changed = dict(self.job)
            changed[key] = b" " + changed[key]
            self.refuse(**changed)
            with self.assertRaises(gate.Refused):
                gate.validate_pending(**changed, receipt=raw)

    def test_seq_seats_and_context(self):
        self.bad_stream("exposure", lines([evidence(1)]))
        self.bad_stream("exposure", lines([evidence(1), evidence(1)]))
        self.bad_stream("exposure", lines([evidence(2), evidence(5)]))
        for seq in (True, -1, 1.0, LOAD_SEQ + 1):
            with self.subTest(seq=seq):
                self.bad_stream("exposure", lines([dict(evidence(i), seq=seq) for i in (1, 4)]))
        for key, bad in (("seq", LOAD_SEQ + 1), ("game_id", []), ("enemies", [{"weight": False, "faction": "a"}]),
                         ("personality", "x__y"), ("main_target", {}), ("map_features", []),
                         ("feature_contract", {"version": 2, "sha256": "00" * 32}),
                         ("feature_contract", {"version": True, "sha256": CONTRACT})):
            with self.subTest(key=key):
                row = evidence(4)
                row[key] = bad
                self.bad_stream("exposure", lines([evidence(1), row]))
        row = evidence(4)
        row["map_features"][0]["present"] = 1
        self.bad_stream("exposure", lines([evidence(1), row]))

    def test_duplicate_knob_bad_signal_and_events(self):
        knob = evidence(1)["knobs"][0]
        for bad in ([], [knob, knob], [dict(knob, signal=True)], [dict(knob, signal=1.1)],
                    [dict(knob, events={"up": -1, "down": 1})], [{"knob": "x"}]):
            with self.subTest(knobs=bad):
                self.bad_stream("exposure", lines([dict(evidence(1), knobs=bad), evidence(4)]))

    def test_subset_with_null_signal_still_uses_load_seq(self):
        row = evidence(4)
        row["knobs"][0]["signal"] = None
        exposure = lines([row])
        end = replace(self.job["end"], exposure_indices=(4,), exposure_sha256=digest(exposure))
        raw = gate.prepare_receipt(**{**self.job, "end": end, "exposure": exposure})
        self.assertEqual(json.loads(raw)["seq"], LOAD_SEQ)

    def test_only_confirmed_no_producers_can_use_last_end_second(self):
        self.refuse(exposure=None)
        self.refuse(exposure=b"")
        end = replace(self.job["end"], exposure_indices=(), exposure_sha256=None, no_producers=True)
        self.refuse(end=end)
        self.refuse(end=end, exposure=b"")
        self.refuse(end=replace(end, no_producers=False), exposure=None)
        self.refuse(end=replace(end, dropped=1), exposure=None)
        self.refuse(end=replace(end, exposure_sha256=digest(b"")), exposure=None)
        raw = gate.prepare_receipt(**{**self.job, "end": end, "exposure": None})
        self.assertEqual(json.loads(raw)["seq"], LOAD_SEQ + 3)


class CompletedReceiptTests(unittest.TestCase):
    def admit(self, job, *, slot="slot-1", attempt=1, completed=(), receipt=None):
        if receipt is None:
            receipt = gate.prepare_receipt(**job)
        return gate.classify_receipt(**job, receipt=receipt, slot_id=slot,
                                     attempt_number=attempt, completed=completed)

    @staticmethod
    def next_game():
        job = sealed(RESTART)
        seq = LOAD_SEQ + 1
        exposure = lines([dict(evidence(i, RESTART), seq=seq) for i in (1, 4)])
        return {**job, "plan": replace(job["plan"], load_seq=seq), "exposure": exposure,
                "end": replace(job["end"], exposure_sha256=digest(exposure))}

    def test_exact_completed_redelivery_is_noop_even_after_a_newer_game(self):
        first = self.admit(sealed())
        self.assertIsInstance(first, gate.Admission)
        self.assertIsNone(self.admit(sealed(), completed=(first,)))

        second = self.admit(self.next_game(), slot="slot-2", completed=(first,))
        self.assertEqual(second.seq, first.seq + 1)
        history = (first, second)
        self.assertIsNone(self.admit(sealed(), completed=history))
        self.assertEqual(history, (first, second))

    def test_invalid_or_interrupted_receipts_cannot_be_idempotent_success(self):
        job = sealed()
        first = self.admit(job)
        with self.assertRaisesRegex(gate.Refused, "pending receipt differs"):
            self.admit(job, completed=(first,), receipt=first.receipt + b"\n")
        interrupted = {**job, "end": replace(job["end"], end_reason="interrupted")}
        with self.assertRaisesRegex(gate.Refused, "interrupted"):
            self.admit(interrupted, completed=(first,), receipt=first.receipt)

    def test_duplicate_game_id_rejects_another_slot_or_mutated_evidence(self):
        job = sealed()
        first = self.admit(job)
        with self.assertRaisesRegex(gate.Refused, "duplicate game ID"):
            self.admit(job, slot="slot-2", completed=(first,))

        rows = [evidence(1), evidence(4)]
        rows[0]["knobs"][0]["signal"] = 0.25
        exposure = lines(rows)
        changed = {**job, "exposure": exposure,
                   "end": replace(job["end"], exposure_sha256=digest(exposure))}
        self.assertEqual(gate.prepare_receipt(**changed), first.receipt)
        with self.assertRaisesRegex(gate.Refused, "duplicate game ID"):
            self.admit(changed, completed=(first,))

    def test_restarted_game_rejects_a_new_uid_in_the_same_logical_slot(self):
        first = self.admit(sealed())
        with self.assertRaisesRegex(gate.Refused, "restarted"):
            self.admit(self.next_game(), completed=(first,))
        # Even without a completed predecessor, the trusted attempt ordinal
        # records a restart after an invalid or interrupted first attempt.
        with self.assertRaisesRegex(gate.Refused, "restarted"):
            self.admit(self.next_game(), attempt=2)

    def test_equal_second_and_bad_history_are_held(self):
        first = self.admit(sealed())
        with self.assertRaisesRegex(gate.Refused, "LastSeq"):
            self.admit(sealed(RESTART), slot="slot-2", completed=(first,))
        with self.assertRaisesRegex(gate.Refused, "conflicting completed history"):
            self.admit(sealed(), completed=(first, first))
        with self.assertRaisesRegex(gate.Refused, "missing completed history"):
            self.admit(sealed(), completed=None)


if __name__ == "__main__":
    unittest.main()
