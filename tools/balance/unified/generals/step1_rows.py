"""Step 1: the Generals rows of the table.   py step1_rows.py TREE FIRST_TABLE OUT
Starts from the first pull request's table plus the Generals rows of the formula's run on Generals (data/generals_complete.tsv), follows everything a
Generals unit can turn into, send out or leave behind, gives every damaging weapon they reach an entry, then keeps every upgraded or elite state at
today's advantage over the starting weapon. No row of the first table is changed. TREE is the mod with the Generals pack before the balance."""
import collections, csv, json, math, pathlib, re, shutil, sys

HERE = pathlib.Path(__file__).resolve().parent; INPUTS = HERE.parent / "inputs"; T = HERE / "tools"
TREE = pathlib.Path(sys.argv[1]).resolve(); FIRST = pathlib.Path(sys.argv[2]).resolve(); H = pathlib.Path(sys.argv[3]).resolve()
DATA = HERE / "data"; sys.dont_write_bytecode = True; H.mkdir(parents=True, exist_ok=True)
sys.path.insert(0, str(HERE))
import common
INV = common.inventory(TREE, H / "inv")                     # fit_tables' helper writes into the inventory it reads
sys.argv = ["fit_tables.py", "--root", str(TREE), "--inventory", str(INV), "--out", str(H / "unused.json")]
src = (T / "fit_tables.py").read_text(encoding="utf-8"); src = src[:src.index("# attackers: weapon with the class group")]
ns = {"__file__": str(T / "fit_tables.py"), "__name__": "f"}; sys.path.insert(0, str(T)); exec(compile(src, "f", "exec"), ns)
rs, S, parts, tg, WP = ns["rs"], ns["S"], ns["parts"], ns["tg"], ns["WP"]
hit = ns.get("hit") or S["hit"]
X = json.load(open(INPUTS / "tables.json", encoding="utf-8"))
base = lambda k: k.split("@")[0]
lower = {n.lower(): n for n in rs.actors if not n.startswith("^")}
low_w = {n.lower(): n for n in rs.weapons if not n.startswith("^")}
TT = list(tg.items())

# ---- the tables we start from
ours = FIRST.read_text(encoding="utf-8").replace("\r\n", "\n").rstrip("\n").split("\n")
run_rows = (DATA / "generals_complete.tsv").read_text(encoding="utf-8-sig").replace("\r\n", "\n").rstrip("\n").split("\n")
U = {p[1]: p for p in (l.split("\t") for l in ours if l.startswith("U\t"))}
W = {(p[1], p[2]): p for p in (l.split("\t") for l in ours if l.startswith("W\t"))}
OUR_U, OUR_W = set(U), set(W)
gen = []
for p in (l.split("\t") for l in run_rows):
    if p[0] == "U" and p[1] not in U:
        U[p[1]] = p; gen.append(p[1])
    elif p[0] == "W" and (p[1], p[2]) not in W:
        W[p[1], p[2]] = p
G_start = sorted(gen); old_gen_w = {k for k in W if k not in OUR_W}

# ---- everything a Generals unit can turn into, send out or leave behind
FORM = {("Transforms", "IntoActor"), ("TransformOnCapture", "IntoActor"), ("TransformOnCondition", "IntoActor")}
MAKE = ("UnitType", "Mines", "Actors", "UnitTypes", "ActorType", "ActorTypes", "Actor", "DeliveringActor", "Mine", "PilotActor", "DriverActor", "DropItems", "InitialUnits", "IntoActor")
NOT_MAKE = {"ProvidesTeamProxyActor", "UpdatesPlayerStatistics", "LobbySystemActorConditionCheckbox", "DuplicateUnitCrateAction", "GrantConditionOnProduction",
            "BotTransportTopology", "CrateSpawner", "ColorPickerManager", "ActorSpawnManager", "GiveBaseBuilderCrateAction", "StartingUnits"}
ACACHE, KILLER, ARMTRAITS = {}, {}, collections.Counter()


