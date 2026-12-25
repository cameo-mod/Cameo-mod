#!/usr/bin/env python3
"""The fair price of every ground unit in a mixed army, under the new tables, the armor number and hit chance.
One standard army for everybody: every class group gets the same money, every unit of the loaded sides an equal share inside its group, at today's prices. Unit X replaces 20% of it and fights the full standard army. The price is right when neither army has an edge. No side appears anywhere.
In the fight the armies close at a normal walking pace; a unit starts shooting when the enemy is inside its range, melee when it has arrived. Fire is spread over the enemies a weapon can hit, by the money they stand for. Splash, overkill and hit chance as in fight_sim.py. It ends when one army is down to 30%.
Usage: first  py fight_sim.py --root TREE --inventory DIR --tables T.json --armor 10 [--density D] --save GRID  then  py mixed_prices.py --grid GRID --out CSV [--budget 50000] [--share 0.2]"""
import argparse, csv, pathlib, pickle, sys
import numpy as np, front, splash
ap = argparse.ArgumentParser(); [ap.add_argument("--" + k, required=True) for k in ("grid", "out")]; ap.add_argument("--budget", type=float, default=50000); ap.add_argument("--share", type=float, default=.2); ap.add_argument("--rounds", type=int, default=14); ap.add_argument("--fine", type=int, default=4, help="this many times smaller time steps than the first version; from 4 on no formula price moves by more than about 2 percent"); a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8"); F = pickle.load(open(a.grid, "rb"))
LA = F["LA"].astype(np.float32); U, K, Rg, Ar, v, grp, side, cost = (F[k] for k in ("U", "K1", "R", "A", "v", "grp", "side", "cost")); dens = np.array([u["dens"] for u in U]); N = len(U); K = K.astype(np.float32); can = K > 0
std = ~np.isin(grp, ("Economy and support", "No class yet")) & can.any(1); w = np.zeros(N)
for g in set(grp[std]): w[(grp == g) & std] = 1 / ((grp == g) & std).sum()
w /= w.sum(); n0 = (a.budget * w / cost).astype(np.float32); PACE = float(np.median(v)); far = float(np.quantile(Rg[can], .98)); reach = np.where(can, Rg, 0).max(1); start = np.where(reach < 2, np.maximum(0, (far - reach)) / np.maximum(PACE + v, .1), np.maximum(0, far - reach) / (2 * PACE)).astype(np.float32); C = cost.astype(np.float32)
SPL = splash.Splash(Ar * dens[None], K * can / LA)
def battle(price):
    """Every row is one battle: standard army with unit i in it against the full standard army."""
    I = np.arange(N); X = np.repeat(n0[None] * (1 - a.share), N, 0); Y = np.repeat(n0[None], N, 0); E = (a.share * a.budget / price).astype(np.float32); e0 = E.copy(); t = np.zeros(N, np.float32); live = np.ones(N, bool); Kt = (K * can).astype(np.float32); Kb = Kt / LA; Cn = can.astype(np.float32); wide = (Ar * dens[None]).astype(np.float32); spl = SPL
    left = lambda: ((X @ C + E * price) / a.budget, (Y @ C) / a.budget)
    for _ in range(90 * a.fine):
        on = (t[:, None] >= start[None]).astype(np.float32); oni = (t >= start).astype(np.float32)
        vy, vx = Y * C, X * C; bodies_y, bodies_x = Y.sum(1), X.sum(1) + E
        fx, fy, fe = X * on, Y * on, E * oni; by = np.maximum(vy @ Cn.T, 1e-6); bx = np.maximum(vx @ Cn.T + (E * price)[:, None] * Cn[:, I].T, 1e-6)
        mel = reach < 2; mi = mel & (E > 0); tot = np.where(np.eye(N, dtype=bool), X + E[:, None], X); onb = on > 0; sX = front.share(tot, onb, mel[None], reach[None], dens[None], Y); sY = front.share(Y, onb, mel[None], reach[None], dens[None], tot)  # front-rank limit
        fx = np.where(mel[None], fx * sX[:, None], fx); fe = np.where(mel, fe * sX, fe); fy = np.where(mel[None], fy * sY[:, None], fy)
        by1, bx1 = np.maximum(bodies_y - 1, 0), np.maximum(bodies_x - 1, 0)
        ay, ax, ae = fx / by, fy / bx, (fe / by[I, I])[:, None]; hitY = (ay @ Kt + spl(ay, by1) + ae * (Kt + np.minimum(by1[:, None], wide) * Kb)) * vy; hitX = (ax @ Kt + spl(ax, bx1)) * vx; hitE = (ax * (Kt[:, I].T + np.minimum(bx1[:, None], wide.T) * Kb[:, I].T)).sum(1) * E * price  # Kb: the extra bodies in a blast are hit by every shot, landed or not
        rate = np.maximum((hitY / np.maximum(Y, 1e-6)).max(1), np.maximum((hitX / np.maximum(X, 1e-6)).max(1), hitE / np.maximum(E, 1e-6))); dt = np.where(rate > 0, np.minimum(.35 / np.maximum(np.maximum((hitY @ C) / np.maximum(vy.sum(1), 1e-6), (hitX @ C + hitE * price) / np.maximum(vx.sum(1) + E * price, 1e-6)), 1e-6) * .15 / a.fine, 2.0 / a.fine), 1.0 / a.fine) * live
        Y = np.maximum(Y - hitY * dt[:, None], 0); X = np.maximum(X - hitX * dt[:, None], 0); E = np.maximum(E - hitE * dt, 0); t += dt.astype(np.float32); lx, ly = left(); live &= (np.minimum(lx, ly) > .3)
        if not live.any(): break
    lx, ly = left(); return lx - ly
price = cost.astype(np.float32).copy(); armed = can.any(1)
for r in range(a.rounds):
    m = battle(price); price = np.where(armed, np.clip(price * np.exp(np.clip(m * (4 if r < 7 else 2.5 if r < 9 else 1.25), -.7, .7)), 10, 90000), price).astype(np.float32); print(f"round {r}: typical edge {np.abs(m[std]).mean():.4f}, worst {np.abs(m[std]).max():.3f}", flush=True)
m = battle(price); lvl = np.exp((np.log(cost) - np.log(price))[std].mean()); price = price * lvl; r = np.log(price / cost)
rows = [{"id": u["id"], "side": u["side"], "class group": u["g"], "judged": "yes" if std[i] else "", "price today": round(float(cost[i])), "even price": round(float(price[i])) if armed[i] else "", "times today": round(float(price[i] / cost[i]), 2) if armed[i] else "", "average result": round(float(m[i]), 4)} for i, u in enumerate(U)]
with open(a.out, "w", newline="", encoding="utf-8-sig") as h: x = csv.DictWriter(h, list(rows[0])); x.writeheader(); x.writerows(rows)
print(f"{int(std.sum())} units judged; overall level x{lvl:.2f}"); print("by class group:", ", ".join(f"{g} x{np.exp(np.median(r[(grp == g) & std])):.2f}" for g in sorted(set(grp[std]), key=lambda g: -np.median(r[(grp == g) & std])))); print("by side:", ", ".join(f"{s} x{np.exp(np.median(r[(side == s) & std])):.2f}" for s in sorted(set(side), key=lambda s: -np.median(r[(side == s) & std]))))
o = np.argsort(r); o = [i for i in o if std[i]]; print("cheapest for what it does today (price should rise):", [(U[i]["id"], round(float(np.exp(r[i])), 2)) for i in o[::-1][:12]]); print("dearest:", [(U[i]["id"], round(float(np.exp(r[i])), 2)) for i in o[:12]])
