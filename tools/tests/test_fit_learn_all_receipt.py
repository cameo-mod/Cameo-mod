"""The game receipt (Orchestrator ruling 2026-11-30; fleet pending/LEARN_ALL_GAME_RECEIPT_SCHEMA_01.md and _02.md) in tools/ai/fit_learn_all.py:
the post-game step writes one receipt per valid game, and the fitter closes a game that has a receipt but no exposure record as zero-signal
(game count +1, every estimate and every observation key untouched). Without a receipt nothing changes for any caller."""
import contextlib
import io
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import fit_learn_all as fit  # noqa: E402
_HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _HERE)
from fitter_receipt import receipt_for  # noqa: E402

KNOB = "raid.start_tick"
UID = "3f2a9c1e-5b7d-4e0a-9c2f-1d6b8a4e7f30"


def record(game, seq, signal, seat="s1"):
    return {"game_id": game, "seq": seq, "seat": seat, "personality": "rush", "own_faction": "gdi", "main_target": "nod",
            "main_target_style": None, "enemies": [{"faction": "nod", "weight": 1}], "knobs": [{"knob": KNOB, "signal": signal}]}


def receipt(game, seq, **changes):
    data = {"receipt": "learn_all_game", "version": 1, "game_id": game, "seq": seq}
    data.update(changes)
    return data


