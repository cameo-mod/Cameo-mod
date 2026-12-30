"""Live roster contracts and negative controls for the static-only classifier."""
from argparse import Namespace
from collections import Counter
from copy import deepcopy
import json
from pathlib import Path
import sys

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "balance"))
import class_membership as cm
import defense_model as dm
import defense_report as dr
from miniyaml import Node

AGT = "td_gdi_advancedguardtower"
SAM = "td_nod_samsite"
GUARD = "td_gdi_guardtower"
RAIL = "asianalliance_railtower"


@pytest.fixture(scope="module")
def live():
    sites = dm.load_sites()
    return sites, dm.load_anchors(sites)


def report(live, mode="check_band", prefix=None, rates=None, role=None):
    args = Namespace(actor_prefix=[prefix] if prefix else [], faction=[], rates=rates or {}, role=role)
    return dr.build_report(mode, *live, args)


def test_reconcile_live_roster(live):
    sites, registry = live
    assert len(sites) == 234
    assert Counter(s["route"] for s in sites.values()) == {
        "direct-screen": 71, "separate": 102, "excluded": 42, "nonstandard": 19}
    assert sum(s["tagged"] for s in sites.values()) == 155
    direct = [s for s in sites.values() if s["route"] == dm.DIRECT]
    assert sum(s["tagged"] for s in direct) == 62
    assert sum(not s["ledger"] for s in direct) == 5
    assert sites["army_aa_turret"]["reason"] == "missing ledger"
    assert sites["scrin_photon_cannon"]["status"] == "screen"
    assert sites["scrin_neutron_spire"]["reason"] == "piercing"
    assert sites["scrin_buzzer_hive"]["reason"] == "indirect"
    assert sites["china_bunker"]["reason"] == "garrison"
    assert sites["brik"]["ledger_id"] == "BRIK"
    assert sites["zerg_creepcolony_defense"]["status"] == "pending"
    assert all("speed" not in s for s in sites.values())
    assert len(registry["anchors"]) == 7
    assert registry["primary"]["dual"] == AGT and registry["primary"]["air"] == SAM


@pytest.mark.parametrize("tag", ["BasicDefense", "AdvancedDefense", "Defense", "Anti-Air Defense",
                                 "Super_Defense", "Bunker"])
def test_mobile_contract_and_overrides(tag):
    design = {"subtype": tag}
    assert cm.is_defense_tag(design)
    assert cm.classify(design) == (None, "not-a-unit")
    assert cm.classify_defense(design, "air") == ("air", "roster")
    design["class_anchor"] = "manual"
    assert cm.classify(design) == ("manual", "explicit")
    assert cm.classify_defense(design, "air") == ("manual", "conflict")


def test_duplicate_scope(tmp_path):
    for file, key in [("a", "X"), ("b", "x")]:
        (tmp_path / f"{file}.json").write_text(json.dumps({"sections": {"infantry": {key: {}}}}))
    assert not dm.join_ledgers(tmp_path, {})
    with pytest.raises(ValueError, match="duplicate defense ID"):
        dm.join_ledgers(tmp_path, {"x": {}})
    path = tmp_path / "dup.csv"
    path.write_text("actor,route,role,weapons\nx,separate,support,\nx,separate,support,\n")
    with pytest.raises(ValueError, match="repeated"):
        dm.load_roster(path)


def test_charge_floor_uses_only_base_slot(live):
    sites, _ = live
    for key, ticks, shots in [(RAIL, 210, 5), ("ra1_soviets_teslacoil", 131, 3),
                              ("ra2_soviets_teslacoil", 95, 1)]:
        assert sites[key]["cadence"] == {"min_cycle_ticks": ticks, "shots": shots}
        assert sites[key]["status"] == "pending"


def test_live_identity_and_supply(live):
    sites, registry = live
    for actor, spec in registry["anchors"].items():
        base = sites[actor]
        for rate in (0, 4):
            score = dm.price(base, base, spec["targets"], registry["targets"], rate, rate)
            assert score["modeled_price"] == pytest.approx(spec["cost"])
            assert score["ratio"] == score["versus_current"] == pytest.approx(1)
            assert score["power_share"] == -rate * spec["power"]
    assert sites[AGT]["tier_source"] == "manual" and sites[AGT]["tier"] == 1
    assert sites["scrin_storm_column"]["tier_source"] == "derived"
    assert sites[AGT]["output"]["Heavy"] == pytest.approx(
        dict(burst=2, cycle_ticks=50, range_wu=8772, flat_dps=22680, maxhp_pct_s=0.53), abs=1e-10)
    assert sites[GUARD]["output"]["Helicopter"]["flat_dps"] > 0
    assert set(registry["anchors"][GUARD]["targets"]) == {"Flak"}


