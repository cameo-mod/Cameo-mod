#!/usr/bin/env python3
"""Equal-money fights on today's numbers with range, closing speed, splash, overkill and crushing. Prints the plain square law first, so the effect of each part shows. No randomness.
Both sides spend BUDGET on one unit type and start at the longer range. The shorter-ranged side closes at its speed on clear ground (LIMIT seconds at most). From then on both fire until one is gone.
  overkill   a shot cannot do more than the target has left: shots to kill are whole numbers
  splash     each shot also hits min(enemies left - 1, density x damage-weighted area) more; density: DENS units per cell for infantry, vehicles
  crushing   a unit whose movement type crushes the other, faster than it, runs over one per second per DENS once it is in contact, times the share that does not get out of the way (1 - WarnProbability)
  misses     only the share of shots that upstream's hit model says land on a moving target
Left out: crowding, status effects, healing, stealth, abilities, terrain, player skill. No match was played.
Usage: py fight_sim.py --root TREE --inventory DIR    writes duel_groups.csv, duel_sides.csv, duel_units.csv, duel_parts.csv"""
import argparse, collections, csv, json, math, pathlib, runpy, statistics as st, sys
import numpy as np
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True, type=pathlib.Path); ap.add_argument("--inventory", required=True, type=pathlib.Path); ap.add_argument("--density", type=float, default=1.0, help="units bunch this many times tighter; anything but 1 prints only and writes nothing")
ap.add_argument("--tables", type=pathlib.Path, help="three-layer tables from fit_tables.py: fight with these percentages and damage factors; prints only"); ap.add_argument("--armor", type=float, default=0, help="fixed part of the armor number per point (10 in design version 07); 0 leaves the armor number out"); ap.add_argument("--numbers", type=pathlib.Path, help="new_numbers.csv from apply_formula.py: fight with those prices, health and damage"); ap.add_argument("--save", type=pathlib.Path, help="save the grids for the price tools and stop"); ap.add_argument("--matrices-only", action="store_true", help="stop before the fights; for the price tools"); a = ap.parse_args()
sys.argv = ["side_strength.py", "--root", str(a.root), "--inventory", str(a.inventory)]
S = runpy.run_path(str(pathlib.Path(__file__).resolve().parent / "side_strength.py"), run_name="side_strength"); hit, rs, base, num = S["hit"], S["rs"], S["base"], S["num"]
import effective_damage as ed  # noqa: E402
LAND = {}
def lands(n, size=426):
    """Share of a shot that lands on a moving target of this hit radius, from upstream's own model: scatter, travel time and falloff (effective_damage.py section 2.2)."""
    if (n, size) not in LAND:
        ed.TARGET_FOOTPRINT_RADIUS = size
        w_ = rs.resolve_weapon(n); keep = ed.weapon_reliability_ctx, ed.homing_missile_terminal_enabled
        try:  # a guided missile: upstream takes its worst possible miss for every shot, which makes a bigger target harder to hit. Here the miss follows upstream's own scatter curve and never exceeds that worst miss.
            worst = ed.homing_missile_terminal_bound(w_)
            if worst is not None: inst, sg = keep[0](w_); ed.weapon_reliability_ctx = lambda _w: (inst, min(sg, worst / math.sqrt(2))); ed.homing_missile_terminal_enabled = lambda: False
        except Exception: pass
        try: r = ed.effective_damage(w_, target_footprint=True); LAND[n, size] = min(1.0, max(0.02, r[3])) if r and r[1] else 1.0
        except Exception: LAND[n, size] = 1.0
        finally: ed.weapon_reliability_ctx, ed.homing_missile_terminal_enabled = keep
    return LAND[n, size]


def size_of(r):
    """Hit radius of a unit from its HitShape; a shape without a radius has the engine's 426. Most infantry have 128."""
    v = []
    for c in r.children:
        if base(c.key) == "HitShape": t = c.child("Type"); q = num(t.get("Radius")) if t is not None else None; v.append(int(q) if q else 512 if t is not None and t.value == "Rectangle" else 426)
    return max(v, default=426)


