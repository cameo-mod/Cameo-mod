#!/usr/bin/env python3
"""Strength per credit of every unit, on one measure for all sides, before and after its side's upgrades.

Read-only on the game tree. Method follows the Generals team's a161-balance-stats.py (Generals, GDI and Nod only), widened to
every side in units.csv. For each unit:
  damage   every armament that is on in that state and used by an attack trait: Burst x Damage x FirepowerMultiplier over the
           full cycle ((Burst-1) x BurstDelays + ReloadDelay x ReloadDelayMultiplier), 25 ticks a second, a direct hit. Each
           damage warhead counts only against targets it allows, with the damage percent the engine applies: Heaviness bell,
           class armors averaged geometrically and plating multiplied (AreaDamage), armors multiplied (other warheads), the
           Generals layer, and the percentage half against the target's own maximum health.
           Averaged over every ground unit of every side (air-only weapons: over every aircraft).
  health   (HP + a shield that is up at the start, each against its own armor) / DamageMultiplier / the mean damage percent of
           every ground weapon in the game that can hit it.
  strength sqrt(damage per credit x health per credit). By the square law, equal money on both sides goes to the higher number.
States: base = no upgrade; upgraded = every research upgrade the side can buy, all at once (a ceiling; no promotions, no
veterancy). Left out: splash size, accuracy, range, speed, shield and health regrowth, heat/cold/corrosion/EMP effects,
abilities, carried passengers, spawned units, income, build time and the price of the upgrades themselves.

Usage: py side_strength.py --root TREE --inventory DIR   (reads units.csv, buildings.csv, upgrades.csv; writes strength.csv, sides.csv)
"""
import argparse, collections, csv, pathlib, re, statistics, sys
ap = argparse.ArgumentParser()
ap.add_argument("--root", required=True, type=pathlib.Path)
ap.add_argument("--inventory", required=True, type=pathlib.Path)
ap.add_argument("--single-damage", action="store_true", help="what-if: drop the added Cameo entry of every weapon in doubled_damage.csv; prints, writes nothing")
a = ap.parse_args()
sys.dont_write_bytecode = True
sys.stdout.reconfigure(encoding="utf-8")
sys.path[:0] = [str(a.root.resolve() / "tools/audit"), str(a.root.resolve() / "tools/balance")]
import engine_rules; engine_rules.patch()  # noqa: E402,E702  read the rules as the engine does
from cameo_model import Model  # noqa: E402
import effective_heaviness as eh, percentage_damage as pd  # noqa: E402,E401
rs = Model(a.root.resolve()).rs
TPS = 25.0
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig")))
units, buildings, upgrades = rd("units"), rd("buildings"), rd("upgrades")
base = lambda k: k.split("@")[0]


def num(s):
    try:
        return float(str(s).strip())
    except (TypeError, ValueError):
        return None


def names(s):
    return {t.strip() for t in str(s or "").split(",") if t.strip()}


TOK = re.compile(r"\s*(&&|\|\||==|!=|>=|<=|>|<|!|\(|\)|-?\d+|[A-Za-z_][\w\-.]*)")


def cond(expr, v):
    """Condition expression with unknown names 0."""
    if not expr:
        return True
    out = []
    for t in TOK.findall(expr):
        out.append({"&&": " and ", "||": " or ", "!": " not "}.get(t) or
                   (t if re.fullmatch(r"[=!<>]=?|[()]|-?\d+", t) else str(int({"true": 1, "false": 0}.get(t, v.get(t, 0))))))
    return bool(eval("".join(out), {"__builtins__": {}}))


drop = {r["weapon"].lower(): names(r["Cameo entry"]) for r in rd("doubled_damage")} if a.single_damage else {}
DAMAGE = {"AreaDamage", "AreaDamagePercentage", "SpreadDamage", "TargetDamage", "HealthPercentageDamage", "GeneralsAreaDamage",
          "GeneralsAreaDamagePercentage", "WarpDamage"}  # OpenToppedDamage hits passengers, DamagesConcrete hits terrain
PLATING = {"HAZMAT", "COMPOSITE", "BLAST", "REFLECTOR", "ARMOR"}


def percent(table, armor, area, gen):
    """Damage percent the engine applies. AreaDamageWarhead.VersusFrom, DamageWarhead.DamageVersus, GenArmour.Apply."""
    rows = [(x, table[x]) for x in armor if x in table]
    if area:
        body = [v for x, v in rows if x not in PLATING]
        plate = [v for x, v in rows if x in PLATING]
        p = 100.0 if not body else 0.0 if min(body) <= 0 else statistics.geometric_mean(body)
        p = p * min(plate) / 100 if plate else p
    else:
        p = 100.0
        for _x, v in rows:
            p *= v / 100
    for x in armor:
        if x in gen:
            p *= gen[x] / 100
    return p / 100


