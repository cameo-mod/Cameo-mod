"""weapon_changes.csv: every damage warhead that has to change, computed from a frozen copy of the numbers."""
import collections, contextlib, csv, io, json, math, pathlib, re, runpy, sys
sys.dont_write_bytecode = True
here = pathlib.Path(__file__).resolve().parent; base = here.parents[2]; root = base / "master_checkout"
sys.path[:0] = [str(here), str(root / "tools/audit"), str(root / "tools/balance")]
sys.argv = ["side_strength.py", "--root", str(root), "--inventory", str(here / "frozen")]
with contextlib.redirect_stdout(io.TextIOWrapper(io.BytesIO())):
    S = runpy.run_path(str(here / "side_strength.py"), run_name="side_strength")
sys.stdout.reconfigure(encoding="utf-8")
rs, state, hit, weapon_sim, lower, cond = S["rs"], S["state"], S["hit"], S["weapon"], S["lower"], S["cond"]
rd = lambda f: list(csv.DictReader(open(here / "frozen" / f, encoding="utf-8-sig")))
T = json.load(open(here / "frozen/tables.json", encoding="utf-8")); WORD = {r["id"]: r for r in rd("three_words.csv")}; UPG = {r["id"].lower(): r for r in rd("upgrades.csv")}
UNITS = rd("units.csv") + rd("buildings.csv")
NUM = {}
for f in ("new_numbers.csv", "new_defenses.csv", "new_aircraft.csv", "new_ships.csv"):
    for r in rd(f): NUM.setdefault(r["id"], (f[:-4], r))
base_ = lambda k: k.split("@")[0]; tag = lambda k: k.split("@", 1)[1] if "@" in k else ""
def num(s, d=0.0):
    try: return float(str(s).strip())
    except Exception: return d
UNITDMG = ("AreaDamage", "AreaDamagePercentage", "SpreadDamage", "TargetDamage", "HealthPercentageDamage", "GeneralsAreaDamage", "GeneralsAreaDamagePercentage", "WarpDamage", "OpenToppedDamage")
NOTUNIT = {"DamagesConcrete": "damages concrete tiles, not units: leave as is", "AffectsIntegrity": "EMP strength, not health damage: leave as is"}
CHILD = ("FireShrapnel", "FireCluster", "FireFragment", "BackFireShrapnel", "FireRadius", "AttachDelayedWeapon", "SpawnSmokeParticle")
SPAWN = ("CarrierMaster", "MissileSpawnerMaster", "DroneSpawnerMaster", "BaseSpawnerMaster", "AirstrikeMaster", "SpawnerMaster", "MobSpawnerMaster")
RES = {}
WLOW = {n.lower(): n for n in rs.weapons}
def W(n):
    if n not in RES: RES[n] = rs.resolve_weapon(n)
    return RES[n]
def children(w):
    out = []
    for c in w.children:
        if base_(c.key) == "Warhead" and str(c.value) in CHILD:
            for k in ("Weapon", "Weapons"):
                for x in str(c.get(k) or "").split(","):
                    if x.strip(): out.append((x.strip(), f"{c.value} {tag(c.key)}"))
        if base_(c.key) == "Projectile":
            stack = [c]
            while stack:
                n = stack.pop()
                for d in n.children:
                    if base_(d.key) in ("Weapon", "Weapons") and d.value: out += [(x.strip(), "projectile trail") for x in str(d.value).split(",") if x.strip()]
                    stack.append(d)
    return out
def chain(n):
    """The weapon and every weapon it sets off, with how it is reached."""
    seen, q = [], [(n, "")]
    while q:
        x, how = q.pop(0)
        if x.lower() in {s.lower() for s, _ in seen} or W(x) is None: continue
        seen.append((x, how)); q += [(y, (how + " > " if how else "") + h) for y, h in children(W(x))]
    return seen
