#!/usr/bin/env python3
"""Joins the results of the formula runs into the number files that tables/ and generals/ start from.
Usage: py join.py RESULTS OUT
RESULTS has new_numbers_complete.csv, new_defenses.csv, new_aircraft.csv, new_ships.csv, building_prices.csv, order_prices.csv. three_words.csv is read from inventory_upstream_only beside it. OUT gets ground_units_complete.csv, unit_words.csv, defenses.csv, aircraft.csv, ships.csv, buildings.csv."""
import csv, pathlib, shutil, sys
F, O = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]); O.mkdir(parents=True, exist_ok=True)
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
def wr(n, t):
    with open(O / n, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(t[0])); z.writeheader(); z.writerows(t)
wr("unit_words.csv", [{k: r[k] for k in ("id", "name", "side", "weight", "unit type", "class group", "needs a person")} for r in rd(F.resolve().parent / "inventory_upstream_only" / "three_words.csv")])
drop = ("damage of main weapon", "new damage of main weapon", "applied", "why not", "needs its own weapon")
wr("ground_units_complete.csv", [{k: v for k, v in r.items() if k not in drop} for r in rd(F / "new_numbers_complete.csv") if r["applied"]])
shutil.copy(F / "building_prices.csv", O / "buildings.csv")
BP = {r["id"]: r["new price"] for r in rd(F / "building_prices.csv") if r["new price"]}  # a few buildings and aircraft are priced for what they produce: one price in every file
TAG = {r["id"]: r["new tag"] for r in rd(F / "building_prices.csv") if r["new tag"]}
# the game multiplies some price tags (order_prices.py): "price" and "new price" are what the player pays, "new tag" is the number to type
MULT = {r["id"]: float(r["one order costs"]) / float(r["tag"]) for r in rd(F / "order_prices.csv") if r["kind"] == "buildings"}
def one_price(r):
    if r["id"] in BP: assert not r.get("applied"), r["id"]; return r | {"new price": BP[r["id"]]} | ({"why not": "priced for what it produces or takes in, see buildings.csv; health and damage unchanged"} if "why not" in r else {})
    return r
def paid(r):
    m = MULT.get(r["id"], 1.0); tag = TAG.get(r["id"]) or r["new price"]; show = lambda x: str(round(float(x) * m)) if x not in ("", None) else x
    return r | {"price": show(r["price"]), "new price": BP[r["id"]] if r["id"] in BP else show(r["new price"]), "new tag": tag, "multiplier": f"{m:g}"}
for g in ("defenses", "aircraft", "ships"): wr(f"{g}.csv", [{k: v for k, v in paid(one_price(r)).items() if k not in ("damage of main weapon", "new damage of main weapon")} for r in rd(F / f"new_{g}.csv")])
print("written:", *sorted(p.name for p in O.iterdir()))