class Workdir:
    """One game folder per call (`<tmp>/<name>/Logs`), one snapshot for all of them."""

    def __init__(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.snapshot = os.path.join(self.tmp.name, "learn_all.yaml")

    def logs(self, name):
        folder = os.path.join(self.tmp.name, name, "Logs")
        os.makedirs(folder, exist_ok=True)
        return folder

    def run(self, name, receipt_data=None, records=None, receipt_text=None, missing_exposure=False):
        folder = self.logs(name)
        argv = ["--snapshot", self.snapshot]
        if receipt_data is not None or receipt_text is not None:
            path = os.path.join(folder, "learn_all_receipt.json")
            with open(path, "w", encoding="utf-8", newline="\n") as handle:
                handle.write(receipt_text if receipt_text is not None else json.dumps(receipt_data))
            argv += ["--receipt", path]
        if records is not None:
            path = os.path.join(folder, "learn_all_exposure_x.jsonl")
            with open(path, "w", encoding="utf-8", newline="\n") as handle:
                for rec in records:
                    handle.write(json.dumps(rec) + "\n")
            argv += ["--exposures", path]
            if records and receipt_data is None and receipt_text is None:
                argv += ["--receipt", receipt_for([path])]  # A04: a real step needs its game receipt
        elif missing_exposure:
            argv += ["--exposures", os.path.join(folder, "learn_all_exposure_none.jsonl")]
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = fit.main(argv, test_unregistered_knobs=(KNOB,))
        return code, out.getvalue() + err.getvalue()

    def text(self):
        with open(self.snapshot, encoding="utf-8") as handle:
            return handle.read()

    def table(self):
        return fit.parse_text_strict(self.text())

    def log(self, name):
        with open(os.path.join(self.logs(name), "learn_all_fit.log"), encoding="utf-8") as handle:
            return handle.read()

    def close(self):
        self.tmp.cleanup()


class ReceiptTest(unittest.TestCase):
    def setUp(self):
        self.w = Workdir()
        self.addCleanup(self.w.close)

    # ---------------------------------------------------------------- receipt only

    def test_a_receipt_without_records_closes_the_game_and_changes_nothing_else(self):
        self.assertEqual(self.w.run("a", records=[record("g1", 10, 0.5)])[0], 0)
        before = self.w.table()
        code, out = self.w.run("b", receipt(UID, 20))
        self.assertEqual(code, 0, out)
        self.assertIn("closed by its receipt", out)
        after = self.w.table()
        self.assertEqual(after.games, {"g1": 10, UID: 20}, "the count of valid games advances")
        self.assertEqual(after.last_seq, 20)
        self.assertEqual(after.applied, before.applied, "no observation key")
        self.assertEqual(fit.stored_values(after), fit.stored_values(before), "no estimate moves")
        self.assertIn("\t%s\tCLOSED_NO_RECORDS seq=20 games=2 snapshot=" % UID, self.w.log("b"), "the log is next to the receipt")
        self.assertTrue(os.path.exists(os.path.join(self.w.logs("b"), "learn_all.before.%s.yaml" % UID)), "the before copy is next to the receipt")

    def test_a_first_game_with_only_a_receipt_makes_a_valid_empty_snapshot(self):
        code, out = self.w.run("a", receipt(UID, 7))
        self.assertEqual(code, 0, out)
        table = self.w.table()
        self.assertEqual((table.games, table.last_seq, table.applied, table.personalities), ({UID: 7}, 7, set(), {}))

    def test_exposure_files_that_do_not_exist_or_are_empty_are_allowed_with_a_receipt(self):
        self.assertEqual(self.w.run("a", receipt("g1", 1), missing_exposure=True)[0], 0)
        self.assertEqual(self.w.run("b", receipt("g2", 2), records=[])[0], 0)
        self.assertEqual(self.w.table().games, {"g1": 1, "g2": 2})
        self.assertIn("CLOSED_NO_RECORDS seq=2", self.w.log("b"))

    def test_a_replay_of_a_receipt_only_game_is_idempotent(self):
        self.assertEqual(self.w.run("a", receipt("g1", 5))[0], 0)
        text = self.w.text()
        code, out = self.w.run("a", receipt("g1", 5))
        self.assertEqual(code, 0, out)
        self.assertIn("already closed; snapshot unchanged", out)
        self.assertEqual(self.w.text(), text)

    def test_a_receipt_only_game_not_above_last_seq_is_refused(self):
        self.assertEqual(self.w.run("a", records=[record("g1", 10, 0.5)])[0], 0)
        text = self.w.text()
        for seq in (10, 9):
            code, out = self.w.run("b", receipt("g2", seq))
            self.assertEqual(code, 4, out)
            self.assertEqual(self.w.text(), text)

    def test_a_receipt_only_game_closed_under_another_seq_is_refused(self):
        self.assertEqual(self.w.run("a", receipt("g1", 5))[0], 0)
        text = self.w.text()
        code, out = self.w.run("a", receipt("g1", 6))
        self.assertEqual(code, 5, out)
        self.assertEqual(self.w.text(), text)

    def test_a_signal_that_arrives_later_for_a_receipt_closed_game_is_refused(self):
        self.assertEqual(self.w.run("a", receipt("g1", 5))[0], 0)
        text = self.w.text()
        code, out = self.w.run("a", receipt("g1", 5), records=[record("g1", 5, 0.5)])
        self.assertEqual(code, 7, out)
        self.assertEqual(self.w.text(), text)
        # records without evidence add nothing: that replay is still exact
        self.assertEqual(self.w.run("a", receipt("g1", 5), records=[record("g1", 5, None)])[0], 0)
        self.assertEqual(self.w.text(), text)

    # ---------------------------------------------------------------- receipt + records

    def test_a_matching_receipt_changes_nothing_about_a_game_with_records(self):
        other = Workdir()
        self.addCleanup(other.close)
        self.assertEqual(other.run("a", records=[record("g1", 3, 0.5)])[0], 0)
        code, out = self.w.run("a", receipt("g1", 3), records=[record("g1", 3, 0.5)])
        self.assertEqual(code, 0, out)
        self.assertEqual(self.w.text(), other.text(), "the same snapshot as without the receipt")
        self.assertIn("APPLIED seq=3", self.w.log("a"))
        # and a game with records but no signal keeps its own log word
        self.assertEqual(self.w.run("b", receipt("g2", 4), records=[record("g2", 4, None)])[0], 0)
        self.assertIn("CLOSED_NO_SIGNAL seq=4", self.w.log("b"))

    def test_a_receipt_whose_id_or_seq_differs_from_the_records_is_refused(self):
        self.assertEqual(self.w.run("a", records=[record("g1", 1, 0.5)])[0], 0)
        text = self.w.text()
        for bad in (receipt("gX", 2), receipt("g2", 3)):
            code, out = self.w.run("b", bad, records=[record("g2", 2, 0.5)])
            self.assertEqual(code, 5, out)
            self.assertIn("the receipt is for game", out)
            self.assertEqual(self.w.text(), text)

    # ---------------------------------------------------------------- malformed receipts

    def test_every_malformed_receipt_is_refused_and_the_snapshot_is_untouched(self):
        self.assertEqual(self.w.run("a", records=[record("g1", 1, 0.5)])[0], 0)
        text = self.w.text()
        good = receipt("g2", 2)
        cases = {
            "not json": "{not json",
            "empty file": "",
            "a list": json.dumps([good]),
            "two objects": json.dumps(good) + "\n" + json.dumps(receipt("g3", 3)),
            "wrong kind": json.dumps(receipt("g2", 2, receipt="learn_all")),
            "version 2": json.dumps(receipt("g2", 2, version=2)),
            "version as text": json.dumps(receipt("g2", 2, version="1")),
            "version true": json.dumps(receipt("g2", 2, version=True)),
            "bad id": json.dumps(receipt("g 2", 2)),
            "empty id": json.dumps(receipt("", 2)),
            "id not text": json.dumps(receipt(7, 2)),
            "negative seq": json.dumps(receipt("g2", -1)),
            "seq as text": json.dumps(receipt("g2", "2")),
            "seq float": json.dumps(receipt("g2", 2.0)),
            "seq true": json.dumps(receipt("g2", True)),
            "extra field": json.dumps(receipt("g2", 2, valid=True)),
            "missing seq": json.dumps({k: v for k, v in good.items() if k != "seq"}),
            "missing game_id": json.dumps({k: v for k, v in good.items() if k != "game_id"}),
            "missing version": json.dumps({k: v for k, v in good.items() if k != "version"}),
            "missing receipt": json.dumps({k: v for k, v in good.items() if k != "receipt"}),
        }
        for name, body in cases.items():
            for records in (None, [record("g2", 2, 0.5)]):
                code, out = self.w.run("b", receipt_text=body, records=records)
                self.assertEqual(code, 5, "%s: %s" % (name, out))
                self.assertIn("refused: the receipt", out, name)
                self.assertEqual(self.w.text(), text, name)

    def test_a_receipt_file_that_does_not_exist_is_refused(self):
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = fit.main(["--snapshot", self.w.snapshot, "--receipt", os.path.join(self.w.logs("a"), "learn_all_receipt.json")])
        self.assertEqual(code, 5, err.getvalue())
        self.assertFalse(os.path.exists(self.w.snapshot))

    # ---------------------------------------------------------------- without a receipt: as before

    def test_no_receipt_and_no_records_closes_nothing_and_is_refused(self):
        # A04/A06: an empty exposure file without a receipt is a writer failure (invalid input), never a zero-signal game.
        code, out = self.w.run("a", records=[])
        self.assertEqual(code, 5, out)
        self.assertIn("requires --receipt", out)
        self.assertFalse(os.path.exists(self.w.snapshot))

    def test_no_receipt_and_a_missing_exposure_file_is_refused(self):
        # A06: a missing exposure file without a receipt is a writer failure (exit 5), not an uncaught OSError.
        code, out = self.w.run("a", missing_exposure=True)
        self.assertEqual(code, 5, out)
        self.assertFalse(os.path.exists(self.w.snapshot))

    def test_neither_argument_is_a_usage_error(self):
        with self.assertRaises(SystemExit) as ctx, contextlib.redirect_stderr(io.StringIO()):
            fit.main(["--snapshot", self.w.snapshot])
        self.assertEqual(ctx.exception.code, 2)

    # ---------------------------------------------------------------- the lock, and the two seq clocks

    def test_the_lock_is_held_for_the_receipt_only_path(self):
        self.assertEqual(self.w.run("a", receipt("g1", 1))[0], 0)
        text = self.w.text()
        wait = fit.LOCK_WAIT_SECONDS
        self.addCleanup(lambda: setattr(fit, "LOCK_WAIT_SECONDS", wait))
        fit.LOCK_WAIT_SECONDS = 0.3
        held = fit.acquire_lock(self.w.snapshot + ".lock", 0)
        try:
            code, out = self.w.run("b", receipt("g2", 2))
        finally:
            fit.release_lock(held)
        self.assertEqual(code, 8, out)
        self.assertEqual(self.w.text(), text)
        self.assertIn("REFUSED exit=8", self.w.log("b"))
        self.assertEqual(self.w.run("b", receipt("g2", 2))[0], 0, "the same command run again later goes through")

    def test_start_time_and_end_time_seqs_mix_in_game_order(self):
        # game 1 has records: seq = its START (1000). game 2 has none: seq = its END (2600; it started at 2000). game 3 has records: START 3000.
        self.assertEqual(self.w.run("a", receipt("g1", 1000), records=[record("g1", 1000, 0.5)])[0], 0)
        self.assertEqual(self.w.run("b", receipt("g2", 2600))[0], 0)
        self.assertEqual(self.w.run("c", receipt("g3", 3000), records=[record("g3", 3000, -0.5)])[0], 0)
        self.assertEqual(self.w.table().games, {"g1": 1000, "g2": 2600, "g3": 3000})
        self.assertIn("ONLY because games on one host never overlap", fit.__doc__, "the rule is written where the next reader looks")


if __name__ == "__main__":
    unittest.main()