def switches(a):
    """condition name -> what turns it on"""
    out = collections.defaultdict(set)
    for c in a.children:
        k, name = base_(c.key), c.get("Condition")
        if k == "GrantConditionOnPrerequisite" and name:
            for p in str(c.get("Prerequisites") or "").split(","):
                p = p.strip("~! ").lower()
                if p: out[name].add(("upgrade " if p in UPG else "prerequisite ") + p)
        elif k == "GrantConditionOnDeploy":
            if c.get("DeployedCondition"): out[c.get("DeployedCondition")].add("deployed")
            if c.get("UndeployedCondition"): out[c.get("UndeployedCondition")].add("not deployed")
        elif name and k != "GrantCondition": out[name].add(k.replace("GrantCondition", "") or k)
        elif name and c.get("RequiresCondition"): out[name].add("when " + c.get("RequiresCondition"))
    return out
def arms_of(aid):
    a = rs.resolve(lower[aid.lower()]); return a, [c for c in a.children if base_(c.key) == "Armament" and c.get("Weapon")]
actors = []  # (owner id, sides, factor, factor reason, attacker class, via, actor node, armaments)
for u in UNITS:
    i = u["id"]
    if i.lower() not in lower: continue
    a, arms = arms_of(i); w = WORD.get(i, {}); kids = []
    for c in a.children:
        if base_(c.key) in SPAWN:
            for k in sorted({x.strip() for x in str(c.get("Actors") or "").split(",") if x.strip()}):
                if k.lower() in lower: kids.append((k, base_(c.key)))
    if not arms and not kids: continue
    src, r = NUM.get(i, (None, None))
    if r is None: fac, why = 1.0, "not priced by any of the four lists: factor 1"
    elif r["applied"]: fac, why = float(r["damage factor"]), f"{src}: changed"
    else: fac, why = 1.0, f"left alone ({r['why not'][:60]}): factor 1"
    atk = "Tank destroyer" if w.get("upstream class") == "tank_destroyer" else w.get("class group", "")
    group = "defense" if u.get("group") == "defenses" else "building" if u.get("group") == "other" else {"naval": "ship"}.get(u.get("group"), u.get("group"))
    meta = dict(id=i, name=u["name"], sides="; ".join(s.strip() for s in u["sides"].split(",") if s.strip()), group=group, fac=fac, why=why, atk=atk)
    if arms: actors.append((meta, "", a, arms))
    for k, trait in kids:
        ka, karms = arms_of(k)
        if karms: actors.append((meta, f"{trait} {k}", ka, karms))