weapon_cache = {}


def weapon(n):
    if n in weapon_cache:
        return weapon_cache[n]
    w = rs.resolve_weapon(n)
    r = None
    if w is not None:
        heads = []
        for x in w.children:
            ty, d = str(x.value), num(x.get("Damage"))
            if base(x.key) != "Warhead" or not d or d <= 0 or ty not in DAMAGE or x.key.split("@")[-1] in drop.get(n.lower(), ()):
                continue
            area = "AreaDamage" in ty
            vs = pd.versus_table(x)
            flat, pct, pvs = d, 0.0, vs
            if area:
                h, shared = eh.heaviness_of(x), eh.heaviness_mode_of(x) == eh.MODE_SHARED
                eff = eh.shared_versus_profile(vs, h) if shared else eh.versus_profile(vs, h)
                scale = int(num(x.get("PercentageScale")) or 0)
                if ty.endswith("Percentage"):
                    flat, pct, pvs = 0.0, d / (num(x.get("PercentageDenominator")) or 100), eff
                elif scale > 0:
                    units_ = pd.shared_folded_units(int(d), scale, h)[1] if shared else pd.folded_units(int(d), scale)[1]
                    pct = units_ / (num(x.get("PercentageDenominator")) or 10000)
                    pvs = eff if shared else eh.percentage_profile(vs, pd.versus_table(x, "PercentageVersus"),
                                                                   pd.versus_table(x, "PercentageVersusLight"), pd.versus_table(x, "PercentageVersusHeavy"), h)
                vs = eff
            elif ty == "HealthPercentageDamage":
                flat, pct = 0.0, d / 100
            heads.append((flat, vs, pct, pvs, area, pd.versus_table(x, "GenVersus"), names(x.get("ValidTargets") or "Ground, Water"), names(x.get("InvalidTargets"))))
        burst = int(num(w.get("Burst")) or 1)
        dl = [num(t) for t in str(w.get("BurstDelays") or w.get("BurstDelay") or "5").split(",") if num(t) is not None] or [5]
        r = dict(heads=heads, burst=burst, gaps=sum(dl[i % len(dl)] for i in range(burst - 1)), reload=num(w.get("ReloadDelay")) or 1,
                 valid=names(w.get("ValidTargets") or "Ground, Water"), invalid=names(w.get("InvalidTargets")))
    weapon_cache[n] = r
    return r


