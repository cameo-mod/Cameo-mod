"""M9.06 H1 / H5 successors for f2cda9a10 plus the recorder-v2 admission slice.

The historical wrapper refusal and archive tests stay in the normal suite.
All files here belong to isolated synthetic attempts. No child is launched.
"""

import contextlib
import io
import json
import pathlib
import sys
import tempfile
import unittest
from dataclasses import replace
from unittest.mock import Mock

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent / "ai"))
import fit_learn_all as fit  # noqa: E402
import learn_all_game_validity as judge  # noqa: E402
import post_game_learn_all as post  # noqa: E402
import test_validate_learn_all_receipt_m906_v2 as cases  # noqa: E402
import validate_learn_all_receipt_v2 as gate  # noqa: E402
import write_learn_all_receipt as archive  # noqa: E402


class LegacyFenceTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.logs = pathlib.Path(tmp.name)
        self.snapshot = self.logs / "working.yaml"
        self.snapshot.write_bytes(b"untouched\n")
        self.key = (cases.UID, cases.START)
        self.matches = self.logs / judge.MATCHES_NAME
        self.matches.write_bytes(cases.lines(cases.duel()))
        self.pending = self.logs / post.RECEIPT
        self.run_child = Mock(side_effect=AssertionError("legacy child invoked"))

    def files(self):
        return {p.name: p.read_bytes() for p in self.logs.iterdir()}

    def assert_held(self, call):
        before = self.files()
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            self.assertEqual(call(), 5)
        self.run_child.assert_not_called()
        self.assertIn("no verified admission job", err.getvalue())
        self.assertNotIn("manual:", err.getvalue())
        self.assertEqual(self.files(), before)

    def test_latest_valid_archive_and_explicit_key_cannot_start_the_chain(self):
        key, game = judge.select_latest(str(self.matches))
        self.assertEqual(key, self.key)
        self.assertEqual(judge.judge_selected(game)[0], judge.VALID)
        for args in ([], ["--game-key", *self.key], ["--dry-run"]):
            with self.subTest(args=args):
                argv = [str(self.logs), "--snapshot", str(self.snapshot), *args]
                self.assert_held(lambda: post.main(argv, run=self.run_child))
        self.assert_held(lambda: post.post_game(str(self.logs), None, self.run_child))

    def test_censored_with_live_signal_cannot_create_or_recover_a_candidate(self):
        self.matches.write_bytes(cases.lines(cases.duel(loser="undecided")))
        filename = post.EXPOSURE_NAME % cases.UID
        (self.logs / filename).write_bytes(cases.sealed()["exposure"])
        self.assert_held(lambda: post.post_game(str(self.logs), self.key, self.run_child, str(self.snapshot)))
        self.assertFalse(self.pending.exists())

        # The historical tool can emit the very same bytes for this censored
        # game as the strict gate emits for an otherwise identical valid game.
        code, message = archive.write_receipt(str(self.logs), self.key)
        self.assertEqual(code, 0, message)
        self.assertIn("CENSORED", message)
        self.assertEqual(self.pending.read_bytes(), gate.prepare_receipt(**cases.sealed()))
        self.assert_held(lambda: post.recover_pending(str(self.logs), self.run_child, str(self.snapshot)))
        self.assert_held(lambda: post.main([str(self.logs), "--game-key", *self.key], run=self.run_child))

    def test_pending_bytes_cannot_authorize_a_restart_or_dry_run(self):
        other = (cases.RESTART, cases.START)
        for raw in (b"{", gate.prepare_receipt(**cases.sealed())):
            self.pending.write_bytes(raw)
            for dry in (False, True):
                with self.subTest(raw=raw, dry=dry):
                    self.assert_held(lambda: post.post_game(str(self.logs), other, self.run_child,
                                                           str(self.snapshot), dry_run=dry))
                    self.assert_held(lambda: post.recover_pending(str(self.logs), self.run_child,
                                                                str(self.snapshot), dry_run=dry))


def no_producer_job():
    job = cases.sealed()
    job["end"] = replace(job["end"], exposure_indices=(), exposure_sha256=None, no_producers=True)
    job["exposure"] = None
    return job


