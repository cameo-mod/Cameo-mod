"""UNIT-EFFECT-01 + UNIT-EFFECT-PORT: the design simulator reproduces its pinned result; the game evidence becomes LEARN-ALL-02 exposure records (knobs
unit_effect.<type>) that the one LearnAll learner steps incrementally (fit_unit_effect_centres.py is retired, Opus R2)."""
import hashlib
import json
import math
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import fit_learn_all as la  # noqa: E402
import os as _os
import sys as _sys
_sys.path.insert(0, _os.path.dirname(_os.path.abspath(__file__)))
from fitter_receipt import receipt_for  # noqa: E402
import unit_effect_exposure as ue  # noqa: E402

WAVE_FIXTURES = ("wave_role.frontline", "wave_role.support")  # fixture keys without a registry row (M9.01 admission)

SIM = pathlib.Path(__file__).resolve().parents[1] / "ai" / "unit_effect_sim.py"


def test_the_simulator_is_the_pinned_script_and_reproduces_its_csv(tmp_path):
    # design 4b66333a section 6: script 757f5e55 (0d26e6cb + the --noise flag), 200 seeds at noise 0.8 -> unit_effect_sim_01.csv ffac131b
    assert hashlib.sha256(SIM.read_bytes()).hexdigest().startswith("757f5e55")
    out = tmp_path / "sim.csv"
    subprocess.run([sys.executable, "-I", "-B", str(SIM), "--seeds", "200", "--csv", str(out)], check=True, capture_output=True)
    assert hashlib.sha256(out.read_bytes()).hexdigest().startswith("ffac131b")


def _row(seat, own, enemies, totals, personality="tech", main="", tick=3000):
    # (type, D, X) gets N = 5 exposures; (type, D, X, N) sets N; N = None writes the pre-N three-field form
    t = "|".join(":".join(str(v) for v in ((*e, 5) if len(e) == 3 else (e if e[3] is not None else e[:3]))) for e in totals)
    return f"{tick},{seat},ub_unit_effect_total,,,own={own};personality={personality};enemies={'|'.join(enemies)};main={main};totals={t}"


def test_the_last_row_of_each_seat_becomes_one_exposure_record_with_bounded_signals():
    lines = [
        _row(0, "allies", ["soviet", "soviet", ""], [("tank", 20, 1), ("rifle", 1, 1)], tick=1500),
        _row(0, "allies", ["soviet", "soviet", ""], [("tank", 80_000_000, 10_000_000), ("rifle", 10_000_000, 10_000_000), ("scout", 5, 1000), ("lone", 0, 4_000_000, 2), ("old", 0, 4_000_000, None)], main="soviet"),
        _row(1, "soviet", ["allies"], [("v2", 1, 1)], personality=""),
    ]
    recs = ue.records(lines, "g1", 7)
    assert [r["seat"] for r in recs] == ["seat_0", "seat_1"]
    r = recs[0]
    assert (r["game_id"], r["seq"], r["personality"], r["own_faction"], r["main_target"]) == ("g1", 7, "tech", "allies", "soviet"), "only the last row of the seat counts"
    assert r["enemies"] == [{"faction": "soviet", "weight": 1}] * 2 + [{"faction": None, "weight": 1}], "one entry per enemy PLAYER; Random = no faction"
    assert r["main_target_style"] is None, "no observed-style classifier yet: S_obs takes no step"
    sig = {k["knob"]: k["signal"] for k in r["knobs"]}
    # the reference counts every type, below the floors included: sum D / sum X = 90000005 / 28001000; tank y = 8 / ref, rifle y = 1 / ref -> clipped 0.5
    ref = 90_000_005 / 28_001_000
    assert 8 / ref > 2 and sig["unit_effect.tank"] == 1.0, "y = 8 / ref (about 2.49) clipped to 2: the full bounded step (the unclipped path: the end-to-end test)"
    assert sig["unit_effect.rifle"] == -1.0
    assert sig["unit_effect.scout"] is None, "under K = 4000 credits of exposure: no evidence, never a zero step"
    assert sig["unit_effect.lone"] is None, "K met but only 2 distinct exposures (N >= 3, Opus deviation 3 ruling)"
    assert sig["unit_effect.old"] is None, "a row without TotalN carries no evidence"
    assert recs[1]["personality"] == "any" and recs[1]["knobs"] == [{"knob": "unit_effect.v2", "signal": None}]


