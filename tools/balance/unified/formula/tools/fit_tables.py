#!/usr/bin/env python3
"""First full set of three-layer tables for every weapon of the loaded sides, fitted to today's game and pushed only by the maintainer's role targets.
Model (design version 07 section 3.2): percent = cube root of W[damage type][weight] x T[delivery][unit type] x C[attacker class][class group], times one number per weapon that moves into its written damage (section 3.3).
Fit: least squares on the logarithm of today's percent over every weapon and every unit or building it may hit, every unit and building counted once (the maintainer's decided rule). A small pull toward 100 decides what the data cannot.
Every row averages 100 over the frozen shares, stays in 25 to 400, Economy and support is exactly 100. No side appears anywhere in the fit.
Usage: py fit_tables.py --root TREE --inventory DIR --out tables.json [--no-targets]"""
import argparse, collections, csv, json, math, pathlib, runpy, sys
import numpy as np
from scipy.optimize import lsq_linear
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True); ap.add_argument("--inventory", required=True, type=pathlib.Path); ap.add_argument("--out", required=True, type=pathlib.Path); ap.add_argument("--frozen", type=pathlib.Path, help="keep every row of this file and only give weapons that are not in it their damage factor, weapons switched on by upgrades included"); ap.add_argument("--no-targets", action="store_true"); ap.add_argument("--buildings-fifth", action="store_true", help="hold buildings to one fifth of the targets (a suggestion in design version 07, not decided)"); a = ap.parse_args()
here = pathlib.Path(__file__).resolve().parent; sys.path.insert(0, str(here)); sys.argv = ["side_strength.py", "--root", a.root, "--inventory", str(a.inventory)]
S = runpy.run_path(str(here / "side_strength.py"), run_name="side_strength"); hit, state, rs, lower = S["hit"], S["state"], S["rs"], S["lower"]; sys.stdout.reconfigure(encoding="utf-8")
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig"))); WORD = {r["id"]: r for r in rd("three_words")}; WP = {r["weapon"]: r for r in rd("weapon_profile")}
WT = ["Scout", "Light", "Medium", "Heavy", "Superheavy"]; TY = ["Infantry", "Vehicle", "Aircraft", "Naval", "Building"]
GR = ["Hero", "Line infantry", "Heavy infantry", "Melee", "Rocket infantry", "Sniper", "Tank", "Light combat vehicle", "Artillery", "Anti-air", "Fighter", "Strike aircraft", "Warship", "Submarine", "Capital", "Economy and support", "Defence", "Structure"]
TYPE = [("TankBuster", "Armor piercing"), ("CannonAP", "Armor piercing"), ("MissileAP", "Armor piercing"), ("Railgun", "Railgun"), ("CannonHE", "Explosive"), ("MissileHE", "Explosive"), ("Demolition", "Explosive"), ("Concussion", "Explosive"), ("Thermobaric", "Explosive"), ("MissileAA", "Fragmentation"), ("Flak", "Fragmentation"), ("Bullet", "Small arms"), ("Sniper", "Precision"), ("Arrow", "Piercing arrow"), ("Melee", "Blade and claw"),
        ("Laser", "Laser"), ("Plasma", "Plasma"), ("Tesla", "Tesla"), ("MissileTesla", "Tesla"), ("Storm", "Sonic"), ("Flame", "Fire"), ("Inferno", "Fire"), ("MissileFire", "Fire"), ("CannonFire", "Fire"), ("Chemical", "Chemical"), ("Toxic", "Chemical"), ("MissileChem", "Chemical"), ("CannonChem", "Chemical"), ("Cryo", "Cryo"), ("Magic", "Magic"), ("Nuclear", "Nuclear")]
