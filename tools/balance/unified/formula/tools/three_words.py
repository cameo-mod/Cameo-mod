#!/usr/bin/env python3
"""Draft of the maintainer's three words (weight, unit type, class group) for every unit and building, from today's armor, the maintainer's price class and the maintainer's unit type.
Follows REBALANCE_3LAYER_HANDOFF_20261222_07.md sections 3.1 and 8, with the maintainer's 18 groups; Fighter, Strike aircraft, Warship and fire support in Artillery are still the maintainer's proposal. Order when several fit: Hero, Capital, Anti-air, unarmed transport, armed transport, Submarine, Artillery, the rest.
Every row says how sure it is and what needs a person. Nothing here is a decision.
Usage: py three_words.py --root TREE --inventory DIR    writes three_words.csv"""
import argparse, collections, csv, pathlib, sys
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True, type=pathlib.Path); ap.add_argument("--inventory", required=True, type=pathlib.Path); a = ap.parse_args(); sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
R = a.root.resolve(); sys.path[:0] = [str(R / "tools/audit"), str(R / "tools/balance")]
import engine_rules; engine_rules.patch()  # noqa: E402,E702  read the rules as the engine does
from cameo_model import Model  # noqa: E402
import extract_stats as xs  # noqa: E402
rs = Model(R).rs; lower = {k.lower(): k for k in rs.actors}
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig")))
DRAFT = {r["id"]: r["draft class"] for r in rd("generals_classes") if r["draft class"] != "none yet"} if (a.inventory / "generals_classes.csv").exists() else {}
P = {r["id"]: r for r in rd("unit_profile")}; units, buildings = rd("units"), rd("buildings")
WEIGHT = {"None": ("Light", "Infantry"), "Flak": ("Medium", "Infantry"), "Plate": ("Heavy", "Infantry"), "Heroic": ("", "Infantry"), "Scout": ("Scout", "Vehicle"), "Light": ("Light", "Vehicle"), "Medium": ("Medium", "Vehicle"), "Heavy": ("Heavy", "Vehicle"), "Superheavy": ("Superheavy", "Vehicle"),
          "Wood": ("Light", "Building"), "Steel": ("Medium", "Building"), "Concrete": ("Heavy", "Building"), "Fighter": ("Scout", "Aircraft"), "Bomber": ("Light", "Aircraft"), "Helicopter": ("Medium", "Aircraft"), "Spaceship": ("Heavy", "Aircraft")}
BY_CLASS = {"commando": "Hero", "scout": "Line infantry", "grenadier": "Line infantry", "closecombat": "Line infantry", "archer": "Rocket infantry", "heavy_infantry": "Heavy infantry", "special_forces": "Heavy infantry", "melee": "Melee", "rocket_trooper": "Rocket infantry", "pure_sniper": "Sniper", "heavy_sniper": "Sniper",
            "light_tank": "Tank", "mbt": "Tank", "high_tech_tank": "Tank", "tank_destroyer": "Tank", "line_breaker": "Tank", "scout_vehicle": "Light combat vehicle", "armed_troop_transport": "Light combat vehicle", "artillery": "Artillery", "artillery_tank": "Artillery", "mortar": "Artillery", "missile_vehicle": "Artillery", "fire_support": "Artillery", "artillery_ship": "Artillery",
            "anti_air_vehicle": "Anti-air", "support": "Economy and support", "harvester": "Economy and support", "epic_vehicle": "Capital", "dreadnought": "Capital", "fighter": "Fighter", "bomber": "Strike aircraft", "helicopter": "Strike aircraft"}