def test_one_game_steps_the_learn_all_knobs_once_and_never_twice(tmp_path):
    lines = [_row(2, "soviet", ["allies"], [("v2", 50_000_000, 5_000_000), ("e1", 5_000_000, 5_000_000)], main="allies")]
    exp = tmp_path / "exposure.jsonl"
    roll = tmp_path / "unit_roll.csv"
    roll.write_text("\n".join(lines) + "\n", encoding="utf-8")
    assert ue.main(["--unit-roll", str(roll), "--game-id", "g1", "--seq", "1", "--out", str(exp)]) == 0
    snap = tmp_path / "learn_all.yaml"
    assert la.main(["--exposures", str(exp), "--snapshot", str(snap), "--receipt", receipt_for([str(exp)])]) == 0
    table = la.parse_text(snap.read_text(encoding="utf-8"))
    v2 = table.find("tech", "unit_effect.v2")
    up = la.step_next(1000, math.log2(min(2.0, (10 / 5.5))))
    assert v2.global_ == up and v2.own == {"soviet": up} and v2.enemy == {"allies": up}, "G, F_own and E step from the global value; S_obs (no style) takes none"
    assert table.find("any", "unit_effect.e1").global_ < 1000 < up
    first = snap.read_text(encoding="utf-8")
    assert la.main(["--exposures", str(exp), "--snapshot", str(snap), "--receipt", receipt_for([str(exp)])]) == 0
    assert snap.read_text(encoding="utf-8") == first, "the same game is never stepped twice"


def test_the_centres_stay_inside_the_store_clamp_over_many_games(tmp_path):
    table = la.Table()
    for n in range(400):
        recs = ue.records([_row(0, "allies", ["soviet"], [("a", 100_000_000, 5_000_000), ("b", 1, 5_000_000)])], f"g{n}", n)
        la.apply_records(table, f"g{n}", recs)
    assert table.find("tech", "unit_effect.a").global_ <= la.STORE_MAX and table.find("tech", "unit_effect.b").global_ >= la.STORE_MIN
    assert table.find("tech", "unit_effect.a").global_ > 2000, "the store is wide; the centre clamp 500..2000 applies once, on read (UnitEffectKnobs.Centre)"


def _wave(seat, personality="tech", own="soviet", seq=1, game="g1"):
    return {"game_id": game, "seq": seq, "seat": seat, "personality": personality, "own_faction": own, "main_target": "allies", "main_target_style": None,
            "enemies": [{"faction": "allies", "weight": 1}], "knobs": [{"knob": "wave_role.frontline", "signal": 0.5}]}


def test_one_fit_run_per_game_takes_every_knob_of_the_game_through_merge(tmp_path):
    roll = tmp_path / "unit_roll.csv"
    roll.write_text(_row(2, "soviet", ["allies"], [("v2", 50_000_000, 5_000_000), ("e1", 5_000_000, 5_000_000)], main="allies") + "\n", encoding="utf-8")
    base = tmp_path / "learn_all_exposure.jsonl"
    base.write_text(json.dumps(_wave("seat_2")) + "\n", encoding="utf-8")
    ours, merged, snap = tmp_path / "ue.jsonl", tmp_path / "merged.jsonl", tmp_path / "learn_all.yaml"
    assert ue.main(["--unit-roll", str(roll), "--game-id", "g1", "--seq", "1", "--out", str(ours)]) == 0
    assert la.main(["--exposures", str(base), str(ours), "--snapshot", str(snap), "--receipt", receipt_for([str(base)])]) == 5, "the same seat in two files of one run is refused: hence --merge"
    assert ue.main(["--unit-roll", str(roll), "--game-id", "g1", "--seq", "1", "--out", str(merged), "--merge", str(base)]) == 0
    recs = [json.loads(x) for x in merged.read_text(encoding="utf-8").splitlines()]
    assert len(recs) == 1 and [k["knob"] for k in recs[0]["knobs"]] == ["wave_role.frontline", "unit_effect.e1", "unit_effect.v2"]
    assert la.main(["--exposures", str(merged), "--snapshot", str(snap), "--receipt", receipt_for([str(merged)])], test_unregistered_knobs=WAVE_FIXTURES) == 0
    table = la.parse_text(snap.read_text(encoding="utf-8"))
    assert table.find("tech", "wave_role.frontline") is not None and table.find("tech", "unit_effect.v2") is not None, "both knobs of the game in ONE fit run"
    late = tmp_path / "late.jsonl"
    late.write_text(json.dumps(dict(_wave("seat_2"), knobs=[{"knob": "wave_role.support", "signal": 0.5}])) + "\n", encoding="utf-8")
    assert la.main(["--exposures", str(late), "--snapshot", str(snap), "--receipt", receipt_for([str(late)])], test_unregistered_knobs=WAVE_FIXTURES) == 7, "a later run that adds a knob to a closed game is refused"


def test_merge_refuses_a_key_mismatch(tmp_path):
    roll = tmp_path / "unit_roll.csv"
    roll.write_text(_row(2, "soviet", ["allies"], [("v2", 50_000_000, 5_000_000)]) + "\n", encoding="utf-8")
    base = tmp_path / "base.jsonl"
    base.write_text(json.dumps(_wave("seat_2", personality="rush")) + "\n", encoding="utf-8")
    assert ue.main(["--unit-roll", str(roll), "--game-id", "g1", "--seq", "1", "--out", str(tmp_path / "m.jsonl"), "--merge", str(base)]) == 5,         "a seat trained under one personality key and read under another is refused"
