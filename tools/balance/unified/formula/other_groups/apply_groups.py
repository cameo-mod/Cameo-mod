#!/usr/bin/env python3
"""Defenses, aircraft and ships: from formula price to numbers, with the rule of apply_formula.py. Each group keeps today's overall price level (a decision): the fights cannot see that a defense never moves, or how freely aircraft and ships do.
One pass only: the numbers are not run through the fights again. Usage: py apply_groups.py   (from the project folder; writes Formula/new_defenses.csv, new_aircraft.csv, new_ships.csv)"""
import collections, csv, json, math, statistics as st, sys
sys.stdout.reconfigure(encoding="utf-8"); rd = lambda f: {r["id"]: r for r in csv.DictReader(open(f, encoding="utf-8-sig"))}; I = "Inventory/upstream_only/"; P, W, B, T = rd(I + "unit_profile.csv"), rd(I + "three_words.csv"), rd(I + "buildings.csv"), json.load(open("Formula/tables.json", encoding="utf-8")); WP = {r["weapon"]: r for r in csv.DictReader(open(I + "weapon_profile.csv", encoding="utf-8-sig"))}; num = lambda x: float(x) if x not in ("", None) else 0.0
def charge():
    """Units that charge before firing: real shots a second against what the fight model used. the maintainer's timing, formula.py charge_attack_cycle: an AttackTesla fires MaxCharges shots in (shots - 1) x gap + ReloadDelay + wind-up; the others add the charge to the weapon's own cycle."""
    out = {}  # charge_rows.json: every actor with one of these traits and its timing fields, read from the resolved rules
    for a, t, b in json.load(open("charge_rows.json", encoding="utf-8")):
        p = P.get(a, {}); w = WP.get((p.get("weapons") or "").split(", ")[0].split(" (")[0])
        if not w: continue
        cyc, n, rl = num(w["cycle seconds"]) * 25, num(w["burst"]) or 1, num(w["reload ticks"])
        if t == "AttackTesla":
            m, up, cd = num(b.get("MaxCharges")) or 1, num(b.get("InitialChargeDelay")) or 22, num(b.get("ChargeDelay")) or 3; gap = rl + up if rl > cd else cd; out[a] = (m * n / ((m - 1) * gap + (num(b.get("ReloadDelay")) or 120) + up)) / (n / cyc)
        else: lv = [num(x) for x in str(b.get("ChargeLevel") or "0").split(",")]; out[a] = cyc / (cyc + sum(lv) / len(lv))
    return out
CH = charge(); print("charge, real shots against modelled:", {k: round(v, 2) for k, v in CH.items() if k in P and v < .97})
ONCE = json.load(open("Formula/counted_once.json"))
M = json.load(open("Formula/model_groups.json", encoding="utf-8"))  # from groups_model.py; artillery ships are only 4 units, so they follow the fleet
EXP = lambda g, c: M["defenses" if g == "defenses" else "fleet" if g == "ships" else "fighters" if c == "Fighter" else "attack aircraft"]
for g in ("defenses", "aircraft", "ships"):
    F = [r for r in rd(f"Work/units/fair_{g}.csv").values()]; pr = [r for r in F if num(r["formula price"])]; level = math.exp(st.median(math.log(num(r["price today"]) / num(r["formula price"])) for r in pr)); out = []
    for r in F:
        i, today = r["id"], num(r["price today"]); p = P.get(i, {}); hp = num(p.get("health")) or num(B.get(i, {}).get("hp")); goal = num(r["formula price"]) * level * CH.get(i, 1) ** EXP(g, r["class group"])["offence"]; total = EXP(g, r["class group"])["offence"] + EXP(g, r["class group"])["staying power"]; why = "" if goal else "no price: " + r["note or reason"]
        if not why and (r["class group"] == "Hero" or (p.get("build limit") or B.get(i, {}).get("build limit")) == "1" and r["class group"] == "Hero"): why = "hero: the maintainer's ruling is to keep them for now"
        if not why and i in ONCE: why = f"undercounted: {ONCE[i]}, and the fights count it once"
        new = max(10, round(min(max(goal, today / 1.5), today * 1.5) / 10) * 10) if goal else today; k = (new / goal) ** (1 / total) if goal else 1.0
        if not why and abs(math.log(k)) > math.log(2): why = "outlier: health and damage would change more than twice; the maintainer's rule is to stop and ask"
        main = (p.get("weapons") or r.get("weapons") or "").split(", ")[0].split(" (")[0]; dx = T["weapons"].get(f"{main} | {W.get(i, {}).get('class group', '')}", {}).get("damage x", 1); d0 = num(WP.get(main, {}).get("damage a shot"))
        out.append({"id": i, "name": r["name"], "side": r["side"], "class group": r["class group"], "price": round(today), "formula price": round(goal) if goal else "", "new price": new if not why else round(today), "health": round(hp), "new health": max(1000, round(hp * k / 1000) * 1000) if hp else "", "damage factor": round(k, 3), "main weapon": main, "damage of main weapon": round(d0), "new damage of main weapon": max(10, round(d0 * dx * k / 10) * 10) if d0 else "", "applied": "" if why else "yes", "why not": why})
    with open(f"Formula/new_{g}.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(out[0])); z.writeheader(); z.writerows(out)
    A = [r for r in out if r["applied"]]; q = lambda v: [round(sorted(v)[int(len(v) * x)], 2) for x in (.05, .5, .95)]; print(f"{g}: {len(out)} rows, level x{level:.2f}, {len(A)} changed, left:", dict(collections.Counter(r["why not"].split(":")[0] for r in out if r["why not"])), "| price x", q([r["new price"] / r["price"] for r in A]), "| stats x", q([r["damage factor"] for r in A]), "| no health found:", sum(not r["health"] for r in A))