def damaging(w):
    r = rs.resolve_weapon(w)
    if r is None:
        return False
    for c in r.children:
        if base(c.key) == "Warhead" and str(c.value) != "DummyWarhead":
            d = str(c.get("Damage") or "0")
            if d.isdigit() and int(d) > 0:
                return True
    return False


def chain(w, seen):
    r = rs.resolve_weapon(w)
    if r is None or w.lower() in seen[0] or len(seen[0]) > 40:
        return seen
    seen[0][w.lower()] = w
    for c in r.children:
        if base(c.key) == "Warhead":
            for key in ("Weapon", "Weapons", "DetonationWeapon", "AirburstWeapon"):
                for x in str(c.get(key) or "").split(","):
                    if x.strip():
                        chain(x.strip(), seen)
            for key in ("Actors", "Actor"):
                for x in str(c.get(key) or "").split(","):
                    if x.strip().lower() in lower:
                        seen[1].add(x.strip().lower())
        for x in c.children:
            if base(c.key) == "Projectile" and "Weapon" in x.key:
                for y in str(x.value or "").split(","):
                    if y.strip():
                        chain(y.strip(), seen)
    return seen


def facts(a):
    """(weapons by name, turns into, makes, has health, flies)"""
    if a in ACACHE:
        return ACACHE[a]
    r = rs.resolve(lower[a]); weapons, forms, made = {}, set(), set()

    def walk(node, trait):
        for c in node.children:
            key = base(c.key)
            field = base(node.key) if key.isdigit() else key
            vals = [x.strip() for x in str(c.value or "").split(",") if x.strip()]
            if ("Weapon" in field and not field.startswith("Dynamic")) or (trait == "FallsToEarth" and field == "Explosion"):
                for v in vals:
                    if rs.resolve_weapon(v) is not None:
                        got = chain(v, ({}, set())); weapons.update(got[0]); made.update(got[1])
                        if field == "Weapon" and "Armament" in trait:
                            ARMTRAITS[trait] += 1
            if field == "Squad":                             # ClassicAirstrikePower: the planes are the keys
                made.update(x.key.lower() for x in c.children if x.key.lower() in lower)
            names = [v.lower() for v in vals if v.lower() in lower and not v.startswith("^")]
            if names and len(names) == len(vals) and trait not in NOT_MAKE:
                if (trait, field) in FORM:
                    forms.update(names)
                elif field in MAKE:
                    made.update(names)
            walk(c, trait)

    for t in r.children:
        walk(t, base(t.key))
        if str(t.get("DamageSource") or "") == "Killer":
            for key in ("Weapon", "EmptyWeapon"):
                if t.get(key):
                    KILLER.update(chain(str(t.get(key)), ({}, set()))[0])
    health = r.child("Health") is not None or r.child("GeneralsHealth") is not None
    ACACHE[a] = (weapons, forms, made, health, any(base(c.key) == "Aircraft" for c in r.children))
    return ACACHE[a]


missing = [a for a in G_start if a not in lower]
mine, added, todo = set(G_start), {}, [a for a in G_start if a in lower]
# Boss General copies and bot-only variants: the run left them without words (data/no_words.csv) and writes today's price and health back on them.
# Rule: the standard unit's words and attacker class, damage factor 1.
norm = lambda a: re.sub(r"_e\d$", "", re.sub(r"^(usa|china|gla)_(leang)?", "", a)).replace("_", "")
stand = collections.defaultdict(list)
for a in G_start:
    stand[norm(a)].append(a)


def standard(a):
    for key in (norm(a),):
        hits = stand.get(key) or [x for k, v in stand.items() if k.startswith(key) or key.startswith(k) and len(k) > 5 for x in v]
        if hits:
            return sorted(hits, key=lambda x: (abs(len(norm(x)) - len(key)), ["china", "usa", "gla"].index(x.split("_")[0]) if x.split("_")[0] in ("china", "usa", "gla") else 3, x))[0]
    return None


