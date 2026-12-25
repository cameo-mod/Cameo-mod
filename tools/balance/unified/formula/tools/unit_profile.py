#!/usr/bin/env python3
"""One wide row per unit and defense, everything a price has to weigh, before upgrades; the upgraded damage and health beside it.
Reuses side_strength.py's engine rules (run through runpy, so strength.csv and sides.csv are refreshed too).
Usage: py unit_profile.py --root TREE --inventory DIR    writes unit_profile.csv and weapon_profile.csv"""
import argparse, collections, csv, json, pathlib, re, runpy, sys
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True, type=pathlib.Path); ap.add_argument("--inventory", required=True, type=pathlib.Path); a = ap.parse_args()
here = pathlib.Path(__file__).resolve().parent
sys.argv = ["side_strength.py", "--root", str(a.root), "--inventory", str(a.inventory)]
S = runpy.run_path(str(here / "side_strength.py"), run_name="side_strength")
rs, state, weapon, hit, damage, health, num, names, base, TPS = (S[k] for k in ("rs", "state", "weapon", "hit", "damage", "health", "num", "names", "base", "TPS"))
import effective_damage as ed, formula, percentage_damage as pd  # noqa: E402,E401
low = {n.lower(): n for n in rs.actors}
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig")))
def dist(v):
    try: return formula.parse_wdist(v)
    except Exception: return None
world = rs.resolve(next(n for n in rs.actors if n.lower() == "world"))
loco = {c.get("Name"): c for c in world.children if "Locomotor" in base(c.key)}
ARMORS = ["None", "Flak", "Plate", "Heroic", "Scout", "Light", "Medium", "Heavy", "Superheavy", "Wood", "Steel", "Concrete", "Fighter", "Bomber", "Helicopter", "Spaceship", "Shield"]
TARGET = {**{x: frozenset({"Ground", "Infantry"}) for x in ARMORS[:4]}, **{x: frozenset({"Ground", "Vehicle"}) for x in ARMORS[4:9]}, **{x: frozenset({"Ground", "Building", "Structure"}) for x in ARMORS[9:12]},
          **{x: frozenset({"Air"}) for x in ARMORS[12:16]}, "Shield": frozenset({"Ground", "Vehicle"})}
TYPICAL = 100000  # maximum health used for the percentage half in the per-armor columns
ABILITY = {"Cloak": "stealth", "Mirage": "disguise as terrain", "Disguise": "disguise as enemy", "GrantConditionOnDeploy": "deploys", "GrantTimedConditionOnDeploy": "timed ability", "AttackFrontalCharged": "charges before firing",
           "AttackTurretedCharged": "charges before firing", "AttackCharges": "charges before firing", "AttackTesla": "charges before firing", "PointDefense": "shoots down projectiles", "Cargo": "carries units", "MassEnterableCargo": "carries units",
           "AttackGarrisoned": "passengers can fire", "AttackOpenTopped": "passengers can fire", "ProximityExternalCondition": "aura", "MindControllerCA": "mind control", "CarrierMaster": "launches craft", "MobSpawnerMaster": "spawns units",
           "DroneSpawnerMaster": "spawns units", "MissileSpawnerMaster": "missile is a unit", "MissileSpawnerMasterCA": "missile is a unit", "AirstrikeMasterCA": "calls airstrike", "Infiltrates": "infiltrates", "Captures": "captures",
           "InstantlyRepairs": "repairs instantly", "RepairsBridges": "repairs bridges", "Harvester": "harvests", "RA2PortableChrono": "teleports", "PortableChronoCA": "teleports", "AttackLeap": "leaps", "AttackInfectCA": "infects vehicles",
           "InfectorOld": "infects vehicles", "Minelayer": "lays mines", "Salvager": "upgrades from wrecks", "JamsMissiles": "jams missiles", "CreatesShroud": "hides area", "Carryall": "carries vehicles", "AutoCarryall": "carries vehicles",
           "DetectCloaked": "detects stealth", "CashTrickler": "makes money", "SpawnActorPower": "own support power", "AirstrikePower": "own support power", "IonCannonPower": "own support power", "ParatroopersPower": "own support power",
           "FireArmamentAtPositionPower": "own support power", "RecallPower": "own support power", "GrantsShield": "gives itself a shield", "SpawnsActorsOnKill": "spawns on kill", "Transforms": "becomes a building", "MadTankCA": "self-destruct area attack",
           "TargetedAttackAbility": "aimed ability", "GeneralsTargetedAttackAbility": "aimed ability", "AttackOmni": "fires all round", "AttackAircraft": "aircraft attack runs", "AttackBomber": "bomber", "PeriodicExplosion": "constant area weapon"}
