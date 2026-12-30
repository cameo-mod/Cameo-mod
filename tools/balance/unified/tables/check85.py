"""Step 8, the readings: NEW = the rules of 607eb5546 (pull request 802, which contains 801's rows), NOBAL = the same without the
unified_balance.yaml files, OLDR = the changed files as at 8aa1d670 (made by build.py from the history), and their two tables."""
import collections, csv, json, math, pathlib, re, runpy, shutil, sys

from where import HERE, IN, WORK, TREES
H = WORK / "fix"; H.mkdir(parents=True, exist_ok=True); T = HERE; TREE = TREES / "607eb5546"
OLD = TREES / "8aa1d670-files"; ADDED = {l.strip() for l in (TREES / "8aa1d670-files.added").read_text(encoding="utf-8").split("\n") if l.strip()}
sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
sys.path[:0] = [str(T), str(TREE / "tools" / "audit"), str(TREE / "tools" / "balance")]
import engine_rules  # noqa: E402
miniyaml = engine_rules.patch()
FULL = miniyaml.Ruleset.__dict__["_merge_files"].__func__
from cameo_model import Model  # noqa: E402
import effective_heaviness as eh, percentage_damage as pd  # noqa: E402,E401
base = lambda k: k.split("@")[0]
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
DAMAGE = {"AreaDamage", "AreaDamagePercentage", "SpreadDamage", "TargetDamage", "HealthPercentageDamage", "GeneralsAreaDamage", "GeneralsAreaDamagePercentage", "WarpDamage"}
rel = lambda p: p.resolve().relative_to(TREE.resolve()).as_posix()


def old_paths(paths):
    out = []
    for p in paths:
        r = rel(p)
        if r in ADDED:
            continue
        out.append(OLD / r if (OLD / r).exists() else p)
    return out


def ruleset(filt):
    miniyaml.Ruleset._merge_files = staticmethod(lambda paths: FULL(filt(paths)))
    rs = Model(TREE).rs
    _ = rs.actors, rs.weapons
    miniyaml.Ruleset._merge_files = staticmethod(FULL)
    return rs


NEW = ruleset(lambda ps: ps)
NOBAL = ruleset(lambda ps: [p for p in ps if p.name != "unified_balance.yaml"])
OLDR = ruleset(old_paths)


def table(path):
    U, W, TT = {}, {}, {}
    for p in (l.split("\t") for l in path.read_text(encoding="utf-8").split("\n") if l):
        if p[0] == "U":
            U[p[1].lower()] = dict(weight=p[2], types=p[3].split("+"), group=p[4], armor=int(p[5]), attacker=p[6], factor=int(p[7]) / 1e6)
        elif p[0] == "W":
            W[p[1].lower(), p[2]] = dict(factor=int(p[3]) / 1e6, type=p[4], delivery=p[5], row=p[6])
        elif p[0] == "T":
            TT[p[1], p[2], p[3]] = int(p[4])
    return U, W, TT


TAB_NEW = table(TREE / "mods" / "cameo" / "rules" / "unified_balance.tsv")
TAB_OLD = table(OLD / "mods" / "cameo" / "rules" / "unified_balance.tsv")


def low(rs):
    return {n.lower(): n for n in rs.actors if not n.startswith("^")}


LN, LB, LO = low(NEW), low(NOBAL), low(OLDR)


def num(s, d=0.0):
    try:
        return float(str(s).strip())
    except (TypeError, ValueError):
        return d


def names(s):
    return {t.strip() for t in str(s or "").split(",") if t.strip()}


def heads(rs, wn):
    w = rs.resolve_weapon(wn)
    if w is None:
        return None
    out = []
    for x in w.children:
        ty, d = str(x.value), num(x.get("Damage"))
        if base(x.key) != "Warhead" or not d or d <= 0 or ty not in DAMAGE:
            continue
        flat, pct = d, 0.0
        if "AreaDamage" in ty:
            h, shared = eh.heaviness_of(x), eh.heaviness_mode_of(x) == eh.MODE_SHARED
            scale = int(num(x.get("PercentageScale")))
            if ty.endswith("Percentage"):
                flat, pct = 0.0, d / num(x.get("PercentageDenominator"), 100)
            elif scale > 0:
                u_ = pd.shared_folded_units(int(d), scale, h)[1] if shared else pd.folded_units(int(d), scale)[1]
                pct = u_ / num(x.get("PercentageDenominator"), 10000)
        elif ty == "HealthPercentageDamage":
            flat, pct = 0.0, d / 100
        out.append((flat, pct, names(x.get("ValidTargets") or "Ground, Water"), names(x.get("InvalidTargets"))))
    return out


def fire_mult(rs, a, ln):
    m = 1.0
    for c in rs.resolve(ln[a]).children:
        if base(c.key) == "FirepowerMultiplier" and not c.get("RequiresCondition"):
            m *= num(c.get("Modifier"), 100) / 100
    return m


