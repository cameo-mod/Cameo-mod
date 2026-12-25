"""The Generals numbers by the frozen rules: ground units (a careful and a complete set), defenses and aircraft by the group formulas.
Writes words.csv and the number sheets.

    generals44.py [--ground-from DIR] [--reuse]"""
import argparse, collections, csv, json, math, os, pathlib, pickle, shutil, statistics as st, subprocess, sys, time
ap = argparse.ArgumentParser(); ap.add_argument("--ground-from", default=None); ap.add_argument("--passes", type=int, default=3); ap.add_argument("--reuse", action="store_true"); a = ap.parse_args()
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; W_ = H / "work"; OUT = H / "out"; GEN = pathlib.Path(a.ground_from) if a.ground_from else B / "runs" / "second"
TREE = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout")); TOOLS = B / "formula" / "tools"; T0 = time.time(); SIDES = ("usa", "china", "gla")
W_.mkdir(exist_ok=True); OUT.mkdir(exist_ok=True); os.environ["PYTHONDONTWRITEBYTECODE"] = "1"; sys.dont_write_bytecode = True
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
def wr(f, rows, cols=None):
    with open(f, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, cols or list(rows[0]), extrasaction="ignore"); z.writeheader(); z.writerows(rows)
def run(args, log, secs, cwd=B):
    with open(W_ / log, "w", encoding="utf-8") as h:
        r = subprocess.run([sys.executable, *map(str, args)], cwd=cwd, stdout=h, stderr=subprocess.STDOUT, timeout=secs, creationflags=subprocess.CREATE_NO_WINDOW)
    text = (W_ / log).read_text(encoding="utf-8", errors="replace")
    if r.returncode: print(log, "FAILED\n", text[-2000:]); sys.exit(1)
    print(log, "ok", round(time.time() - T0), "s", flush=True); return text
head = os.environ.get("GENERALS_HEAD") or subprocess.run(["git", "-C", str(TREE), "rev-parse", "--short=12", "HEAD"], capture_output=True, text=True, timeout=60, creationflags=subprocess.CREATE_NO_WINDOW).stdout.strip()

# ---- 1. one inventory: every other faction as the formula was made on it, plus the Generals rows
INV = W_ / "inv"
if INV.exists(): shutil.rmtree(INV)
shutil.copytree(B / "inventory" / "upstream_only", INV)
gen_rows = {}
for name, key in (("units", "id"), ("buildings", "id"), ("upgrades", "id"), ("unit_profile", "id"), ("weapon_profile", "weapon"), ("three_words", "id")):
    mine, theirs = rd(INV / f"{name}.csv"), rd(GEN / "invG" / f"{name}.csv"); have = {r[key].lower() for r in mine}
    if name in ("units", "buildings", "upgrades"): extra = [r for r in theirs if (r.get("costed for") or r.get("sides") or "") in SIDES and r[key].lower() not in have]
    elif name == "weapon_profile": extra = [r for r in theirs if r[key].lower() not in have]
    else: extra = [r for r in theirs if r[key].lower() not in have and (r.get("costed for") or r.get("side") or "") in SIDES]
    wr(INV / f"{name}.csv", mine + extra, list(mine[0])); gen_rows[name] = extra
print("generals rows added:", {k: len(v) for k, v in gen_rows.items()}, flush=True)
TAB = json.load(open(GEN / "tables_gen.json", encoding="utf-8")); json.dump(TAB, open(W_ / "tables.json", "w", encoding="utf-8"))

# ---- a. words and armor number
WORDS = {r["id"].lower(): r for r in rd(INV / "three_words.csv")}; POINTS = {"Scout": 10, "Light": 20, "Medium": 30, "Heavy": 40, "Superheavy": 50}
priced = {r["id"].lower(): r for r in gen_rows["units"] + gen_rows["buildings"]}
words = [{"id": r["id"], "name": r["name"], "side": r.get("costed for") or r.get("sides"), "weight": WORDS.get(i, {}).get("weight", ""), "unit type": WORDS.get(i, {}).get("unit type", ""), "class group": WORDS.get(i, {}).get("class group", ""),
          "armor number": POINTS.get(WORDS.get(i, {}).get("weight", ""), "")} for i, r in sorted(priced.items())]
wr(OUT / "words.csv", words); no_words = [w["id"] for w in words if not w["weight"]]
# ---- b. the table entries its weapons need (rows of the tables stay as they are: only weapon entries are added)
added = json.load(open(GEN / "added.json", encoding="utf-8"))
wr(OUT / "weapon_entries.csv", [{"weapon": k.split(" | ")[0], "carried by class": k.split(" | ")[1], "damage type": TAB["weapons"][k]["parts"][0], "delivery": TAB["weapons"][k]["parts"][1], "attacker class": TAB["weapons"][k]["parts"][2], "damage x": TAB["weapons"][k]["damage x"]} for k in added])

