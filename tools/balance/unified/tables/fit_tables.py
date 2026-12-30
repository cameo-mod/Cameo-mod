#!/usr/bin/env python3
"""The part of the fit of the damage tables that the table steps run (steps 2 and 3): the reference targets (every unit and building with words,
once) and the reading of a weapon's damage type and delivery. The fit itself is in ../formula. Run through runpy or exec, with
--root TREE --inventory DIR --out FILE (nothing is written here)."""
import argparse, collections, csv, json, math, pathlib, runpy, sys
import numpy as np
from scipy.optimize import lsq_linear
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True); ap.add_argument("--inventory", required=True, type=pathlib.Path); ap.add_argument("--out", required=True, type=pathlib.Path); ap.add_argument("--frozen", type=pathlib.Path, help="keep every row of this file and only give weapons that are not in it their damage factor, weapons switched on by upgrades included"); ap.add_argument("--no-targets", action="store_true"); ap.add_argument("--buildings-fifth", action="store_true", help="hold buildings to one fifth of the targets (a suggestion of the design, not decided)"); a = ap.parse_args()
here = pathlib.Path(__file__).resolve().parent; sys.path.insert(0, str(here)); sys.argv = ["side_strength.py", "--root", a.root, "--inventory", str(a.inventory)]
S = runpy.run_path(str(here / "side_strength.py"), run_name="side_strength"); hit, state, rs, lower = S["hit"], S["state"], S["rs"], S["lower"]; sys.stdout.reconfigure(encoding="utf-8")
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig"))); WORD = {r["id"]: r for r in rd("three_words")}; WP = {r["weapon"]: r for r in rd("weapon_profile")}
WT = ["Scout", "Light", "Medium", "Heavy", "Superheavy"]; TY = ["Infantry", "Vehicle", "Aircraft", "Naval", "Building"]
GR = ["Hero", "Line infantry", "Heavy infantry", "Melee", "Rocket infantry", "Sniper", "Tank", "Light combat vehicle", "Artillery", "Anti-air", "Fighter", "Strike aircraft", "Warship", "Submarine", "Capital", "Economy and support", "Defence", "Structure"]
TYPE = [("TankBuster", "Armor piercing"), ("CannonAP", "Armor piercing"), ("MissileAP", "Armor piercing"), ("Railgun", "Railgun"), ("CannonHE", "Explosive"), ("MissileHE", "Explosive"), ("Demolition", "Explosive"), ("Concussion", "Explosive"), ("Thermobaric", "Explosive"), ("MissileAA", "Fragmentation"), ("Flak", "Fragmentation"), ("Bullet", "Small arms"), ("Sniper", "Precision"), ("Arrow", "Piercing arrow"), ("Melee", "Blade and claw"),
        ("Laser", "Laser"), ("Plasma", "Plasma"), ("Tesla", "Tesla"), ("MissileTesla", "Tesla"), ("Storm", "Sonic"), ("Flame", "Fire"), ("Inferno", "Fire"), ("MissileFire", "Fire"), ("CannonFire", "Fire"), ("Chemical", "Chemical"), ("Toxic", "Chemical"), ("MissileChem", "Chemical"), ("CannonChem", "Chemical"), ("Cryo", "Cryo"), ("Magic", "Magic"), ("Nuclear", "Nuclear")]
def parts(n):
    w = WP.get(n, {}); main = max((c for c in rs.resolve_weapon(n).children if c.key.startswith("Warhead") and str(c.value) in S["DAMAGE"] and "Percentage" not in str(c.value)), key=lambda c: S["num"](c.get("Damage")) or 0, default=None); tag = main.key.split("@")[-1] if main is not None else ""; fam = tag if any(tag.startswith(k) for k, _v in TYPE) else (w.get("damage family") or "").split(", ")[0]  # the warhead that does the damage names the type
    pj = w.get("projectile") or ""; d = next((v for k, v in sorted(TYPE, key=lambda x: -len(x[0])) if fam.startswith(k)), "")
    beam = pj in ("LaserZap", "LaserZapCA", "Railgun", "LightningZap", "TeslaZap", "RadBeam", "KKNDLaser", "PlasmaBeam", "AreaBeam", "LinearPulse", "SpriteAthenaLaser")
    if not d: d = "Laser" if pj in ("LaserZap", "LaserZapCA", "KKNDLaser") else "Tesla" if pj in ("LightningZap", "TeslaZap") else "Plasma" if pj == "PlasmaBeam" else "Fire" if pj == "RadBeam" else "Armor piercing" if pj == "Missile" else "Blade and claw" if pj == "InstantHit" and float(w.get("range") or 0) < 2500 else "Small arms" if "InstantHit" in pj else "Explosive"
    if fam.startswith("Melee"): v = "Melee"
    elif pj == "GravityBomb": v = "Bomb"
    elif fam.startswith(("MissileAA", "Flak")): v = "Anti-air burst"
    elif pj in ("Missile", "NukeLaunch") or fam.startswith("Missile"): v = "Missile"
    elif beam: v = "Beam"
    elif d in ("Fire", "Chemical", "Cryo") and float(w.get("range") or 0) < 7000: v = "Spray"
    elif float(w.get("minimum range") or 0) > 0 and float(w.get("range") or 0) >= 9000 and d not in ("Small arms", "Precision") or fam.startswith("Demolition") or float(w.get("range") or 0) >= 11000 and d == "Explosive": v = "Artillery"
    elif d in ("Small arms", "Precision") or "InstantHit" in pj: v = "Bullet"
    else: v = "Cannon"
    return d, v
# targets: every unit and building with three words, once
tg = collections.Counter(); every = [x for x in WORD.values() if x["complete"]]; nb = sum(x["group today"] == "building" for x in every); fifth = (len(every) - nb) / 4 / nb if a.buildings_fifth else 1.0
for x in every:
    s = state(rs.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft")
    if s: tg[(x["weight"], x["unit type"], x["class group"], tuple(z for z in s["armor"]), s["targets"], s["maxhp"])] += fifth if x["group today"] == "building" else 1.0
share = [np.zeros(5), np.zeros(5), np.zeros(18)]
for (we, ty, g, *_r), n in tg.items():
    share[0][WT.index(we)] += n; share[2][GR.index(g)] += n
    for t in ty.split(" + "): share[1][TY.index(t)] += n / len(ty.split(" + "))
share = [s / s.sum() for s in share]
# attackers: weapon with the class group of the units that carry it (the steps cut the text here)