wp, wrows = {}, []


def weapon_facts(n):
    if n in wp: return wp[n]
    r = rs.resolve_weapon(n); w = weapon(n); p = r.child("Projectile"); f = lambda k: p.get(k) if p else None
    heads = [c for c in r.children if base(c.key) == "Warhead"]; eff, splash, tags = [], 0, []
    for c in heads:
        t = str(c.value); d = num(c.get("Damage")) or 0
        if t in S["DAMAGE"] and d > 0:
            tags += [x for x in names(c.get("DamageTypes")) if x not in tags]
            if "Percentage" not in t and t != "TargetDamage":
                try:
                    fo, radii = ed.falloff_and_radii(c)[:2]; splash = max([splash] + [int(radii[i + 1] if i + 1 < len(radii) and v > 0 else radii[i]) for i, v in enumerate(fo) if v > 0 or (i and fo[i - 1] > 0)])
                except Exception: pass
        st = {x.key: x.value for x in (c.child("PhysicalStates").children if c.child("PhysicalStates") else [])}
        if c.get("PhysicalStateName"): st[c.get("PhysicalStateName")] = c.get("PhysicalStateScale") or c.get("Amount")
        for k, v in st.items():
            v = num(v) or 0
            eff.append({"Temperature": "heat" if v > 0 else "cold"}.get(k, k.lower())) if v else None
        if (num(c.get("IntegrityScale")) or 0) > 0 or (t == "AffectsIntegrity" and d > 0): eff.append("EMP")
        if t == "GrantExternalCondition" and c.get("Condition") != "shieldhit": eff.append("condition " + str(c.get("Condition")))
        if t in ("FireShrapnel", "FireCluster", "FireFragment", "FireRadius", "BackFireShrapnel", "FireReverseRadius"): eff.append("secondary weapon " + str(c.get("Weapon")))
        if t in ("AttachDelayedWeapon", "DetachDelayedWeapon"): eff.append("delayed weapon " + str(c.get("Weapon")))
        if t in ("SpawnActor", "SpawnActorInArea", "SpawnActorOrWeapon"): eff.append("spawns " + str(c.get("Actors")))
        if t in ("CreateTintedCells", "MindControl", "ChangeOwner", "StealResource", "OpenToppedDamage", "WarpDamage", "DamagesConcrete"): eff.append({"CreateTintedCells": "leaves radiation or gas", "OpenToppedDamage": "hits passengers", "WarpDamage": "chrono erase", "DamagesConcrete": "", "MindControl": "mind control", "ChangeOwner": "changes owner", "StealResource": "steals money"}[t])
        if d < 0 and t in S["DAMAGE"]: eff.append("heals or repairs")
    fam = []
    def walk(x, seen):
        node = rs.weapon(x)
        if node is None or x in seen: return
        seen.add(x)
        for _t, v in rs.inherits_of(node):
            if v.startswith("^Warhead_") and v[9:] not in fam: fam.append(v[9:])
            walk(v, seen)
    walk(n, set())
    if not fam: fam = [x for x in dict.fromkeys(c.key.split("@")[-1] for c in heads if str(c.value) in S["DAMAGE"])]
    pt = str(p.value) if p else ""
    guided = pt == "Missile" and (num(f("HorizontalRateOfTurn")) or 0) > 0
    wp[n] = {"weapon": n, "damage family": ", ".join(fam), "damage tags": ", ".join(tags), "projectile": pt, "projectile speed": f("Speed"), "guided": "yes" if guided else "", "inaccuracy": dist(f("Inaccuracy")), "can be blocked by walls": f("Blockable"),
             "can be shot down": f("PointDefenseTypes") or f("PointDefenseType"), "range": dist(r.get("Range")) or 0, "minimum range": dist(r.get("MinRange")) or 0, "reload ticks": w["reload"], "burst": w["burst"], "burst gap ticks": w["gaps"], "cycle seconds": round((w["gaps"] + w["reload"]) / TPS, 2),
             "damage a shot": round(sum(h[0] for h in w["heads"])), "percent of health a shot": round(100 * sum(h[2] for h in w["heads"]), 3), "splash radius": splash, "warhead types": ", ".join(dict.fromkeys(str(c.value) for c in heads if str(c.value) in S["DAMAGE"])),
             "effects": ", ".join(x for x in dict.fromkeys(eff) if x), "valid targets": ", ".join(sorted(w["valid"])), "invalid targets": ", ".join(sorted(w["invalid"]))}
    return wp[n]