def parts(n):
    w = WP.get(n, {}); main = max((c for c in rs.resolve_weapon(n).children if c.key.startswith("Warhead") and str(c.value) in S["DAMAGE"] and "Percentage" not in str(c.value)), key=lambda c: S["num"](c.get("Damage")) or 0, default=None); tag = main.key.split("@")[-1] if main is not None else ""; fam = tag if any(tag.startswith(k) for k, _v in TYPE) else (w.get("damage family") or "").split(", ")[0]  # the warhead that does the damage names the type
    pj = w.get("projectile") or ""; d = next((v for k, v in sorted(TYPE, key=lambda x: -len(x[0])) if fam.startswith(k)), "")
    beam = pj in ("LaserZap", "LaserZapCA", "Railgun", "LightningZap", "TeslaZap", "RadBeam", "KKNDLaser", "PlasmaBeam", "AreaBeam", "LinearPulse", "SpriteAthenaLaser")
    if not d: d = "Laser" if pj in ("LaserZap", "LaserZapCA", "KKNDLaser") else "Tesla" if pj in ("LightningZap", "TeslaZap") else "Plasma" if pj == "PlasmaBeam" else "Fire" if pj == "RadBeam" else "Armor piercing" if pj == "Missile" else "Blade and claw" if pj == "InstantHit" and float(w.get("range") or 0) < 2500 else "Small arms" if "InstantHit" in pj else "Explosive"
    if fam.startswith("Melee"): v = "Melee"
    elif pj == "GravityBomb": v = "Bomb"
    elif fam.startswith(("MissileAA", "Flak")): v = "Anti-air burst"
    elif pj in ("Missile", "NukeLaunch") or fam.startswith("Missile"): v = "Missile"
    elif beam: v = "Beam"
    elif d in ("Fire", "Chemical", "Cryo") and float(w.get("range") or 0) < 7000: v = "Spray"
    elif float(w.get("minimum range") or 0) > 0 and float(w.get("range") or 0) >= 9000 and d not in ("Small arms", "Precision") or fam.startswith("Demolition") or float(w.get("range") or 0) >= 11000 and d == "Explosive": v = "Artillery"
    elif d in ("Small arms", "Precision") or "InstantHit" in pj: v = "Bullet"
    else: v = "Cannon"
    return d, v