BUDGET, LIMIT, DENS = 10000.0, 20.0, {"infantry": 2.0 * a.density, "vehicles": 0.5 * a.density}
rd = lambda n, k="id": {r[k]: r for r in csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig"))}
P, W, WP = rd("unit_profile"), rd("three_words"), rd("weapon_profile", "weapon"); area = {}


def splash(n):
    """Damage-weighted area of a weapon in cells: its biggest damage warhead, minus the share the main target takes."""
    if n not in area:
        best = (0, 0.0)
        for c in rs.resolve_weapon(n).children:
            d = num(c.get("Damage")) or 0
            if base(c.key) == "Warhead" and str(c.value) in ("AreaDamage", "SpreadDamage", "GeneralsAreaDamage") and d > best[0]:
                try: best = (d, ed.footprint_cells2(*ed.falloff_and_radii(c)[:2]))
                except Exception: best = (d, 0.0)
        area[n] = best[1]
    return area[n]


NEW = json.loads(a.tables.read_text(encoding="utf-8")) if a.tables else None; POINTS = {"Scout": 10, "Light": 20, "Medium": 30, "Heavy": 40, "Superheavy": 50}
def layered(n, atk, words, d, fp):
    """Damage of one hit under the three layers and the armor number; d is the written damage without any table."""
    x = NEW["weapons"].get(f"{n} | {atk}")
    if not x or d < 100: return 0.0  # under 100 written damage is a marker (EMP, launchers, drones), not a hit
    (dt, dv, ac), (we, ty, g) = x["parts"], words; tt = [NEW["deliveries"][dv][t] for t in ty.split(" + ")]; v = (NEW["damage_types"][dt][we] * math.prod(tt) ** (1 / len(tt)) * NEW["attackers"][ac][g]) ** (1 / 3)
    d = d * x["damage x"] * v / 100 * fp; p = POINTS[we]
    return d if not a.armor else d * 100 / (100 + p) if dt in ("Fire", "Chemical") else max(.1 * d, d * 100 / (100 + p) - a.armor * p)  # fire and poison take only the percentage; the 10% floor is the maintainer's suggestion in 3.4
if a.density != 1 or NEW: S["write"] = lambda *_x: None
NUM = {r["id"]: r for r in csv.DictReader(open(a.numbers, encoding="utf-8-sig")) if r["applied"]} if a.numbers else {}
U, seen = [], set()
for u, s, _x in S["rows"]:
    p, w = P[u["id"]], W[u["id"]]; key = (u["name"], u["costed for"], u["cost"], s["hp"], tuple(n for n, *_ in s["arms"]))
    if u["group"] not in DENS or w["unit type"] == "Aircraft" or not s["arms"] or key in seen: continue  # flyers that hatch or roll out of a ground queue are not ground units
    if NEW and not w["complete"]: continue
    if u["id"] in NUM: z = NUM[u["id"]]; h = float(z["new health"]) / float(z["health"]); s = {**s, "hp": s["hp"] * h, "maxhp": s["maxhp"] * h, "shield": s["shield"] * h, "fp": s["fp"] * float(z["damage factor"]), "arms": [(n, q * float(z["damage factor"]), w_) for n, q, w_ in s["arms"]]}; u = {**u, "cost": z["new price"]}
    u = {**u, "_sp": s["sp"]}; seen.add(key); r = rs.resolve(S["lower"][u["id"].lower()]); cr = next((c for c in r.children if base(c.key) == "Crushable"), None); f = lambda k: float(p[k] or 0)
    U.append(dict(size=size_of(r), words=(w["weight"], w["unit type"], w["class group"]) if NEW else (), atk="Tank destroyer" if w["upstream class"] == "tank_destroyer" else w["class group"], id=u["id"], side=u["costed for"], g=w["class group"] or "No class yet", c=float(u["cost"]), s=s, v=u["_sp"] * f("speed") * (f("speed clear ground %") or 100) / 100 * 25 / 1024, dens=DENS[u["group"]], crush={x.strip() for x in p["crushes"].split(",")}, soft=cr and (cr.get("CrushClasses") or "infantry"), stay=1 - float((cr.get("WarnProbability") if cr else 100) or 75) / 100))
N = len(U); types = {}
for u in U: u["k"] = types.setdefault((u["s"]["armor"], u["s"]["shield_armor"], u["s"]["targets"], u["s"]["maxhp"], u["s"]["hp"], u["s"]["shield"], u["words"], u["size"]), len(types))
T = list(types); rate = np.zeros((3, N, len(T))); reach = np.zeros((N, len(T))); wide = np.zeros((N, len(T))); share_ = np.ones((N, len(T)))
for i, u in enumerate(U):
    for j, (ar, sa, tt, mh, hp, sh, words, size) in enumerate(T):
        plain = whole = ar_ = fired = 0.0; far = 0.0
        for n, r, w in u["s"]["arms"]:
            fp = u["s"]["fp"]; shots = r / fp if fp else 0; shots *= lands(n, size); bare = hit(w, (), tt, mh) if NEW else 0; plates = tuple(x for x in ar if x in S["PLATING"]); d = layered(n, u["atk"], words, bare, fp * (hit(w, plates, tt, mh) / bare if plates and bare else 1)) if NEW else hit(w, ar, tt, mh) * fp
            if d <= 0: continue
            ds = hit(w, sa, tt, mh) * fp * (NEW["weapons"].get(f"{n} | {u['atk']}", {}).get("damage x", 1) if NEW else 1) if sh else 1
            if sh and ds <= 0: continue
            need = hp / d + (sh / ds if sh else 0); k = shots / need; k2 = shots / (math.ceil(hp / d - 1e-9) + (math.ceil(sh / ds - 1e-9) if sh else 0)); plain += k; whole += k2; shots_ = k2 / max(lands(n, size), .02); ar_ += shots_ * splash(n); fired += shots_  # LA: share of shots that land on the aimed unit; the others in the blast are hit by every shot
            far = max(far, float(WP[n]["range"] or 0) / 1024 * u["s"]["rg"])
        rate[0, i, j], rate[1, i, j], reach[i, j], wide[i, j] = plain, whole, far, ar_ / fired if fired else 0; share_[i, j] = whole / fired if fired else 1
k = np.array([u["k"] for u in U]); cost = np.array([u["c"] for u in U]); v = np.maximum(np.array([u["v"] for u in U]), .05); dens = np.array([u["dens"] for u in U])
K0, K1, R, A, LA = rate[0][:, k], rate[1][:, k], reach[:, k], wide[:, k], share_[:, k]
CR = np.array([[(x["v"] / max(1, 1 / y["dens"]) * y["stay"]) if y["soft"] in x["crush"] and x["v"] > y["v"] else 0.0 for y in U] for x in U])


def fight(over, spl, crush):
    """Share of the row unit's money left, minus the column unit's."""
    K = K1 if over else K0; n0 = BUDGET / cost; x = np.repeat(n0[:, None], N, 1); y = x.T.copy(); gap = R - R.T; can = (K > 0) & (K.T > 0)
    free = np.where(can, np.minimum(LIMIT, np.abs(gap) / np.where(gap > 0, v[None, :], v[:, None])), 0.0); D = dens[None, :]; DT = dens[:, None]; t = np.zeros((N, N)); meet = np.minimum(R, R.T) / v[:, None]
    import front; short = R.max(1) < 2; SX, SY = short[:, None] & (R > 0), short[None, :] & (R.T > 0)  # front-rank limit of short-reach units: front.py
    for _ in range(220):
        xs = np.where(SX, np.minimum(x, front.room(y, D, DT, R)), x); ys = np.where(SY, np.minimum(y, front.room(x, DT, D, R.T)), y)
        early = t < free; fx, fy = ~(early & (gap < 0)), ~(early & (gap > 0))
        sx = 1 + (np.minimum(np.maximum(y - 1, 0), D * A) / LA if spl else 0); sy = 1 + (np.minimum(np.maximum(x - 1, 0), DT * A.T) / LA.T if spl else 0)
        ky = xs * K * sx * fx; kx = ys * K.T * sy * fy
        if crush: ky = ky + x * CR * (t > free + meet); kx = kx + y * CR.T * (t > free + meet.T)
        dt = 0.06 * np.minimum(y / np.maximum(ky, 1e-12), x / np.maximum(kx, 1e-12)); dt = np.minimum(dt, np.where(early, np.maximum(free - t, 1e-3), 30.0)); dt = np.where((x > .02 * n0[:, None]) & (y > .02 * n0[None, :]), dt, 0.0)
        y = np.maximum(y - ky * dt, 0); x = np.maximum(x - kx * dt, 0); t += dt
    a_, b_ = x / n0[:, None], y / n0[None, :]
    return np.where(a_ > b_, np.where(b_ <= .05, a_, 0), np.where(a_ <= .05, -b_, 0))


side = np.array([u["side"] for u in U]); grp = np.array([u["g"] for u in U]); other = side[:, None] != side[None, :]
if a.save:
    import pickle
    pickle.dump(dict(U=[{k: z for k, z in u.items() if k != "s"} | {"s": {k: u["s"][k] for k in ("hp", "shield", "fp")}} for u in U], K1=K1, R=R, A=A, LA=LA, CR=CR, v=v, grp=grp, side=side, cost=cost, land=np.array([max(lands(n) for n, *_ in u["s"]["arms"]) for u in U]), shot=np.array([max(float(WP[n]["damage a shot"] or 0) * u["s"]["fp"] if n in WP else 0 for n, *_ in u["s"]["arms"]) for u in U])), open(a.save, "wb"))
    print("saved", N, "units"); sys.exit()
if not a.matrices_only:
    G = [g for g, _n in collections.Counter(grp).most_common() if g != "No class yet"]; sides = sorted(set(side)); parts = {}
    for name, f in (("range only", (0, 0, 0)), ("and overkill", (1, 0, 0)), ("and splash", (1, 1, 0)), ("and crushing", (1, 1, 1))): parts[name] = fight(*f)
    med = lambda F, g, h: float(np.median(F[(grp[:, None] == g) & (grp[None, :] == h) & other])); F = parts["and crushing"]
    wins = lambda F, m: 100 * float((F[m] > 0).mean() + .5 * (F[m] == 0).mean())
    S["write"]("duel_groups.csv", [{"group": g, "units": int((grp == g).sum()), **{f"against {h}": round(med(F, g, h), 2) for h in G}, "wins %": round(wins(F, (grp[:, None] == g) & other))} for g in G])
    S["write"]("duel_parts.csv", [{"group": g, "against": h, **{n: round(med(X, g, h), 2) for n, X in parts.items()}} for g in G for h in G if g != h])
    sw = {n: {s: st.mean(wins(X, (side[:, None] == s) & (side[None, :] == t)) for t in sides if t != s) for s in sides} for n, X in parts.items()}
    S["write"]("duel_sides.csv", sorted(({"side": s, "units": int((side == s).sum()), "wins %": round(sw["and crushing"][s], 1), "wins % with range only": round(sw["range only"][s], 1), **{f"against {t}": round(wins(F, (side[:, None] == s) & (side[None, :] == t))) if s != t else "" for t in sides}} for s in sides), key=lambda r: -r["wins %"]))
    S["write"]("duel_units.csv", sorted(({"id": u["id"], "side": u["side"], "group": u["g"], "cost": u["c"], "wins %": round(wins(F[i], other[i]), 1), "wins % with range only": round(wins(parts["range only"][i], other[i]), 1), "typical share left": round(float(np.median(F[i][other[i]])), 2)} for i, u in enumerate(U)), key=lambda r: -r["wins %"]))
    print(N, "units,", int(other.sum() // 2), "fights; undecided", f"{100 * float((F[other] == 0).mean()):.1f}%"); print("group | " + " | ".join(G))
    for g in G: print(g, "|", " | ".join(f"{med(F, g, h):+.2f}" for h in G))
    for n, X in parts.items(): print(n, "| line infantry v tank", f"{med(X, 'Line infantry', 'Tank'):+.2f}", "v artillery", f"{med(X, 'Line infantry', 'Artillery'):+.2f}", "| melee v line", f"{med(X, 'Melee', 'Line infantry'):+.2f}", "| tank v rocket", f"{med(X, 'Tank', 'Rocket infantry'):+.2f}", "| wins: line", round(wins(X, (grp[:, None] == "Line infantry") & other)), "tank", round(wins(X, (grp[:, None] == "Tank") & other)))
    print("sides:", ", ".join(f"{s} {x:.0f} ({sw['range only'][s]:.0f})" for s, x in sorted(sw["and crushing"].items(), key=lambda z: -z[1])))
