"""Step 2a: every armed Generals actor that can appear in a match and has no row yet.   py step2_census.py TREE OUT
TREE holds the rules with both balance files. Writes OUT/census.json (what was found and who refers to it) and prints a summary."""
import collections, csv, json, pathlib, re, sys

HERE = pathlib.Path(__file__).resolve().parent; TREE = pathlib.Path(sys.argv[1]).resolve(); H = pathlib.Path(sys.argv[2]).resolve(); H.mkdir(parents=True, exist_ok=True)
sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
sys.path[:0] = [str(HERE / "tools"), str(TREE / "tools" / "audit"), str(TREE / "tools" / "balance")]
import engine_rules; engine_rules.patch()  # noqa: E402,E702
from cameo_model import Model  # noqa: E402

rs = Model(TREE).rs; base = lambda k: k.split("@")[0]
LOW = {n.lower(): n for n in rs.actors if not n.startswith("^")}
WL = {n.lower(): n for n in rs.weapons if not n.startswith("^")}
tsv = [l.split("\t") for l in (TREE / "mods" / "cameo" / "rules" / "unified_balance.tsv").read_text(encoding="utf-8").split("\n") if l]
U = {p[1].lower(): p for p in tsv if p[0] == "U"}
W = {(p[1].lower(), p[2]) for p in tsv if p[0] == "W"}
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
NOT_REF = {"ProvidesTeamProxyActor", "UpdatesPlayerStatistics", "LobbySystemActorConditionCheckbox", "BotTransportTopology", "ColorPickerManager", "DuplicateUnitCrateAction"}
WEAPON_KEYS = ("Weapon", "Weapons", "DetonationWeapon", "AirburstWeapon", "ShrapnelWeapons", "EmptyWeapon")


DAMAGE = {"AreaDamage", "AreaDamagePercentage", "SpreadDamage", "TargetDamage", "HealthPercentageDamage", "GeneralsAreaDamage", "GeneralsAreaDamagePercentage", "WarpDamage"}


def damaging(w):
    """hurts units or buildings (concrete and dummy warheads do not count)"""
    r = rs.resolve_weapon(WL.get(w, w))
    if r is None:
        return False
    return any(base(c.key) == "Warhead" and str(c.value) in DAMAGE and str(c.get("Damage") or "").isdigit() and int(c.get("Damage")) > 0 for c in r.children)


def chain(w, seen, made):
    """the weapon and every weapon its warheads or projectile set off; actors its warheads make"""
    k = w.strip().lower()
    if not k or k in seen or k not in WL or len(seen) > 60:
        return
    seen.add(k)
    r = rs.resolve_weapon(WL[k])
    for c in r.children:
        if base(c.key) == "Warhead":
            for key in WEAPON_KEYS:
                for x in str(c.get(key) or "").split(","):
                    chain(x, seen, made)
            for key in ("Actors", "Actor"):
                made.update(x.strip().lower() for x in str(c.get(key) or "").split(",") if x.strip().lower() in LOW)
        for x in c.children:
            if base(c.key) == "Projectile" and "Weapon" in x.key:
                for y in str(x.value or "").split(","):
                    chain(y, seen, made)


CACHE = {}


def facts(a):
    """(weapons, actors referred to with the trait that does, weapons credited to the killer)"""
    if a in CACHE:
        return CACHE[a]
    r = rs.resolve(LOW[a]); weapons, refs, killer = set(), collections.defaultdict(set), set()

    def walk(node, trait):
        for c in node.children:
            key = base(c.key); field = base(node.key) if key.isdigit() else key
            vals = [x.strip() for x in str(c.value or "").split(",") if x.strip()]
            if "Weapon" in field and not field.startswith("Dynamic") or trait == "FallsToEarth" and field == "Explosion":
                for v in vals:
                    made = set(); chain(v, weapons, made)
                    for m in made:
                        refs[m].add(trait + " weapon")
            if field == "Squad":
                for x in c.children:
                    if x.key.lower() in LOW:
                        refs[x.key.lower()].add(trait + " squad")
            if trait not in NOT_REF and field not in ("Prerequisites", "Prerequisite", "Image", "RequiresCondition", "Condition", "Actors@exclude"):
                for v in vals:
                    if v.lower() in LOW:
                        refs[v.lower()].add(f"{trait}.{field}")
            walk(c, trait)

    for t in r.children:
        walk(t, base(t.key))
        if str(t.get("DamageSource") or "") == "Killer":
            for key in ("Weapon", "EmptyWeapon"):
                if t.get(key):
                    chain(str(t.get(key)), killer, set())
    refs.pop(a, None)
    CACHE[a] = (weapons, refs, killer)
    return CACHE[a]


