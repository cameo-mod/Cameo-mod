"""Step 1: the complete number set as a rules overlay (price, health, shields) and the first layer table, from the formula's result files.
Reads inputs/numbers, inputs/tables.json, inputs/inventory_upstream_only/three_words.csv and the master's rules (trees/e87c9d17).
Writes numbers/unified_balance.yaml, numbers/compare.json, layers/base.tsv and layers/missing.json."""
import collections, csv, json, pathlib, re, shutil, sys

from where import HERE, IN, WORK, TREES, NUMBERS
H = WORK / "layers"; H.mkdir(parents=True, exist_ok=True); PR = NUMBERS; PR.mkdir(parents=True, exist_ok=True); SNAP = TREES / "e87c9d17"; NUM = IN / "numbers"
T = HERE; OUT = PR; TREE = H / "resolve_tree"; OUT.mkdir(parents=True, exist_ok=True); sys.dont_write_bytecode = True
sys.path[:0] = [str(T), str(SNAP / "tools" / "audit"), str(SNAP / "tools" / "balance")]
import engine_rules  # noqa: E402
engine_rules.patch()
from cameo_model import Model  # noqa: E402
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
base = lambda k: k.split("@")[0]
POINTS = {"Scout": 10, "Light": 20, "Medium": 30, "Heavy": 40, "Superheavy": 50}

# ---- a private copy of the mod's text files
if TREE.exists(): shutil.rmtree(TREE)
for p in (SNAP / "mods" / "cameo").rglob("*"):
    if p.is_file() and p.suffix.lower() in (".yaml", ".yml", ".ftl", ".config"):
        d = TREE / p.relative_to(SNAP); d.parent.mkdir(parents=True, exist_ok=True); shutil.copy2(p, d)
shutil.copy2(SNAP / "mod.config", TREE / "mod.config")


def flat(node, prefix=""):
    for c in node.children:
        key = f"{prefix}{c.key}"
        yield key, c.value
        yield from flat(c, key + "/")


def resolve_all(root):
    rs = Model(root).rs; out = {}
    for n in list(rs.actors):
        r = rs.resolve(n)
        if r is not None: out[n] = dict(flat(r))
    return rs, out


rs, BEFORE = resolve_all(TREE); LOW = {n.lower(): n for n in BEFORE}

# ---- what to change
want = collections.defaultdict(dict); factor = {}; skipped = []


def target(i):
    n = LOW.get(i.lower())
    if n is None: skipped.append((i, "no such actor"))
    return n


for f in ("ground_units_complete", "defenses", "aircraft", "ships"):
    for r in rd(NUM / f"{f}.csv"):
        applied = f == "ground_units_complete" or r.get("applied")
        if not applied: continue
        n = target(r["id"])
        if not n: continue
        factor[n.lower()] = float(r["damage factor"])
        tag = r.get("new tag") or r["new price"]
        if BEFORE[n].get("Valued/Cost") and int(float(tag)) != int(float(BEFORE[n]["Valued/Cost"])): want[n]["Valued/Cost"] = str(int(float(tag)))
        if float(r["new health"]) != float(r["health"]):
            if "Health/HP" not in BEFORE[n]: skipped.append((n, "health is not in a trait called Health")); continue
            k = float(r["new health"]) / float(r["health"]); want[n]["Health/HP"] = str(round(float(r["new health"])))
            for key, value in BEFORE[n].items():
                m = re.fullmatch(r"(Shielded(@[^/]*)?)/(MaxStrength|InitialStrength|RegenAmount)", key)
                if m and str(value or "0").lstrip("-").isdigit() and int(value or 0): want[n][key] = str(round(int(value) * k))
for r in rd(NUM / "buildings.csv"):
    n = target(r["id"])
    if n and BEFORE[n].get("Valued/Cost") and r["new tag"] and int(float(r["new tag"])) != int(float(BEFORE[n]["Valued/Cost"])): want[n]["Valued/Cost"] = str(int(float(r["new tag"])))


def write_overlay(changes):
    lines = ["# Unified balance, complete number set, price and health. Needs the layer table and the layer code.", ""]
    for actor in sorted(changes):
        lines.append(f"{actor}:")
        traits = collections.OrderedDict()
        for path, value in changes[actor].items():
            trait, field = path.split("/", 1); traits.setdefault(trait, []).append((field, value))
        for trait, fields in traits.items():
            lines.append(f"\t{trait}:")
            lines += [f"\t\t{f}: {v}" for f, v in fields]
    (OUT / "unified_balance.yaml").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")


# ---- apply to the private copy; anything that changes though nobody asked (actors that inherit a changed one) is written back to today's value
MOD = TREE / "mods" / "cameo" / "mod.yaml"; original = MOD.read_text(encoding="utf-8-sig")
assert re.search(r"^Rules:\s*$", original, re.M)
MOD.write_text(re.sub(r"^Rules:\s*$", "Rules:", original, count=1, flags=re.M), encoding="utf-8", newline="\n")
# the overlay has to be the last rules file, so that it wins
lines = MOD.read_text(encoding="utf-8").split("\n"); i = lines.index("Rules:") + 1
while i < len(lines) and (lines[i].startswith(("\t", " ")) or not lines[i].strip()): i += 1
while not lines[i - 1].strip(): i -= 1
lines.insert(i, "\tcameo|rules/unified_balance.yaml"); MOD.write_text("\n".join(lines), encoding="utf-8", newline="\n")