def next_job(load_second):
    # A distinct UID, later terminal rows and one real signal on each seat.
    # The first game ends at 00:00:03.750 UTC. A load at 03.9 shares second 3.
    job = cases.sealed(cases.RESTART)
    rows = cases.duel(cases.RESTART)
    rows[0]["recorded_utc"] = "2026-01-01T00:00:06.0000000Z"
    rows[1]["recorded_utc"] = "2026-01-01T00:00:07.7500000Z"
    job["matches"] = cases.lines(rows)
    job["plan"] = replace(job["plan"], load_seq=load_second)
    job["exposure"] = cases.lines([dict(cases.evidence(i, cases.RESTART), seq=load_second) for i in (1, 4)])
    job["end"] = replace(job["end"], session_start=rows[0]["recorded_utc"],
                         matches_sha256=cases.digest(job["matches"]), exposure_sha256=cases.digest(job["exposure"]))
    return job


class MixedSequenceTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = pathlib.Path(tmp.name)
        self.snapshot = self.root / "working.yaml"
        self.second = cases.LOAD_SEQ + 3
        self.first = self.stage(no_producer_job())
        self.assertEqual(json.loads(self.first.read_bytes())["seq"], self.second)
        self.fit_attempt(self.first, 0)
        self.closed = self.snapshot.read_bytes()
        table = fit.parse_text_strict(self.closed.decode("utf-8"))
        self.assertEqual(table.games, {cases.UID: self.second})
        self.assertEqual(table.last_seq, self.second)
        self.assertFalse(table.applied)
        self.assertFalse(fit.stored_values(table))

    def stage(self, job):
        raw = gate.prepare_receipt(**job)
        self.assertEqual(gate.validate_pending(**job, receipt=raw), raw)
        uid = job["plan"].game_uid
        folder = self.root / uid
        folder.mkdir()
        receipt = folder / post.RECEIPT
        receipt.write_bytes(raw)
        if job["exposure"] is not None:
            (folder / (post.EXPOSURE_NAME % uid)).write_bytes(job["exposure"])
        return receipt

    def fit_attempt(self, receipt, expected):
        uid = receipt.parent.name
        path = receipt.parent / (post.EXPOSURE_NAME % uid)
        argv = ["--snapshot", str(self.snapshot), "--receipt", str(receipt)]
        if path.exists():
            argv += ["--exposures", str(path)]
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = fit.main(argv)
        self.assertEqual(code, expected, out.getvalue())
        return out.getvalue()

    def test_end_second_equal_to_next_load_is_a_hold_even_after_redelivery(self):
        pending = self.stage(next_job(self.second))
        raw = pending.read_bytes()
        self.assertEqual(json.loads(raw)["game_id"], cases.RESTART)
        self.assertEqual(json.loads(raw)["seq"], self.second)
        exposure = pending.parent / (post.EXPOSURE_NAME % cases.RESTART)
        original = exposure.read_bytes()
        for delivery in (1, 2):
            with self.subTest(delivery=delivery):
                self.assertIn("LastSeq", self.fit_attempt(pending, 4))
                self.assertEqual(self.snapshot.read_bytes(), self.closed)
                self.assertEqual(pending.read_bytes(), raw)
                self.assertEqual(exposure.read_bytes(), original)
                self.assertFalse(list(pending.parent.glob("learn_all_receipt.*.json")))
                self.assertFalse(list(pending.parent.glob("learn_all.before.*.yaml")))
        self.assertIn("already closed", self.fit_attempt(self.first, 0))
        self.assertEqual(self.snapshot.read_bytes(), self.closed)

    def test_distinct_later_load_is_accepted_once_on_a_separate_history(self):
        # A separate synthetic run. Never repair, increment or retry a held seq.
        later = self.stage(next_job(cases.LOAD_SEQ + 4))
        self.fit_attempt(later, 0)
        after = self.snapshot.read_bytes()
        table = fit.parse_text_strict(after.decode("utf-8"))
        self.assertEqual(table.games, {cases.UID: self.second, cases.RESTART: cases.LOAD_SEQ + 4})
        self.assertEqual(table.last_seq, cases.LOAD_SEQ + 4)
        self.assertEqual(table.applied, {cases.RESTART + "|" + name + "|army.engage_line_permille"
                                         for name in ("steady", fit.ANY)})
        self.assertIn("already closed", self.fit_attempt(later, 0))
        self.assertEqual(self.snapshot.read_bytes(), after)


if __name__ == "__main__":
    unittest.main()