listed = {u["id"]: u for u in S["units"] + S["buildings"]}; done = {u["id"]: (u, x, y) for u, x, y in S["rows"]}; out = []
for u in S["units"] + [b for b in S["buildings"] if b["group"] == "defenses"]:
    r = rs.resolve(low[u["id"].lower()]); air = u["group"] == "aircraft"
    if u["id"] in done: _u, s0, s1 = done[u["id"]]
    else:
        s0 = state(r, frozenset(), air); s1 = state(r, S["grants"][u["costed for"]] | S["grants"]["all"], air)
        if s0 is None: continue
    v = dict.fromkeys(s0["conditions"] | {"electronics"}, 1)
    for c in r.children:
        if base(c.key) == "GrantConditionOnDeploy" and c.get("UndeployedCondition"): v[c.get("UndeployedCondition")] = 1
    on = lambda c: S["cond"](c.get("RequiresCondition"), v)
    first = lambda t: next((c for c in r.children if base(c.key) == t and on(c)), None)
    mv = first("Mobile"); fly = first("Aircraft"); m = mv or fly; L = loco.get(mv.get("Locomotor")) if mv else None
    ter = {t.key: num(t.value) for t in (L.child("TerrainSpeeds").children if L and L.child("TerrainSpeeds") else [])}
    heal = sum((num(c.get("Step")) or 0) / max(num(c.get("Delay")) or 5, 1) * TPS + (num(c.get("PercentageStep")) or 0) * s0["maxhp"] / 100 / max(num(c.get("Delay")) or 5, 1) * TPS for c in r.children if base(c.key) == "ChangesHealth" and on(c))
    traits = collections.Counter(base(c.key) for c in r.children if on(c)); gated = {base(c.key) for c in r.children} - set(traits)
    facts = [(n, rate, w, weapon_facts(n)) for n, rate, w in s0["arms"]]
    main = max(facts, key=lambda x: x[1] * (sum(h[0] for h in x[2]["heads"]) + sum(h[2] for h in x[2]["heads"]) * TYPICAL), default=None)
    att = next((base(c.key) for c in r.children if base(c.key).startswith("Attack") and on(c) and base(c.key) not in ("AttackMove", "AttackFollow", "AttackGarrisoned", "AttackOpenTopped")), "")
    pool = next((c for c in r.children if base(c.key) == "AmmoPool" and on(c)), None); rel = first("ReloadAmmoPool")
    auras = [f'{c.get("Condition")} {c.get("Range")}' for c in r.children if base(c.key) == "ProximityExternalCondition" and on(c)]
    shot = lambda s, ar: round(sum(rate * hit(w, (ar,), TARGET[ar], TYPICAL) for _n, rate, w in s["arms"]))
    row = {k: u.get(k) for k in ("id", "name", "costed for", "group", "queue", "upstream class", "class status", "cost", "build seconds", "build limit", "cost of those buildings", "cost of that research", "promotions needed first", "cost to field the first one", "upstream tier chain cost")}
    row |= {"health": round(s0["maxhp"]), "shield at start": round(s0["shield"]) or "", "armor": ", ".join(s0["armor"]), "armor under shield": ", ".join(s0["shield_armor"]) if s0["shield"] else "", "damage taken multiplier": round(s0["maxhp"] / s0["hp"], 3),
            "self repair a second": round(heal, 1) or "", "effective health": round(health(s0)) if health(s0) else "", "effective health upgraded": round(health(s1)) if health(s1) else "",
            "moves by": mv.get("Locomotor") if mv else "air" if fly else "fixed", "speed": m.get("Speed") if m else 0, "turn speed": m.get("TurnSpeed") if m else "", "speed clear ground %": ter.get("Clear", ""), "speed rough %": ter.get("Rough", ""), "speed water %": ter.get("Water", ""),
            "crushes": L.get("Crushes") if L else "", "crushed as": (first("Crushable").get("CrushClasses") or "infantry") if first("Crushable") else "", "sight": max([dist(c.get("Range")) or 0 for c in r.children if base(c.key) == "RevealsShroud" and on(c) and not c.get("ValidRelationships")], default=0),
            "aims by": {"AttackFrontal": "whole unit turns", "AttackTurreted": "turret"}.get(att, att), "weapons": ", ".join(n for n, *_ in facts), "weapons that need a state": ", ".join(dict.fromkeys(c.get("Weapon") for c in r.children if base(c.key) == "Armament" and not on(c) and c.get("Weapon"))),
            "ammo": pool.get("Ammo") if pool else "", "ammo refill ticks": (rel.get("Delay") or 50) if rel and pool else "returns to base" if pool and "Rearmable" in traits else ""}
    if main: row |= {"main " + k if k == "weapon" else k: main[3][k] for k in ("weapon", "damage family", "damage tags", "projectile", "projectile speed", "guided", "inaccuracy", "range", "minimum range", "cycle seconds", "burst", "damage a shot", "percent of health a shot", "splash radius")}
    row |= {"effects": ", ".join(dict.fromkeys(e for x in facts for e in x[3]["effects"].split(", ") if e)), "hits air": "yes" if any("Air" in x[2]["valid"] for x in facts) else "", "hits ground": "yes" if any(x[2]["valid"] & {"Ground", "Vehicle", "Infantry"} for x in facts) else ""}
    row |= {"abilities": ", ".join(dict.fromkeys(ABILITY[t] for t in ABILITY if traits[t])), "abilities behind an upgrade or state": ", ".join(dict.fromkeys(ABILITY[t] for t in ABILITY if t in gated and not traits[t])), "auras": "; ".join(auras)}
    row |= {"damage a second, average ground target": round(damage(s0), 1), "after upgrades": round(damage(s1), 1)}
    row |= {f"dps vs {x}": shot(s0, x) for x in ARMORS}
    out.append(row)
S["write"]("unit_profile.csv", out); S["write"]("weapon_profile.csv", sorted(wp.values(), key=lambda x: x["weapon"].lower()))
print(len(out), "profiles;", len(wp), "weapons;", sum(1 for x in out if not x["weapons"]), "unarmed at the start")
c = collections.Counter(x for r in out for x in r["abilities"].split(", ") if x); print("abilities", dict(c)); c = collections.Counter(re.sub(r" .*", "", x) if x.startswith(("condition", "secondary", "delayed", "spawns")) else x for r in out for x in r["effects"].split(", ") if x); print("effects", dict(c))
c = collections.Counter(r.get("projectile") for r in out); print("projectiles", dict(c))
