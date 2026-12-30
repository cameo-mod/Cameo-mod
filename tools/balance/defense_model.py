"""Read-only, powered base defense comparisons. No mobile fitter or price writer."""
from __future__ import annotations

from collections import Counter
import csv
import json
import math
from pathlib import Path
import re
import sys

import class_membership as cm
import formula
import tier_chain

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset  # noqa: E402

MASKS = {"Flak": {"Ground", "Infantry"}, "Heavy": {"Ground", "Vehicle"},
         "Helicopter": {"Air", "Aircraft"}}
DIRECT = "direct-screen"
ROUTES = {DIRECT, "separate", "nonstandard", "excluded"}
DAMAGE = {"AreaDamage", "AreaDamagePercentage", "SpreadDamage", "TargetDamage"}


def unique_fields(entries):
    result = {}
    for key, val in entries:
        if key in result:
            raise ValueError(f"duplicate registry key {key}")
        result[key] = val
    return result


def positive(value):
    if value is None:
        raise ValueError("missing positive input")
    number = float(value)
    if isinstance(value, bool) or not math.isfinite(number) or number <= 0:
        raise ValueError(f"expected finite positive input, got {value!r}")
    return number


def value(item):
    return item.get("v") if isinstance(item, dict) else item


def tags(node, field, default=""):
    return {s.strip() for s in (node.get(field) or default).split(",") if s.strip()}


def applies(node, mask):
    return ("Enemy" in tags(node, "ValidRelationships", "Enemy")
            and bool(mask & tags(node, "ValidTargets", "Ground, Water"))
            and not mask & tags(node, "InvalidTargets"))


def multiplier(actor, key):
    """Unconditional global modifiers only, expressed as a factor."""
    return math.prod(positive(t.get("Modifier") or 100) / 100
                     for t in actor.children_named(key)
                     if not (t.get("RequiresCondition") or t.get("Condition") or t.get("Types")))


def damage(weapon, armor):
    """One central enemy contact. Keep flat HP and percentage points separate."""
    mask = MASKS[armor]
    flat = percent = 0.0
    if not applies(weapon, mask):
        return flat, percent
    for wh in weapon.children_named("Warhead"):
        if wh.value not in DAMAGE or not applies(wh, mask):
            continue
        raw = int(wh.get("Damage") or 0)
        if raw <= 0:
            continue
        if wh.get("HeavinessMode") or wh.get("Delay"):
            raise ValueError("special damage curve or delayed warhead")
        center = float((wh.get("Falloff") or "100").split(",")[0]) / 100
        versus = float(wh.get("Versus", armor) or 100) / 100
        if wh.value == "AreaDamagePercentage":
            percent += raw * center * versus * 100 / positive(wh.get("PercentageDenominator") or 100)
            continue
        flat += raw * center * versus
        scale = int(wh.get("PercentageScale") or 0)
        if wh.value == "AreaDamage" and scale > 0:
            # Legacy folded warheads round the scaled half before armor.
            points = (raw * scale + 100000) // 200000
            if wh.child("PercentageVersus"):
                versus = float(wh.get("PercentageVersus", armor) or 100) / 100
            percent += points * center * versus * 100 / positive(wh.get("PercentageDenominator") or 10000)
    return flat, percent


def shot_profile(actor, weapon, armor):
    flat, percent = damage(weapon, armor)
    if not flat and not percent:
        return None
    burst = int(weapon.get("Burst") or 1)
    delays = [int(s) for s in (weapon.get("BurstDelays") or "5").split(",")]
    if burst < 1 or len(delays) not in (1, burst - 1) or min(delays) < 0:
        raise ValueError("invalid burst cadence")
    reload = max(1, int(positive(weapon.get("ReloadDelay")) * multiplier(actor, "ReloadDelayMultiplier")))
    cycle = positive(formula.eff_reload(reload, burst, delays))
    rate = 25 * burst * multiplier(actor, "FirepowerMultiplier") / cycle
    reach = positive(formula.wdist_value(weapon.get("Range"))) * multiplier(actor, "RangeMultiplier")
    return dict(range_wu=int(reach), flat_dps=flat * rate, maxhp_pct_s=percent * rate,
                burst=burst, cycle_ticks=cycle)