ORDER = lambda k: ({"Shielded": 0, "Valued": 1, "Health": 2}.get(base(k.split("/")[0]), 3), k)
restored = {}
for turn in range(4):
    allc = {a: dict(v) for a, v in want.items()}
    for a, v in restored.items(): allc.setdefault(a, {}).update(v)
    write_overlay({a: v for a, v in allc.items() if v})
    shutil.copy(OUT / "unified_balance.yaml", TREE / "mods" / "cameo" / "rules" / "unified_balance.yaml")
    _rs, AFTER = resolve_all(TREE)
    unwanted, missed = collections.defaultdict(dict), []
    for actor in set(BEFORE) | set(AFTER):
        b, a_ = BEFORE.get(actor, {}), AFTER.get(actor, {})
        for key in sorted(set(b) | set(a_), key=ORDER):
            if b.get(key) != a_.get(key) and key not in want.get(actor, {}):
                unwanted[actor][key] = b.get(key)
        for key, value in want.get(actor, {}).items():
            if a_.get(key) != value: missed.append((actor, key, value, a_.get(key)))
    print(f"turn {turn}: {sum(map(len, want.values()))} intended fields, {len(missed)} not arriving, {sum(map(len, unwanted.values()))} unintended on {len(unwanted)} actors", flush=True)
    if not unwanted: break
    for actor, v in unwanted.items():
        for key, value in v.items():
            if key.count("/") == 1 and value is not None: restored.setdefault(actor, {})[key] = value
            else: skipped.append((actor, f"unintended change that cannot be written back: {key}"))

fields = collections.Counter(k.split("/")[0].split("@")[0] + "." + k.split("/")[1] for v in want.values() for k in v)
json.dump(dict(actors=len([a for a in want if want[a]]), fields=dict(fields), restored={a: v for a, v in restored.items()}, missed=missed, unintended_left=sum(map(len, unwanted.values())), skipped=skipped), open(PR / "compare.json", "w", encoding="utf-8"), indent=1)
print("actors changed", len([a for a in want if want[a]]), dict(fields), "| written back on inheritors", len(restored), "| skipped", len(skipped))

# ---- the layer table: every unit and building with words
X = json.load(open(IN / "tables.json", encoding="utf-8"))
up = {r["id"].lower(): r.get("upstream class") for r in rd(IN / "inventory_upstream_only" / "three_words.csv")}
L, have = [], {}
for r in rd(NUM / "unit_words.csv"):
    i = r["id"].lower()
    if i not in LOW: skipped.append((r["id"], "words but no such actor")); continue
    atk = "Tank destroyer" if up.get(i) == "tank_destroyer" else r["class group"]
    have[i] = atk
    L.append("\t".join(["U", i, r["weight"], r["unit type"].replace(" + ", "+"), r["class group"], str(POINTS[r["weight"]]), atk, str(round(factor.get(i, 1.0) * 1e6))]))
for k, v in X["weapons"].items():
    w, atk = k.split(" | "); L.append("\t".join(["W", w.lower(), atk, str(round(v["damage x"] * 1e6)), *v["parts"]]))
for t, k in enumerate(("damage_types", "deliveries", "attackers")): L += ["\t".join(["T", str(t), row, col, str(round(x))]) for row, d in X[k].items() for col, x in d.items()]
L += [f"P\t{p}" for p in ("COMPOSITE", "BLAST", "HAZMAT", "REFLECTOR", "ARMOR")]
(H / "base.tsv").write_text("\n".join(L) + "\n", encoding="utf-8", newline="\n")
print("layer table:", len(have), "units,", len(X["weapons"]), "weapon cells")
# ---- what still falls on the old table
cells = {k.lower() for k in X["weapons"]}


def damaging(w):
    r = rs.resolve_weapon(w.lower())
    return r is not None and any(base(c.key) == "Warhead" and str(c.value) not in ("DummyWarhead",) and str(c.get("Damage") or "0").lstrip("-").isdigit() and int(c.get("Damage") or 0) >= 100 for c in r.children)


def walk(w, seen):
    r = rs.resolve_weapon(w.lower())
    if r is None or w.lower() in seen or len(seen) > 6: return
    seen.add(w.lower())
    for c in r.children:
        if base(c.key) == "Warhead" and c.get("Weapon"):
            for x in str(c.get("Weapon")).split(","): walk(x.strip(), seen)


kinds = collections.defaultdict(set); spawned = set()
SPAWN = ("CarrierMaster", "MobSpawnerMaster", "DroneSpawnerMaster", "MissileSpawnerMaster", "MissileSpawnerMasterCA", "AirstrikeMasterCA")
for i, atk in have.items():
    r = rs.resolve(LOW[i])
    for c in r.children:
        k = base(c.key)
        if k in SPAWN: spawned |= {x.strip().lower() for x in (c.get("Actors") or "").split(",") if x.strip()}
        if k not in ("Armament", "FireWarheadsOnDeath", "Explodes", "PeriodicExplosion"): continue
        cond = (c.get("RequiresCondition") or "").lower()
        for key in ("Weapon", "EmptyWeapon"):
            if not c.get(key): continue
            seen = set(); walk(c.get(key), seen)
            for w in seen:
                if damaging(w) and f"{w} | {atk.lower()}" not in cells:
                    kind = "explosion or set off" if k != "Armament" else "behind an upgrade" if "upgrade" in cond or "doctrine" in cond else "behind a rank" if "rank" in cond else "set off by a shot" if w != c.get(key).lower() else "a unit's own weapon"
                    kinds[kind].add((i, w))
spawned = sorted(spawned - set(have))
json.dump(dict(no_cell={k: sorted(v) for k, v in kinds.items()}, spawned_without_words=spawned), open(H / "missing.json", "w", encoding="utf-8"), indent=1)
print("weapons with damage and no cell:", {k: (len({w for _u, w in v}), "weapons,", len({u for u, _w in v}), "units") for k, v in kinds.items()})
print("actors spawned by others and without words:", len(spawned), spawned[:10])