def test_mixed_keeps_distinct_domains_and_tier(live):
    sites, registry = live
    base = sites[AGT]
    other = deepcopy(base)
    other.update(tier=1.1, power=-20)
    other["output"]["Heavy"]["range_wu"] //= 2
    mixed = dm.price(other, base, ["Heavy", "Helicopter"], registry["targets"], 2, 4)
    air = mixed["lanes"]["Helicopter"]
    ground = mixed["lanes"]["Heavy"]
    assert ground["output"] == 23210
    assert ground["range_wu"] * 2 == air["range_wu"]
    assert air["effective_cost"] == pytest.approx((1600 + 320) * 1.1)
    assert mixed["modeled_price"] == pytest.approx((air["effective_cost"] + ground["effective_cost"]) / 2 - 40)
    assert mixed["ratio"] == mixed["modeled_price"] / 1600
    with pytest.raises(ValueError, match="no comparable"):
        dm.price(sites[SAM], base, ["Heavy"], registry["targets"])


@pytest.mark.parametrize("value", [None, False, 0, -1, float("inf"), float("nan")])
def test_invalid_stats_are_not_free(value):
    with pytest.raises(ValueError):
        dm.positive(value)


def test_enemy_masks_and_legacy_percentage():
    wh = Node("Warhead@hit", "AreaDamage", [
        Node("Damage", "20000"), Node("PercentageScale", "10"),
        Node("PercentageVersus", "", [Node("Heavy", "200")]),
        Node("Versus", "", [Node("Heavy", "50")]), Node("InvalidTargets", "Infantry")])
    weapon = Node("w", "", [wh, Node("ValidTargets", "Ground")])
    assert dm.damage(weapon, "Heavy") == (10000, .02)
    assert dm.damage(weapon, "Flak") == dm.damage(weapon, "Helicopter") == (0, 0)
    wh.children.append(Node("ValidRelationships", "Ally"))
    assert dm.damage(weapon, "Heavy") == (0, 0)


def test_stale_anchors_fail_closed(live, tmp_path):
    sites, registry = live
    for field in ("hp", "tier", "power", "weapons", "status"):
        stale = dict(sites)
        stale[AGT] = {**sites[AGT], field: "changed"}
        with pytest.raises(ValueError):
            dm.load_anchors(stale)
    changed = deepcopy(registry)
    changed["primary"]["dual"] = SAM
    path = tmp_path / "anchors.json"
    path.write_text(json.dumps(changed))
    with pytest.raises(ValueError, match="primary"):
        dm.load_anchors(sites, path)
    path.write_text('{"anchors": {}, "anchors": {}}')
    with pytest.raises(ValueError, match="duplicate"):
        dm.load_anchors(sites, path)


def test_missing_screen_cannot_pass_beside_a_good_one(live):
    full, code = report(live)
    assert code == 2 and full["incomplete"]
    assert full["dispositions"]["evaluated"] > 7
    assert report(live, prefix=AGT)[1] == 0
    assert report(live, prefix=RAIL)[1] == 2
    with pytest.raises(ValueError, match="no defenses"):
        report(live, prefix="nothing_here")
    assert report(live, role="defense.water")[1] == 2


def test_input_provenance_and_occupancy(live):
    ready = "anchor_readiness"
    basic, _ = report(live, ready, prefix=AGT)
    ledger = live[0][AGT]["ledger"]
    supplied, _ = report(live, ready, prefix=AGT, rates={ledger: 4})
    assert basic["inputs_sha256"] != supplied["inputs_sha256"]
    coverage = supplied["full_role_coverage"][AGT]
    assert coverage["members"] == 20
    assert coverage["spare"]["comparable"] > coverage["supply"]["comparable"] == 1
    assert coverage["supply"]["in_sweet_spot"] == 1
    assert supplied["rows"][0]["comparisons"][AGT]["supply"]["power_share"] == 320
    sites = deepcopy(live[0])
    sites[AGT]["queue"] = "changed"
    changed, _ = report((sites, live[1]), ready, prefix=AGT)
    assert basic["inputs_sha256"] != changed["inputs_sha256"]
    assert "comparisons" not in live[0][AGT]


def test_references_are_read_only_and_filtered_after_review(live):
    full, _ = report(live, "assign_references")
    paired = [r for r in full["rows"] if r["saved"]]
    assert len(paired) == 34 and sum(r["route"] == dm.DIRECT for r in paired) == 21
    isolated, _ = report(live, "assign_references", prefix=RAIL)
    assert isolated["rows"] == [r for r in paired if r["actor"] == RAIL]
    assert all(x["reason"] == "outside ordinary screen" for x in isolated["rows"][0]["saved"].values())


