"""The formula's outside test on the Generals: tools and tables frozen, the three price tools copied with one change (the yardstick
uses only the other factions' units), then the fight grid, the fair prices, the formula prices and the side test."""
from common import *
fine = int(sys.argv[1]) if len(sys.argv) > 1 else 4; G5 = C / "gen5"; d = fresh(H / "gen"); tools = d / "frozen" / "tools"; tools.mkdir(parents=True)
for f in T.glob("*.py"): shutil.copy(f, tools / f.name)
for f in ("role_targets.json", "words_additions.csv", "words_changes.csv"):
    if (T / f).exists(): shutil.copy(T / f, tools / f)
for f in ("generals_words.csv", "gen_tables.py", "mark.py"): shutil.copy(G5 / f, d / f)
for f in ("invG", "invU"): shutil.copytree(G5 / f, d / f)
for f in ("tables.json", "model.json", "mixed_prices_1.0.csv", "fair_prices_1.0.csv", "formula_prices.csv"): shutil.copy(F / f, d / "frozen" / f)
patch(d / "gen_tables.py", [('root = here.parent / "first_tree"', 'root = base / "runs/first_tree"'), ("base = here.parents[2]", "base = here.parents[3]")])
# the yardstick uses loaded sides only, as in version 5
L = 'L_ = np.array([u["side"] not in ("usa", "china", "gla") for u in U])'
shutil.copy(tools / "mixed_prices.py", tools / "gen_mixed.py"); shutil.copy(tools / "fair_prices.py", tools / "gen_fair.py"); shutil.copy(tools / "price_formula.py", tools / "gen_formula.py")
patch(tools / "gen_mixed.py", [('std = ~np.isin(grp, ("Economy and support", "No class yet")) & can.any(1)', L + '\nelig = ~np.isin(grp, ("Economy and support", "No class yet")) & can.any(1); std = elig & L_'),
    ('PACE = float(np.median(v)); far = float(np.quantile(Rg[can], .98))', 'PACE = float(np.median(v[L_])); far = float(np.quantile(Rg[can & np.outer(L_, L_)], .98))'),
    ('"judged": "yes" if std[i] else ""', '"judged": "yes" if elig[i] else ""')])
patch(tools / "gen_fair.py", [('w = np.array([1 / (grp == g).sum() for g in grp]); w /= w.sum()', 'L_ = ~np.isin(side, ("usa", "china", "gla")); w = np.array([1 / max(((grp == g) & L_).sum(), 1) if l else 0 for g, l in zip(grp, L_)]); w /= w.sum()'),
    ('lvl = lambda p: p * np.exp((np.log(cost0) - np.log(p)).mean())', 'lvl = lambda p: p * np.exp((np.log(cost0) - np.log(p))[L_].mean())')])
patch(tools / "gen_formula.py", [('for x in set(grp[ok]): w[(grp == x) & ok] = 1 / ((grp == x) & ok).sum()', L + '\nfor x in set(grp[ok & L_]): w[(grp == x) & ok & L_] = 1 / ((grp == x) & ok & L_).sum()'),
    ('far = float(np.quantile(Rg[can], .98))', 'far = float(np.quantile(Rg[can & np.outer(L_, L_)], .98))'), ('pace = float(np.median(v))', 'pace = float(np.median(v[L_]))')])
env = {"PYTHONPATH": str(tools)}
run(d, ["gen_tables.py"], "gen_tables.log", 900, env)
run(d, [tools / "fight_sim.py", "--root", "../../first_tree", "--inventory", "invG", "--tables", "tables_gen.json", "--armor", "10", "--save", "grid_gen.pkl"], "gen_grid.log", 900, env)
run(d, [tools / "gen_mixed.py", "--grid", "grid_gen.pkl", "--out", "mixed.csv", "--fine", fine], "gen_mixed.log", 3600 * max(1, fine // 2), env)
run(d, [tools / "gen_fair.py", "--grid", "grid_gen.pkl", "--mixed", "mixed.csv", "--out", "fair.csv"], "gen_fair.log", 1800, env)
run(d, [tools / "gen_formula.py", "--grid", "grid_gen.pkl", "--even", "fair.csv", "--out", "formula_predict.csv", "--model", "frozen/model.json", "--predict"], "gen_formula.log", 900, env)
import csv
rd = lambda f: {x["id"]: x for x in csv.DictReader(open(d / f, encoding="utf-8-sig"))}
P, E = rd("formula_predict.csv"), rd("fair.csv")
rows = [{"id": i, "side": E[i]["side"], "class group": E[i]["class group"], "price today": E[i]["price today"], "even price": E[i]["even price"], "formula price": round(float(P[i]["formula price"])), "formula / even": round(float(P[i]["formula price"]) / float(E[i]["even price"]), 3)} for i in P]
with open(d / "formula.csv", "w", newline="", encoding="utf-8-sig") as h: w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(rows)
run(d, [tools / "side_test.py", "--grid", "grid_gen.pkl", "--even", "fair.csv", "--formula", "formula.csv", "--out", "side_test_gen.csv"], "gen_side.log", 1800, env)
# loaded units must reproduce the recorded figures, or the run does not count
import math
for theirs, mine, col in (("frozen/mixed_prices_1.0.csv", "mixed.csv", "even price"), ("frozen/fair_prices_1.0.csv", "fair.csv", "even price"), ("frozen/formula_prices.csv", "formula.csv", "formula price")):
    A, Bm = rd(theirs), rd(mine); k = [i for i in A if i in Bm and A[i].get(col) and Bm[i].get(col) and A[i].get("judged", "yes") == "yes"]; dd = [abs(math.log(float(Bm[i][col]) / float(A[i][col]))) for i in k]
    print(f"method check {col:14} {mine:12} loaded {len(k)}, within 2% {100 * sum(x <= math.log(1.02) for x in dd) / len(dd):.1f}%, worst x{math.exp(max(dd)):.3f}")
out = run(d, ["mark.py"], "gen/mark.log", 300, env); print("\n".join(out.splitlines()[:12]))