def parents(a):
    out = []
    for c in rs.actors[LOW[a]].children:
        if base(c.key) == "Inherits" and c.value and not str(c.value).startswith("^") and str(c.value).lower() in LOW:
            p = str(c.value).lower(); out += [p] + parents(p)
    return out


file_of = lambda a: str(getattr(rs.actors[LOW[a]], "file", "")).replace("\\", "/")
generals = {a for a in LOW if "ContentPacks/Generals" in file_of(a) or a.startswith(("usa_", "china_", "gla_", "generals"))}
roots = [a for a in LOW if rs.resolve(LOW[a]).child("Buildable") is not None] + [a for a in ("player", "world") if a in LOW]
reach, todo, via = set(roots), list(roots), collections.defaultdict(set)
while todo:
    a = todo.pop()
    for t, how in facts(a)[1].items():
        via[t] |= {f"{a}: {h}" for h in how}
        if t not in reach:
            reach.add(t); todo.append(t)


def switched_off(a):
    b = rs.resolve(LOW[a]).child("Buildable")
    return b is not None and "~disabled" in str(b.get("Prerequisites") or "")


armed = sorted(a for a in generals if any(damaging(w) for w in facts(a)[0]))
report = {}
for a in armed:
    weapons = sorted(w for w in facts(a)[0] if damaging(w))
    row = U.get(a)
    lack = [w for w in weapons if not row or (w, row[6]) not in W]
    if row and not lack:
        continue
    how = sorted(via.get(a, set()))[:6]
    report[a] = dict(row=bool(row), attacker=row[6] if row else "", missing_weapons=lack, reached=a in reach, buildable=rs.resolve(LOW[a]).child("Buildable") is not None,
                     switched_off=switched_off(a), parents=parents(a), flies=any(base(c.key) == "Aircraft" for c in rs.resolve(LOW[a]).children),
                     referred_by=how, file=file_of(a).split("ContentPacks/")[-1])
targets = sorted(a for a in generals & reach if a not in U and a not in report and rs.resolve(LOW[a]).child("Health") is not None or a in generals & reach and a not in U and a not in report and rs.resolve(LOW[a]).child("GeneralsHealth") is not None)
killer = sorted({w for a in generals for w in facts(a)[2] if damaging(w)})
json.dump(dict(missing=report, unarmed_targets=targets, killer_weapons=killer, generals=sorted(generals), armed=armed), open(H / "census.json", "w", encoding="utf-8"), indent=1)
print("generals actors", len(generals), "| armed", len(armed), "| without a row or a weapon row", len(report), "| of them no U row", sum(not r["row"] for r in report.values()), "| unreached", sum(not r["reached"] for r in report.values()))
for a, r in report.items():
    print(f"{a} | {'row, lacks weapons ' + str(r['missing_weapons'])[:90] if r['row'] else 'NO ROW'}{'' if r['reached'] else ' | UNREACHED'}{' | off' if r['switched_off'] else ''}{' | flies' if r['flies'] else ''} | parents {r['parents'][:3]} | {'; '.join(r['referred_by'])[:150]}")
print("unarmed things that can be hit, without a row:", len(targets), targets[:40])
print("killer weapons:", killer)