@pytest.mark.parametrize("module", ["class_membership", "anchor_readiness", "check_band", "assign_references"])
def test_cli_read_only(live, module, tmp_path, monkeypatch):
    import importlib

    entry = importlib.import_module(module)
    # The real input snapshot is shared across the four entry points in this process.
    monkeypatch.setattr(dm, "load_sites", lambda: live[0])
    out = tmp_path / "review.json"
    args = [module, "--defenses", "--actor-prefix", AGT, "--json", str(out)]
    monkeypatch.setattr(sys, "argv", args)
    assert entry.main() == 0
    doc = json.loads(out.read_text(encoding="utf8"))
    assert doc["mode"] == module
    assert [s["actor"] for s in doc["rows"]] == [AGT]
    if module == "assign_references":
        assert doc["rows"][0]["saved"]
    monkeypatch.setattr(sys, "argv", args + ["--write"])
    with pytest.raises(SystemExit) as error:
        entry.main()
    assert error.value.code == 2


def test_cli_output_guards_and_filters(live, tmp_path, monkeypatch):
    monkeypatch.setattr(dm, "load_sites", lambda: live[0])
    config = tmp_path / "rates.json"
    config.write_text('{"tiberiandawn_gdi": 4}')
    args = ["check_band", "--defenses", "--power-rates", str(config),
            "--faction", "tiberiandawn_gdi", "--class", "defense.dual", "--json"]
    out = tmp_path / "receipt.json"
    monkeypatch.setattr(sys, "argv", args + [str(out)])
    assert dr.main("check_band") == 0
    doc = json.loads(out.read_text(encoding="utf8"))
    assert [r["actor"] for r in doc["rows"]] == [AGT]
    assert doc["rows"][0]["comparisons"][AGT]["supply"]["modeled_price"] == 1600
    for rate in (5, -1, True, float("inf")):
        config.write_text(json.dumps({"tiberiandawn_gdi": rate}))
        with pytest.raises(SystemExit):
            dr.main("check_band")
        assert json.loads(out.read_text(encoding="utf8")) == doc
    monkeypatch.setattr(sys, "argv", ["check_band", "--defenses", "--json", str(dm.HERE / "defense_anchors.json")])
    with pytest.raises(SystemExit):
        dr.main("check_band")


@pytest.mark.parametrize("limit", [1, 2, -1, "unknown"])
def test_limit_does_not_enter_ordinary_pool(limit):
    actor = Node("site", "", [Node("Buildable", "", [Node("BuildLimit", str(limit))])])
    row = {"queue": "Defence", "prerequisites": ""}
    with pytest.raises(ValueError):
        dm.site_inputs(row, actor, {"buildable": True, "build_limit": {"v": limit}}, {}, None)


def test_zero_limit_screens_and_invalid_input_stays_pending(monkeypatch):
    actor = Node("site", "", [Node("Building", ""), Node("Buildable", "", [Node("BuildLimit", "0")])])
    row = {"queue": "Defence", "prerequisites": "", "hp": "50", "armor": "Wood", "cost": "20", "weapons": "gun"}
    unit = dict(buildable=True, build_limit=0, cost=20, hp=50, armor="Wood")
    monkeypatch.setattr(dm, "static_inputs", lambda *_: {"test": 1})
    with pytest.raises(ValueError, match="tier"):
        dm.site_inputs(row, actor, unit, {}, None)
    dm.site_inputs(row, actor, unit, {"tier_multiplier": .8}, None)
    assert row["tier"] == .8 and row["output"] == {"test": 1}
    with pytest.raises(ValueError, match="cost"):
        dm.site_inputs(dict(row, cost=21), actor, unit, {}, None)


def test_reject_stacked_or_conditional_slots():
    gun = Node("gun", "", [Node("Range", "4c0"), Node("ReloadDelay", "15"),
                           Node("Warhead", "SpreadDamage", [Node("Damage", "20")])])
    rules = Namespace(resolve_weapon=lambda _: gun)
    arm = Node("Armament", "", [Node("Weapon", "gun")])
    actor = Node("site", "", [Node("AttackTurreted", ""), arm, deepcopy(arm)])
    with pytest.raises(ValueError, match="overlapping"):
        dm.static_inputs(rules, actor, "gun gun")
    with pytest.raises(ValueError, match="count"):
        dm.static_inputs(rules, actor, "gun")
    arm.children.append(Node("RequiresCondition", "upgrade"))
    with pytest.raises(ValueError, match="condition"):
        dm.static_inputs(rules, actor, "gun")


def test_tier_and_armor_match_before_scoring(live):
    sites, registry = live
    actor = "other_sam"
    subject = {**sites[SAM], "actor": actor, "armor": "Wood"}
    rows = {**sites, actor: subject}
    listing, code = report((rows, registry), prefix=actor)
    assert code == 2
    assert listing["rows"][0]["status"] == "pending"
    subject.update(armor=sites[SAM]["armor"], tier=4)
    listing, code = report((rows, registry), prefix=actor)
    assert code == 1 and listing["flags"] == [actor]
    assert report((rows, registry), prefix=actor, rates={"elsewhere": 4})[1] == 2
