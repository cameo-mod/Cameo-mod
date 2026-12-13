"""Offline tests for the learn_all post-game step: the order of the steps and the exit codes. The runner is a fake; no
process is started and no fitter runs."""
import contextlib
import io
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
OLD_UID = "11111111-2222-3333-4444-555555555555"


def leave_pending(logs):
    """A receipt left in place by an earlier run whose fit or retire did not finish (game OLD_UID)."""
    with open(os.path.join(logs, post.RECEIPT), "w", encoding="utf-8") as handle:
        handle.write(json.dumps({"receipt": "learn_all_game", "version": 1, "game_id": OLD_UID, "seq": 4}) + "\n")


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
        if "--retire" in args and code == 0:
            path = os.path.join(self.logs, post.RECEIPT)
            if os.path.exists(path):
                os.remove(path)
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

    def test_a_failed_retire_of_the_new_game_keeps_the_receipt(self):
        fake = FakeRun([0, 0, 1], self.logs)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 1)
        self.assertEqual(fake.names(), ["write_learn_all_receipt.py", "fit_learn_all.py",
                                        "write_learn_all_receipt.py --retire"])
        self.assertTrue(os.path.exists(os.path.join(self.logs, post.RECEIPT)))

    def test_a_pending_receipt_is_fitted_and_retired_before_the_new_game_is_judged(self):
        leave_pending(self.logs)
        fake = FakeRun([0, 0, 0, 0, 0], self.logs)
        code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 0)
        self.assertEqual(fake.names(), ["fit_learn_all.py", "write_learn_all_receipt.py --retire",
                                        "write_learn_all_receipt.py", "fit_learn_all.py",
                                        "write_learn_all_receipt.py --retire"])
        pending_fit = fake.calls[0]
        self.assertEqual(pending_fit[pending_fit.index("--receipt") + 1], os.path.join(self.logs, post.RECEIPT))
        self.assertEqual(pending_fit[pending_fit.index("--exposures") + 1],
                         os.path.join(self.logs, "learn_all_exposure_%s.jsonl" % OLD_UID))

    def test_a_pending_fit_that_fails_stops_before_the_new_game_is_judged(self):
        leave_pending(self.logs)
        fake = FakeRun([8], self.logs)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 8)
        self.assertEqual(fake.names(), ["fit_learn_all.py"])
        line = out.getvalue().strip()
        self.assertEqual(len(line.splitlines()), 1)
        self.assertIn(OLD_UID, line)
        self.assertIn("manual:", line)

    def test_a_pending_retire_that_fails_stops_before_the_new_game_is_judged(self):
        leave_pending(self.logs)
        fake = FakeRun([0, 1], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 1)
        self.assertEqual(fake.names(), ["fit_learn_all.py", "write_learn_all_receipt.py --retire"])

    def test_a_dry_run_does_not_recover_a_pending_receipt(self):
        leave_pending(self.logs)
        fake = FakeRun([], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            code = post.post_game(self.logs, None, fake, dry_run=True)
        self.assertEqual(code, 5)
        self.assertEqual(fake.calls, [])

    def test_an_unreadable_pending_receipt_stops_before_any_step(self):
        with open(os.path.join(self.logs, post.RECEIPT), "w", encoding="utf-8") as handle:
            handle.write("not json\n")
        fake = FakeRun([], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            code = post.post_game(self.logs, None, fake)
        self.assertEqual(code, 5)
        self.assertEqual(fake.calls, [])

    def log_lines(self):
        path = os.path.join(self.logs, post.LOG)
        if not os.path.exists(path):
            return []
        with open(path, encoding="utf-8") as handle:
            return handle.read().splitlines()

    def test_an_invalid_game_is_logged_as_a_writer_stop(self):
        fake = FakeRun([2], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            post.post_game(self.logs, None, fake)
        self.assertIn("post-game: stopped at writer exit 2 game=latest", self.log_lines())

    def test_a_failed_fit_is_logged_with_the_game(self):
        fake = FakeRun([0, 1], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            post.post_game(self.logs, None, fake)
        self.assertIn("post-game: stopped at fitter exit 1 game=%s" % UID, self.log_lines())

    def test_a_failed_retire_is_logged_with_the_game(self):
        fake = FakeRun([0, 0, 1], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            post.post_game(self.logs, None, fake)
        self.assertIn("post-game: stopped at retire exit 1 game=%s" % UID, self.log_lines())

    def test_a_fitted_game_is_logged_as_done(self):
        fake = FakeRun([0, 0, 0], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            post.post_game(self.logs, None, fake)
        self.assertIn("post-game: done game=%s fitted and retired" % UID, self.log_lines())

    def test_a_dry_run_is_logged_and_not_retired(self):
        fake = FakeRun([0, 0], self.logs)
        with contextlib.redirect_stdout(io.StringIO()):
            post.post_game(self.logs, None, fake, dry_run=True)
        self.assertIn("post-game: dry-run fitted game=%s, not retired" % UID, self.log_lines())

    def test_a_pending_fit_stop_is_one_line_with_the_game_and_is_logged(self):
        leave_pending(self.logs)
        fake = FakeRun([8], self.logs)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            post.post_game(self.logs, None, fake)
        line = out.getvalue().strip()
        self.assertEqual(len(line.splitlines()), 1)
        self.assertIn("post-game: stopped at fitter exit 8 game=%s" % OLD_UID, line)
        self.assertIn("manual:", line)
        self.assertIn(line, self.log_lines())

    def test_a_permanent_fitter_code_points_at_the_fitter_log_not_the_manual_command(self):
        leave_pending(self.logs)
        fake = FakeRun([5], self.logs)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            post.post_game(self.logs, None, fake)
        line = out.getvalue().strip()
        self.assertIn("stopped at fitter exit 5 game=%s" % OLD_UID, line)
        self.assertIn(os.path.join(self.logs, post.FIT_LOG), line)
        self.assertNotIn("manual:", line)

    def test_the_exposure_name_is_the_writers(self):
        writer = (ROOT / "tools/ai/write_learn_all_receipt.py").read_text(encoding="utf-8")
        self.assertIn(post.EXPOSURE_NAME, writer)


if __name__ == "__main__":
    unittest.main()