# ---- c. ground units: the frozen formula, then the number rule, settled as the other factions' numbers were (three passes)
AF = (TOOLS / "apply_formula.py").read_text(encoding="utf-8")
old = 'LEVEL = st.median(math.log(float(OLD[i]["new price"]) / float(NOW[i]["formula price"])) for i in NOW if i in OLD and OLD[i]["applied"]) if NOW else 0.0'
assert AF.count(old) == 1
(W_ / "apply_gen.py").write_text(AF.replace(old, 'LEVEL = float(os.environ.get("LEVEL", "0"))  # the other factions\' level, not one of the Generals units\' own').replace("import argparse, collections, csv, json, math, sys", "import argparse, collections, csv, json, math, os, sys"), encoding="utf-8")
predicted = rd(GEN / "formula.csv"); mine = [r for r in predicted if r["side"] in SIDES]
wr(W_ / "formula_gen.csv", [{"id": r["id"], "side": r["side"], "price today": r["price today"], "formula price": r["formula price"]} for r in mine])
(W_ / "bands.csv").write_text((B / "formula" / "tools" / "bands.csv").read_text(encoding="utf-8-sig"), encoding="utf-8-sig")
FROZEN = GEN / "frozen"
for label, extra_flags, loaded_file in (("careful", [], "new_numbers.csv"), ("complete", ["--allow", "outlier,undercounted"], "new_numbers_complete.csv")):
    out = W_ / f"ground_{label}.csv"
    if a.reuse and (OUT / f"ground_{label}.csv").exists(): continue
    flags = ["--inventory", INV, "--tables", W_ / "tables.json", "--formula", W_ / "formula_gen.csv", "--bands", W_ / "bands.csv", "--out", out, *extra_flags]
    os.environ["LEVEL"] = "0"
    run([W_ / "apply_gen.py", *flags], f"apply_{label}_0.log", 600)
    loaded = {r["id"]: r for r in rd(B / "formula_results" / loaded_file)}
    for n in range(1, a.passes + 1):
        gen = rd(out); both = list(loaded.values()) + [r for r in gen if r["id"] not in loaded]
        wr(W_ / f"numbers_{label}.csv", both, list(next(iter(loaded.values())).keys()))
        run([FROZEN / "tools" / "fight_sim.py", "--root", TREE, "--inventory", INV, "--tables", W_ / "tables.json", "--armor", "10", "--numbers", W_ / f"numbers_{label}.csv", "--save", W_ / f"grid_{label}.pkl"], f"grid_{label}_{n}.log", 1500)
        run([FROZEN / "tools" / "gen_formula.py", "--grid", W_ / f"grid_{label}.pkl", "--even", GEN / "fair.csv", "--out", W_ / f"now_{label}.csv", "--model", FROZEN / "model.json", "--predict"], f"predict_{label}_{n}.log", 900, cwd=GEN)
        now = {r["id"]: r for r in rd(W_ / f"now_{label}.csv")}
        level = st.median(math.log(float(r["new price"]) / float(now[i]["formula price"])) for i, r in loaded.items() if r["applied"] and i in now and float(now[i]["formula price"] or 0) > 0)
        os.environ["LEVEL"] = str(level)
        run([W_ / "apply_gen.py", *flags, "--now", W_ / f"now_{label}.csv"], f"apply_{label}_{n}.log", 600)
    shutil.copy(out, OUT / f"ground_{label}.csv")

# ---- d. defenses and aircraft: the group fights, against the other factions' armies only, with the frozen weights
G = W_ / "groups"; src = B / "formula" / "other_groups"
if not (a.reuse and (G / "all_grid.pkl").exists()):
    if G.exists(): shutil.rmtree(G)
    G.mkdir()
    for f in src.iterdir():
        if f.is_file() and (f.suffix in (".py", ".dll", ".csv", ".pkl") and f.name not in ("all_grid.pkl", "air_factor.pkl")): shutil.copy(f, G / f.name)
    shutil.copy(W_ / "tables.json", G / "tables.json")
    g = (G / "grid.py").read_text(encoding="utf-8")
    o = "B=H.parents[2]; R=B/'master_checkout'; I=B/'inventory'/'upstream_only'"; assert g.count(o) == 1, o
    (G / "grid.py").write_text(g.replace(o, f"B=pathlib.Path(r'{B}'); R=pathlib.Path(r'{TREE}'); I=pathlib.Path(r'{INV}')"), encoding="utf-8")
    run([G / "grid.py"], "groups_grid.log", 1800, cwd=G)
