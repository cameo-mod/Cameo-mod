#!/usr/bin/env python3
"""What one order really costs and what it brings: price tag x every always-on ProductionCostMultiplier, against BuildAmount x (the unit + its AdditionalActors), as ProductionQueue.GetProductionCost and Production.ProduceActors do it.
Lists every unit and building whose real price differs from the tag our files use. Superweapons (x0.5) go to a count. Usage: order_prices.py --inventory DIR --out CSV [--results DIR], with TREE set to a checkout. DIR of --results has the new_*.csv and building_prices.csv files; it fills the last column, which nothing reads."""
import argparse, csv, pathlib, sys
sys.stdout.reconfigure(encoding="utf-8"); ap = argparse.ArgumentParser(); ap.add_argument("--inventory", required=True, type=pathlib.Path); ap.add_argument("--out", required=True, type=pathlib.Path); ap.add_argument("--results", type=pathlib.Path); a_ = ap.parse_args(); ROOT = pathlib.Path(__import__("os").environ["TREE"]); sys.dont_write_bytecode = True
sys.path[:0] = [str(pathlib.Path(__file__).resolve().parent), str(ROOT / "tools/audit"), str(ROOT / "tools/balance")]
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs = Model(ROOT).rs; rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
def tag(i): r = rs.resolve(i); v = r and r.child("Valued"); return float(v.get("Cost") or 0) if v else 0.0
priced = {r["id"] for f in ("new_numbers", "new_numbers_complete", "new_defenses", "new_aircraft", "new_ships", "building_prices") for r in (rd(a_.results / f"{f}.csv") if a_.results and (a_.results / f"{f}.csv").exists() else [])}; out = []
for kind in ("units", "buildings"):
    for u in rd(a_.inventory / f"{kind}.csv"):
        r = rs.resolve(u["id"]); b = r and r.child("Buildable")
        if not b or not tag(u["id"]): continue
        f, why = 1.0, []
        for c in r.children:
            if c.key.split("@")[0] != "ProductionCostMultiplier": continue
            p = [x.strip().lstrip("~") for x in (c.get("Prerequisites") or "").split(",") if x.strip()]
            if all(x.startswith("!") for x in p): f *= int(c.get("Multiplier")) / 100; why.append(c.key.split("@")[-1])
        n = int(b.get("BuildAmount") or 1); add = [x.strip() for x in (b.get("AdditionalActors") or "").split(",") if x.strip()]; order = tag(u["id"]) * f; worth = n * (tag(u["id"]) + sum(map(tag, add)))
        if abs(order / worth - 1) > .001: out.append({"kind": kind, "id": u["id"], "faction": u.get("costed for") or u.get("sides"), "tag": round(tag(u["id"])), "one order costs": round(order), "brings": f"{n} x ({u['id']}" + "".join(" + " + x for x in add) + ")", "their tags together": round(worth), "real price against tag": round(order / worth, 3), "why": " ".join(why), "in our price files": "yes" if u["id"] in priced else ""})
with open(a_.out, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(out[0])); z.writeheader(); z.writerows(out)
sw = [o for o in out if o["why"] == "Superweapon"]; print(len(out), "differ;", len(sw), "of them superweapon buildings at half their tag")
for o in out:
    if o not in sw: print(o["kind"], o["id"], "| tag", o["tag"], "| order", o["one order costs"], "| brings", o["brings"][:150], "| tags", o["their tags together"], "| x", o["real price against tag"], "|", o["why"], "| priced by us:", o["in our price files"] or "no")
