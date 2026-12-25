#!/usr/bin/env python3
"""One price formula for every ground unit, built from stats alone and tested on units it has not seen.
Offence = value the unit removes from the frozen standard army per second; staying power = seconds it lasts when that army spreads its fire. Both come from the new tables, the armor number, hit chance, hit size, overkill, splash and shields, so all of those are priced.
Two forms are compared on the units the formula is built from only (five-fold), and the better one is then tried once on the held-back fifth:
  product   price = c x offence^a x staying^b x range^r x speed^s
  sum       price = c x (share x offence/typical + (1 - share) x staying/typical) x offence^a ... the way the maintainer's O, P and Q mix sums and products
The exponents are the same for all; no class, side or name is in it. Held back: ids with crc32 modulo 5 = 0, fixed before any result.
Usage: first  py fight_sim.py --root TREE --inventory DIR --tables T.json --armor 10 [--density D] --save GRID  then  py price_formula.py --grid GRID --even mixed.csv --out CSV"""
import argparse, csv, json, pickle, sys, zlib
import numpy as np, front
from scipy.optimize import least_squares
ap = argparse.ArgumentParser(); [ap.add_argument("--" + k, required=True) for k in ("grid", "even", "out")]; ap.add_argument("--model", default="work/formula/model.json", help="where the fitted formula is written"); ap.add_argument("--predict", action="store_true", help="fit nothing: price the units of this grid with the written formula"); a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8"); F = pickle.load(open(a.grid, "rb"))
KB = F["K1"] / F["LA"]; U, K, Rg, Ar, v, grp, side, cost = (F[k] for k in ("U", "K1", "R", "A", "v", "grp", "side", "cost")); E = {r["id"]: r for r in csv.DictReader(open(a.even, encoding="utf-8-sig"))}; can = K > 0; dens = np.array([u["dens"] for u in U]); N = len(U)
even = np.array([float(E[u["id"]]["even price"] or 0) for u in U]); ok = np.array([E[u["id"]]["judged"] == "yes" for u in U]) & (even > 0); w = np.zeros(N)
for x in set(grp[ok]): w[(grp == x) & ok] = 1 / ((grp == x) & ok).sum()
w /= w.sum(); n0 = w / cost; val = w  # money in the standard army, today's prices, frozen
hits = np.maximum((can * val[None]).sum(1), 1e-9)
# the reference battle: standard army against itself, once. Who shoots when, and at what, comes from it, so a unit is not charged for enemies that are dead or out of range.
B0 = 50000.0; far = float(np.quantile(Rg[can], .98)); reach = np.where(can, Rg, 0).max(1); pace = float(np.median(v)); start = np.where(reach < 2, np.maximum(0, far - reach) / np.maximum(pace + v, .1), np.maximum(0, far - reach) / (2 * pace)); wide = Ar * dens[None]; n = B0 * w / cost; t = 0.0; T_ = 0.0; off = np.zeros(N); harm = np.zeros(N); caught = np.ones((N, N))
while (n @ cost) > .3 * B0 and t < 200:
    on = t >= start; value = n * cost; can_v = np.maximum(can @ value, 1e-9); caught = np.minimum(max(n.sum() - 1, 0), wide); fr = np.where(reach < 2, front.share(n, on, reach < 2, reach, dens, n), 1.0); shoot = n * on * fr / can_v; taken = shoot @ (K + caught * KB); dead = taken * value
    rate = max((dead @ cost) / max(value.sum(), 1e-9), 1e-6); dt = min(.05 / rate, 1.0); weight = dt * value.sum() / B0  # later seconds count for less: less is left to win or lose
    off += weight * on * fr * (((K + caught * KB) * cost[None]) @ value) / can_v; harm += weight * taken; T_ += weight; n = np.maximum(n - dead * dt, 0); t += dt  # harm is per credit of target: fire follows money, so the unit's own price must not appear here
off /= T_; stay = T_ / np.maximum(harm, 1e-12)  # value removed per second by one unit; seconds one unit lasts
rng = np.where(can.any(1), np.array([np.average(Rg[i], weights=val * can[i] + 1e-15) for i in range(N)]), .1); useful = hits  # share of the standard army it can hurt at all
L = lambda x: np.log(np.maximum(x, 1e-9)); MD = json.load(open(a.model)) if a.predict else {"off": float(np.median(L(off[ok]))), "stay": float(np.median(L(stay[ok]))), "speed": float(np.median(L(v)))}; lo, ls, lr, lv, lu = L(off) - MD["off"], L(stay) - MD["stay"], L(np.maximum(rng, .5)) - np.log(5), L(v) - MD["speed"], L(useful)
def product(p, i): return p[0] + p[1] * lo[i] + p[2] * ls[i] + p[3] * lr[i] + p[4] * lv[i] + p[5] * lu[i]
def total(p, i): s = 1 / (1 + np.exp(-p[6])); q = p[7]; m = np.log(s * np.exp(q * lo[i]) + (1 - s) * np.exp(q * ls[i])) / q; return p[0] + p[1] * m + p[2] * (lo[i] + ls[i]) / 2 + p[3] * lr[i] + p[4] * lv[i] + p[5] * lu[i]
if a.predict:
    q = np.exp({"product": product, "sum": total}[MD["form"]](np.array(MD["parameters"]), np.arange(N)))
    with open(a.out, "w", newline="", encoding="utf-8-sig") as h: z = csv.writer(h); z.writerow(["id", "formula price"]); z.writerows([[u["id"], round(float(q[i]), 1)] for i, u in enumerate(U) if ok[i]])
    sys.exit()
