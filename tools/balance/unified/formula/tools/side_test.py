#!/usr/bin/env python3
"""Are the sides even at a given set of prices? Two tests on the same grid.
one against one   every ground unit against every unit of the other sides for equal money: percent of fights a side wins (the plan's pass mark, 45 to 55)
army against army each side's whole ground roster, every class group it has getting the same money, against each other side for equal money: what the winner has left, averaged (plus for winning). No player picks an army like this; it shows the roster, not the best army.
A faction's units are all it can build (rosters.py); its opponents are the units of every other faction, a unit counted once for each faction
that has it, and a unit against itself is even.
Usage: py side_test.py --grid GRID --even mixed.csv --formula formula.csv --out CSV [--rosters FILE|old]
--rosters old (or the environment variable OLD_ROSTERS=1) gives every unit to the one faction it is costed for, as before."""
import argparse, csv, os, pathlib, pickle, re, sys
import numpy as np, front, splash
ap = argparse.ArgumentParser(); [ap.add_argument("--" + k, required=True) for k in ("grid", "even", "formula", "out")]; ap.add_argument("--rosters", default="work/inventory/rosters.csv"); ap.add_argument("--all-factions", action="store_true", help="also the factions Random does not draw from"); a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8"); F = pickle.load(open(a.grid, "rb"))
U, K1, R, A, LA, CR, v, grp, side, cost0 = (F[k] for k in ("U", "K1", "R", "A", "LA", "CR", "v", "grp", "side", "cost")); K0 = K1; dens = np.array([u["dens"] for u in U]); N = len(U); BUDGET, LIMIT = 10000.0, 20.0; cost = cost0
src = (pathlib.Path(__file__).resolve().parent / "fight_sim.py").read_text(encoding="utf-8"); exec(re.search(r"^def fight\(.*?(?=^\S)", src, re.S | re.M)[0])  # the one-against-one fight is the one in fight_sim.py, not a second copy
rd = lambda f, k: {r["id"]: float(r[k] or 0) for r in csv.DictReader(open(f, encoding="utf-8-sig"))}; ev, fo = rd(a.even, "even price"), rd(a.formula, "formula price"); J = np.array([u["id"] in fo for u in U]); can = K1 > 0
PR = {"today": cost0.astype(float), "even": np.array([ev.get(u["id"]) or 1e9 for u in U]), "formula": np.array([fo.get(u["id"]) or 1e9 for u in U])}; S = sorted(set(side[J])); pace = float(np.median(v)); far = float(np.quantile(R[can], .98)); reach = np.where(can, R, 0).max(1); start = np.where(reach < 2, np.maximum(0, far - reach) / np.maximum(pace + v, .1), np.maximum(0, far - reach) / (2 * pace)); wide = (A * dens[None]).astype(np.float32)
if a.rosters == "old" or os.environ.get("OLD_ROSTERS") == "1":
    MEMBER = np.array([J & (side == s) for s in S]); print("rosters: each unit in the one faction it is costed for")
else:
    can_build = {}
    for r in csv.DictReader(open(a.rosters, encoding="utf-8-sig")): can_build.setdefault(r["unit"], set()).add(r["faction"])
    MEMBER = np.array([[bool(J[n]) and str(s) in can_build.get(u["id"], ()) for n, u in enumerate(U)] for s in S]); print(f"rosters: what each faction can build, from {a.rosters}")
assert MEMBER.any(1).all(), "a faction without a unit: is the rosters file that of this tree?"
if not a.all_factions:  # only the factions in the game, as own side and as opponents (column "in the game" of rosters.csv)
    RR = list(csv.DictReader(open(a.rosters, encoding="utf-8-sig"))); assert RR and "in the game" in RR[0], "rosters.csv has no column in the game: make it again with rosters.py"
    IN = {r["faction"] for r in RR if r["in the game"] == "yes"}; keep = [i for i, s in enumerate(S) if str(s) in IN]; S = [S[i] for i in keep]; MEMBER = MEMBER[keep]; print(f"factions in the game: {len(S)}")