variants, no_standard = [], []
for r in csv.DictReader(open(DATA / "no_words.csv", encoding="utf-8-sig")):
    a = r["id"].lower()
    if a not in lower or a in U or r["switched off"] or "comingsoon" in a or "comingsoon" in r["prerequisites"]:
        continue
    s = standard(a)
    if not s:
        no_standard.append(a); continue
    m = U[s]; U[a] = ["U", a, m[2], m[3], m[4], m[5], m[6], "1000000"]; added[a] = ("variant", s); mine.add(a); todo.append(a); variants.append((a, s))
while todo:
    nxt = []
    for i in todo:
        weapons, forms, made, _h, _f = facts(i)
        for rel, targets in (("form", forms), ("made", made)):
            for a in sorted(targets):
                if a in U:
                    continue
                w2, f2, m2, health, flies = facts(a)
                if not (health or any(damaging(n) for n in w2.values()) or f2 or m2):
                    continue
                m = U[i]
                wreck = rel == "made" and "husk" in a
                if rel == "form" or wreck:
                    U[a] = ["U", a, m[2], m[3], m[4], m[5], m[6], m[7]]; added[a] = ("form" if not wreck else "wreck", i)
                else:
                    U[a] = ["U", a, "Scout", "Aircraft" if flies else "Vehicle", m[4], "10", m[6], m[7]]; added[a] = ("made", i)
                mine.add(a); nxt.append(a)
    todo = sorted(nxt)

need = {}
for i in sorted(mine):
    if i in lower:
        for low, name in facts(i)[0].items():
            if damaging(name) and (low, U[i][6]) not in W:
                need.setdefault((low, U[i][6]), (name, i))
for low, name in sorted(KILLER.items()):
    if damaging(name):
        for atk in sorted({r[6] for r in U.values()}):
            if (low, atk) not in W:
                need.setdefault((low, atk), (name, "killer"))


def weapon(n):
    return S["weapon"](low_w.get(n, n))


def layer(d, v, row, i):
    we, ty, g = TT[i][0][:3]
    return (X["damage_types"][d][we] * math.exp(sum(math.log(X["deliveries"][v][t]) for t in ty.split(" + ")) / len(ty.split(" + "))) * X["attackers"][row][g]) ** (1 / 3) / 100


def mean(idx, f):
    total = sum(TT[i][1] for i in idx)
    return sum(TT[i][1] * f(i) for i in idx) / total


def dmg(w, i, armor):
    (_we, _ty, _g, ar, tt, mh), _k = TT[i]
    return hit(w, ar if armor else (), tt, mh)


HURT = {}


def hurts(n):
    if n in HURT:
        return HURT[n]
    w = weapon(n); major, old = [], []
    if w:
        top = max((h[0] for h in w["heads"]), default=0)
        heads = [h for h in w["heads"] if (h[0] >= .5 * top if top else h[2])]
        for i, ((we, ty, g, ar, tt, mh), k) in enumerate(TT):
            if not (w["valid"] & tt) or w["invalid"] & tt:
                continue
            if not (hit(w, (), tt, mh) > 0 and hit(w, ar, tt, mh) > 0):
                continue
            old.append(i)
            if any(h[6] & tt and not h[7] & tt for h in heads):
                major.append(i)
    HURT[n] = (major, old)
    return HURT[n]


def fit(n, d, v, row, idx):
    w = weapon(n)
    return math.exp(mean(idx, lambda i: math.log(dmg(w, i, True) / dmg(w, i, False)) - math.log(layer(d, v, row, i))))