y = np.log(np.maximum(even, 1)); held = np.array([zlib.crc32(u["id"].encode()) % 5 == 0 for u in U]); tr, te = np.where(ok & ~held)[0], np.where(ok & held)[0]
START = {"product": np.array([6.5, .5, .5, .2, .1, 0.]), "sum": np.array([6.5, .6, .4, .2, .1, 0., 0., .7])}; FORM = {"product": product, "sum": total}
fit = lambda f, i: least_squares(lambda p: FORM[f](p, i) - y[i], START[f], loss="soft_l1", f_scale=.1, bounds=([-np.inf] * 6 + [-6, .05], [np.inf] * 6 + [6, 4]) if f == "sum" else (-np.inf, np.inf)).x
within = lambda e, z: float((np.abs(e) <= np.log(1 + z)).mean()); cv = {}
for f in FORM: e = np.concatenate([FORM[f](fit(f, tr[np.arange(len(tr)) % 5 != k]), tr[np.arange(len(tr)) % 5 == k]) - y[tr[np.arange(len(tr)) % 5 == k]] for k in range(5)]); cv[f] = within(e, .15); print(f"{f}: five-fold on the building units, within 15%: {within(e, .15):.0%}, within 25%: {within(e, .25):.0%}, typical miss x{np.exp(np.median(np.abs(e))):.2f}")
best = "sum" if cv["sum"] > cv["product"] + .01 else "product"; p = fit(best, tr); al = np.arange(N); pred = FORM[best](p, al); e = pred - y; json.dump({**MD, "form": best, "parameters": [float(x) for x in p]}, open(a.model, "w"), indent=1); print("chosen:", best, "| parameters", dict(zip(("constant", "main", "second", "range", "speed", "what it can hurt", "offence share (logit)", "mix"), np.round(p, 3).tolist())))
for n, i in (("built from", tr), ("HELD BACK", te)): print(f"{n}: {len(i)} units, within 15%: {within(e[i], .15):.0%}, within 25%: {within(e[i], .25):.0%}, within 50%: {within(e[i], .5):.0%}, typical miss x{np.exp(np.median(np.abs(e[i]))):.2f}")
lv0 = (np.log(cost) - y)[ok].mean(); print(f"today's prices on the same scale: within 15%: {within((np.log(cost) - y - lv0)[ok], .15):.0%}"); print("middle miss by class group:", {str(x): round(float(np.exp(np.median(e[ok & (grp == x)]))), 2) for x in sorted(set(grp[ok]))}); print("middle miss by side:", {str(x): round(float(np.exp(np.median(e[ok & (side == x)]))), 2) for x in sorted(set(side[ok]))})
rows = [{"id": u["id"], "side": u["side"], "class group": u["g"], "held back": "yes" if held[i] else "", "price today": round(float(cost[i])), "even price": round(float(even[i])), "formula price": round(float(np.exp(pred[i]))), "formula / even": round(float(np.exp(e[i])), 2)} for i, u in enumerate(U) if ok[i]]; rows.sort(key=lambda r: -abs(np.log(r["formula / even"] or 1e-3)))
with open(a.out, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(rows[0])); z.writeheader(); z.writerows(rows)
print("worst misses:", [(r["id"], r["class group"], r["formula / even"]) for r in rows[:16]])
hp = np.array([u["s"]["hp"] + u["s"]["shield"] for u in U]); shot = F["shot"]; isv = lambda k: np.array([k in u["words"][1] for u in U]); vi, vv = isv("Infantry"), isv("Vehicle"); early = np.minimum(np.max(np.where(can, Rg, 0), 1), 12)
top = np.array([np.sort(K[i] * cost)[-40:].mean() / max((K[i] * cost)[can[i]].mean() if can[i].any() else 1, 1e-9) for i in range(N)]); land = F["land"]
D = {"health of one body": L(hp), "damage of one hit": L(shot), "own density": L(dens), "splash": L(1 + caught.mean(1)), "longest range": L(early), "peak over average": L(top), "hit chance": L(land), "bodies per 1,000": L(1000 / even), "infantry share it hurts": (can * val[None])[:, vi].sum(1) / hits, "being infantry": vi * 1.0, "can be crushed": np.array([bool(u["soft"]) for u in U]) * 1.0}
print("leftover against other facts, building units only:", {k: round(float(np.corrcoef(d[tr], e[tr])[0, 1]), 2) for k, d in D.items()})