def weapons_for(rules, actor, expected):
    # Roster slots name the reviewed base guns. Never silently take a promotion,
    # assist arm or both modes of an upgraded armament.
    wanted = Counter(expected.split())
    guns = []
    attacks = [t for t in actor.children if t.key.split("@")[0] in
               ("AttackOmni", "AttackTurreted", "AttackPopupTurreted")]
    for arm in actor.children_named("Armament"):
        name = arm.get("Weapon")
        if name not in wanted:
            continue
        condition = arm.get("RequiresCondition") or ""
        if condition and not all(re.fullmatch(r"![\w.-]+", c.strip()) for c in condition.split("&&")):
            raise ValueError(f"unverified base condition on {name}")
        slot = arm.get("Name") or "primary"
        if not any(slot in tags(a, "Armaments", "primary, secondary") for a in attacks):
            raise ValueError(f"no direct controller for {slot}")
        if "Enemy" not in tags(arm, "TargetRelationships", "Enemy"):
            raise ValueError(f"no enemy armament for {name}")
        gun = rules.resolve_weapon(name)
        if gun is None:
            raise ValueError(f"missing weapon {name}")
        if any(t.value in {"FireShrapnel", "FireFragment", "DetachDelayedWeapon"}
               for t in gun.children_named("Warhead")):
            raise ValueError("child payload needs review")
        wanted[name] -= 1
        guns.append(gun)
    if not guns or any(wanted.values()):
        raise ValueError("reviewed armament count changed")
    return guns


def static_inputs(rules, actor, expected):
    guns = weapons_for(rules, actor, expected)
    outputs = {}
    for armor in MASKS:
        hits = [p for gun in guns if (p := shot_profile(actor, gun, armor))]
        if len(hits) > 1:
            raise ValueError("overlapping arms need a concurrency check")
        if hits:
            outputs[armor] = hits[0]
    if not outputs:
        raise ValueError("no comparable direct output")
    return outputs


def cycle_diagnostic(unit):
    """Report the Tesla floor for a separate-model site, never price its nominal gun."""
    charge = unit.get("charge_up") or {}
    # Tesla upgrades and overcharged variants also have pricing slots.
    guns = [a for a in unit.get("armaments", []) if a.get("pricing") and a.get("slot") == "Armament"]
    if charge.get("v") == "AttackTesla" and len(guns) == 1 and charge.get("charge_delay") is not None:
        result = formula.charge_attack_cycle(charge, positive(guns[0].get("reloaddelay")))
        if result:
            ticks, shots = result
            return dict(min_cycle_ticks=ticks, shots=shots)
    return None


def join_ledgers(ledger, roster):
    """Resolve only defense collisions. The two shared RA infantry repeats are legal."""
    units = {}
    for path in sorted(ledger.glob("*.json")):
        doc = json.loads(path.read_text(encoding="utf-8-sig"))
        for section, rows in (doc.get("sections", {}) if isinstance(doc, dict) else {}).items():
            for original, unit in rows.items():
                key = original.casefold()
                if key not in roster and section != "defenses" and not cm.is_defense_tag(unit.get("design")):
                    continue
                if key in units:
                    raise ValueError(f"duplicate defense ID {original}")
                units[key] = (path.stem, original, unit)
    return units


def load_roster(path):
    roster = {}
    with path.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            key = row["actor"].casefold()
            if (not key or key != row["actor"] or key in roster or row["route"] not in ROUTES
                    or not row["role"] or bool(row["weapons"]) != (row["route"] == DIRECT)):
                raise ValueError(f"invalid or repeated defense {key}")
            roster[key] = row
    if not roster:
        raise ValueError("empty defense roster")
    return roster


