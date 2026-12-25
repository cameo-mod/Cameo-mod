#!/usr/bin/env python3
"""From formula price to numbers a person can type in. The rule was written before the result.
Price: toward the formula price by at most 1.5 times, 10-credit steps, inside 75 to 350% of the class cost where the class has one. The rest: health (1,000 steps) and damage (10 steps) by one common factor. Range, speed and fire rate stay.
Damage here is the unit's own factor; the factor each weapon gets with the new tables ("damage x" in tables.json) comes on top and is included in "new damage of main weapon".
A unit whose health and damage would change more than twice keeps today's numbers and is listed: "if a unit's current stats place it so far outside the allowed band that fixing it would completely change its character, stop and ask the maintainer before editing" (FORMULA_V2 section 3d). Twice is this project's reading of "completely".
Usage: py apply_formula.py --inventory DIR --tables T.json --formula formula_prices.csv --bands bands.csv --out new_numbers.csv"""
import argparse, collections, csv, json, math, sys
ap = argparse.ArgumentParser(); [ap.add_argument("--" + k, required=True) for k in ("inventory", "tables", "formula", "bands", "out")]; ap.add_argument("--allow", default="", help="for tests: change these too, comma list of hero, support, carrier, undercounted, outlier"); ap.add_argument("--limit", type=float, default=1.5, help="for tests: the price step"); ap.add_argument("--multi", help="multi_hits.csv: offence factor of units whose shots hit more often than the fights count; only rows marked sure are used (the complete set)"); ap.add_argument("--now", help="formula prices of the units with the numbers in --out as they stand (price_formula.py --predict): correct health and damage by what is still off"); a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8"); rd = lambda f: {r["id"]: r for r in csv.DictReader(open(f, encoding="utf-8-sig"))}
P, W, F, B = rd(f"{a.inventory}/unit_profile.csv"), rd(f"{a.inventory}/three_words.csv"), rd(a.formula), rd(a.bands); T = json.load(open(a.tables, encoding="utf-8")); WP = {r["weapon"]: r for r in csv.DictReader(open(f"{a.inventory}/weapon_profile.csv", encoding="utf-8-sig"))}; POINTS = {"Scout": 10, "Light": 20, "Medium": 30, "Heavy": 40, "Superheavy": 50}
MODEL = json.load(open("work/formula/model.json"))["parameters"]; SUM = MODEL[1] + MODEL[2]  # offence and staying exponents of price_formula.py: health and damage times k change the price by k to this power
OLD, NOW = (rd(a.out), rd(a.now)) if a.now else ({}, {}); off_by = []; import statistics as st
LEVEL = st.median(math.log(float(OLD[i]["new price"]) / float(NOW[i]["formula price"])) for i in NOW if i in OLD and OLD[i]["applied"]) if NOW else 0.0  # only relative prices mean anything: the middle unit stays where it is
CHARGE = {"steelconsortium_dagger": .57, "wc2_humans_siegeengine": .77, "wc2_orcs_siegeengine": .77, "wc2_humans_dwarvenrifleman": .97}  # share of the modelled shots left once the charge before firing counts: apply_groups.py charge(), the maintainer's timing
import pathlib
# one order can bring several units for one price (order_prices.py). Off the tags of everything it brings by more than 15%, the project's margin for
# "priced right", no price of ours sets what a unit costs: left alone. run_formula.sh writes the file.
_orders = pathlib.Path(a.inventory) / "order_prices.csv";
ORDERS = {r["id"]: r for r in csv.DictReader(open(_orders, encoding="utf-8-sig")) if r["kind"] == "units" and abs(float(r["real price against tag"]) - 1) > .15}
ONCE = json.load(open("work/formula/counted_once.json"))  # counted_once.py
HITS = {}
if a.multi:
    for r in csv.DictReader(open(a.multi, encoding="utf-8-sig")): HITS.setdefault(r["id"], []).append((float(r["unit factor"] or 1), r["sure or guess"].strip().lower() == "sure"))
    HITS = {i: v[0][0] for i, v in HITS.items() if all(s for _f, s in v)}
