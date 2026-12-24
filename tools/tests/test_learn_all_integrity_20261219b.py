"""Learning-pipeline integrity (ChatGPT round 3 triage, Code Monkey R6 A01/A02/A03/A04/A06; reviewer Sol).
A01 the promotion gate refuses a candidate that drops any scope entry (Own@/Enemy@/Style@) of an accepted knob.
A02 the fitter never writes the accepted snapshot: --snapshot is required and the accepted path is refused.
A03 a seat's knobs are unique by name within a record (the (game, seat, knob) key).
A04 a real step needs the game receipt; exposure-only runs are --dry-run only.
A06 a missing or empty exposure input is a writer failure (exit 5), never zero evidence."""
import contextlib
import hashlib
import io
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
sys.path.insert(0, HERE)
import fit_learn_all as f  # noqa: E402
import promote_learn_all as p  # noqa: E402
from fitter_receipt import promotion_args, receipt_for  # noqa: E402


def record(game, seq, knobs=None, seat="s1"):
    return {"game_id": game, "seq": seq, "seat": seat, "personality": "rush", "own_faction": "gdi", "main_target": "nod",
            "main_target_style": "boom", "enemies": [{"faction": "nod", "weight": 1}],
            "knobs": knobs if knobs is not None else [{"knob": "wave_role.frontline", "signal": 1.0}]}


def sha(path):
    with open(path, "rb") as handle:
        return hashlib.sha256(handle.read()).hexdigest()


class Base(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)
        self.snap = os.path.join(self.dir.name, "work.yaml")

    def write_exposure(self, name, records):
        path = os.path.join(self.dir.name, name + ".jsonl")
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            for rec in records:
                handle.write(json.dumps(rec) + "\n")
        return path

    def run_main(self, argv):
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = f.main(argv, test_unregistered_knobs=("wave_role.frontline",))
        return code, out.getvalue() + err.getvalue()


class PromotionScopeHistory(Base):
    """A01: the promotion gate checks every scope entry of every knob, not only the knob names."""

    def test_a_candidate_that_drops_an_own_scope_entry_is_refused(self):
        accepted = os.path.join(self.dir.name, "accepted.yaml")
        exp = self.write_exposure("g1", [record("g1", 1)])
        self.assertEqual(self.run_main(["--exposures", exp, "--snapshot", accepted, "--receipt", receipt_for([exp])])[0], 0)
        with open(accepted, encoding="utf-8") as handle:
            lines = handle.read().splitlines(keepends=True)
        own = [i for i, line in enumerate(lines) if "Own@" in line]
        self.assertTrue(own, "the accepted snapshot must carry an Own@ entry for this check to mean anything")
        candidate = os.path.join(self.dir.name, "cand", "learn_all.yaml")
        os.makedirs(os.path.dirname(candidate))
        with open(candidate, "w", encoding="utf-8", newline="\n") as handle:
            handle.write("".join(line for i, line in enumerate(lines) if i != own[0]))
        code = p.main(promotion_args(candidate, accepted))
        self.assertEqual(code, 3)
        with open(accepted, encoding="utf-8") as handle:
            self.assertIn("Own@", handle.read(), "the accepted file is untouched")


