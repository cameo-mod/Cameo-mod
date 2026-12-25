"""The same outside test on a newer head of the Generals pack: frozen tools, tables and marks; unit and weapon profiles rebuilt for its tree."""
import csv, math, pathlib, shutil, subprocess, sys, os
H = pathlib.Path(__file__).resolve().parent; C = H.parent; B = C.parents[1]; OLD = C / "first"; TREE = H / "tree"
d = H / "gen"
assert not d.exists(), "remove gen before a second run"
shutil.copytree(OLD / "frozen", d / "frozen"); shutil.copytree(OLD / "invG", d / "invG"); shutil.copytree(OLD / "invU", d / "invU")
for f in ("generals_words.csv", "gen_tables.py", "mark.py"): shutil.copy(OLD / f, d / f)
GONE = {"china_upgrade_radiationwarheads", "gla_upgrade_ksvkantimaterielrifle"}          # removed by the new head
import csv as _c
for f in (d / "invG").glob("*.csv"):
    rows = list(_c.DictReader(open(f, encoding="utf-8-sig")))
    if rows and "id" in rows[0]:
        kept = [r for r in rows if r["id"].lower() not in GONE]
        if len(kept) != len(rows):
            with open(f, "w", newline="", encoding="utf-8-sig") as h: w = _c.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(kept)
            print("dropped", len(rows) - len(kept), "from", f.name)
t = (d / "gen_tables.py").read_text(encoding="utf-8")
for old, new in (('root = base / "runs/first_tree"', 'root = base / "runs/second_tree"'), ("base = here.parents[3]", "base = here.parents[3]")):
    assert t.count(old) == 1, old; t = t.replace(old, new)
(d / "gen_tables.py").write_text(t, encoding="utf-8")
tools = d / "frozen" / "tools"


def run(args, log, secs):
    env = os.environ | {"PYTHONPATH": str(tools), "PYTHONDONTWRITEBYTECODE": "1"}
    with open(d / log, "w", encoding="utf-8") as h:
        r = subprocess.run([sys.executable, *map(str, args)], cwd=d, stdout=h, stderr=subprocess.STDOUT, env=env, timeout=secs, creationflags=subprocess.CREATE_NO_WINDOW)
    text = (d / log).read_text(encoding="utf-8", errors="replace")
    print(log, "exit", r.returncode, flush=True)
    if r.returncode: print(text[-2500:]); sys.exit(1)
    return text


run([tools / "unit_profile.py", "--root", TREE, "--inventory", "invG"], "gen_profile.log", 900)
run(["gen_tables.py"], "gen_tables.log", 900)
run([tools / "fight_sim.py", "--root", TREE, "--inventory", "invG", "--tables", "tables_gen.json", "--armor", "10", "--save", "grid_gen.pkl"], "gen_grid.log", 1800)
run([tools / "gen_mixed.py", "--grid", "grid_gen.pkl", "--out", "mixed.csv", "--fine", "4"], "gen_mixed.log", 10800)
run([tools / "gen_fair.py", "--grid", "grid_gen.pkl", "--mixed", "mixed.csv", "--out", "fair.csv"], "gen_fair.log", 1800)
run([tools / "gen_formula.py", "--grid", "grid_gen.pkl", "--even", "fair.csv", "--out", "formula_predict.csv", "--model", "frozen/model.json", "--predict"], "gen_formula.log", 900)
rd = lambda f: {x["id"]: x for x in csv.DictReader(open(d / f, encoding="utf-8-sig"))}
P, E = rd("formula_predict.csv"), rd("fair.csv")
rows = [{"id": i, "side": E[i]["side"], "class group": E[i]["class group"], "price today": E[i]["price today"], "even price": E[i]["even price"], "formula price": round(float(P[i]["formula price"])), "formula / even": round(float(P[i]["formula price"]) / float(E[i]["even price"]), 3)} for i in P]
with open(d / "formula.csv", "w", newline="", encoding="utf-8-sig") as h: w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(rows)
run([tools / "side_test.py", "--grid", "grid_gen.pkl", "--even", "fair.csv", "--formula", "formula.csv", "--out", "side_test_gen.csv"], "gen_side.log", 1800)
for theirs, mine, col in (("frozen/mixed_prices_1.0.csv", "mixed.csv", "even price"), ("frozen/fair_prices_1.0.csv", "fair.csv", "even price"), ("frozen/formula_prices.csv", "formula.csv", "formula price")):
    A, M = rd(theirs), rd(mine); k = [i for i in A if i in M and A[i].get(col) and M[i].get(col) and A[i].get("judged", "yes") == "yes"]; dd = [abs(math.log(float(M[i][col]) / float(A[i][col]))) for i in k]
    print(f"method check {col:14} {mine:12} loaded {len(k)}, within 2% {100 * sum(x <= math.log(1.02) for x in dd) / len(dd):.1f}%, worst x{math.exp(max(dd)):.3f}")
out = run(["mark.py"], "mark.log", 300); print("\n".join(out.splitlines()[:14]))