SKIPPED_KIDS = []
rows = []
for meta, via, a, arms in actors:
    sw = switches(a); v0 = state(a, frozenset(), meta["group"] == "aircraft"); on0 = v0["conditions"] if v0 else set(); on0 = {**{x: 1 for x in on0}, "electronics": 1}
    for c in a.children:
        if base_(c.key) == "GrantConditionOnDeploy" and c.get("UndeployedCondition"): on0[c.get("UndeployedCondition")] = 1
    for c in arms:
        req = c.get("RequiresCondition") or ""; start = cond(req, on0)
        names = [t for t in re.findall(r"[A-Za-z_][\w\-.]*", req)]
        by = sorted({x for t in names for x in sw.get(t, ())})
        for wn, how in chain(c.get("Weapon")):
            w = W(wn); x = T["weapons"].get(f"{wn} | {meta['atk']}")
            heads = [h for h in w.children if base_(h.key) == "Warhead" and h.get("Damage") is not None and num(h.get("Damage")) != 0]
            flat_total = sum(num(h.get("Damage")) for h in heads if str(h.value) in UNITDMG and "Percentage" not in str(h.value))
            common = {"unit id": meta["id"], "unit name": meta["name"], "sides": meta["sides"], "group": meta["group"], "fired by": via, "slot": f"{c.key} ({c.get('Name') or 'primary'})", "condition": req, "switched on by": "; ".join(by)[:200], "starting state": "yes" if start else "no", "weapon": wn, "set off by": how}
            if not heads:
                rows.append(common | {"warhead tag": "", "warhead type": "", "damage today": "", "new damage": "", "exact": "", "exact value in 1/10000": "", "damage x": "", "unit factor": meta["fac"], "damage type": "", "delivery": "", "attacker class": meta["atk"], "note": "no damage warhead on this weapon (effect, launcher or script only)"})
                continue
            for h in heads:
                ty, d = str(h.value), num(h.get("Damage")); pct = "Percentage" in ty; note = []; new = exact = ""
                fine = ""
                if ty in NOTUNIT: note.append(NOTUNIT[ty])
                elif d < 0: note.append("heals or repairs (negative damage): leave as is")
                elif ty not in UNITDMG: note.append(f"warhead type {ty}: not a damage type the tables cover, leave as is")
                elif not pct and flat_total < 100: note.append("marker under 100 damage (EMP, launcher, drone): leave as is")
                elif x is None: note.append("NO CELL in tables.json for this weapon and attacker class: no number" + (" (cells exist for " + ", ".join(sorted(k.split(" | ")[1] for k in T["weapons"] if k.split(" | ")[0] == wn)) + ")" if any(k.startswith(wn + " | ") for k in T["weapons"]) else ""))
                else:
                    exact = d * x["damage x"] * meta["fac"]
                    if pct:
                        new = max(1, int(exact + .5)); den = h.get("PercentageDenominator") or "100"
                        note.append(f"percent of health, in 1/{den} of max health: whole numbers, not steps of 10")
                        if abs(new / exact - 1) > .005 and ty == "AreaDamagePercentage": fine = max(1, int(exact * 10000 / num(den, 100) + .5)); note.append("to type it exactly: Damage = the value in 'exact value in 1/10000' and PercentageDenominator: 10000")
                        elif abs(new / exact - 1) > .1: note.append(f"rounding is {new / exact - 1:+.0%} off and this warhead type has no finer unit")
                    else:
                        new = max(10, int(exact / 10 + .5) * 10)
                        if abs(new / exact - 1) > .1: note.append(f"step of 10 is {new / exact - 1:+.0%} off the exact value")
                        if num(h.get("PercentageScale")): note.append("its percent part is derived from Damage and follows by itself")
                    if ty == "OpenToppedDamage": note.append("hits passengers; the fights do not use it")
                rows.append(common | {"warhead tag": tag(h.key), "warhead type": ty, "damage today": int(d), "new damage": new, "exact": round(exact, 2) if exact != "" else "", "exact value in 1/10000": fine, "damage x": x["damage x"] if x else "", "unit factor": meta["fac"], "damage type": x["parts"][0] if x else "", "delivery": x["parts"][1] if x else "", "attacker class": meta["atk"], "note": "; ".join(note)})
PENDING = not (here / "groups_ready").exists()
for r in rows:
    if PENDING and NUM.get(r["unit id"], ("new_numbers",))[0] != "new_numbers" and r["new damage"] != "":
        r["new damage"] = r["exact"] = r["exact value in 1/10000"] = ""; r["unit factor"] = ""; r["note"] = "WAITING: version 5 numbers for defenses, aircraft and ships are not in yet: do not type"
# one safe instruction where there is no cell: multiply by the basic weapon's total factor (its damage x times the unit factor)
def slotname(r): return re.search(r"\((.*)\)", r["slot"]).group(1)
basic = collections.defaultdict(list)
for r in rows:
    if r["new damage"] != "" and r["starting state"] == "yes" and not r["set off by"] and "Percentage" not in r["warhead type"]:
        basic[r["unit id"], r["fired by"]].append(r)
for r in rows:
    r["fallback new damage (no cell: basic weapon's total factor)"] = ""; r["fallback factor taken from"] = ""
    if not r["note"].startswith("NO CELL"): continue
    L = basic.get((r["unit id"], r["fired by"])) or basic.get((r["unit id"], "")) or []
    same = [b for b in L if slotname(b) == slotname(r)] or [b for b in L if slotname(b) == "primary"] or L
    if not same: r["fallback new damage (no cell: basic weapon's total factor)"] = f"keep {r['damage today']}"; r["fallback factor taken from"] = "no basic weapon to copy: keep today's damage AND today's table (no new profile on this weapon)"; continue
    b = same[0]; f = b["damage x"] * b["unit factor"]; d = r["damage today"]; exact = d * f
    if "Percentage" in r["warhead type"]: r["fallback new damage (no cell: basic weapon's total factor)"] = f"{max(1, int(exact * 100 + .5))} with PercentageDenominator 10000" if r["warhead type"] == "AreaDamagePercentage" else max(1, int(exact + .5))
    else: r["fallback new damage (no cell: basic weapon's total factor)"] = max(10, int(exact / 10 + .5) * 10)
    r["fallback factor taken from"] = f"{b['weapon']} x{f:.3f}"
