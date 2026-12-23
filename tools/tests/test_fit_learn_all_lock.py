"""One writer for the learned snapshot (ARC2_VERIFY_01 item 10): tools/ai/fit_learn_all.py reads, steps and replaces the snapshot under an exclusive OS lock
and writes through a temp file with a unique name, so two fitters started together can neither lose a game nor clobber each other's temp file."""
import contextlib
import io
import json
import os
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
FITTER = os.path.join(HERE, "..", "ai", "fit_learn_all.py")
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import fit_learn_all as fit  # noqa: E402
import sys as _sys
_sys.path.insert(0, __import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fitter_receipt import receipt_for  # noqa: E402


def record(game, seq, signal=0.5):
    return {"game_id": game, "seq": seq, "seat": "s1", "personality": "rush", "own_faction": "gdi", "main_target": "nod", "main_target_style": None,
            "enemies": [{"faction": "nod", "weight": 1}], "knobs": [{"knob": "army.engage_line_permille", "signal": signal}]}


class LockTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.snapshot = os.path.join(self.tmp.name, "learn_all.yaml")
        self.wait = fit.LOCK_WAIT_SECONDS
        self.addCleanup(lambda: setattr(fit, "LOCK_WAIT_SECONDS", self.wait))

    def exposure(self, game, seq, signal=0.5):
        folder = os.path.join(self.tmp.name, game)
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(folder, "exposure.jsonl")
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(json.dumps(record(game, seq, signal)) + "\n")
        return path

    def run_here(self, game, seq):
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            exp = self.exposure(game, seq)
            code = fit.main(["--exposures", exp, "--snapshot", self.snapshot, "--receipt", receipt_for([exp])])
        return code, out.getvalue()

    def test_a_second_fitter_is_refused_while_the_lock_is_held_and_changes_nothing(self):
        self.assertEqual(self.run_here("g1", 1)[0], 0)
        with open(self.snapshot, encoding="utf-8") as handle:
            text = handle.read()
        fit.LOCK_WAIT_SECONDS = 0.3
        held = fit.acquire_lock(self.snapshot + ".lock", 0)
        try:
            code, out = self.run_here("g2", 2)
        finally:
            fit.release_lock(held)
        self.assertEqual(code, 8, out)
        self.assertIn("another fitter holds", out)
        with open(self.snapshot, encoding="utf-8") as handle:
            self.assertEqual(handle.read(), text)
        self.assertFalse(os.path.exists(os.path.join(self.tmp.name, "g2", "learn_all.before.g2.yaml")), "nothing was written, not even the before copy")
        code, out = self.run_here("g2", 2)
        self.assertEqual(code, 0, "the same game runs once the lock is free: " + out)

    def test_the_lock_is_released_after_every_exit_path(self):
        self.assertEqual(self.run_here("g1", 1)[0], 0)
        self.assertEqual(self.run_here("g1", 1)[0], 0, "already closed")
        self.assertEqual(self.run_here("g0", 0)[0], 4, "refused by game order")
        with open(self.snapshot, "w", encoding="utf-8") as handle:
            handle.write("not a snapshot\n")
        self.assertEqual(self.run_here("g3", 3)[0], 6, "refused: invalid snapshot")
        fit.release_lock(fit.acquire_lock(self.snapshot + ".lock", 0))

    def test_fitters_started_together_lose_no_game_and_leave_no_temp_file(self):
        games = [("g%d" % i, i) for i in range(1, 9)]
        procs = [subprocess.Popen([sys.executable, FITTER, "--exposures", self.exposure(g, seq), "--snapshot", self.snapshot, "--receipt", receipt_for([self.exposure(g, seq)])],
                                  stdout=subprocess.PIPE, stderr=subprocess.STDOUT) for g, seq in games]
        codes = {}
        for (game, _), proc in zip(games, procs):
            out, _ = proc.communicate(timeout=120)
            codes[game] = proc.returncode
            self.assertIn(proc.returncode, (0, 4), out.decode("utf-8", "replace"))
        with open(self.snapshot, encoding="utf-8") as handle:
            table = fit.parse_text_strict(handle.read())
        accepted = {g for g, code in codes.items() if code == 0}
        self.assertTrue(accepted)
        self.assertEqual(set(table.games), accepted, "every fitter that reported success is in the snapshot: no lost update")
        self.assertEqual({k.split("|")[0] for k in table.applied}, accepted)
        self.assertEqual(table.last_seq, max(seq for g, seq in games if g in accepted))
        self.assertEqual([f for f in os.listdir(self.tmp.name) if f.endswith(".tmp")], [])


if __name__ == "__main__":
    unittest.main()