# entries for the new weapons, against what their main warheads hurt
left_w, fitted_new = [], []
for (low, atk), (name, unit) in sorted(need.items()):
    n = next((k for k in (low, name) if rs.resolve_weapon(k) is not None), None)
    try:
        w = weapon(low)
    except Exception as e:                                   # noqa: BLE001
        w, why = None, f"the fit cannot read it ({type(e).__name__})"
    else:
        why = "no damage warhead the fit can read"
    if not w:
        left_w.append((name, atk, unit, why)); continue
    d, v = parts(n); row = atk if atk in X["attackers"] else "Defence"
    major, old = hurts(low)
    idx = major or old
    if not idx:
        left_w.append((name, atk, unit, "does no damage to any target of the reference set")); continue
    W[low, atk] = ["W", low, atk, str(round(fit(low, d, v, row, idx) * 1e6)), d, v, row]; fitted_new.append((low, atk))

# ---- the run's Generals entries, fitted again where the main warheads hurt less than the old fit took in
NEW = {k: list(p) for k, p in W.items()}; why = {}; refit = []; repro = [0, 0]; moved = []
# weapons redefined by pull request 800 after the run: their entries are fitted again
CHANGED_ = {"china_artillerybarrage1", "china_nukecannonneutron", "usa_a10miss", "usa_avengerlaser", "usa_fuelbomb", "usa_gecarpetbomb", "usa_motherbomb"}
for k in sorted(old_gen_w):
    n, atk = k; p = W[k]
    if not weapon(n):
        continue
    major, old = hurts(n)
    if not old:
        continue
    changed_ = n in CHANGED_
    if changed_:
        moved.append(n)
    if not major or major == old and not changed_:
        continue
    repro[1] += 1; repro[0] += abs(fit(n, p[4], p[5], p[6], old) / (int(p[3]) / 1e6) - 1) < .02
    NEW[k][3] = str(round(fit(n, p[4], p[5], p[6], major) * 1e6)); why[k] = "fitted again against what its main warheads hurt"; refit.append(k)
gen_w = old_gen_w | set(fitted_new)


def holds(cond):
    if not cond:
        return True
    e = re.sub(r"[A-Za-z_][A-Za-z0-9_.\-@]*", "0", cond).replace("&&", " and ").replace("||", " or ")
    e = re.sub(r"!(?!=)", " not ", e)
    try:
        return bool(eval(e, {}, {}))                        # noqa: S307  digits and operators only
    except Exception:                                       # noqa: BLE001
        return False


def arms(unit):
    out = []
    for c in rs.resolve(lower[unit]).children:
        if "Armament" not in c.key.split("@")[0] or not c.get("Weapon"):
            continue
        n = str(c.get("Weapon")).strip().lower(); w = weapon(n)
        if not w or not w["heads"]:
            continue
        air = bool(w["valid"]) and all("Air" in t for t in w["valid"])
        out.append(((str(c.get("Name") or "primary"), air), n, holds(str(c.get("RequiresCondition") or "")), c.key, str(c.get("RequiresCondition") or "")))
    return out


PAIRS = []
for u in sorted(mine):
    if u not in lower:
        continue
    A = arms(u)
    for slot, n, on, key, cond in A:
        if on:
            continue
        start = [m for s, m, o, _k, _c in A if o and s == slot] or [m for s, m, o, _k, _c in A if o and s[1] == slot[1]]
        if start and n != start[0]:
            PAIRS.append((u, slot, start[0], n, key, cond))
STARTING = {(n, U[u][6]) for u in U if u in lower for _s, n, on, _k, _c in arms(u) if on}


def common(a, b):
    x = sorted(set(hurts(a)[0]) & set(hurts(b)[0]))
    return x or sorted(set(hurts(a)[1]) & set(hurts(b)[1]))


def advantage(u, start, st_, table):
    atk = U[u][6]; a, b = table.get((start, atk)), table.get((st_, atk)); idx = common(start, st_)
    if not (a and b and idx):
        return None
    wa, wb = weapon(start), weapon(st_)
    today = math.exp(mean(idx, lambda i: math.log(dmg(wb, i, True) / dmg(wa, i, True))))
    new = math.exp(mean(idx, lambda i: math.log(dmg(wb, i, False) / dmg(wa, i, False)) + math.log(layer(b[4], b[5], b[6], i) / layer(a[4], a[5], a[6], i)))) * int(b[3]) / int(a[3])
    return today, new


