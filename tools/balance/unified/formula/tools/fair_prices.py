#!/usr/bin/env python3
"""The fair price: the geometric middle of the solo price and the mixed-army price (rule and marks were written before the result).
Solo price: from today's prices, every unit alone against every other for equal money, every class group of opponents counting the same; its price moves until it comes out even. The fight is the one in fight_sim.py.
Usage: py fair_prices.py --grid GRID --mixed mixed.csv --out CSV [--rounds 12]"""
import argparse, csv, pathlib, pickle, re, sys
import numpy as np, front
ap = argparse.ArgumentParser(); [ap.add_argument("--" + k, required=True) for k in ("grid", "mixed", "out")]; ap.add_argument("--rounds", type=int, default=12); a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8"); F = pickle.load(open(a.grid, "rb"))
U, K1, R, A, LA, CR, v, grp, side, cost0 = (F[k] for k in ("U", "K1", "R", "A", "LA", "CR", "v", "grp", "side", "cost")); E = {r["id"]: r for r in csv.DictReader(open(a.mixed, encoding="utf-8-sig"))}; J = np.where(np.array([E[u["id"]]["judged"] == "yes" for u in U]))[0]
K1, R, A, LA, CR = (x[np.ix_(J, J)].astype(np.float32) for x in (K1, R, A, LA, CR)); K0 = K1; v = v[J].astype(np.float32); grp, side, cost0 = grp[J], side[J], cost0[J].astype(np.float32); dens = np.array([U[i]["dens"] for i in J], np.float32); N = len(J); BUDGET, LIMIT = 10000.0, 20.0; cost = cost0.copy()
exec(re.search(r"^def fight\(.*?(?=^\S)", (pathlib.Path(__file__).resolve().parent / "fight_sim.py").read_text(encoding="utf-8"), re.S | re.M)[0])
w = np.array([1 / (grp == g).sum() for g in grp]); w /= w.sum()
for t in range(a.rounds):
    m = fight(True, True, True) @ w; cost = np.clip(cost * np.exp((.55 if t < 8 else .3) * m), 10, 90000).astype(np.float32)
    if t in (0, 4, a.rounds - 1): print(f"round {t}: typical unit off by {np.abs(m).mean():.3f}", flush=True)
lvl = lambda p: p * np.exp((np.log(cost0) - np.log(p)).mean()); solo = lvl(cost); mix = lvl(np.array([float(E[U[i]["id"]]["even price"]) for i in J])); fair = np.sqrt(solo * mix); rows = [dict(E[u["id"]]) for u in U]; at = {U[i]["id"]: n for n, i in enumerate(J)}
for r in rows:
    n = at.get(r["id"]); r["mixed price"], r["solo price"] = (round(float(mix[n])), round(float(solo[n]))) if n is not None else (r["even price"], ""); r["even price"] = round(float(fair[n])) if n is not None else r["even price"]; r["times today"] = round(float(fair[n] / cost0[n]), 2) if n is not None else r["times today"]
with open(a.out, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(rows[0])); z.writeheader(); z.writerows(rows)
d = np.log(solo / mix); print(f"solo against mixed: typical gap x{np.exp(np.median(np.abs(d))):.2f}"); print("solo / mixed by class group:", ", ".join(f"{g} x{np.exp(np.median(d[grp == g])):.2f}" for g in sorted(set(grp), key=lambda g: -np.median(d[grp == g]))))