# the share of their fire aircraft deliver over a sortie (sorties.py's own simulation), kept by unit id: it is stored by grid position
q = (B / "formula" / "other_groups" / "sorties.py").read_text(encoding="utf-8")
for o, n in (("H=pathlib.Path(__file__).parent; B=H.parents[1]; R=B/'master_checkout'", f"H=pathlib.Path(__file__).parent; B=pathlib.Path(r'{B}'); R=pathlib.Path(r'{TREE}')"), ("B/'Inventory/upstream_only'", f"pathlib.Path(r'{INV}')")):
    assert q.count(o) == 1, o; q = q.replace(o, n)
(G / "sorties_gen.py").write_text(q, encoding="utf-8")
f_ = (G / "air_factor.py").read_text(encoding="utf-8"); assert f_.count("H.parent/'sorties.py'") == 2
(G / "air_factor.py").write_text(f_.replace("H.parent/'sorties.py'", "H/'sorties_gen.py'"), encoding="utf-8")
run([G / "air_factor.py"], "groups_air_factor.log", 600, cwd=G)
import numpy as np  # noqa: E402
new_meta = pickle.load(open(G / "all_grid.pkl", "rb"))["meta"]; factor = pickle.load(open(G / "air_factor.pkl", "rb"))
loaded_factor = pickle.load(open(src / "air_factor.pkl", "rb")); loaded_meta = pickle.load(open(src / "all_grid.pkl", "rb"))["meta"]; assert len(loaded_factor) == len(loaded_meta)
by_id = {m["id"]: v for m, v in zip(loaded_meta, loaded_factor)}; moved = 0
for n_, m in enumerate(new_meta):
    if m["side"] not in SIDES and m["id"] in by_id: moved += abs(factor[n_] - by_id[m["id"]]) > 0.01; factor[n_] = by_id[m["id"]]  # the loaded one, so the stored prices come back
pickle.dump(factor, open(G / "air_factor.pkl", "wb"))
gen_factor = {m["id"]: round(float(factor[n_]), 3) for n_, m in enumerate(new_meta) if m["side"] in SIDES and factor[n_] < 0.999}
print("sortie factors: generals below 1:", gen_factor, "| other factions' differing on this head:", int(moved), flush=True)
s = (G / "solve.py").read_text(encoding="utf-8").replace("what=sys.argv[1]", "what='defenses'")
ns = {"__file__": str(G / "solve.py"), "__name__": "solve"}; sys.path.insert(0, str(G))
exec(compile(s, "solve.py", "exec"), ns)
meta, can, GROUND, gw, J, formula, weights, aircraft = (ns[k] for k in ("meta", "can", "GROUND", "gw", "J", "formula", "weights", "aircraft"))
MODEL = json.load(open(B / "formula_results" / "model_groups.json", encoding="utf-8")); TERMS = ["offence", "staying power", "range", "speed"]
is_gen = np.array([m["side"] in SIDES for m in meta])
defs = np.array([i for i, m in enumerate(meta) if m["group"] == "defenses"]); air = aircraft[can[aircraft].any(1)]
air_loaded = np.array([i for i in air if not is_gen[i]])
out_rows, check = {}, {}
for group, members, army, aw, key, fair_file in (
        ("defenses", defs[can[np.ix_(defs, J)].any(1) & can[np.ix_(J, defs)].any(0)], GROUND, gw, "defenses", "fair_defenses.csv"),
        ("attack aircraft", np.array([i for i in air if meta[i]["cls"] not in ("Fighter", "Economy and support") and can[i, J].any()]), GROUND, gw, "attack aircraft", "fair_aircraft.csv"),
        ("fighters", np.array([i for i in air if meta[i]["cls"] == "Fighter" and can[i, air_loaded].any()]), air_loaded, weights(air_loaded), "fighters", "fair_aircraft.csv")):
    fair_rows = {r["id"]: r for r in rd(B / "formula" / "other_groups" / fair_file)}
    old = np.array([i for i in members if not is_gen[i] and fair_rows.get(meta[i]["id"], {}).get("fair price")]); new = np.array([i for i in members if is_gen[i]])
    if not len(new): continue
    price = np.array([float(fair_rows[meta[i]["id"]]["fair price"]) for i in old]); sides = np.array([meta[i]["side"] for i in old])
    formula(old, army, aw, price, sides); X_old = formula.X.copy()
    use = (X_old[:, 0] > 0) & (price > 10.5) & (price < 89000) & (X_old[:, 1] < 1e11); mid = np.median(np.log(np.maximum(X_old[use], 1e-9)), 0)
    formula(new, army, aw, np.full(len(new), 1000.0), np.array([meta[i]["side"] for i in new])); X_new = formula.X.copy()
    p = MODEL[key]; weight = np.array([p.get(t, 0.0) for t in TERMS])
    predict = lambda X: np.exp(p["constant"] + (np.log(np.maximum(X, 1e-9)) - mid) @ weight)
    stored = np.array([float(fair_rows[meta[i]["id"]]["formula price"] or 0) for i in old]); again = predict(X_old); ok = stored > 0
    check[group] = {"other factions' units": int(ok.sum()), "their stored formula price given back within 2%": round(float((np.abs(np.log(again[ok] / stored[ok])) < 0.02).mean()), 3), "middle ratio": round(float(np.median(again[ok] / stored[ok])), 4)}
    level = math.exp(st.median(math.log(float(r["price today"]) / float(r["formula price"])) for r in fair_rows.values() if r["formula price"]))
    for i, value, x in zip(new, predict(X_new), X_new): out_rows[meta[i]["id"]] = (group, float(value), level, float(x[0]) > 0)
    print(group, check[group], "generals priced", len(new), flush=True)