TRUE = lambda i: (CHARGE.get(i, 1) * HITS.get(i, 1)) ** MODEL[1]
num = lambda x: float(x) if x not in ("", None) else None; rows = []; users = collections.defaultdict(set)
for i, f in F.items():
    p, w, b = P[i], W[i], B.get(i, {}); today, goal, hp = float(f["price today"]), float(f["formula price"]) * TRUE(i), float(p["health"] or 1); why = ""
    if w["class group"] == "Hero" or "commando" in (b.get("class") or ""): why = "hero or commando: the maintainer's ruling is to keep them for now"
    elif w["class group"] == "Economy and support" or (b.get("class") or "") == "support": why = "support: outside the formula by the maintainer's ruling"
    elif "passenger" in (b.get("why") or "").lower() or "cargo" in (b.get("why") or "").lower(): why = "carrier: priced by its passengers"
    elif i in ORDERS: why = f"order: one order costs {ORDERS[i]['one order costs']} and brings units with {ORDERS[i]['their tags together']} of price tags; no rule here can set that price"
    if why and why.split(":")[0].split(" ")[0] in a.allow: why = ""
    if not why and i in ONCE and not ("undercounted" in a.allow and (not a.multi or i in HITS)): why = f"undercounted: {ONCE[i]}, and the fights count it once"
    lo, hi = num(b.get("practical floor (75%)")), num(b.get("highest price (350%)")); new = min(max(goal, today / a.limit), today * a.limit); banded = min(hi or 1e9, max(lo or 0, new)); new = banded if abs(math.log(banded / goal)) <= abs(math.log(today / goal)) else new  # no class baseline is signed off, so a band may not push a price away from its target
    new = max(10, round(new / 10) * 10); k = (new / goal) ** (1 / SUM)
    if i in NOW and i in OLD and not why: gap = new / (float(NOW[i]["formula price"]) * TRUE(i)) / math.exp(LEVEL); off_by.append(abs(math.log(gap))); k = min(12.0, max(1 / 12, float(OLD[i]["damage factor"]) * gap ** (.8 / SUM))); k = min(2.0, max(.5, k)) if OLD[i]["applied"] and "outlier" not in a.allow else k  # what the new numbers are really worth against what they cost
    if i in OLD and a.now and OLD[i]["why not"].startswith("outlier"): rows.append({kk: vv for kk, vv in OLD[i].items() if kk != "needs its own weapon"}); continue  # decided once, on the first pass
    why = why or ("outlier: health and damage would change more than twice; the maintainer's rule (FORMULA_V2 section 3d) is to stop and ask" if abs(math.log(k)) > math.log(2) and not a.now and "outlier" not in a.allow else "")
    if why.startswith(("outlier", "order")): new = round(today)
    nh = max(1000, round(hp * k / 1000) * 1000); main = (p["weapons"] or "").split(", ")[0].split(" (")[0]; atk = "Tank destroyer" if w["upstream class"] == "tank_destroyer" else w["class group"]; dx = T["weapons"].get(f"{main} | {atk}", {}).get("damage x", 1); d0 = num(WP.get(main, {}).get("damage a shot")) or 0
    r = {"id": i, "name": p["name"], "side": f["side"], "weight": w["weight"], "unit type": w["unit type"], "class group": w["class group"], "armor number": POINTS[w["weight"]], "price": round(today), "formula price": round(goal), "new price": new, "health": round(hp), "new health": nh, "damage factor": round(k, 3), "main weapon": main, "damage of main weapon": round(d0), "new damage of main weapon": max(10, round(d0 * dx * k / 10) * 10) if d0 else "", "applied": "" if why else "yes", "why not": why, "at the band's edge": "yes" if (lo and abs(new - lo) < 10) or (hi and abs(new - hi) < 10) else ""}
    rows.append(r)
    if not why: users[main].add(round(k, 2))
for r in rows: r["needs its own weapon"] = "yes" if r["applied"] and len(users[r["main weapon"]]) > 1 else ""
rows.sort(key=lambda r: (r["side"], r["class group"], r["name"]))
with open(a.out, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(rows[0])); z.writeheader(); z.writerows(rows)
if off_by: print(f"before this pass: {sum(x <= math.log(1.15) for x in off_by) / len(off_by):.0%} of units within 15% of their price")
A = [r for r in rows if r["applied"]]; q = lambda v: [round(sorted(v)[int(len(v) * x)], 2) for x in (.05, .25, .5, .75, .95)]
print(f"{len(rows)} units, {len(A)} applied; left alone:", collections.Counter(r["why not"].split(":")[0] for r in rows if r["why not"])); print("price x (5th, 25th, middle, 75th, 95th):", q([r["new price"] / r["price"] for r in A])); print("health and damage x:", q([r["damage factor"] for r in A])); print("stats change over 2x either way:", sum(abs(math.log(r["damage factor"])) > math.log(2) for r in A), "| at the edge of the band:", sum(bool(r["at the band's edge"]) for r in A), "| need their own weapon:", sum(bool(r["needs its own weapon"]) for r in A))
for n in ("ra1_allies_rifleinfantry", "ra1_soviets_heavytank", "wc2_orcs_grunt", "td_gdi_mammothtank", "ra2_allies_gi", "ra2_soviets_apocalypsetank", "zerg_zergling", "harkonnen_flametank", "terran_marine"):
    r = next((r for r in rows if r["id"] == n), None)
    if r: print("  ", r["name"], "|", r["side"], "| price", r["price"], "->", r["new price"], "(formula", str(r["formula price"]) + ") | health", r["health"], "->", r["new health"], "| damage x", r["damage factor"], r["why not"])
