"""Table entries for every Generals weapon and attacker class the damage list asks for (upgraded, spawned and set-off weapons
included), by the same fit. Table rows and existing entries are not changed. Writes weapon_entries.csv."""
import collections, csv, json, math, pathlib, shutil, sys
import numpy as np
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; W = H / "work"; OUT = H / "out"; TREE = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout"))
GEN = pathlib.Path(sys.argv[sys.argv.index("--ground-from") + 1]) if "--ground-from" in sys.argv else H.parent / "second"
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
T = json.load(open(W / "tables.json", encoding="utf-8")); added = json.load(open(GEN / "added.json", encoding="utf-8"))
rows = rd(W / "wl_need" / "need.csv")
need = {(r["weapon"], r["attacker class"]) for r in rows if r["note"].startswith("NO CELL")}
again = {tuple(k.split(" | ")) for k in added}                      # fitted a second time only to check the method
loaded = {r["id"] for r in rd(GEN / "invU" / "three_words.csv")}
inv = W / "cells_inv"                                               # the fit's helper writes into the inventory it reads
if inv.exists(): shutil.rmtree(inv)
shutil.copytree(W / "inv", inv)
src = (GEN / "frozen" / "tools" / "fit_tables.py").read_text(encoding="utf-8"); src = src[:src.index("weps = sorted(")]
for old, new in (('every = [x for x in WORD.values() if x["complete"]]', 'every = [x for x in WORD.values() if x["complete"] and x["id"] in LOADED]'),
                 ("acc = collections.defaultdict(lambda: [0.0, 0.0, 0.0])", 'att = collections.Counter({k: 1 for k in NEED if S["weapon"](k[0])})\nacc = collections.defaultdict(lambda: [0.0, 0.0, 0.0])')):
    assert src.count(old) == 1, old; src = src.replace(old, new)
sys.argv = ["fit_tables.py", "--root", str(TREE), "--inventory", str(inv), "--out", str(H / "work" / "unused.json")]
sys.path.insert(0, str(GEN / "frozen" / "tools"))
ns = {"__file__": str(GEN / "frozen" / "tools" / "fit_tables.py"), "__name__": "fit_gen", "LOADED": loaded, "NEED": need | again}
exec(compile(src, "fit_tables_head", "exec"), ns)
parts, obs = ns["parts"], ns["obs"]
parts_of, outside = {}, {}
for n, g in {(o[0], o[1]) for o in obs}:
    key = f"{n} | {g}"; d, v = T["weapons"][key]["parts"][:2] if key in T["weapons"] else list(parts(n))[:2]
    if d in T["damage_types"] and v in T["deliveries"] and g in T["attackers"]: parts_of[n, g] = (d, v)
    else: outside[key] = f"no table row for {d} / {v} / {g}"
by = collections.defaultdict(list)
for o in obs:
    if (o[0], o[1]) in parts_of: by[o[0], o[1]].append(o)
fac = {}
for (n, g), L in by.items():   # gen_tables.py's factor: the weighted middle over all targets stays at today's damage
    w = np.array([o[6] for o in L], float); w /= w.sum(); y = np.array([math.log(o[5] / 100) for o in L]); d, dv = parts_of[n, g]
    v = [math.log((T["damage_types"][d][o[2]] * math.exp(np.mean([math.log(T["deliveries"][dv][t]) for t in o[3].split(" + ")])) * T["attackers"][g][o[4]]) ** (1 / 3) / 100) for o in L]
    fac[n, g] = math.exp(float(w @ y - w @ np.array(v)))
gaps = [abs(math.log(fac[n, g] / T["weapons"][f"{n} | {g}"]["damage x"])) for n, g in again if (n, g) in fac and f"{n} | {g}" in T["weapons"]]
new = {f"{n} | {g}": {"parts": [*parts_of[n, g], g], "damage x": round(x, 3)} for (n, g), x in fac.items() if f"{n} | {g}" not in T["weapons"]}
T["weapons"].update(new); json.dump(T, open(W / "tables_full.json", "w", encoding="utf-8"))
keys = sorted(set(added) | set(new))
with open(OUT / "weapon_entries.csv", "w", newline="", encoding="utf-8-sig") as h:
    z = csv.writer(h); z.writerow(["weapon", "carried by class", "damage type", "delivery", "attacker class", "damage x"])
    z.writerows([k.split(" | ")[0], k.split(" | ")[1], *T["weapons"][k]["parts"], T["weapons"][k]["damage x"]] for k in keys)
left = sorted(f"{n} | {g}" for n, g in need if f"{n} | {g}" not in T["weapons"])
info = {"asked": len(need), "entries added": len(new), "entries in all": len(keys), "the 66 fitted again": len(gaps), "of them within 1%": sum(x <= math.log(1.01) for x in gaps), "worst": round(math.exp(max(gaps)), 3) if gaps else None,
        "left without an entry": {k: outside.get(k, "no target in the fights it can hurt, or no damage the fit reads") for k in left}}
json.dump(info, open(OUT / "cells.json", "w", encoding="utf-8"), indent=1); print(json.dumps(info, indent=1)[:2500])
