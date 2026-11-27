"""UNIT-EFFECT-01: the design simulator reproduces its pinned result, and the DEV centre learner steps incrementally."""
import hashlib
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import fit_unit_effect_centres as fit  # noqa: E402

SIM = pathlib.Path(__file__).resolve().parents[1] / "ai" / "unit_effect_sim.py"


def test_the_simulator_is_the_pinned_script_and_reproduces_its_csv(tmp_path):
    # design 4b66333a section 6: script 757f5e55 (0d26e6cb + the --noise flag), 200 seeds at noise 0.8 -> unit_effect_sim_01.csv ffac131b
    assert hashlib.sha256(SIM.read_bytes()).hexdigest().startswith("757f5e55")
    out = tmp_path / "sim.csv"
    subprocess.run([sys.executable, "-I", "-B", str(SIM), "--seeds", "200", "--csv", str(out)], check=True, capture_output=True)
    assert hashlib.sha256(out.read_bytes()).hexdigest().startswith("ffac131b")


def _row(seat, own, enemies, totals, personality="tech", tick=3000):
    t = "|".join(f"{n}:{d}:{x}" for n, d, x in totals)
    return f"{tick},{seat},ub_unit_effect_total,,,own={own};personality={personality};enemies={'|'.join(enemies)};main=;totals={t}"


def test_one_game_steps_every_scope_from_the_global_value(tmp_path):
    csv = tmp_path / "g1" / "unit_roll.csv"
    csv.parent.mkdir()
    # tank: 2x the average damage per exposed cost, rifle: 0.5x; both above K = 4000 credits of exposure
    csv.write_text("\n".join([
        _row(0, "allies", ["soviet", "soviet", ""], [("tank", 20, 1), ("rifle", 1, 1)], tick=1500),
        _row(0, "allies", ["soviet", "soviet", ""], [("tank", 80_000_000, 10_000_000), ("rifle", 10_000_000, 10_000_000), ("scout", 5, 1000)]),
    ]) + "\n", encoding="utf-8")
    state = fit.new_state()
    detail = fit.last_totals(csv)["0"]
    assert fit.apply_seat(state, detail) == 2, "scout is under K and takes no step; only the last row of the seat counts"
    tab = state["tables"]["tech"]
    up, down = 1000 * (2.0 ** 0.05), 1000 * (0.5 ** 0.05)
    # the reference counts every type, the scout included: sum D / sum X = 90000005 / 20001000 (about 4.5); tank z = 8 / ref (1.78), rifle z = 1 / ref (0.22) -> clamped 0.5
    ref = 90_000_005 / 20_001_000
    assert abs(tab["Global"]["tank"] - 1000 * (8 / ref) ** 0.05) < 1e-9
    assert abs(tab["Global"]["rifle"] - down) < 1e-9
    assert tab["Own"]["allies"]["tank"] == tab["Global"]["tank"], "a new own value starts at the pre-step global value"
    assert list(tab["Enemy"]) == ["soviet"], "one step per distinct public enemy faction; unknown factions take none"
    assert "scout" not in tab["Global"]
    assert tab["Style"] == {}, "no style label yet: S_obs takes no step"
    assert down < 1000 < up


def test_the_state_round_trips_and_a_game_is_never_stepped_twice(tmp_path):
    csv = tmp_path / "g1" / "unit_roll.csv"
    csv.parent.mkdir()
    csv.write_text(_row(2, "soviet", ["allies"], [("v2", 50_000_000, 5_000_000), ("e1", 5_000_000, 5_000_000)]) + "\n", encoding="utf-8")
    state_file = tmp_path / "centres.yaml"
    assert fit.main([str(tmp_path), "--state", str(state_file), "--write"]) == 0
    first = state_file.read_text(encoding="utf-8")
    assert "UnitEffectCentres:\n\tTable@tech:\n\t\tGlobal:\n" in first
    assert fit.main([str(tmp_path), "--state", str(state_file), "--write"]) == 0
    assert state_file.read_text(encoding="utf-8").split("\n", 2)[2] == first.split("\n", 2)[2], "the second run finds the game processed and changes no value"
    loaded = fit.load(state_file)
    assert round(loaded["tables"]["tech"]["Enemy"]["allies"]["v2"]) == round(1000 * (10 / 5.5) ** 0.05)


def test_values_stay_inside_the_clamp_over_many_games():
    state = fit.new_state()
    detail = fit.parse_detail("own=allies;personality=;enemies=soviet;main=;totals=a:100000000:5000000|b:1:5000000")
    for _ in range(500):
        fit.apply_seat(state, detail)
    tab = state["tables"]["any"]
    assert tab["Global"]["a"] == 2000 and tab["Global"]["b"] == 500
