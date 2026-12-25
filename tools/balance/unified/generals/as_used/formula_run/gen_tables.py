"""Adds damage factors for the Generals weapons to the damage tables the formula had fitted; the table rows are not touched.
Also checks the method on the weapons already in the tables."""
import collections, csv, json, math, pathlib, sys, numpy as np
sys.dont_write_bytecode = True
here = pathlib.Path(__file__).resolve().parent; base = here.parents[3]; root = base / "runs/first_tree"
T = json.load(open(here / "frozen/tables.json", encoding="utf-8"))
loaded = {r["id"] for r in csv.DictReader(open(here / "invU/three_words.csv", encoding="utf-8-sig"))}
G = {r["id"]: r for r in csv.DictReader(open(here / "generals_words.csv", encoding="utf-8-sig"))}
# combined words: loaded rows from upstream_only, Generals rows with the checked words
rows = list(csv.DictReader(open(here / "invG/three_words.csv", encoding="utf-8-sig"))); U = {r["id"]: r for r in csv.DictReader(open(here / "invU/three_words.csv", encoding="utf-8-sig"))}
out = []
for r in rows:
    if r["id"] in U: out.append(U[r["id"]]); continue
    g = G.get(r["id"])
    if g: r.update({"weight": g["weight"], "unit type": g["unit type"], "class group": g["class group"], "complete": "yes" if g["weight"] and g["unit type"] and g["class group"] else ""})
    else: r["complete"] = ""
    out.append(r)
with open(here / "invG/three_words.csv", "w", newline="", encoding="utf-8-sig") as h: w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(out)
src = (here / "frozen/tools/fit_tables.py").read_text(encoding="utf-8")
src = src[:src.index("weps = sorted(")]
src = src.replace('every = [x for x in WORD.values() if x["complete"]]', 'every = [x for x in WORD.values() if x["complete"] and x["id"] in LOADED]')
src = src.replace("for x in WORD.values():  # every armed unit", "for x in [y for y in WORD.values() if y['id'] in ATTACKERS]:  # every armed unit")
def observe(ids):
    sys.argv = ["fit_tables.py", "--root", str(root), "--inventory", str(here / "invG"), "--out", str(here / "unused.json")]
    ns = {"__file__": str(here / "frozen/tools/fit_tables.py"), "__name__": "fit_gen", "LOADED": loaded, "ATTACKERS": ids}
    exec(compile(src, "fit_tables_head", "exec"), ns); return ns
def factor(obs):
    by = collections.defaultdict(list)
    for o in obs: by[o[0], o[1]].append(o)
    res = {}
    for k, L in by.items():
        w = np.array([o[6] for o in L], float); w /= w.sum()
        y = np.array([math.log(o[5] / 100) for o in L]); v = []
        for n, g, we, ty, tg, p, c, _s in L:
            d, dv = parts_of[n]
            v.append(math.log((T["damage_types"][d][we] * math.exp(np.mean([math.log(T["deliveries"][dv][t]) for t in ty.split(" + ")])) * T["attackers"][g][tg]) ** (1 / 3) / 100))
        res[k] = math.exp(float(w @ y - w @ np.array(v)))
    return res
ns = observe(set(G) | loaded); parts = ns["parts"]; obs = ns["obs"]
parts_of = {}; missing = []
for n, g in {(o[0], o[1]) for o in obs}:
    key = f"{n} | {g}"
    parts_of[n] = T["weapons"][key]["parts"][:2] if key in T["weapons"] else list(parts(n))
    d, dv = parts_of[n]
    if d not in T["damage_types"] or dv not in T["deliveries"] or g not in T["attackers"]: missing.append((n, g, d, dv))
assert not missing, missing
fac = factor(obs)
old = [(fac[n, g], T["weapons"][f"{n} | {g}"]["damage x"]) for n, g in fac if f"{n} | {g}" in T["weapons"]]
r = np.array([abs(math.log(a / b)) for a, b in old])
print(f"method check on {len(old)} table weapons: this damage x against the table's, median gap x{math.exp(np.median(r)):.4f}, within 2%: {(r <= math.log(1.02)).mean():.1%}, worst x{math.exp(r.max()):.3f}")
new = {f"{n} | {g}": {"parts": [*parts_of[n], g], "damage x": round(v, 3)} for (n, g), v in fac.items() if f"{n} | {g}" not in T["weapons"]}
print("Generals weapon and class pairs added:", len(new))
vals = sorted((v["damage x"], k) for k, v in new.items()); print("damage x lowest", vals[:4], "highest", vals[-4:])
T["weapons"].update(new); json.dump(T, open(here / "tables_gen.json", "w", encoding="utf-8"))
json.dump(sorted(new), open(here / "added.json", "w"))
