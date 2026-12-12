"""Offline tests for the learn_all post-game step: the order of the steps and the exit codes. The runner is a fake; no
process is started and no fitter runs."""
import json
import os
import pathlib
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/ai"))
import post_game_learn_all as post  # noqa: E402

UID = "33333333-4444-5555-6666-777777777777"
START = "2026-12-12T10:00:00.1234567Z"


class FakeRun:
    """Scripted steps, one exit code per call. A successful judge call writes the receipt, as the real writer does."""

    def __init__(self, codes, logs, write_receipt=True):
        self.codes = list(codes)
        self.logs = logs
        self.write_receipt = write_receipt
        self.calls = []

    def __call__(self, args):
        self.calls.append(args)
        code = self.codes.pop(0)
        judging = args[0] == post.WRITER and "--retire" not in args
        if judging and code == 0 and self.write_receipt:
            path = os.path.join(self.logs, post.RECEIPT)
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(json.dumps({"receipt": "learn_all_game", "version": 1, "game_id": UID, "seq": 5}) + "\n")
        return code

    def names(self):
        return [os.path.basename(call[0]) + (" --retire" if "--retire" in call else "") for call in self.calls]


class PostGameTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.logs = tmp.name

    def test_invalid_game_stops_at_the_writer(self):
        fake = FakeRun([2], self.logs)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 2)
        self.assertEqual(fake.names(), ["write_learn_all_receipt.py"])

    def test_refused_key_stops_at_the_writer(self):
        fake = FakeRun([5], self.logs)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 5)
        self.assertEqual(fake.names(), ["write_learn_all_receipt.py"])

    def test_failed_fit_keeps_the_receipt_and_does_not_retire(self):
        fake = FakeRun([0, 1], self.logs)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 1)
        self.assertEqual(fake.names(), ["write_learn_all_receipt.py", "fit_learn_all.py"])

    def test_fitted_game_is_retired(self):
        fake = FakeRun([0, 0, 0], self.logs)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 0)
        self.assertEqual(fake.names(),
                         ["write_learn_all_receipt.py", "fit_learn_all.py", "write_learn_all_receipt.py --retire"])

    def test_the_fitter_gets_the_receipt_and_this_games_exposure_file(self):
        fake = FakeRun([0, 0, 0], self.logs)
        post.post_game(self.logs, None, fake)
        fit = fake.calls[1]
        self.assertEqual(fit[fit.index("--receipt") + 1], os.path.join(self.logs, post.RECEIPT))
        self.assertEqual(fit[fit.index("--exposures") + 1], os.path.join(self.logs, "learn_all_exposure_%s.jsonl" % UID))

    def test_the_game_key_goes_to_the_writer(self):
        fake = FakeRun([0, 0, 0], self.logs)
        post.post_game(self.logs, (UID, START), fake)
        self.assertEqual(fake.calls[0][2:], ["--game-key", UID, START])

    def test_dry_run_fits_but_does_not_retire(self):
        fake = FakeRun([0, 0], self.logs)
        code = post.post_game(self.logs, None, fake, dry_run=True)
        self.assertEqual(code, 0)
        self.assertEqual(fake.names(), ["write_learn_all_receipt.py", "fit_learn_all.py"])
        self.assertIn("--dry-run", fake.calls[1])

    def test_snapshot_is_passed_to_the_fitter(self):
        fake = FakeRun([0, 0, 0], self.logs)
        post.post_game(self.logs, None, fake, snapshot="snap.json")
        fit = fake.calls[1]
        self.assertEqual(fit[fit.index("--snapshot") + 1], "snap.json")

    def test_an_unreadable_receipt_after_the_writer_is_refused(self):
        fake = FakeRun([0], self.logs, write_receipt=False)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 5)
        self.assertEqual(fake.names(), ["write_learn_all_receipt.py"])


if __name__ == "__main__":
    unittest.main()