# targets: every unit and building with three words, once
tg = collections.Counter(); every = [x for x in WORD.values() if x["complete"]]; nb = sum(x["group today"] == "building" for x in every); fifth = (len(every) - nb) / 4 / nb if a.buildings_fifth else 1.0
for x in every:
    s = state(rs.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft")
    if s: tg[(x["weight"], x["unit type"], x["class group"], tuple(z for z in s["armor"]), s["targets"], s["maxhp"])] += fifth if x["group today"] == "building" else 1.0
share = [np.zeros(5), np.zeros(5), np.zeros(18)]
for (we, ty, g, *_r), n in tg.items():
    share[0][WT.index(we)] += n; share[2][GR.index(g)] += n
    for t in ty.split(" + "): share[1][TY.index(t)] += n / len(ty.split(" + "))
share = [s / s.sum() for s in share]
# attackers: weapon with the class group of the units that carry it
att = collections.Counter()
for x in WORD.values():  # every armed unit and defense, ships included; tank destroyers attack on a row of their own, as in design version 07 section 3.6
    if not x["class group"] or x["class group"] == "Structure": continue
    st_ = state(rs.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft"); g = "Tank destroyer" if x["upstream class"] == "tank_destroyer" else x["class group"]
    if st_: att.update({(n, g): 1 for n, _r, _w in st_["arms"]})
if a.frozen:  # what every upgrade of its side together switches on
    for x in WORD.values():
        if not x["class group"] or x["class group"] == "Structure": continue
        st_ = state(rs.resolve(lower[x["id"].lower()]), S["grants"][x["side"]] | S["grants"]["all"], x["group today"] == "aircraft"); g = "Tank destroyer" if x["upstream class"] == "tank_destroyer" else x["class group"]
        if st_: att.update({(n, g): 1 for n, _r, _w in st_["arms"]})
    def setoff(n, seen):  # a weapon and every weapon its warheads set off
        w_ = rs.resolve_weapon(n) if n else None
        if w_ is None or n in seen: return seen
        seen.add(n)
        for c in w_.children:
            if c.key.startswith("Warhead"):
                for m_ in S["names"](c.get("Weapon")) | S["names"](c.get("Weapons")): setoff(m_, seen)
        return seen
    for x in WORD.values():  # every weapon slot in any state: rank, garrison, deploy, single upgrades
        if not x["class group"] or x["class group"] == "Structure": continue
        g = "Tank destroyer" if x["upstream class"] == "tank_destroyer" else x["class group"]
        for c in rs.resolve(lower[x["id"].lower()]).children:
            if S["base"](c.key) == "Armament" and c.get("Weapon"): att.update({(n, g): 1 for n in setoff(c.get("Weapon"), set()) if S["weapon"](n)})
acc = collections.defaultdict(lambda: [0.0, 0.0, 0.0])
for (n, g) in att:
    w = S["weapon"](n)
    for (we, ty, tgp, ar, tt, mh), k in tg.items():
        if not (w["valid"] & tt) or w["invalid"] & tt: continue
        full, now = hit(w, (), tt, mh), hit(w, ar, tt, mh)
        if full > 0 and now > 0: l = math.log(now / full); c = acc[n, g, we, ty, tgp]; c[0] += k; c[1] += k * l; c[2] += k * l * l
obs = [(*key, 100 * math.exp(c[1] / c[0]), c[0], c[2] - c[1] ** 2 / c[0]) for key, c in acc.items()]  # same words, same prediction: only the mean matters to the fit; the spread inside a cell is kept for the report
weps = sorted({(o[0], o[1]) for o in obs}); P = {w: parts(w[0]) for w in weps}; D = sorted({p[0] for p in P.values()}); V = sorted({p[1] for p in P.values()}); A = sorted({w[1] for w in weps}, key=(GR + ["Tank destroyer"]).index)
nD, nV, nA = len(D) * 5, len(V) * 5, len(A) * 18; N0 = nD + nV + nA; tot = collections.Counter()
for o in obs: tot[o[0], o[1]] += o[6]
cell = lambda d, v, c, we, ty, g: [(D.index(d) * 5 + WT.index(we), 1 / 3)] + [(nD + V.index(v) * 5 + TY.index(t), 1 / 3 / len(ty.split(" + "))) for t in ty.split(" + ")] + [(nD + nV + A.index(c) * 18 + GR.index(g), 1 / 3)]
H, b = np.zeros((N0, N0)), np.zeros(N0); by = collections.defaultdict(list)
for o in obs: by[o[0], o[1]].append(o)
def full_row(terms):
    x = np.zeros(N0)
    for c, v_ in terms: x[c] += v_
    return x
centre = {}
for (n, g), L in by.items():  # every weapon weighs the same; its own factor is solved out exactly by taking differences from its mean
    d, v = P[n, g]; X = np.array([full_row(cell(d, v, g, o[2], o[3], o[4])) for o in L]); y = np.array([math.log(o[5] / 100) for o in L]); w = np.array([o[6] for o in L]) / tot[n, g]; mx, my = w @ X, w @ y; centre[n, g] = mx, my; X -= mx; y = y - my; H += X.T @ (X * w[:, None]); b += X.T @ (w * y)
def add(terms, y, w): x = full_row(terms); H.__iadd__(w * w * np.outer(x, x)); b.__iadd__(w * w * y * x)
rows = [(i * 5, share[0]) for i in range(len(D))] + [(nD + i * 5, share[1]) for i in range(len(V))] + [(nD + nV + i * 18, share[2]) for i in range(len(A))]
for o, s in rows: add([(o + j, x) for j, x in enumerate(s) if x], 0.0, 300.0)  # the 100% rule
H += np.diag([0.12 ** 2] * (nD + nV) + [0.5 ** 2] * nA)  # the pull toward 100; four times as strong on the class layer, which is there for what weight and unit type cannot say
for j in range(18): add([(nD + nV + i * 18 + j, 1 / len(A)) for i in range(len(A))], 0.0, 40.0)  # no class group may be hard or soft for everybody: that would be a hidden reduction, which section 3.5 rules out
TARGETS = json.loads((here / "role_targets.json").read_text(encoding="utf-8"))["targets"]; known = lambda t: t["weapon"][0] in D and t["weapon"][1] in V and t["weapon"][2] in A
if not a.no_targets:
    for t in filter(known, TARGETS): add(cell(*t["weapon"], *t["unit"]), math.log(t["want"] / 100), 12.0)
lo, hi = np.full(N0, math.log(.25)), np.full(N0, math.log(4))
for i in range(len(A)): j = nD + nV + i * 18 + GR.index("Economy and support"); lo[j], hi[j] = -1e-9, 1e-9
if a.frozen:
    Z = json.loads(a.frozen.read_text(encoding="utf-8")); rowv = [[Z["damage_types"][d][k] for k in WT] if d in Z["damage_types"] else [100] * 5 for d in D] + [[Z["deliveries"][v][k] for k in TY] if v in Z["deliveries"] else [100] * 5 for v in V] + [[Z["attackers"][c][k] for k in GR] if c in Z["attackers"] else [100] * 18 for c in A]
    x0 = np.log(np.concatenate([np.array(q, float) for q in rowv]) / 100); fac = {w: my - float(mx @ x0) for w, (mx, my) in centre.items()}; new = {f"{n} | {g}": {"parts": [*P[n, g], g], "damage x": round(math.exp(fac[n, g]), 3)} for n, g in weps}; both = [k for k in new if k in Z["weapons"]]
    print(len(both), "weapons already in the file, same factor within 1%:", sum(abs(new[k]["damage x"] / Z["weapons"][k]["damage x"] - 1) < .01 for k in both), "| added:", len(new) - len(both), "| words missing in the file:", [w for w in D if w not in Z["damage_types"]] + [w for w in V if w not in Z["deliveries"]] + [w for w in A if w not in Z["attackers"]])
    Z["weapons"].update({k: v for k, v in new.items() if k not in Z["weapons"]}); a.out.write_text(json.dumps(Z, indent=1), encoding="utf-8"); sys.exit()
Lc = np.linalg.cholesky(H); r = lsq_linear(Lc.T, np.linalg.solve(Lc, b), bounds=(lo, hi), max_iter=300); fac = {w: my - float(mx @ r.x) for w, (mx, my) in centre.items()}
z = r.x; row = lambda o, k: [int(round(100 * math.exp(v))) for v in z[o:o + k]]
out = {"note": "Fitted to upstream master by fit_tables.py. A proposal; no game file has it.", "weights": WT, "types": TY, "groups": GR, "shares": {k: [round(float(x), 4) for x in s] for k, s in zip(("weight", "unit type", "class group"), share)},
       "damage_types": {d: dict(zip(WT, row(i * 5, 5))) for i, d in enumerate(D)}, "deliveries": {v: dict(zip(TY, row(nD + i * 5, 5))) for i, v in enumerate(V)}, "attackers": {c: dict(zip(GR, row(nD + nV + i * 18, 18))) for i, c in enumerate(A)},
       "weapons": {f"{n} | {g}": {"parts": [*P[n, g], g], "damage x": round(math.exp(fac[n, g]), 3)} for n, g in weps}, "targets": TARGETS}
a.out.write_text(json.dumps(out, indent=1), encoding="utf-8")
val = lambda d, v, c, we, ty, g: (out["damage_types"][d][we] * math.exp(np.mean([math.log(out["deliveries"][v][t]) for t in ty.split(" + ")])) * out["attackers"][c][g]) ** (1 / 3)
e = np.array([math.log(p / 100) - math.log(val(*P[n, g], g, we, ty, tgp) / 100) - fac[n, g] for n, g, we, ty, tgp, p, k, _s in obs]); w = np.array([o[6] / tot[o[0], o[1]] for o in obs]); inner = sum(o[7] / tot[o[0], o[1]] for o in obs); SSE = (w * e ** 2).sum() + inner; y = np.array([math.log(o[5] / 100) for o in obs]); m = np.array([fac[o[0], o[1]] for o in obs])
print(len(obs), "weapon and word cells;", len(weps), "weapons;", len(D), "damage types,", len(V), "deliveries,", len(A), "attacker classes; solver", r.message); print(f"today's spread explained: {1 - SSE / ((w * (y - np.array([centre[o[0], o[1]][1] for o in obs])) ** 2).sum() + inner):.0%}; typical difference x{math.exp(math.sqrt(SSE / w.sum())):.2f}")
sh = lambda k, words: [round(math.exp(sum(s * math.log(v[x]) for s, x in zip(share[k], words))), 1) for v in out[("damage_types", "deliveries", "attackers")[k]].values()]
for k, words in ((0, WT), (1, TY), (2, GR)): q = sh(k, words); print("averages", ("weight", "type", "class")[k], min(q), "to", max(q))
for k in ("damage_types", "deliveries", "attackers"):
    print(k, "|", *(WT if k == "damage_types" else TY if k == "deliveries" else GR), sep=" | ")
    for n, v in out[k].items(): print(f"  {n:18}", *[f"{x:4}" for x in v.values()])
for t in TARGETS:
    if known(t): print(f"  target {' / '.join(t['weapon'])} on {' '.join(t['unit'])}: {val(*t['weapon'], *t['unit']):.0f}, wanted {t['want']} ({t['source']})")