def shots_of(rs, a, ln, wn):
    """shots of one volley: armaments with this weapon that fire together times the burst"""
    r = rs.resolve(ln[a]); w = rs.resolve_weapon(wn)
    arms = [c for c in r.children if base(c.key) == "Armament" and str(c.get("Weapon") or "").strip().lower() == wn.lower() and (c.get("Name") or "primary") != "garrisoned"]
    groups = collections.Counter(str(c.get("RequiresCondition") or "") for c in arms)
    return (max(groups.values()) if groups else 1) * int(num(w.get("Burst"), 1))


def volley(rs, ln, tab, attacker, wn, target, types, hp, shots, fp):
    """UnifiedBalance.Final for one volley: every shot takes the fixed part once, warheads of one shot share it"""
    U, W, TT = tab
    a, t = U[attacker], U[target]; wr = W.get((wn.lower(), a["attacker"]))
    if not wr:
        return None
    hs = heads(rs, wn) or []
    lay = round((TT["0", wr["type"], t["weight"]] * math.exp(sum(math.log(TT["1", wr["delivery"], x]) for x in t["types"]) / len(t["types"])) * TT["2", wr["row"], t["group"]]) ** (1 / 3))
    calls = []
    for flat, share, valid, invalid in hs:
        if not (valid & types) or invalid & types:
            continue
        for raw in (flat, share * hp):
            d1 = raw * fp * wr["factor"] * a["factor"] * lay / 100
            if d1 >= 1:
                calls.append((d1, d1 * 100 / (100 + t["armor"])))
    total = 0.0
    for _ in range(shots):
        left = 0.0 if wr["type"] in ("Fire", "Chemical") else 10 * t["armor"]
        for d1, d2 in calls:
            r = max(max(1.0, d1 / 10), d2 - left); left = max(0.0, left - (d2 - r)); total += r
    return total


def hp_of(rs, ln, a):
    r = rs.resolve(ln[a])
    return next((num(r.child(k).get("HP")) for k in ("GeneralsHealth", "Health") if r.child(k) is not None and r.child(k).get("HP")), 0.0)


def damage_weapons(rs, ln, a):
    """every damaging weapon the actor itself can fire or explode with, in any state: name -> how"""
    r = rs.resolve(ln[a]); out = {}

    def add(wn, how, seen=()):
        k = wn.strip().lower()
        if not k or k in seen or len(seen) > 6:
            return
        w = rs.resolve_weapon(k)
        if w is None:
            return
        if heads(rs, k):
            out.setdefault(k, how)
        for c in w.children:
            if base(c.key) == "Warhead":
                for key in ("Weapon", "Weapons", "DetonationWeapon", "AirburstWeapon", "ShrapnelWeapons"):
                    for x in str(c.get(key) or "").split(","):
                        add(x, how, seen + (k,))
            if base(c.key) == "Projectile":
                for y in c.children:
                    if "Weapon" in y.key:
                        for x in str(y.value or "").split(","):
                            add(x, how, seen + (k,))
    for c in r.children:
        if base(c.key) == "Armament" and c.get("Weapon"):
            add(c.get("Weapon"), f"{c.key} {c.get('RequiresCondition') or ''}".strip())
        elif base(c.key) in ("Explodes", "FireWarheadsOnDeath", "FireProjectilesOnDeath", "FireWarheads"):
            for key in ("Weapon", "EmptyWeapon", "Weapons"):
                for x in str(c.get(key) or "").split(","):
                    add(x, f"{c.key} {c.get('RequiresCondition') or ''}".strip())
    return out


def line_of(path, pattern):
    for i, l in enumerate(path.read_text(encoding="utf-8-sig").split("\n"), 1):
        if re.match(pattern, l, re.I):
            return i
    return ""


TSV = TREE / "mods" / "cameo" / "rules" / "unified_balance.tsv"
INV = {r["id"].lower(): r for r in rd(IN / "inventory" / "units.csv") + rd(IN / "inventory" / "buildings.csv")}
F26 = set("td_gdi td_nod ra1_allies ra1_soviets japan ts_gdi ts_nod forgotten cabal ra2_allies ra2_soviets yuri asianalliance steelconsortium latinsyndicate naxis schwarzermond futuretech tkm ordos ixian terran protoss zerg wc2_humans wc2_orcs".split())
GEN = ("usa_", "china_", "gla_")


def ours(a):
    u = INV.get(a)
    return a.startswith(GEN) or bool(u and set(u["sides"].split(", ")) & (F26 | {"usa", "china", "gla"}))


def buildable(rs, ln, a):
    b = rs.resolve(ln[a]).child("Buildable")
    return b is not None and bool(b.get("Queue")) and "~disabled" not in str(b.get("Prerequisites") or "")
