#!/usr/bin/env python3
"""What the 100% rule of the three-layer design is weighted by: how many real units and buildings carry each weight, unit type and class group, for the sides that are loaded.
Follows design version 07 section 3.3: every separately buildable unit or building of a loaded side counts once, a hybrid gives half a vote to each type, Economy and support stays exactly 100. Buildings are shown at full count and held to one fifth (the maintainer's suggestion).
Also: which side lacks which weight (infantry and vehicles together), and the maintainer's section 3.6 example rows averaged over the real shares.
Usage: py layer_shares.py --inventory DIR   writes layer_shares.csv and weight_gaps.csv"""
import argparse, collections, csv, math, pathlib, sys
ap = argparse.ArgumentParser(); ap.add_argument("--inventory", required=True, type=pathlib.Path); a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8")
r = [x for x in csv.DictReader(open(a.inventory / "three_words.csv", encoding="utf-8-sig")) if x["complete"]]; bld = [x["group today"] == "building" for x in r]; nb, nu = sum(bld), len(r) - sum(bld)
VIEWS = {"every unit and building once": [1.0] * len(r), "buildings held to one fifth": [nu / 4 / nb if b else 1.0 for b in bld], "units only": [0.0 if b else 1.0 for b in bld]}
ORDER = {"weight": ["Scout", "Light", "Medium", "Heavy", "Superheavy"], "unit type": ["Infantry", "Vehicle", "Aircraft", "Naval", "Building"], "class group": ["Hero", "Line infantry", "Heavy infantry", "Melee", "Rocket infantry", "Sniper", "Tank", "Light combat vehicle", "Artillery", "Anti-air", "Fighter", "Strike aircraft", "Warship", "Submarine", "Capital", "Economy and support", "Defence", "Structure"]}
share = {}; rows = []
for v, w in VIEWS.items():
    for k in ORDER:
        c = collections.Counter()
        for x, z in zip(r, w):
            p = x[k].split(" + ")
            for y in p: c[y] += z / len(p)
        t = sum(c.values()); share[v, k] = {y: c[y] / t for y in ORDER[k]}
for k in ORDER:
    for y in ORDER[k]: rows.append({"layer": k, "word": y, "count": sum(1 for x in r if y in x[k].split(" + "))} | {f"share, {v} %": round(share[v, k][y] * 100, 1) for v in VIEWS})
def wr(n, t):
    with open(a.inventory / f"{n}.csv", "w", newline="", encoding="utf-8-sig") as h: x = csv.DictWriter(h, list(t[0])); x.writeheader(); x.writerows(t)
wr("layer_shares", rows); print(f"{len(r)} items: {nu} units, {nb} buildings and defenses")
for x in rows: print(f"{x['layer']:12}{x['word']:22}", *[f"{z:>7}" for z in list(x.values())[2:]])
INF = ["Line infantry", "Heavy infantry", "Melee", "Rocket infantry", "Sniper"]
EX = {"weight": {"Armor piercing": [36, 59, 100, 169, 280], "Small arms": [280, 169, 100, 59, 36], "Explosive": [200, 150, 100, 70, 48]}, "unit type": {"Bullet": [195, 73, 100, 73, 97], "Cannon": [51, 195, 51, 148, 133], "Missile": [45, 185, 185, 100, 65], "Artillery": [140, 90, 40, 100, 200]},
      "class group": {"Tank destroyer": [250 if g == "Tank" else 85 if g in INF else 95 if g in ("Defence", "Structure") else 100 for g in ORDER["class group"]]}}
print("\nHis example rows (made for one vote per word), averaged over the real shares:")
for k, t in EX.items():
    for n, v in t.items(): print(f"  {n:16}", *[f"{view}: {math.exp(sum(share[view, k][y] * math.log(z) for y, z in zip(ORDER[k], v))):.1f};" for view in VIEWS])
for v in VIEWS: s = share[v, "class group"]; i = sum(s[g] for g in INF); print(f"tanks {s['Tank']:.1%}, five infantry groups {i:.1%} ({v}): 250 on tanks, paid by infantry alone, needs {100 * 2.5 ** (-s['Tank'] / i):.0f}")
side = collections.defaultdict(lambda: collections.defaultdict(list))
for x in csv.DictReader(open(a.inventory / "three_words.csv", encoding="utf-8-sig")):
    if x["group today"] in ("infantry", "vehicles") and x["weight"] and x["unit type"] != "Aircraft":
        for s in x["sides"].split(", "): side[s][x["weight"]].append(x["name"])
g = [{"side": s, "missing": ", ".join(w for w in ORDER["weight"] if not d[w])} | {w: len(d[w]) for w in ORDER["weight"]} | {"only one": "; ".join(f"{w}: {d[w][0]}" for w in ORDER["weight"] if len(set(d[w])) == 1)} for s, d in sorted(side.items()) if s and s != "all"]
wr("weight_gaps", g); print("\nWeights per side, infantry and vehicles together"); [print(" ", x["side"], "| missing:", x["missing"] or "-", "|", *[x[w] for w in ORDER["weight"]], "|", x["only one"]) for x in g]