# shared weapons: same weapon, different result
use = collections.defaultdict(dict)
for r in [x for x in rows if not x["note"].startswith("WAITING")]:
    use[r["weapon"].lower()].setdefault(r["unit id"], {})[r["warhead tag"] + "/" + r["warhead type"]] = r["new damage"]
listed = {m["id"].lower() for m, *_ in actors} | {via.split(" ", 1)[1].lower() for _m, via, *_ in actors if via}
allusers = collections.defaultdict(set)
for name in rs.actors:
    if name.startswith("^"): continue
    try:
        for c in rs.resolve(name).children:
            if base_(c.key) == "Armament" and c.get("Weapon"):
                for wn, _h in chain(c.get("Weapon")): allusers[wn.lower()].add(name)
    except Exception: pass
for r in rows:
    others = use[r["weapon"].lower()]; mine = others.get(r["unit id"])
    diff = [f"{u} ({', '.join(str(v) if v != '' else 'unchanged' for v in o.values())})" for u, o in sorted(others.items()) if mine is not None and u != r["unit id"] and o != mine]
    out = sorted(x for x in allusers[r["weapon"].lower()] if x.lower() not in listed)
    r["shared with (different result: needs its own copy)"] = "; ".join(diff)
    r["also fired outside this list"] = f"{len(out)}: {', '.join(out[:6])}" if out else ""
def where(node): return str(node.file).replace("\\", "/").split("mods/")[-1] + f":{node.line}" if node is not None else ""
for r in rows:
    actor = r["fired by"].split(" ", 1)[1] if r["fired by"] else r["unit id"]
    r["unit defined in"] = where(rs.actors.get(lower.get(actor.lower(), actor))); r["weapon defined in"] = where(rs.weapons.get(next((n for n in (r["weapon"], r["weapon"].lower()) if n in rs.weapons), None) or WLOW.get(r["weapon"].lower(), "")))
