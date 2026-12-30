"""Writes the table rows and the price file of the Generals (generals_careful and generals_complete, .tsv and .yaml) from the sheets
of the run."""
import csv, json, pathlib, sys, collections
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; R = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout")); OUT = H / "out"; W = H / "work"
sys.path[:0] = [str(B / "formula" / "tools"), str(R / "tools/audit"), str(R / "tools/balance")]
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs = Model(R).rs; low = {k.lower(): k for k in rs.actors}
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
base = lambda k: k.split("@")[0]
POINTS = {"Scout": 10, "Light": 20, "Medium": 30, "Heavy": 40, "Superheavy": 50}
# the game halves this tag, and it is a superweapon: its numbers were worked from the tag, so nothing is written for it
HELD = {"gla_scudstorm": "the game halves its price tag (a player pays 2,500 of 5,000) and it is a superweapon"}
words = rd(OUT / "words.csv"); TAB = json.load(open(W / ("tables_full.json" if (W / "tables_full.json").exists() else "tables.json"), encoding="utf-8"))
up = {r["id"].lower(): r.get("upstream class") for r in rd(W / "inv" / "three_words.csv")}
entries = rd(OUT / "weapon_entries.csv")
today_tsv = B / "first_pull_request" / "unified_balance.tsv"
have_keys = {tuple(l.split("\t")[:2]) if l.startswith("U") else ("W", *l.split("\t")[1:3]) for l in today_tsv.read_text(encoding="utf-8").splitlines() if l[:1] in "UW"}


def trait(actor, name):
    return next((c for c in rs.resolve(actor).children if base(c.key) == name), None)


def value(actor, t, f):
    c = trait(actor, t); v = c and c.get(f)
    return str(v) if v is not None else None


def parents(name, seen):
    node = rs.actors.get(name)
    for c in (node.children if node is not None else []):
        if base(c.key) == "Inherits" and str(c.value) in rs.actors and str(c.value) not in seen:
            seen.add(str(c.value)); parents(str(c.value), seen)
    return seen


def own(name, t, f):
    return any(base(c.key) == t and c.get(f) is not None for c in rs.actors[name].children)


checks = {}
for label in ("careful", "complete"):
    want = collections.defaultdict(dict); factor = {}
    for name in (f"ground_{label}", "defenses", "aircraft"):
        for r in rd(OUT / f"{name}.csv"):
            i = r["id"].lower()
            if not r["applied"] or i in HELD or (r.get("side") or "") not in ("usa", "china", "gla"): continue
            a = low[i]; factor[i] = float(r["damage factor"])
            if int(float(r["new price"])) != int(value(a, "Valued", "Cost") or 0): want[a][("Valued", "Cost")] = str(int(float(r["new price"])))
            if r["new health"] and int(float(r["new health"])) != int(value(a, "GeneralsHealth", "HP") or 0): want[a][("GeneralsHealth", "HP")] = str(int(float(r["new health"])))
    for r in rd(OUT / "buildings.csv"):
        a = low[r["id"].lower()]
        if r["new tag"] and int(float(r["new tag"])) != int(value(a, "Valued", "Cost") or 0): want[a][("Valued", "Cost")] = str(int(float(r["new tag"])))
    # actors that copy a changed one would change with it: write today's value back
    changed = {a: set(v) for a, v in want.items()}; back = []
    for a in rs.actors:
        for p in parents(a, set()) & set(changed):
            for t, f in changed[p]:
                if (t, f) not in want.get(a, {}) and not own(a, t, f) and value(a, t, f) is not None:
                    want[a][(t, f)] = value(a, t, f); back.append(f"{a} {t}.{f} (copies {p})")
    lines = [f"# Generals in the unified balance, {label} set: price tag and health. Needs the layer code and the table rows of generals_{label}.tsv. List it after every Generals rules file."]
    for a in sorted(want):
        lines.append(f"{a}:")
        for t in ("Valued", "GeneralsHealth"):
            fields = [(f, v) for (tt, f), v in want[a].items() if tt == t]
            if fields: lines.append(f"\t{t}:"); lines += [f"\t\t{f}: {v}" for f, v in fields]
    (OUT / f"generals_{label}.yaml").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    rows = []
    for r in words:
        i = r["id"].lower(); atk = "Tank destroyer" if up.get(i) == "tank_destroyer" else r["class group"]
        rows.append(["U", i, r["weight"], r["unit type"].replace(" + ", "+"), r["class group"], str(POINTS[r["weight"]]), atk, str(round(factor.get(i, 1.0) * 1e6))])
    for e in entries:
        v = TAB["weapons"][f"{e['weapon']} | {e['carried by class']}"]
        rows.append(["W", e["weapon"].lower(), e["carried by class"], str(round(v["damage x"] * 1e6)), *v["parts"]])
    (OUT / f"generals_{label}.tsv").write_text("\n".join("\t".join(r) for r in rows) + "\n", encoding="utf-8", newline="\n")
    keys = [(r[0], r[1]) if r[0] == "U" else ("W", r[1], r[2]) for r in rows]
    n = collections.Counter(f for v in want.values() for _t, f in v)
    checks[label] = {"actors in the yaml": len(want), "price tags": n["Cost"], "health values": n["HP"], "written back on copies": back, "table rows": dict(collections.Counter(r[0] for r in rows)),
                     "rows already in the other factions' table file": sum(k in have_keys for k in keys), "rows twice": len(keys) - len(set(keys)), "units with a damage factor": sum(1 for v in factor.values() if abs(v - 1) > 0.0005)}
checks["held back"] = HELD
json.dump(checks, open(OUT / "emit_checks.json", "w", encoding="utf-8"), indent=1); print(json.dumps(checks, indent=1))
