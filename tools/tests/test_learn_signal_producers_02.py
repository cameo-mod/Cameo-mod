"""LEARN-SIGNAL-PRODUCERS-02: the two new producers write their signals while the rows are frozen, and no value moves."""
import contextlib
import io
import tempfile
import unittest
from pathlib import Path

import test_validate_learn_all_receipt_m906_v2 as inputs
import fit_learn_all as fitter
from fitter_receipt import receipt_for

HELD = ("harv.value_per_refinery", "prod_cap.surplus_permille")
ACTIVE = "army.engage_line_permille"


def parent_text():
    return "BotLearnAll:\n\tVersion: 1\n" + "".join(
        f"\tKnob@any__{key}:\n\t\tGlobal: 1100\n\t\tOwn@a: 1150\n\t\tEnemy@b: 1200\n\t\tStyle@rush: 1250\n"
        for key in HELD)


def records():
    rows = [inputs.evidence(index) for index in (1, 4)]
    for row in rows:
        row["knobs"].extend({"knob": key, "signal": 1.0} for key in HELD)
    return rows


class FrozenProducerTests(unittest.TestCase):
    def test_signals_written_value_unchanged(self):
        with tempfile.TemporaryDirectory() as work:
            snapshot = Path(work) / "learn_all.yaml"
            exposure = Path(work) / "exposure.jsonl"
            snapshot.write_text(parent_text(), encoding="utf-8")
            exposure.write_bytes(inputs.lines(records()))
            written = exposure.read_bytes()
            err = io.StringIO()
            args = ["--snapshot", str(snapshot), "--exposures", str(exposure),
                    "--receipt", receipt_for([str(exposure)])]
            with contextlib.redirect_stderr(err):
                self.assertEqual(fitter.main(args), 0)

            table = fitter.parse_text_strict(snapshot.read_bytes().decode("utf-8"))
            original = fitter.parse_text_strict(parent_text())
            for key in HELD:
                self.assertIn(key.encode("utf-8"), written)
                self.assertIn(key, err.getvalue())
                before, after = original.personalities["any"][key], table.personalities["any"][key]
                self.assertEqual((after.global_, after.own, after.enemy, after.style),
                                 (before.global_, before.own, before.enemy, before.style))

            self.assertEqual(exposure.read_bytes(), written, "the signals stay on disk for the released step")
            self.assertEqual({key.rsplit("|", 1)[-1] for key in table.applied}, {ACTIVE})


if __name__ == "__main__":
    unittest.main()