def discover(rules):
    """New queue entries or armed buildings need explicit review before comparison."""
    for key in rules.actors:
        if key.startswith("^"):
            continue
        actor = rules.resolve(key)
        build = actor.child("Buildable")
        # D2k concrete foundations also appear in the defense tab.
        if not (actor.child("Building") or actor.child("Plug")) or not build or not build.get("Queue"):
            continue
        if (tags(build, "Queue") & {"Defense", "RADefense", "Defence", "RADefence"}
                or any(actor.children_named(t) for t in ("Armament", "AttackGarrisoned", "AttackOpenTopped"))):
            yield key.casefold()


def site_inputs(row, actor, unit, derived, rules):
    if not unit:
        raise ValueError("missing ledger")
    if any(c.key.split("@")[0] in {"AttackTesla", "AttackPrismSupportedCA", "AttackCharges"}
           for c in actor.children):
        raise ValueError("charge controller needs separate review")
    if (not unit.get("buildable") or not row["queue"] or "~disabled" in row["prerequisites"]
            or re.search(r"(?<!!)\bbotplayer\b", row["prerequisites"])):
        raise ValueError("no ordinary build route")
    limit = value(unit.get("build_limit"))
    raw_limit = actor.get("Buildable", "BuildLimit")
    if int(limit or 0) != int(raw_limit or 0):
        raise ValueError("build limit drift")
    if int(limit or 0) != 0:
        raise ValueError("limited site" if int(limit) == 1 else "capped or invalid build limit")
    if not actor.child("Building") or actor.child("Cargo") or actor.child("Plug") or actor.child("Pluggable"):
        raise ValueError("host, cargo or non-building state")
    if row["armor"] != value(unit.get("armor")) or not row["armor"]:
        raise ValueError("armor drift")
    for field in ("cost", "hp"):
        if positive(row[field]) != positive(value(unit.get(field))):
            raise ValueError(f"{field} drift")
    if any(not (c.get("Prerequisites") or c.get("RequiresCondition"))
           for c in actor.children_named("ProductionCostMultiplier")):
        raise ValueError("unmodeled purchase multiplier")
    override = (unit.get("design") or {}).get("tech_tier")
    computed = derived.get("tier_multiplier")
    if override is None and computed is None:
        raise ValueError("missing tier")
    positive(override if override is not None else computed)
    row["tier"] = tier_chain.effective_tier(override, computed)
    row["tier_source"] = "manual" if override is not None else "derived"
    row["ehp"] = positive(row["hp"]) / multiplier(actor, "DamageMultiplier")
    row["output"] = static_inputs(rules, actor, row["weapons"])


def load_sites(root=ROOT):
    ledger = root / "docs/balance"
    roster = load_roster(HERE / "defense_roster.csv")
    units = join_ledgers(ledger, roster)
    tiers = tier_chain.load_derived_map(ledger)
    rules = Ruleset(root)
    result = {}
    for key in sorted(set(roster) | set(units) | set(discover(rules))):
        stem, original, unit = units.get(key, ("", key, {}))
        design = unit.get("design") or {}
        spec = roster.get(key, dict(actor=key, route="unreviewed", role="unknown", weapons=""))
        role, source = cm.classify_defense(design, spec["role"])
        row = result[key] = dict(spec, ledger=stem, ledger_id=original, role=role, source=source,
                                 tagged=cm.is_defense_tag(design), status="pending", reason=spec["role"])
        actor = rules.resolve(key)
        if not actor:
            row["reason"] = "missing active actor"
            continue
        row.update(queue=actor.get("Buildable", "Queue"), prerequisites=actor.get("Buildable", "Prerequisites") or "",
                   cost=actor.get("Valued", "Cost"), armor=actor.get("Armor", "Type"),
                   hp=actor.get("Health", "HP") or actor.get("GeneralsHealth", "HP"),
                   power=int(actor.get("Power", "Amount") or 0))
        if source == "conflict":
            row["reason"] = "explicit class conflicts with static role"
        elif row["route"] in ("excluded", "nonstandard"):
            row["status"] = "excluded"
        elif row["route"] == DIRECT:
            try:
                site_inputs(row, actor, unit, tiers.get(original, {}), rules)
                row.update(status="screen", reason="")
            except (ValueError, TypeError, OverflowError) as exc:
                row["reason"] = str(exc)
        elif row["role"] == "charge":
            row["cadence"] = cycle_diagnostic(unit)
    return result