PROF = {r["id"]: r for r in rd(INV / "unit_profile.csv")}; WP = {r["weapon"]: r for r in rd(INV / "weapon_profile.csv")}
def numbers(i, group, goal, level, armed):
    p, w = PROF.get(i, {}), WORDS.get(i.lower(), {}); today = float(priced.get(i.lower(), {}).get("cost") or p.get("cost") or 0); hp = float(p.get("health") or 0)
    why = "" if armed and goal and today else "no price: it cannot hurt its opponent, or no weapon on a fresh unit"
    goal_ = goal * level; total = MODEL[group]["offence"] + MODEL[group]["staying power"]
    new = max(10, round(min(max(goal_, today / 1.5), today * 1.5) / 10) * 10) if not why else today; k = (new / goal_) ** (1 / total) if not why else 1.0
    if not why and abs(math.log(k)) > math.log(2): why = "outlier: health and damage would change more than twice; the maintainer's rule is to stop and ask"
    if why: new, k = round(today), 1.0
    main = (p.get("weapons") or "").split(", ")[0].split(" (")[0]; atk = w.get("class group", ""); dx = TAB["weapons"].get(f"{main} | {atk}", {}).get("damage x", 1); d0 = float(WP.get(main, {}).get("damage a shot") or 0)
    return {"id": i, "name": p.get("name", ""), "side": w.get("side") or priced.get(i.lower(), {}).get("costed for", ""), "group": group, "price": round(today), "formula price": round(goal_) if goal else "", "new price": new, "health": round(hp), "new health": max(1000, round(hp * k / 1000) * 1000) if hp and not why else round(hp),
            "damage factor": round(k, 3), "main weapon": main, "damage of main weapon": round(d0), "new damage of main weapon": max(10, round(d0 * dx * k / 10) * 10) if d0 else "", "applied": "" if why else "yes", "why not": why}
for name, groups_ in (("defenses", ("defenses",)), ("aircraft", ("attack aircraft", "fighters"))):
    rows = [numbers(i, grp, goal, level, armed) for i, (grp, goal, level, armed) in out_rows.items() if grp in groups_]
    have = {r["id"].lower() for r in rows}
    for i, r in priced.items():
        group_today = r.get("group", "")
        if i not in have and (group_today == ("defenses" if name == "defenses" else "aircraft")):
            rows.append({"id": r["id"], "name": r["name"], "side": r.get("costed for") or r.get("sides"), "group": name, "price": r.get("cost"), "new price": r.get("cost"), "applied": "", "why not": "not in the group fight: unarmed, or its weapons have no table entry, or it cannot reach its opponent"})
    if rows: wr(OUT / f"{name}.csv", sorted(rows, key=lambda r: (r["side"] or "", r["id"])), ["id", "name", "side", "group", "price", "formula price", "new price", "health", "new health", "damage factor", "main weapon", "damage of main weapon", "new damage of main weapon", "applied", "why not"])
summary = {"head": head, "words": len(words), "without words": no_words, "weapon entries added": len(added), "group check": check, "generals sortie factors": gen_factor}
for f in ("ground_careful", "ground_complete", "defenses", "aircraft"):
    if (OUT / f"{f}.csv").exists():
        R = [r for r in rd(OUT / f"{f}.csv") if (r.get("side") or "") in SIDES]
        summary[f] = {"rows": len(R), "changed": sum(bool(r["applied"]) for r in R), "left": dict(collections.Counter(r["why not"].split(":")[0] for r in R if r["why not"]))}
json.dump(summary, open(OUT / "checks.json", "w", encoding="utf-8"), indent=1)
print(json.dumps(summary, indent=1)); print(round(time.time() - T0), "s")
