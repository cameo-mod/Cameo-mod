#!/usr/bin/env python3
"""How each side turns credits into units: every building with a unit lane, what the lane can absorb, and what it costs.
A lane's rate = median over the units it can build of cost / build seconds, in the lobby default (Hybrid): each unit building has its own lane,
only base construction is shared. Larva hatcheries run MaxParallel lanes in every mode. Low power and larva regrowth are not in it.
Usage: py production.py --root TREE --inventory DIR   (writes production.csv, production_sides.csv)"""
import argparse, csv, pathlib, re, statistics as st, sys
ap = argparse.ArgumentParser()
ap.add_argument("--root", required=True, type=pathlib.Path); ap.add_argument("--inventory", required=True, type=pathlib.Path)
a = ap.parse_args(); sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
sys.path.insert(0, str(a.root.resolve() / "tools/audit"))
import engine_rules; engine_rules.patch()  # noqa: E402,E702  read the rules as the engine does
from cameo_model import Model  # noqa: E402
m = Model(a.root.resolve()); rs = m.rs; low = {n.lower(): n for n in rs.actors}
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig")))
U, B = rd("units"), rd("buildings"); armed = {r["id"] for r in rd("strength") if r["strength per credit"]}; base = lambda k: k.split("@")[0]
names = lambda s: {t.strip() for t in str(s or "").split(",") if t.strip()}
cost = {b["id"].lower(): b for b in B}
QUEUES = re.compile(r"ProductionQueue$|ProductionQueueFromSelection$")
rows, sides = [], []
for s in rd("sides"):
    side = s["side"]; mine = [u for u in U if side in u["sides"].split(", ") or u["sides"] == "all"]
    ids = [b["id"] for b in B if b["costed for"] == side] + list(m.starting_actors(side))
    ids += [x.get("IntoActor") for i in ids if i.lower() in low for x in rs.resolve(low[i.lower()]).children if base(x.key) == "Transforms" and x.get("IntoActor")]
    side_rows = []
    for i in dict.fromkeys(ids):
        if i.lower() not in low: continue
        r = rs.resolve(low[i.lower()])
        makes = set().union(*[names(c.get("Produces")) for c in r.children if base(c.key).endswith("Production") and c.get("Produces")] or [set()])
        for c in r.children:
            if not base(c.key).endswith("ProductionQueue") or not c.get("Type") or (makes and c.get("Type") not in makes): continue
            can = [u for u in mine if c.get("Type") in names(u["queue"]) and float(u["build seconds"] or 0) > 0 and float(u["cost"] or 0) > 0]
            can = [u for u in can if u["id"] in armed]  # lanes that only make workers are not army output
            if not can: continue
            lanes = int(float(c.get("MaxParallel") or 1))
            speed = 100 / float(c.get("BuildDurationModifier") or 100)  # 25 = four times as fast (reinforcement pads, drop ships)
            rate = speed * st.median(float(u["cost"]) / float(u["build seconds"]) for u in can)
            v = next((x.get("Cost") for x in r.children if x.key == "Valued"), None)
            price = float(cost.get(i.lower(), {}).get("cost") or v or 0)
            first = float(cost.get(i.lower(), {}).get("cost to field the first one") or price)
            side_rows.append({"side": side, "producer": i, "name": cost.get(i.lower(), {}).get("name", ""), "queue": c.get("Type"), "kind": base(c.key), "lanes": lanes, "speed against a normal lane": speed, "units it can build": len(can),
                              "producer cost": price, "cost to have the first one": first, "credits a second per lane": round(rate, 1), "credits a second, all lanes": round(rate * lanes, 1),
                              "credits a second per 1,000 spent on another one": round(rate * lanes / price * 1000, 1) if price else None})
    rows += side_rows
    army = [r for r in side_rows if "Infantry" in r["queue"] or "Vehicle" in r["queue"]]
    out = {"side": side, "name": s["name"], "army producers": ", ".join(f'{r["name"] or r["producer"]} ({r["lanes"]})' for r in army)}
    if army:
        best = max(army, key=lambda r: r["credits a second per 1,000 spent on another one"] or 0)
        out |= {"cheapest way to add output": best["name"] or best["producer"], "its cost": best["producer cost"], "credits a second it adds": best["credits a second, all lanes"],
                "added per 1,000 spent": best["credits a second per 1,000 spent on another one"], "one of each: credits a second": round(sum(r["credits a second, all lanes"] for r in army), 1),
                "one of each: cost": sum(r["producer cost"] for r in army)}
    sides.append(out)
for n, t in (("production", rows), ("production_sides", sides)):
    with open(a.inventory / f"{n}.csv", "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, list(dict.fromkeys(k for r in t for k in r))); w.writeheader(); w.writerows(t)
for r in sorted(sides, key=lambda r: -(r.get("added per 1,000 spent") or 0)): print(*[r.get(k, "") for k in ("side", "cheapest way to add output", "its cost", "credits a second it adds", "added per 1,000 spent", "one of each: credits a second", "one of each: cost", "army producers")], sep=" | ")