def load_anchors(sites, path=HERE / "defense_anchors.json"):
    registry = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_fields)
    anchors = registry["anchors"]
    if not anchors or set(registry["targets"]) != set(MASKS):
        raise ValueError("incomplete defense registry")
    primary = registry["primary"]
    if set(primary) != {entry["role"] for entry in anchors.values()} or any(
            anchors.get(key, {}).get("role") != role for role, key in primary.items()):
        raise ValueError("missing or incompatible primary reference")
    for hp in registry["targets"].values():
        positive(hp)
    for key, spec in anchors.items():
        row = sites.get(key, {})
        if row.get("status") != "screen" or not spec["targets"] or spec["weapon"] != row["weapons"]:
            raise ValueError(f"missing or changed defense reference: {key}")
        for field in ("role", "armor", "cost", "hp", "power", "tier"):
            if str(row[field]) != str(spec[field]):
                raise ValueError(f"stale {field} on defense reference: {key}")
        if row["ehp"] != positive(spec["hp"]):
            raise ValueError(f"changed protection on defense reference: {key}")
        for armor, target in spec["targets"].items():
            observed = row["output"].get(armor, {})
            if (armor not in MASKS or observed.get("range_wu") != spec["range_wu"]
                    or any(not math.isclose(observed[field], target[field], abs_tol=0.0000051)
                           for field in ("flat_dps", "maxhp_pct_s"))):
                raise ValueError(f"stale {armor} profile on defense reference: {key}")
    return registry


def price(member, reference, profile, targets, member_rate=0, reference_rate=0):
    """A static comparison at a declared power cost per unit of drain on each side."""
    for rate in (member_rate, reference_rate):
        if not math.isfinite(rate) or rate < 0:
            raise ValueError("invalid power rate")
    tier = positive(member["tier"]) / positive(reference["tier"])
    supply = member_rate * max(0, -member["power"])
    base = positive(reference["cost"]) + reference_rate * max(0, -reference["power"])
    lanes = {}

    def inputs(row, armor):
        hit = row["output"].get(armor)
        if hit is None:
            raise ValueError(f"no comparable {armor} attack")
        dps = hit["flat_dps"] + positive(targets[armor]) * hit["maxhp_pct_s"] / 100
        return positive(row["ehp"]), positive(hit["range_wu"]), positive(dps)

    for armor in profile:
        hp, reach, dps = inputs(member, armor)
        args = (*inputs(reference, armor), base)
        modeled = formula.class_baseline_price_3(hp, reach, dps, *args, tech_tier=tier)
        inverse = formula.solve_class_baseline_range_3(modeled, hp, dps, *args, tech_tier=tier)
        if not math.isclose(positive(inverse), reach):
            raise ValueError("inverse range failed")
        lanes[armor] = dict(output=dps, range_wu=reach, effective_cost=positive(modeled))
    # Each target gets the same opportunity. Two domains do not double uptime.
    if not lanes:
        raise ValueError("empty target profile")
    estimate = positive(math.fsum(l["effective_cost"] for l in lanes.values()) / len(lanes) - supply)
    return dict(lanes=lanes, tier_ratio=tier, power_share=supply, modeled_price=estimate,
                ratio=estimate / positive(reference["cost"]), versus_current=estimate / positive(member["cost"]))