BY_TYPE = {"HeroInfantry": "Hero", "ScoutInfantry": "Line infantry", "GrenadierInfantry": "Line infantry", "CloseCombatInfantry": "Line infantry", "AntiTankAntiAirInfantry": "Rocket infantry", "RocketTrooperInfantry": "Rocket infantry", "HeavyInfantry": "Heavy infantry", "SpecialForcesInfantry": "Heavy infantry", "MeleeInfantry": "Melee", "Dog": "Melee",
           "SniperInfantry": "Sniper", "MortarInfantry": "Artillery", "LightTank": "Tank", "MainBattleTank": "Tank", "HighTechTank": "Tank", "TankDestroyer": "Tank", "LineBreaker": "Tank", "ScoutVehicle": "Light combat vehicle", "ArmedTroopTransport": "Light combat vehicle", "Artillery": "Artillery", "ArtilleryTank": "Artillery", "MissileVehicle": "Artillery",
           "FireSupport": "Artillery", "ArtilleryShip": "Artillery", "AntiAirVehicle": "Anti-air", "AntiAirShip": "Anti-air", "EpicVehicle": "Capital", "Dreadnought": "Capital", "Spaceship": "Capital", "Fighter": "Fighter", "Bomber": "Strike aircraft", "Helicopter": "Strike aircraft", "ScoutShip": "Warship", "BattleShip": "Warship",
           "Harvester": "Economy and support", "SupportVehicle": "Economy and support", "EngineerInfantry": "Economy and support", "Medic": "Economy and support", "Mechanic": "Economy and support", "UnarmedTransportHelicopter": "Economy and support"}