def armies(p):
    X = np.zeros((len(S), N))
    for i, s in enumerate(S):
        m = MEMBER[i]; gs = set(grp[m])
        for g in gs: k = m & (grp == g); X[i, k] = 50000 / len(gs) / k.sum() / p[k]
    return X
K32, C32 = K1.astype(np.float32), can.astype(np.float32); K32B = (K1 / LA).astype(np.float32)  # what the extra bodies in a blast take: every shot, landed or not
spl = splash.Splash(wide, K32B)
def war(x, y, p):
    """All battles at once, one per row; what the first army has left minus the second, as a share of its money."""
    x, y, p = x.astype(np.float32), y.astype(np.float32), p.astype(np.float32); t = np.zeros(len(x), np.float32); live = np.ones(len(x), bool)
    for _ in range(140):
        on = t[:, None] >= start[None]; vx, vy = x * p, y * p; cx, cy = vx @ C32.T, vy @ C32.T
        sx = np.where(cy > 1e-3, x * on / np.maximum(cy, 1e-3), 0); sy = np.where(cx > 1e-3, y * on / np.maximum(cx, 1e-3), 0); ex = np.maximum(y.sum(1) - 1, 0); ey = np.maximum(x.sum(1) - 1, 0)
        mel = (reach < 2)[None]; sx = np.where(mel, sx * front.share(x, on, mel, reach[None], dens[None], y)[:, None], sx); sy = np.where(mel, sy * front.share(y, on, mel, reach[None], dens[None], x)[:, None], sy)
        sx, sy = sx.astype(np.float32), sy.astype(np.float32); dy, dx = (sx @ K32 + spl(sx, ex)) * vy, (sy @ K32 + spl(sy, ey)) * vx; r = np.maximum(np.maximum((dy @ p) / np.maximum(vy.sum(1), 1), (dx @ p) / np.maximum(vx.sum(1), 1)), 1e-6); dt = (np.minimum(.05 / r, 1.5) * live)[:, None]; y = np.maximum(y - dy * dt, 0); x = np.maximum(x - dx * dt, 0); t += dt[:, 0]; live &= np.minimum(x @ p, y @ p) >= 2500
        if not live.any(): break
    return (x @ p - y @ p) / 50000
rows = {s: {"side": s, "units": int(MEMBER[i].sum())} for i, s in enumerate(S)}
for n, p in PR.items():
    cost = np.where(J, p, 1e9); M = fight(True, True, True); np.fill_diagonal(M, 0.0); X = armies(np.where(J, p, 1.0)); q = np.where(J, p, 1.0); W = np.zeros((len(S), len(S)))
    ii, jj = np.tril_indices(len(S), -1); W[ii, jj] = war(X[ii], X[jj], q); W -= W.T
    for i, s in enumerate(S): B = M[np.ix_(np.flatnonzero(MEMBER[i]), np.concatenate([np.flatnonzero(MEMBER[j]) for j in range(len(S)) if j != i]))]; rows[s][f"one against one, {n}, wins %"] = round(100 * float((B > 0).mean() + .5 * (B == 0).mean()), 1); rows[s][f"army, {n}, average margin %"] = round(100 * float(W[i].sum() / (len(S) - 1)), 1); rows[s][f"army, {n}, wins of {len(S) - 1}"] = int((W[i] > 0).sum())
    o = [rows[s][f"one against one, {n}, wins %"] for s in S]; m = [rows[s][f"army, {n}, average margin %"] for s in S]; print(f"{n:8} one against one {min(o):.0f} to {max(o):.0f}%, {sum(45 <= x <= 55 for x in o)} of {len(S)} sides inside 45-55 | army margin {min(m):.0f} to {max(m):+.0f}%, typical {np.mean(np.abs(m)):.0f}%")
T = sorted(rows.values(), key=lambda r: -r["one against one, formula, wins %"])
with open(a.out, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(T[0])); z.writeheader(); z.writerows(T)
for r in T: print(" ", *r.values(), sep=" | ")
