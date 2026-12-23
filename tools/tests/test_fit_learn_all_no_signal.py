"""No-signal learning (user ruling 2026-11-29) in the shared fitter tools/ai/fit_learn_all.py: a valid game without evidence is closed (game count +1) with
every estimate and every observation key untouched; a neutral signal is an observation, a missing one is not; games without evidence never change the rate."""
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
import sys as _sys
_sys.path.insert(0, __import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fitter_receipt import receipt_for  # noqa: E402

KNOB = "raid.start_tick"


def record(game, seq, signal, knob=KNOB, seat="s1", own="gdi", enemy="nod", style=None, personality="rush"):
    return {"game_id": game, "seq": seq, "seat": seat, "personality": personality, "own_faction": own, "main_target": enemy,
            "main_target_style": style, "enemies": [{"faction": enemy, "weight": 1}], "knobs": [{"knob": knob, "signal": signal}]}


class Workdir:
    def __init__(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.snapshot = os.path.join(self.tmp.name, "learn_all.yaml")

    def run(self, records, name="exposure.jsonl"):
        path = os.path.join(self.tmp.name, name)
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            for rec in records:
                handle.write(json.dumps(rec) + "\n")
        out, err = io.StringIO(), io.StringIO()
        argv = ["--exposures", path, "--snapshot", self.snapshot]
        if records:
            argv += ["--receipt", receipt_for([path])]
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = fit.main(argv, test_unregistered_knobs=(KNOB,))
        return code, out.getvalue() + err.getvalue()

    def text(self):
        with open(self.snapshot, encoding="utf-8") as handle:
            return handle.read()

    def table(self):
        return fit.parse_text_strict(self.text())

    def log(self):
        with open(os.path.join(self.tmp.name, "learn_all_fit.log"), encoding="utf-8") as handle:
            return handle.read()

    def close(self):
        self.tmp.cleanup()


class NoSignalTest(unittest.TestCase):
    def setUp(self):
        self.w = Workdir()
        self.addCleanup(self.w.close)

    def test_a_game_without_evidence_is_closed_and_nothing_else_changes(self):
        self.assertEqual(self.w.run([record("g1", 1, 0.5)])[0], 0)
        before = self.w.table()
        code, out = self.w.run([record("g2", 2, None)])
        self.assertEqual(code, 0, out)
        self.assertIn("no signal", out)
        after = self.w.table()
        self.assertEqual(after.games, {"g1": 1, "g2": 2}, "the game count advances")
        self.assertEqual(after.last_seq, 2)
        self.assertEqual(after.applied, before.applied, "the observation count does not")
        self.assertEqual(fit.stored_values(after), fit.stored_values(before), "no estimate moves")
        self.assertIn("CLOSED_NO_SIGNAL seq=2 steps=0 moved=0 missing=1 games=2", self.w.log())

    def test_a_game_without_evidence_does_not_write_the_superseded_key_seed(self):
        # S11 (master 3079aadda) seeds a renamed knob from its old key "written only with a step". A no-signal close is not a step.
        new = "army.engage_line_permille"
        olds = fit.SEED_FROM[new]
        # The old key is superseded, so the fitter holds its signals (M9.01): the snapshot of game 1 is written here, not trained.
        with open(self.w.snapshot, "w", encoding="utf-8", newline="\n") as handle:
            handle.write("BotLearnAll:\n\tVersion: 1\n\tLastSeq: 1\n\tGames:\n\t\tg1: 1\n\tKnob@any__%s:\n\t\tGlobal: 1180\n" % olds[0])
        before = self.w.table()
        self.assertNotIn(new, before.personalities["any"], "game 1 seeds nothing: the old key did not exist before its own step")
        code, out = self.w.run([record("g2", 2, None)])
        self.assertEqual(code, 0, out)
        after = self.w.table()
        self.assertEqual(after.games, {"g1": 1, "g2": 2})
        self.assertEqual(fit.stored_values(after), fit.stored_values(before), "no estimate moves and none is added")
        self.assertNotIn(new, after.personalities["any"])
        self.assertIn("CLOSED_NO_SIGNAL seq=2 steps=0 moved=0 missing=1 games=2", self.w.log())
        self.assertEqual(self.w.run([record("g3", 3, 0.5)])[0], 0)
        self.assertIn(new, self.w.table().personalities["any"], "the next game with a step writes the seed")

    def test_a_first_game_without_evidence_makes_a_valid_snapshot_with_no_estimates(self):
        code, out = self.w.run([record("g1", 7, None)])
        self.assertEqual(code, 0, out)
        table = self.w.table()
        self.assertEqual((table.games, table.last_seq, table.applied, table.personalities), ({"g1": 7}, 7, set(), {}))

    def test_a_never_used_parameter_stays_exact_over_many_games_and_the_rate_is_not_reduced(self):
        self.assertEqual(self.w.run([record("g0", 0, 0.5)])[0], 0)
        start = fit.stored_values(self.w.table())
        for i in range(1, 41):
            self.assertEqual(self.w.run([record("g%d" % i, i, None)])[0], 0)
        self.assertEqual(fit.stored_values(self.w.table()), start)
        self.assertEqual(len(self.w.table().games), 41)
        self.assertEqual(self.w.run([record("g41", 41, 0.5)])[0], 0)
        with_gap = fit.stored_values(self.w.table())

        other = Workdir()
        self.addCleanup(other.close)
        other.run([record("g0", 0, 0.5)])
        other.run([record("g41", 41, 0.5)])
        self.assertEqual(with_gap, fit.stored_values(other.table()), "forty games without evidence change neither the estimate nor the size of the next step")

    def test_a_replay_is_recognised_and_a_closed_game_cannot_get_a_signal_later(self):
        self.w.run([record("g1", 1, None)])
        text = self.w.text()
        code, out = self.w.run([record("g1", 1, None)])
        self.assertEqual(code, 0, out)
        self.assertIn("already closed", out)
        self.assertEqual(self.w.text(), text, "no double count on a duplicate or a restart")
        self.assertEqual(self.w.log().count("CLOSED_NO_SIGNAL"), 1)
        code, out = self.w.run([record("g1", 1, 0.5)])
        self.assertEqual(code, 7, out)
        self.assertEqual(self.w.text(), text)
        code, out = self.w.run([record("g1", 2, None)])
        self.assertEqual(code, 5, "the same game under another seq is refused")

    def test_a_closed_game_holds_its_place_in_the_game_order(self):
        self.w.run([record("g5", 5, None)])
        code, out = self.w.run([record("g4", 4, 0.5)])
        self.assertEqual(code, 4, out)
        self.assertEqual(self.w.table().games, {"g5": 5})

    def test_positive_negative_neutral_and_missing_are_four_different_things(self):
        def after(signal):
            w = Workdir()
            self.addCleanup(w.close)
            w.run([record("g0", 0, 0.0)])
            base = w.table()
            w.run([record("g1", 1, signal)])
            return base, w.table()

        base, up = after(0.5)
        self.assertGreater(up.find("rush", KNOB).global_, base.find("rush", KNOB).global_)
        base, down = after(-0.5)
        self.assertLess(down.find("rush", KNOB).global_, base.find("rush", KNOB).global_)
        base, neutral = after(0.0)
        self.assertEqual(fit.stored_values(neutral), fit.stored_values(base), "a neutral observation moves nothing")
        self.assertIn("g1|rush|" + KNOB, neutral.applied, "but it is an observation")
        base, missing = after(None)
        self.assertEqual(fit.stored_values(missing), fit.stored_values(base))
        self.assertNotIn("g1|rush|" + KNOB, missing.applied, "a missing signal is not an observation")
        self.assertIn("g1", missing.games)

    def test_one_knob_with_evidence_and_one_without_in_the_same_game(self):
        rec = record("g1", 1, 0.5)
        rec["knobs"].append({"knob": "allin.ratio", "signal": None})
        self.assertEqual(self.w.run([rec])[0], 0)
        table = self.w.table()
        self.assertIsNone(table.personalities.get("rush", {}).get("allin.ratio"), "no entry is made for the knob without evidence")
        self.assertEqual({k.split("|")[2] for k in table.applied}, {KNOB})
        self.assertIn("APPLIED seq=1 steps=2 ", self.w.log())
        self.assertIn(" missing=1 ", self.w.log())

    def test_only_the_scopes_of_the_game_are_touched(self):
        self.w.run([record("g1", 1, 0.5, own="gdi", enemy="nod", style="boom")])
        axes = self.w.table().find("rush", KNOB)
        self.assertEqual((set(axes.own), set(axes.enemy), set(axes.style)), ({"gdi"}, {"nod"}, {"boom"}))
        before = fit.stored_values(self.w.table())
        self.w.run([record("g2", 2, 0.5, own="allies", enemy="soviet")])
        after = fit.stored_values(self.w.table())
        for key in before:
            if key[2] in ("Own@gdi", "Enemy@nod", "Style@boom"):
                self.assertEqual(after[key], before[key], "a faction or style that was not in the game is not treated as observed: %r" % (key,))

    def test_a_step_is_bounded_whatever_the_signal(self):
        def step(signal):
            w = Workdir()
            self.addCleanup(w.close)
            w.run([record("g1", 1, signal)])
            return fit.stored_values(w.table())

        self.assertEqual(step(50.0), step(1.0))
        self.assertEqual(step(-50.0), step(-1.0))
        for value in list(step(1.0).values()) + list(step(-1.0).values()):
            self.assertTrue(fit.STORE_MIN <= value <= fit.STORE_MAX)

    def test_an_invalid_game_is_neither_learned_nor_counted(self):
        self.w.run([record("g1", 1, 0.5)])
        text = self.w.text()
        for bad in ([record("g2", 2, None), record("g3", 2, None, seat="s2")],
                    [record("g2", "two", None)],
                    [record("g2", 2, None), record("g2", 2, None)],
                    [record("bad id", 2, None)]):
            code, out = self.w.run(bad)
            self.assertNotEqual(code, 0, out)
            self.assertEqual(self.w.text(), text)

    def test_an_invocation_without_records_closes_nothing(self):
        code, out = self.w.run([])
        self.assertEqual(code, 5, out)
        self.assertIn("exposure", out)
        self.assertFalse(os.path.exists(self.w.snapshot), "no game id, so no game can be closed")


if __name__ == "__main__":
    unittest.main()
