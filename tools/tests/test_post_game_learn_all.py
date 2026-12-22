"""The closed legacy entry points refuse without reading or changing the game archive."""
import contextlib
import io
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/ai"))
import post_game_learn_all as post  # noqa: E402

UID = "33333333-4444-5555-6666-777777777777"
START = "2026-12-12T10:00:00.1234567Z"


class PostGameTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.logs = pathlib.Path(temp.name)
        self.snapshot = self.logs / "learn_all.yaml"
        self.snapshot.write_bytes(b"old snapshot")
        self.runner = Mock(side_effect=AssertionError("legacy workflow invoked a callback"))

    def assert_refused(self, call):
        before = {p.name: p.read_bytes() for p in self.logs.iterdir()}
        err, out = io.StringIO(), io.StringIO()
        with (contextlib.redirect_stderr(err), contextlib.redirect_stdout(out),
              patch("builtins.open", side_effect=AssertionError("legacy workflow accessed a file")),
              patch("io.open", side_effect=AssertionError("legacy workflow accessed a file"))):
            self.assertEqual(call(), 5)
        self.runner.assert_not_called()
        self.assertEqual(out.getvalue(), "")
        self.assertEqual(len(err.getvalue().splitlines()), 1)
        self.assertIn("refused legacy workflow", err.getvalue())
        self.assertEqual({p.name: p.read_bytes() for p in self.logs.iterdir()}, before)

    def test_latest_and_explicit_game_refuse_with_or_without_dry_run(self):
        for key in (None, (UID, START), ("invalid", "invalid")):
            for dry_run in (False, True):
                with self.subTest(key=key, dry_run=dry_run):
                    self.assert_refused(lambda: post.post_game(
                        str(self.logs), key, self.runner, str(self.snapshot), dry_run))

    def test_legacy_recovery_refuses_and_preserves_every_pending_receipt(self):
        receipt = self.logs / post.RECEIPT
        for contents in (b"not json\n",
                         b'{"receipt":"learn_all_game","version":1,"game_id":"g1","seq":4}\n'):
            receipt.write_bytes(contents)
            for dry_run in (False, True):
                with self.subTest(contents=contents, dry_run=dry_run):
                    self.assert_refused(lambda: post.recover_pending(
                        str(self.logs), self.runner, str(self.snapshot), dry_run))
                    self.assert_refused(lambda: post.post_game(
                        str(self.logs), (UID, START), self.runner, str(self.snapshot), dry_run))

    def test_cli_with_snapshot_and_game_key_still_refuses(self):
        args = [str(self.logs), "--snapshot", str(self.snapshot), "--game-key", UID, START, "--dry-run"]
        self.assert_refused(lambda: post.main(args, run=self.runner))

    def test_the_exposure_name_is_the_writers(self):
        writer = (ROOT / "tools/ai/write_learn_all_receipt.py").read_text(encoding="utf-8")
        self.assertIn(post.EXPOSURE_NAME, writer)


if __name__ == "__main__":
    unittest.main()