FIELDS = list(rows[0])
with open(here.parent / "weapon_changes_careful.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, FIELDS); z.writeheader(); z.writerows(rows)
# ---- upgrades may not be worse than the basic version
POINTS = {"Scout": 10, "Light": 20, "Medium": 30, "Heavy": 40, "Superheavy": 50}
tg = collections.Counter()
for x in WORD.values():
    if not x["complete"] or x["id"].lower() not in lower: continue
    s = state(rs.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft")
    if s: tg[(x["weight"], x["unit type"], x["class group"], s["armor"], s["targets"], s["maxhp"])] += 1
tg = list(tg.items()); CA = {}
def per_shot(wn, atk, fac, kind):
    """per target: damage of one projectile, new tables or today's"""
    key = (wn, atk, fac, kind)
    if key not in CA:
        sim = weapon_sim(wn); x = T["weapons"].get(f"{wn} | {atk}"); out = []
        for (we, ty, g, ar, tt, mh), _k in tg:
            if not sim or not sim["heads"] or not (sim["valid"] & tt) or sim["invalid"] & tt: out.append(None); continue
            if kind == "today": out.append(hit(sim, ar, tt, mh)); continue
            if x is None: out.append(None); continue
            d = hit(sim, (), tt, mh)
            if d < 100: out.append(0.0); continue
            tt_ = [T["deliveries"][x["parts"][1]][t] for t in ty.split(" + ")]; V = (T["damage_types"][x["parts"][0]][we] * math.prod(tt_) ** (1 / len(tt_)) * T["attackers"][x["parts"][2]][g]) ** (1 / 3)
            d = d * x["damage x"] * fac * V / 100; p = POINTS[we]
            out.append(d * 100 / (100 + p) if x["parts"][0] in ("Fire", "Chemical") else max(.1 * d, d * 100 / (100 + p) - 10 * p))
        CA[key] = out
    return CA[key]
def dps(armlist, atk, fac, kind):
    tot = [None] * len(tg); written = 0.0; rng = 0.0
    for c in armlist:
        wn = c.get("Weapon"); sim = weapon_sim(wn)
        if not sim or not sim["heads"]: continue
        rate = sim["burst"] * 25 / max(sim["gaps"] + sim["reload"], 1); x = T["weapons"].get(f"{wn} | {atk}")
        flat = sum(num(h.get("Damage")) for h in W(wn).children if base_(h.key) == "Warhead" and str(h.value) in UNITDMG and "Percentage" not in str(h.value) and str(h.value) != "OpenToppedDamage")
        written += flat * (x["damage x"] * fac if (kind == "new" and x) else 1) * rate
        rng = max(rng, num(str(W(wn).get("Range") or "0").split("c")[0]) if "c" in str(W(wn).get("Range") or "") else num(W(wn).get("Range")) / 1024)
        for k, v in enumerate(per_shot(wn, atk, fac, kind)):
            if v is not None: tot[k] = (tot[k] or 0) + v * rate
    return tot, written, rng
pairs = []; nocell = set()
for meta, via, a, arms in actors:
    if meta["group"] == "building": continue
    sw = switches(a); v0 = state(a, frozenset(), meta["group"] == "aircraft"); on0 = {**{x: 1 for x in (v0["conditions"] if v0 else set())}, "electronics": 1}
    for c in a.children:
        if base_(c.key) == "GrantConditionOnDeploy" and c.get("UndeployedCondition"): on0[c.get("UndeployedCondition")] = 1
    active = lambda v: [c for c in arms if cond(c.get("RequiresCondition"), v)]
    basic = active(on0)
    if not basic: continue
    seen = set()
    groups = collections.defaultdict(set)  # what turns it on -> condition names it grants
    for name, srcs in sw.items():
        for s_ in srcs: groups[s_].add(name)
    for src, names in sorted(groups.items()):
        if src == "not deployed": continue
        v = dict(on0, **{n: 1 for n in names})
        if src == "deployed":
            for c in a.children:
                if base_(c.key) == "GrantConditionOnDeploy" and c.get("UndeployedCondition"): v.pop(c.get("UndeployedCondition"), None)
        for _ in range(4):
            for c in a.children:
                if base_(c.key) == "GrantCondition" and c.get("Condition") and c.get("RequiresCondition") and cond(c.get("RequiresCondition"), v): v[c.get("Condition")] = 1
        now = active(v); key = tuple(sorted(c.key for c in now))
        if key == tuple(sorted(c.key for c in basic)) or not now or (key, src) in seen: continue
        seen.add((key, src))
        now_w = now
        miss = [c.get("Weapon") for c in now if weapon_sim(c.get("Weapon")) and weapon_sim(c.get("Weapon"))["heads"] and f"{c.get('Weapon')} | {meta['atk']}" not in T["weapons"]]
        if miss:
            bt, bn = dps(basic, meta["atk"], meta["fac"], "today"), dps(basic, meta["atk"], meta["fac"], "new"); ut = dps(now, meta["atk"], meta["fac"], "today")
            if bn[1] > 0 and bt[1] > 0: nocell.add((meta["id"], meta["sides"], src, ", ".join(sorted(set(miss))), round(ut[1] / bt[1], 3), round(ut[1] / bn[1], 3)))
            else: nocell.add((meta["id"], meta["sides"], src, ", ".join(sorted(set(miss))), "", ""))
            continue
        res = {}
        for kind in ("new", "today"):
            (b, bw, br), (u, uw, ur) = dps(basic, meta["atk"], meta["fac"], kind), dps(now, meta["atk"], meta["fac"], kind)
            idx = [k for k in range(len(tg)) if b[k] is not None or u[k] is not None]; w_ = [tg[k][1] for k in idx]
            bs = sum((b[k] or 0) * n for k, n in zip(idx, w_)); us = sum((u[k] or 0) * n for k, n in zip(idx, w_))
            res[kind] = (bs / sum(w_) if w_ else 0, us / sum(w_) if w_ else 0, bw, uw, br, ur, sum(w_), sum(tg[k][1] for k in range(len(tg)) if b[k] is not None), sum(tg[k][1] for k in range(len(tg)) if u[k] is not None))
        n, t = res["new"], res["today"]
        if n[0] <= 0: continue
        pairs.append({"unit id": meta["id"], "sides": meta["sides"], "group": meta["group"], "fired by": via, "switched on by": src, "basic weapons": ", ".join(sorted({c.get("Weapon") for c in basic})), "upgraded weapons": ", ".join(sorted({c.get("Weapon") for c in now})),
                      "new: damage a second basic": round(n[0]), "new: upgraded": round(n[1]), "new: upgraded / basic": round(n[1] / n[0], 3), "today: upgraded / basic": round(t[1] / t[0], 3) if t[0] else "", "written damage a second, upgraded / basic": round(n[3] / n[2], 3) if n[2] else "",
                      "range basic": round(n[4], 1), "range upgraded": round(n[5], 1), "targets basic": n[7], "targets upgraded": n[8]})
worse = [p for p in pairs if p["new: upgraded / basic"] < .99]
stronger = [p for p in pairs if p["today: upgraded / basic"] not in ("", 0) and p["new: upgraded / basic"] / p["today: upgraded / basic"] > 1.5]
with open(here.parent / "weapon_upgrades_stronger_careful.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(pairs[0])); z.writeheader(); z.writerows(sorted(stronger, key=lambda p: -p["new: upgraded / basic"] / p["today: upgraded / basic"]))
print("upgraded over 1.5x stronger against basic than today:", len(stronger), "states,", len({p["unit id"] for p in stronger}), "units; by switch:", dict(collections.Counter(p["switched on by"].split(" ")[0] for p in stronger)))
with open(here.parent / "weapon_upgrades_worse_careful.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(pairs[0])); z.writeheader(); z.writerows(sorted(worse, key=lambda p: p["new: upgraded / basic"]))
with open(here / "upgrade_pairs_all.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(pairs[0])); z.writeheader(); z.writerows(pairs)
# ---- counts
owners = {m["id"] for m, *_ in actors}
exp = sum(sum(1 for h in W(wn).children if base_(h.key) == "Warhead" and h.get("Damage") is not None and num(h.get("Damage")) != 0) or 1 for m, via, a, arms in actors for c in arms for wn, _h in chain(c.get("Weapon")))
print("actors with a weapon:", len(owners), dict(collections.Counter({m["id"]: m["group"] for m, *_ in actors}.values())), "| of them through spawned craft or missiles:", len({m["id"] for m, via, *_ in actors if via}))
print("armament slots:", sum(len(arms) for *_x, arms in actors), "| rows:", len(rows), "| warheads expected from the rules:", exp, "| match:", exp == len(rows))
cat = lambda r: "number" if r["new damage"] != "" else r["note"].split(":")[0].split(" (")[0]
print("rows by outcome:", dict(collections.Counter(cat(r) for r in rows).most_common()))
print("starting state rows:", sum(r["starting state"] == "yes" for r in rows), "| switched-on rows:", sum(r["starting state"] == "no" for r in rows), "| via set-off weapons:", sum(bool(r["set off by"]) for r in rows), "| via spawned actors:", sum(bool(r["fired by"]) for r in rows))
print("percent rows:", sum("Percentage" in r["warhead type"] and r["new damage"] != "" for r in rows), "of them over 10% rounding:", sum("needs a larger" in r["note"] for r in rows))
print("weapons with no cell:", len({(r["weapon"], r["attacker class"]) for r in rows if "NO CELL" in r["note"]}), "weapon and class pairs;", sum("NO CELL" in r["note"] for r in rows), "rows")
print("rows needing their own weapon copy:", sum(bool(r["shared with (different result: needs its own copy)"]) for r in rows), "| distinct weapons:", len({r["weapon"] for r in rows if r["shared with (different result: needs its own copy)"]}))
print("rows whose weapon is also fired outside the list:", sum(bool(r["also fired outside this list"]) for r in rows), "| weapons", len({r["weapon"] for r in rows if r["also fired outside this list"]}))
print("upgrade states compared:", len(pairs), "| worse than basic:", len(worse), "| already worse today:", sum(1 for p in worse if p["today: upgraded / basic"] != "" and p["today: upgraded / basic"] < .99), "| not comparable (no cell):", len(nocell))
print("units with a worse upgrade:", len({p["unit id"] for p in worse}), "| by switch:", collections.Counter(p["switched on by"].split(" ")[0] for p in worse))
# other weapon references on these units (not weapon slots)
other = collections.Counter()
for m, via, a, arms in actors:
    for c in a.children:
        if base_(c.key) in ("FireWarheads", "PeriodicExplosion", "FireWarheadsOnDeath", "FireProjectilesOnDeath", "FireWarheadsOnDeathCA", "SpawnedExplodes"):
            names = [x.strip() for k in ("Weapon", "Weapons", "EmptyWeapon") for x in str(c.get(k) or "").split(",") if x.strip()]
            if any(W(x) is not None and any(base_(h.key) == "Warhead" and str(h.value) in UNITDMG and num(h.get("Damage")) >= 100 for h in W(x).children) for x in names): other[base_(c.key)] += 1
print("damage outside weapon slots on these actors (not listed):", dict(other))
nc = sorted(nocell, key=str)
with open(here.parent / "weapon_upgrades_no_cell_careful.csv", "w", newline="", encoding="utf-8-sig") as h:
    z = csv.writer(h); z.writerow(["unit id", "sides", "switched on by", "weapons without a cell", "written damage a second, upgraded / basic today", "upgraded (left as today) / basic with its new number"]); z.writerows(nc)
k = [x for x in nc if x[4] != ""]
print("no-cell upgrade states with written damage:", len(k), "| if the upgraded weapon is left as it is it ends BELOW the new basic:", sum(x[5] < .99 for x in k), "of them not below today:", sum(x[5] < .99 and x[4] >= .99 for x in k), "| over 1.5 times its ratio of today:", sum(x[4] > 0 and x[5] / x[4] > 1.5 for x in k))

EX = {}
for u in UNITS:
    i = u["id"]
    if i.lower() not in lower: continue
    a = rs.resolve(lower[i.lower()]); armed = any(num(h.get("Damage")) >= 100 for c in a.children if base_(c.key) == "Armament" and c.get("Weapon") for wn, _h in chain(c.get("Weapon")) for h in W(wn).children if base_(h.key) == "Warhead" and str(h.value) in UNITDMG)
    for c in a.children:
        k = base_(c.key)
        if k not in ("FireWarheadsOnDeath", "FireWarheadsOnDeathCA", "PeriodicExplosion", "FireProjectilesOnDeath", "SpawnedExplodes", "FireWarheads"): continue
        for key in ("Weapon", "Weapons", "EmptyWeapon"):
            for n in [x.strip() for x in str(c.get(key) or "").split(",") if x.strip()]:
                for wn, _how in chain(n):
                    d = [num(h.get("Damage")) for h in W(wn).children if base_(h.key) == "Warhead" and str(h.value) in UNITDMG and "Percentage" not in str(h.value)]
                    p = [num(h.get("Damage")) for h in W(wn).children if base_(h.key) == "Warhead" and "Percentage" in str(h.value)]
                    if max(d + [0]) < 100 and max(p + [0]) <= 0: continue
                    e = EX.setdefault((wn, "periodic" if k == "PeriodicExplosion" else "on death" if "Death" in k or k == "SpawnedExplodes" else "triggered"), dict(units=set(), attack=set(), flat=int(sum(x for x in d if x > 0)), pct=int(sum(x for x in p if x > 0)), heals=any(x < 0 for x in d + p)))
                    e["units"].add(i)
                    if not armed: e["attack"].add(i)
out = []
for (wn, kind), e in sorted(EX.items()):
    cells = sorted(k.split(" | ")[1] for k in T["weapons"] if k.split(" | ")[0] == wn)
    out.append({"weapon": wn, "fires": kind, "gets the new tables": "yes" if e["flat"] >= 100 or e["pct"] > 0 else "no", "flat damage": e["flat"], "percent parts": e["pct"], "units": len(e["units"]), "units with no other damaging weapon": "; ".join(sorted(e["attack"])[:8]), "example units": "; ".join(sorted(e["units"])[:4]), "cells in tables.json": ", ".join(cells)})
with open(here.parent / "explosions_careful.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(out[0])); z.writeheader(); z.writerows(out)
print("explosion weapons that damage units:", len(out), collections.Counter(o["fires"] for o in out), "| with a cell:", sum(bool(o["cells in tables.json"]) for o in out), "| the only attack of a unit:", sum(bool(o["units with no other damaging weapon"]) for o in out))