wrong, delivery = set(), {}
want = collections.defaultdict(list); named = collections.defaultdict(list)
for u, slot, start, st_, key, cond in PAIRS:
    atk = U[u][6]
    if (start, atk) not in NEW or (st_, atk) not in NEW:
        named["no entry for the start or the state"].append(f"{u}: {start} -> {st_}"); continue
    if (st_, atk) in OUR_W:
        named["the state entry is one of the first pull request's, left as it is"].append(f"{u}: {start} -> {st_} ({atk})"); continue
    if (st_, atk) in STARTING:
        named["the state is a starting weapon of another unit of the same class, left as it is"].append(f"{u}: {start} -> {st_} ({atk})"); continue
    idx = common(start, st_)
    if not idx:
        named["start and state hurt no common target"].append(f"{u}: {start} -> {st_}"); continue
    cur = advantage(u, start, st_, {(start, atk): NEW[start, atk], (st_, atk): W[st_, atk]})
    if cur and abs(cur[1] / cur[0] - 1) > .02 or cur and cur[1] < .999 <= cur[0]:
        wrong.add((st_, atk))
    a, b = NEW[start, atk], list(W[st_, atk])
    if low_w.get(st_, st_) not in WP and st_ not in WP and b[4] == a[4]:
        b[5] = a[5]; delivery[st_, atk] = a[5]
    wa, wb = weapon(start), weapon(st_)
    lf = math.log(int(a[3]) / 1e6) + mean(idx, lambda i: math.log(dmg(wb, i, True) / dmg(wa, i, True)) - math.log(dmg(wb, i, False) / dmg(wa, i, False)) - math.log(layer(b[4], b[5], b[6], i) / layer(a[4], a[5], a[6], i)))
    today = math.exp(mean(idx, lambda i: math.log(dmg(wb, i, True) / dmg(wa, i, True))))
    want[st_, atk].append((u, math.exp(lf), today))

for k, L in want.items():
    if k not in wrong:
        continue
    if k in delivery:
        NEW[k][5] = delivery[k]
    f = math.exp(sum(math.log(x) for _u, x, _t in L) / len(L))
    if max(x for _u, x, _t in L) / min(x for _u, x, _t in L) > 1.1:
        named["one entry shared by units that need different values (the middle taken)"].append(f"{k[0]} ({k[1]}): " + ", ".join(f"{u} {x:.2f}" for u, x, _t in L))
    for _u, x, t in L:
        if t >= 1 and f * t < x:
            f = x / t
    NEW[k][3] = str(round(f * 1e6)); why[k] = "state kept at today's advantage over the starting weapon"

# ---- the Generals rows: every row not in the first pull request's table
u_rows = ["\t".join(U[a]) for a in sorted(U) if a not in OUR_U]
w_rows = ["\t".join(NEW[k]) for k in sorted(NEW) if k not in OUR_W]
(H / "generals_rows.tsv").write_text("\n".join(u_rows + w_rows) + "\n", encoding="utf-8", newline="\n")
with open(H / "added_rows.csv", "w", newline="", encoding="utf-8-sig") as h:
    z = csv.writer(h); z.writerow(["actor", "rule", "from", "weight", "unit type", "class group", "attacker class", "damage factor"])
    z.writerows([a, r, p, U[a][2], U[a][3], U[a][4], U[a][6], int(U[a][7]) / 1e6] for a, (r, p) in sorted(added.items()))
json.dump({"U rows": len(u_rows), "W rows": len(w_rows), "rows added by rule": dict(collections.Counter(r for r, _p in added.values())), "weapons left without a row": left_w,
           "variants with no standard unit": no_standard, "named": dict(named)}, open(H / "step1.json", "w", encoding="utf-8"), indent=1)
shutil.rmtree(INV); (H / "unused.json").unlink(missing_ok=True)
print(len(u_rows), "U rows and", len(w_rows), "W rows written")