def state(r, tokens, air):
    v = {"electronics": 1}  # working until an EMP empties it; "!electronics" is the disabled state
    if UNDER: v["underwater"] = 1
    for c in r.children:
        if base(c.key) == "Aircraft" and air:
            for k in ("AirborneCondition", "CruisingCondition"):
                if c.get(k):
                    v[c.get(k)] = 1
        elif base(c.key) == "GrantConditionOnDeploy" and c.get("UndeployedCondition"):
            v[c.get("UndeployedCondition")] = 1  # every deployable unit starts packed up
    seed = set()
    for _ in range(8):  # condition grants feed each other; repeat until nothing changes
        now = set()
        for c in r.children:
            k, name = base(c.key), c.get("Condition")
            if not name:
                continue
            if k == "GrantConditionOnPrerequisite":
                p = [t.strip("~ ").lower() for t in names(c.get("Prerequisites"))]
                if all((t[1:].strip("~ ") not in tokens) if t.startswith("!") else (t in tokens) for t in p) and cond(c.get("RequiresCondition"), {**v, **dict.fromkeys(seed, 1)}):
                    now.add(name)
            elif k == "GrantCondition" and cond(c.get("RequiresCondition"), {**v, **dict.fromkeys(seed, 1)}):
                now.add(name)
        if now == seed:
            break
        seed, last = now, seed
    else: seed = seed & last  # two states that switch each other on and off for ever: neither counts as on
    v.update(dict.fromkeys(seed, 1))
    on = lambda c: cond(c.get("RequiresCondition"), v)

    def mult(key):
        m = 1.0
        for c in r.children:
            if base(c.key) == key and num(c.get("Modifier")) is not None and on(c):
                m *= num(c.get("Modifier")) / 100
        return m
    hp = next((num(c.get("HP")) for k in ("GeneralsHealth", "Health") for c in r.children if c.key == k and num(c.get("HP"))), None)
    if not hp:
        return None
    pool = 0.0
    for c in r.children:  # a shield that is up at the start: its own pool, read against the armor worn while it holds
        if base(c.key) == "Shielded" and on(c):
            size = lambda f, q, z: (num(c.get(f)) if c.get(f) else z) + (num(c.get(q)) or 0) * hp / 100
            if min(size("MaxStrength", "MaxPercentageStrength", 1000), size("InitialStrength", "InitialPercentageStrength", 1000)) > 0:
                pool = size("InitialStrength", "InitialPercentageStrength", 1000)
                up = {**v, **({c.get("ShieldsUpCondition"): 1} if c.get("ShieldsUpCondition") else {})}
    wear = lambda vv: tuple(sorted(c.get("Type") for c in r.children if base(c.key) == "Armor" and c.get("Type") and cond(c.get("RequiresCondition"), vv)))
    armor, shield_armor = wear(v), wear(up) if pool else ()
    targets = frozenset(t for c in r.children if base(c.key) == "Targetable" and on(c) for t in names(c.get("TargetTypes")))
    fire = [c for c in r.children if base(c.key).startswith("Attack") and on(c)]
    allowed = set().union(*(names(c.get("Armaments") or "primary, secondary") for c in fire)) if fire else set()
    fp, rl, arms = mult("FirepowerMultiplier"), mult("ReloadDelayMultiplier"), []
    for c in r.children:
        if base(c.key) != "Armament" or not on(c) or (c.get("Name") or "primary") not in allowed:
            continue
        w = weapon(c.get("Weapon"))
        if w and w["heads"]:
            arms.append((c.get("Weapon"), w["burst"] * fp * TPS / max(w["gaps"] + w["reload"] * rl, 1), w))
    dm = max(mult("DamageMultiplier"), .01)
    return dict(fp=fp, rl=rl, rg=mult("RangeMultiplier"), sp=mult("SpeedMultiplier"), hp=hp / dm, maxhp=hp, shield=pool / dm, shield_armor=shield_armor, armor=armor, targets=targets, arms=arms, conditions=seed)


cache = {}


def hit(w, armor, targets, maxhp):
    """Damage of one direct shot on a target with these armors, target types and maximum health."""
    key = (id(w), armor, targets)
    if key not in cache:
        f = p = 0.0
        if w["valid"] & targets and not w["invalid"] & targets:
            for flat, vs, pct, pvs, area, gen, ok, no in w["heads"]:
                if ok & targets and not no & targets:
                    f += flat * percent(vs, armor, area, gen)
                    p += pct * percent(pvs, armor, area, gen) if pct else 0
        cache[key] = f, p
    f, p = cache[key]
    return f + p * maxhp


lower = {n.lower(): n for n in rs.actors}
grants = collections.defaultdict(set)
for u in upgrades:
    r = rs.resolve(lower[u["id"].lower()])
    got = {u["id"].lower()}
    for c in r.children:
        if base(c.key) == "ProvidesPrerequisite":
            got.add((c.get("Prerequisite") or u["id"]).strip().lower())
        elif base(c.key) == "ProvidesTeamProxyActor" and lower.get((c.get("Actor") or "").lower()):
            p = lower[c.get("Actor").lower()]
            got.add(p.lower())
            got |= {(x.get("Prerequisite") or p).strip().lower() for x in rs.resolve(p).children if base(x.key) == "ProvidesPrerequisite"}
    for s in u["sides"].split(", "):
        grants[s] |= got

rows, seen = [], set()
UNDER = False
SUBS = {r["id"] for r in rd("three_words") if r["class group"] == "Submarine"}
AIRSET = {r["id"] for r in rd("three_words") if r["unit type"] == "Aircraft"}
for u in units + [b for b in buildings if b["group"] == "defenses"]:
    if u["group"] not in ("infantry", "vehicles", "aircraft", "defenses", "naval") or not num(u["cost"]):
        continue
    r = rs.resolve(lower[u["id"].lower()])
    UNDER = u["id"] in SUBS
    s0 = state(r, frozenset(), u["group"] == "aircraft" or u["id"] in AIRSET)
    if s0:
        s1 = state(r, grants[u["costed for"]] | grants["all"], u["group"] == "aircraft" or u["id"] in AIRSET)
        rows.append((u, s0, s1))
    UNDER = False