VEHICLE = {"light_tank", "mbt", "high_tech_tank", "tank_destroyer", "scout_vehicle", "armed_troop_transport", "artillery_tank", "missile_vehicle", "anti_air_vehicle", "epic_vehicle", "dreadnought", "artillery"}
TYPE = {"infantry": "Infantry", "vehicles": "Vehicle", "aircraft": "Aircraft", "naval": "Naval", "defenses": "Building"}; ORDER = ["Scout", "Light", "Medium", "Heavy", "Superheavy"]; PLATE = {"HAZMAT", "COMPOSITE", "BLAST", "REFLECTOR", "ARMOR", "Shield"}
def under(r): return any((c.key.split("@")[0] == "Cloak" and "Underwater" in str([(x.key, x.value) for x in c.children])) or (c.key.split("@")[0] == "Targetable" and any(w in str([x.value for x in c.children]) for w in ("Submarine", "Underwater"))) for c in r.children)
ADD = {r["id"].lower(): r for r in csv.DictReader(open(pathlib.Path(__file__).resolve().parent / "words_additions.csv", encoding="utf-8-sig"))}  # chosen by rule for units the map cannot place; checks/unit-words-rules.md
CHANGE = {r["id"].lower(): r for r in csv.DictReader(open(pathlib.Path(__file__).resolve().parent / "words_changes.csv", encoding="utf-8-sig"))}  # reviewed words that replace the map's
out = []
for u in units + buildings:
    p = P.get(u["id"], {}); isb = u in buildings; armor = [x.strip() for x in (p.get("armor") or u.get("armor") or "").split(",") if x.strip() and x.strip() not in PLATE and not x.strip().startswith("Gen")]
    grp = u["group"] if not isb else "building"; t = "Building" if isb else TYPE.get(grp, ""); why = []; ab = p.get("abilities") or ""; key = lower.get(u["id"].lower(), u["id"]); raw = rs.actor(key)
    up = u.get("upstream class") or ""; cls = up or DRAFT.get(u["id"], ""); sub = "" if isb or raw is None else xs.actor_subtype(rs, raw, grp) or ""; armed = bool(p.get("weapons") or p.get("weapons that need a state")); air, ground = p.get("hits air") == "yes", p.get("hits ground") == "yes"
    ws = [WEIGHT[x] for x in armor if x in WEIGHT]; weights = [w for w, _t in ws if w]; at = {x for _w, x in ws}
    w = "" if not weights else weights[0] if len(set(weights)) == 1 else ORDER[round(sum(ORDER.index(x) for x in weights) / len(weights))]
    if len(set(weights)) > 1: why.append("two armors of different weight: " + ", ".join(armor))
    if not w: why.append("Heroic says nothing about weight" if "Heroic" in armor else "no armor found")
    if t == "Infantry" and (sub in ("Helicopter", "UnarmedTransportHelicopter", "Spaceship") or sub == "Fighter" and "Infantry" not in at) or t == "Vehicle" and sub in ("Helicopter", "UnarmedTransportHelicopter"): t = "Aircraft"  # Zerg and Protoss flyers come out of the infantry and vehicle queues
    if t == "Infantry" and cls in VEHICLE: t = "Vehicle"; why.append("trained as infantry, but its class is a vehicle class")
    elif t == "Infantry" and "Aircraft" in at or "flying_infantry" == cls or sub == "FlyingInfantry": t = "Infantry + Aircraft"
    elif t == "Infantry" and "Vehicle" in at: t = "Infantry + Vehicle"; why.append("infantry with vehicle armor: cyborg, or on purpose?")
    elif t in ("Vehicle", "Naval") and at - {"Vehicle"}: why.append(f"{t.lower()} with other armor: " + ", ".join(armor))
    elif t == "Aircraft" and at - {"Aircraft"}: why.append("aircraft with ground armor: " + ", ".join(armor))
    c1, c2 = BY_CLASS.get(cls, ""), BY_TYPE.get(sub, "")
    if isb: g = "Defence" if u.get("kind") == "defense" else "Structure"
    elif "Hero" in (c1, c2): g = "Hero"
    elif c1 == "Capital" or (c2 == "Capital" and not c1): g = "Capital"
    elif sub == "FlyingInfantry" or cls == "flying_infantry": g = "Rocket infantry" if air and any(x in (p.get("weapons") or "").lower() for x in ("rocket", "missile")) else "Line infantry"; why.append("flying infantry: group guessed from its weapon")
    elif "harvests" in ab or "becomes a building" in ab and not cls: g = "Economy and support"
    elif t == "Naval" and raw is not None and under(rs.resolve(key)): g = "Submarine"
    elif c1 or c2: g = c1 or c2
    else: g = "" if armed else "Economy and support"
    if g == "Strike aircraft" and not armed: g = "Economy and support"
    if g == "Strike aircraft" and air and not ground: g = "Fighter"
    if g == "Fighter" and ground and t == "Aircraft": why.append("fighter that also hits the ground: Fighter or Strike aircraft?")
    if not g and t == "Naval": g = "Warship"
    if not g and t == "Aircraft": g = "Strike aircraft" if ground else "Fighter"
    if g == "Artillery" and not armed and grp == "naval": why.append("artillery ship without a direct weapon")
    if not g: why.append("no price class and no unit type that says its job")
    if c1 and c2 and c1 != c2 and not isb and g not in ("Hero", "Capital", "Submarine"): why.append(f"the maintainer's price class says {c1}, the maintainer's unit type {sub} says {c2}")
    if cls and not up: why.append("class drafted for this project (generals_classes), not upstream's")
    elif cls and u.get("class status") != "explicit": why.append("class derived by upstream, not set")
    x = ADD.get(u["id"].lower())
    if x and not (w and t and g): w, t, g = w or x["weight"], x["unit type"] if x["how sure"] == "sure" else t or x["unit type"], g or x["class group"]; why = [f"word chosen by rule ({x['how sure']}): {x['reason']}"]
    x = CHANGE.get(u["id"].lower())
    if x: w, t, g = x["weight"], x["unit type"], x["class group"]; why = [f"word changed after review ({x['how sure']}): {x['reason']}"]
    out.append({"id": u["id"], "name": u["name"], "side": u["costed for"], "sides": u["sides"], "group today": grp, "armor today": ", ".join(armor), "upstream class": cls, "upstream unit type": sub, "weight": w, "unit type": t, "class group": g, "complete": "yes" if w and t and g else "", "needs a person": "; ".join(why)})
with open(a.inventory / "three_words.csv", "w", newline="", encoding="utf-8-sig") as h: x = csv.DictWriter(h, list(out[0])); x.writeheader(); x.writerows(out)
C = collections.Counter; us = [r for r in out if r["group today"] != "building"]; print(len(out), "items;", sum(1 for r in out if r["complete"]), "have all three words | units:", len(us), "complete", sum(1 for r in us if r["complete"]), "nothing to check", sum(1 for r in us if r["complete"] and not r["needs a person"]))
print("no group:", C((r["group today"], r["upstream class"], r["upstream unit type"]) for r in us if not r["class group"]).most_common(14)); print("no weight:", C(r["armor today"] for r in out if not r["weight"]))
print("reasons:", C(x.split(":")[0] for r in out for x in r["needs a person"].split("; ") if x).most_common(20)); print("groups:", C(r["class group"] for r in out).most_common())
