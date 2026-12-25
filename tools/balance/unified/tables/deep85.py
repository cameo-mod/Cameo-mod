"""Step 8, helpers: today's damage of a weapon on a target, the reference targets of four kinds, and the fire cycle of a weapon."""
import collections, math, pathlib, re, shutil, sys

from where import HERE
exec((HERE / "check85.py").read_text(encoding="utf-8").split('what = sys.argv[1]')[0])
U, W, TT = TAB_NEW
Uo, Wo, TTo = TAB_OLD
import effective_heaviness as eh, percentage_damage as pd  # noqa: E402,E401,F811
PLATING = {"HAZMAT", "COMPOSITE", "BLAST", "REFLECTOR", "ARMOR"}
HEADS = {}


def today_heads(rs, key, n):
    """side_strength.py's reading of a weapon: every damage warhead with the armor table the engine applies today"""
    if (key, n) not in HEADS:
        w = rs.resolve_weapon(n); out = []
        for x in (w.children if w is not None else ()):
            ty, d = str(x.value), num(x.get("Damage"))
            if base(x.key) != "Warhead" or not d or d <= 0 or ty not in DAMAGE:
                continue
            area = "AreaDamage" in ty; vs = pd.versus_table(x); flat, pct, pvs = d, 0.0, vs
            if area:
                h, shared = eh.heaviness_of(x), eh.heaviness_mode_of(x) == eh.MODE_SHARED
                eff = eh.shared_versus_profile(vs, h) if shared else eh.versus_profile(vs, h)
                scale = int(num(x.get("PercentageScale")))
                if ty.endswith("Percentage"):
                    flat, pct, pvs = 0.0, d / num(x.get("PercentageDenominator"), 100), eff
                elif scale > 0:
                    u_ = pd.shared_folded_units(int(d), scale, h)[1] if shared else pd.folded_units(int(d), scale)[1]
                    pct = u_ / num(x.get("PercentageDenominator"), 10000)
                    pvs = eff if shared else eh.percentage_profile(vs, pd.versus_table(x, "PercentageVersus"), pd.versus_table(x, "PercentageVersusLight"), pd.versus_table(x, "PercentageVersusHeavy"), h)
                vs = eff
            elif ty == "HealthPercentageDamage":
                flat, pct = 0.0, d / 100
            out.append((flat, vs, pct, pvs, area, pd.versus_table(x, "GenVersus"), names(x.get("ValidTargets") or "Ground, Water"), names(x.get("InvalidTargets"))))
        HEADS[key, n] = out
    return HEADS[key, n]


def percent(table, armor, area, gen):
    rows = [(x, table[x]) for x in armor if x in table]
    if area:
        body = [v for x, v in rows if x not in PLATING]; plate = [v for x, v in rows if x in PLATING]
        p = 100.0 if not body else 0.0 if min(body) <= 0 else math.exp(sum(map(math.log, body)) / len(body))
        p = p * min(plate) / 100 if plate else p
    else:
        p = 100.0
        for _x, v in rows:
            p *= v / 100
    for x in armor:
        if x in gen:
            p *= gen[x] / 100
    return p / 100


def armor_of(rs, ln, a):
    return tuple(sorted(str(c.get("Type")) for c in rs.resolve(ln[a]).children if base(c.key) == "Armor" and c.get("Type") and not c.get("RequiresCondition") or base(c.key) == "Armor" and str(c.get("RequiresCondition") or "").startswith("!") and c.get("Type")))


def today(rs, key, n, armor, types, hp):
    total = 0.0
    for flat, vs, pct, pvs, area, gen, ok, no in today_heads(rs, key, n):
        if ok & types and not no & types:
            total += flat * percent(vs, armor, area, gen) + (pct * hp * percent(pvs, armor, area, gen) if pct else 0.0)
    return total


NEWH = {}


def newv(rs, ln, tab, attacker, n, t, types, hp, shots, fp):
    return volley(rs, ln, tab, attacker, n, t, types, hp, shots, fp)


def first_of(kind, weights, types):
    out = []
    for we in weights:
        c = next((t for t in PREFER if t in U and t in LN and t in LO and t in Uo and U[t]["weight"] == we and U[t]["types"] == [kind] and hp_of(NEW, LN, t)), None) or \
            next((t for t in sorted(U) if t in LN and t in LO and t in Uo and U[t]["weight"] == we and U[t]["types"] == [kind] and hp_of(NEW, LN, t)), None)
        if c:
            out.append((c, types))
    return out


PREFER = ["ra1_soviets_rocketsoldier", "ra1_allies_lighttank", "ra1_allies_mediumtank", "ra1_soviets_mammothtank", "ra1_allies_ranger", "ra1_allies_apc"]
CLASSES = {"infantry": first_of("Infantry", ["Scout", "Light", "Medium", "Heavy"], {"Ground", "Infantry"}),
           "vehicles": first_of("Vehicle", ["Light", "Medium", "Heavy", "Superheavy"], {"Ground", "Vehicle"}),
           "aircraft": first_of("Aircraft", ["Scout", "Light", "Medium", "Heavy"], {"Air"}),
           "buildings": first_of("Building", ["Light", "Medium", "Heavy", "Superheavy"], {"Ground", "Structure", "Building"})}
print("targets:", {k: [t for t, _ in v] for k, v in CLASSES.items()})
ARM = {}


def arm(t):
    if t not in ARM:
        ARM[t] = armor_of(NOBAL, LB, t)
    return ARM[t]


def ours_attacker(n, atk):
    return sorted(a for a in set(U) & set(LN) if U[a]["attacker"] == atk and ours(a) and any(str(c.get("Weapon") or "").lower() == n for c in NEW.resolve(LN[a]).children if base(c.key) == "Armament"))


# ---- (a) the translation of every row (a report, not needed here)

# ---- (b) every state against the starting weapon, per kind of target, per second
def holds(cond):
    e = re.sub(r"[A-Za-z_][A-Za-z0-9_.\-@]*", "0", cond or "1").replace("&&", " and ").replace("||", " or ")
    return bool(eval(re.sub(r"!(?!=)", " not ", e), {}, {}))


def cycle(n):
    w = NOBAL.resolve_weapon(n); burst = int(num(w.get("Burst"), 1))
    gaps = [num(t) for t in str(w.get("BurstDelays") or "5").split(",") if t.strip()] or [5]
    return max(num(w.get("ReloadDelay"), 1) + sum(gaps[i % len(gaps)] for i in range(burst - 1)), 1), burst