ground = collections.Counter((s["shield_armor"] or s["armor"], s["targets"], s["maxhp"]) for u, s, _ in rows if u["group"] in ("infantry", "vehicles"))
airs = collections.Counter((s["shield_armor"] or s["armor"], s["targets"], s["maxhp"]) for u, s, _ in rows if u["group"] == "aircraft")
attack = collections.Counter()
for u, s, _ in rows:
    for n, _r, w in s["arms"]:
        attack[n] += 1


REF_HP = statistics.median(s["maxhp"] for u, s, _ in rows if u["group"] in ("infantry", "vehicles"))


def health(s):
    """Mean over the game's weapons of how fast they get through this unit, turned back into health."""
    v = n = 0
    for name, k in attack.items():
        w = weapon(name)
        full = hit(w, (), s["targets"], REF_HP)
        body = hit(w, s["armor"], s["targets"], s["maxhp"])
        if full <= 0:
            continue
        n += k
        shots = s["hp"] / body if body > 0 else None
        if s["shield"] and shots:
            worn = hit(w, s["shield_armor"], s["targets"], s["maxhp"])
            shots = shots + s["shield"] / worn if worn > 0 else None
        if shots:
            v += k / (shots * full)
    return n / v if v else None


def damage(s):
    best = 0.0
    for pool in (ground, airs):
        best = sum(k * sum(rate * hit(w, ar, tt, mh) for _n, rate, w in s["arms"]) for (ar, tt, mh), k in pool.items()) / sum(pool.values())
        if best > 0:
            break
    return best


out = []
for u, s0, s1 in rows:
    c = num(u["cost"])
    d = [(damage(s), health(s)) for s in (s0, s1)]
    row = {k: u[k] for k in ("id", "name", "costed for", "group", "cost")}
    for tag, (dm, he) in zip(("", " upgraded"), d):
        row["damage a second" + tag], row["effective health" + tag] = round(dm, 1), round(he) if he else None
        row["strength per credit" + tag] = round((dm * he) ** .5 / c, 3) if dm > 0 and he else None
    row["conditions switched on"] = ", ".join(sorted(s1["conditions"] - s0["conditions"]))
    row["weapons"] = ", ".join(n for n, _r, _w in s0["arms"])
    key = (row["name"], row["costed for"], c, row["damage a second"], row["effective health"])
    row["same stats as another entry"] = key in seen
    seen.add(key)
    out.append(row)


def write(name, table):
    if a.single_damage:
        return
    if __name__ != "__main__" and (a.inventory / name).exists():
        return  # imported by another tool: the table is already there
    f = list(dict.fromkeys(k for r in table for k in r))
    with open(a.inventory / name, "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, f)
        w.writeheader()
        w.writerows(table)


write("strength.csv", out)
old = rd("sides")
keep = ("side", "name", "units", "buildings and defenses", "upgrades", "promotions", "cost of every upgrade", "median cost to field the first of a unit")
table = []
for o in old:
    row = {k: o[k] for k in keep}
    mine = [r for r in out if r["costed for"] == o["side"] and not r["same stats as another entry"] and r["strength per credit"]]
    for label, gs in (("ground army", ("infantry", "vehicles")), ("infantry", ("infantry",)), ("vehicles", ("vehicles",)), ("aircraft", ("aircraft",)), ("defenses", ("defenses",))):
        g = [r for r in mine if r["group"] in gs]
        row[f"{label}: measured"] = len(g)
        for tag in ("", " upgraded"):
            v = [r["strength per credit" + tag] for r in g if r["strength per credit" + tag]]
            row[f"{label}{tag}"] = round(statistics.median(v), 3) if v else None
            if label == "ground army":
                row[f"best quarter{tag}"] = round(statistics.quantiles(v, n=4, method="inclusive")[2], 3) if len(v) > 1 else None
    table.append(row)
for col in ("ground army", "ground army upgraded", "best quarter", "best quarter upgraded"):
    mid = statistics.median(r[col] for r in table if r[col])
    for r in table:
        r[col + ", against the middle side"] = round(r[col] / mid, 2) if r[col] else None
write("sides.csv", table)
for r in table:
    if r["side"] in ("usa", "china", "gla"):
        print(r["side"], *(r[c + ", against the middle side"] for c in ("ground army", "ground army upgraded", "best quarter", "best quarter upgraded")))
print("states on at the start:", collections.Counter(c for _u, s0, _s in rows for c in s0["conditions"]).most_common(60))
print(len(out), "measured;", sum(1 for r in out if not r["strength per credit"]), "without a strength (unarmed, or damage the measure cannot see)")