class AcceptedPathIsNeverWritten(Base):
    """A02: the fitter's only target is a working snapshot named on the command line."""

    def test_no_snapshot_argument_is_a_usage_error(self):
        exp = self.write_exposure("g1", [record("g1", 1)])
        with self.assertRaises(SystemExit) as ctx, contextlib.redirect_stderr(io.StringIO()):
            f.main(["--exposures", exp, "--receipt", receipt_for([exp])])
        self.assertEqual(ctx.exception.code, 2)

    def test_the_accepted_path_is_refused_and_its_bytes_are_untouched(self):
        before = sha(f.DEFAULT_SNAPSHOT) if os.path.exists(f.DEFAULT_SNAPSHOT) else None
        exp = self.write_exposure("g1", [record("g1", 1)])
        code, out = self.run_main(["--exposures", exp, "--snapshot", f.DEFAULT_SNAPSHOT, "--receipt", receipt_for([exp])])
        self.assertEqual(code, 2, out)
        self.assertIn("accepted snapshot", out)
        after = sha(f.DEFAULT_SNAPSHOT) if os.path.exists(f.DEFAULT_SNAPSHOT) else None
        self.assertEqual(before, after)

    def test_same_path_catches_spelling_and_hardlink_aliases(self):
        # A02 nit (Frontrunner, 8580eaba2): a spelling variant or a hardlink of the accepted file is the same file
        snap = f.DEFAULT_SNAPSHOT
        self.assertTrue(f.same_path(snap, os.path.join(os.path.dirname(snap), ".", os.path.basename(snap))))
        target = os.path.join(self.dir.name, "target.yaml")
        alias = os.path.join(self.dir.name, "alias.yaml")
        with open(target, "w", encoding="utf-8") as handle:
            handle.write("x")
        try:
            os.link(target, alias)
        except OSError:
            self.skipTest("hardlinks are not available on this file system")
        self.assertTrue(f.same_path(alias, target))
        self.assertFalse(f.same_path(target, os.path.join(self.dir.name, "other.yaml")))


class SeatKnobUniqueness(Base):
    """A03: one knob name appears at most once per seat record."""

    def test_a_knob_repeated_within_one_seat_is_refused_and_nothing_is_written(self):
        knobs = [{"knob": "wave_role.frontline", "signal": 1.0}, {"knob": "wave_role.frontline", "signal": 0.5}]
        exp = self.write_exposure("g1", [record("g1", 1, knobs=knobs)])
        code, out = self.run_main(["--exposures", exp, "--snapshot", self.snap, "--receipt", receipt_for([exp])])
        self.assertEqual(code, 5, out)
        self.assertIn("repeats a knob", out)
        self.assertFalse(os.path.exists(self.snap))

    def test_a_knob_entry_without_a_name_is_refused(self):
        exp = self.write_exposure("g1", [record("g1", 1, knobs=[{"signal": 1.0}])])
        code, out = self.run_main(["--exposures", exp, "--snapshot", self.snap, "--receipt", receipt_for([exp])])
        self.assertEqual(code, 5, out)
        self.assertFalse(os.path.exists(self.snap))


class RealStepNeedsReceipt(Base):
    """A04: exposure-only runs are --dry-run only; a real step needs the receipt of ONE valid game."""

    def test_exposure_only_real_run_is_refused_and_writes_nothing(self):
        exp = self.write_exposure("g1", [record("g1", 1)])
        code, out = self.run_main(["--exposures", exp, "--snapshot", self.snap])
        self.assertEqual(code, 5, out)
        self.assertIn("requires --receipt", out)
        self.assertFalse(os.path.exists(self.snap))

    def test_exposure_only_dry_run_is_allowed_and_writes_nothing(self):
        exp = self.write_exposure("g1", [record("g1", 1)])
        code, out = self.run_main(["--exposures", exp, "--snapshot", self.snap, "--dry-run"])
        self.assertEqual(code, 0, out)
        self.assertFalse(os.path.exists(self.snap))


class WriterFailureIsInvalidInput(Base):
    """A06: an empty or missing exposure file without a receipt is exit 5, never a silent zero-signal result."""

    def test_an_empty_exposure_file_is_refused_even_as_a_dry_run(self):
        exp = self.write_exposure("g1", [])
        code, out = self.run_main(["--exposures", exp, "--snapshot", self.snap, "--dry-run"])
        self.assertEqual(code, 5, out)
        self.assertIn("invalid input, not zero evidence", out)
        self.assertFalse(os.path.exists(self.snap))

    def test_a_missing_exposure_file_without_receipt_is_refused(self):
        missing = os.path.join(self.dir.name, "never_written.jsonl")
        code, out = self.run_main(["--exposures", missing, "--snapshot", self.snap, "--dry-run"])
        self.assertEqual(code, 5, out)
        self.assertIn("missing", out)


if __name__ == "__main__":
    unittest.main()
