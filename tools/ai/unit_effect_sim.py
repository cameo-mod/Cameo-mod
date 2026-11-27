# unit_effect_sim.py (Workhorse, 2026-11-26): UNIT-EFFECT-01 parameter sweep (design UNIT_EFFECT_01_DESIGN.md, successor of Sol's draft 64B221DF).
#
# A stylised single-bot match, aggregated per unit type (no per-instance state, so a full sweep takes seconds). It answers one question:
# which evidence decay q (per 25 ticks) and which gain g make the per-type multiplier M_t worth having, i.e. buy more of what works without
# chasing noise, and re-adapt when the enemy changes composition. Units: 1 step = 25 ticks.
#
# Estimator under test (the design's section 3, here in floats; the C# uses the same formula in fixed point):
#   D_t, X_t  = decayed credited damage value and decayed exposure cost of own type t; on each step both are multiplied by q, then the new evidence is added.
#   r_t       = D_t / X_t (damage value per cost of exposure), r_ref = sum D / sum X (the bot's own average this match).
#   z_t       = clamp(r_t / r_ref, ZMIN, ZMAX), w_t = X_t / (X_t + K) (confidence, K = pseudo-cost prior).
#   M_t       = clamp(1 + g * w_t * (z_t - 1), MMIN, MMAX)  -> 1 (the centre) when evidence is absent or has decayed away.
#   roll weight of t = base_t * M_t, then the build-everything floor (every type keeps FLOOR of the weight share at least).
#
# The truth: each type has an effectiveness e_t (lognormal); at SHIFT_STEP the enemy changes composition and the e_t are permuted.
# Scored per run against the same seed with M = 1 (the baseline roll):
#   gain_all   = cost-weighted mean true e of everything bought / the baseline's  (higher is better)
#   gain_shift = the same over the 8000 ticks after the shift (adaptation)
#   churn      = mean |M_t(s) - M_t(s - 10)| over types and steps (multiplier noise per 250 ticks; lower is better)
#   coverage   = share of (run, type) pairs with at least one unit bought, against the baseline's (the build-everything floor must hold)
# Score = gain_all + gain_shift - CHURN_PENALTY * churn. The recommendation is the best score whose churn is under CHURN_CAP.
#
# Usage: python -I unit_effect_sim.py [--seeds N] [--csv out.csv]. Deterministic: random.Random(seed) per run, no wall clock, no numpy.
import argparse
import math
import random
import statistics

TYPES = 8
STEPS = 1600                 # 40000 ticks
SHIFT_STEP = 800             # tick 20000
POST_STEPS = 320             # 8000 ticks after the shift
INCOME = 120.0               # credits per step (4.8 per tick): about 230 units per bot per match, as V08G (2795 units, 12 bots)
ENGAGE_P = 0.30              # chance an alive unit fights in a step
DEATH_P = 0.02               # chance an engaged unit dies in that step
DMG_K = 0.02                 # damage value per cost per engaged step, times e_t
NOISE_SIGMA = 0.8            # lognormal noise of one type's damage in a step (splash, focus fire, terrain)
FLOOR = 0.03                 # build-everything floor: each type keeps at least this weight share
ZMIN, ZMAX = 0.25, 4.0
CHURN_PENALTY = 2.0
CHURN_CAP = 0.02

Q_GRID = [0.97, 0.98, 0.99, 0.995, 0.998]                     # 0.99 = the user's prior, about 1% per 25 ticks
G_GRID = [0.5, 1.0, 2.0, 3.0]
CLAMPS = {"narrow": (0.75, 1.25), "wide": (0.5, 2.0)}         # narrow = Sol's draft proposal clamp


def half_life_ticks(q):
    return 25.0 * math.log(0.5) / math.log(q)


def make_types(rng):
    cost = [rng.choice([100, 200, 300, 500, 800, 1200, 1500, 2000]) for _ in range(TYPES)]
    eff = [math.exp(rng.gauss(0.0, 0.5)) for _ in range(TYPES)]
    perm = list(range(TYPES))
    rng.shuffle(perm)
    return cost, eff, [eff[perm[i]] for i in range(TYPES)]


def binomial(rng, n, p):
    if n <= 0:
        return 0
    if n < 30:
        return sum(1 for _ in range(n) if rng.random() < p)
    mu, sd = n * p, math.sqrt(n * p * (1 - p))
    return max(0, min(n, int(round(rng.gauss(mu, sd)))))


def run(seed, q, g, clamp, k_cost, adaptive=True):
    rng = random.Random(seed)
    cost, eff_a, eff_b = make_types(rng)
    mmin, mmax = clamp
    alive = [0] * TYPES
    d = [0.0] * TYPES
    x = [0.0] * TYPES
    m = [1.0] * TYPES
    hist = []
    bank = 0.0
    pending = None
    bought_cost = [0.0] * TYPES
    bought_n = [0] * TYPES
    value_all = value_post = cost_all = cost_post = 0.0
    for step in range(STEPS):
        eff = eff_a if step < SHIFT_STEP else eff_b

        # combat: evidence of this step (event-driven in the C#; the per-step product q^1 equals the lazy q^(delta/25) read)
        for t in range(TYPES):
            d[t] *= q
            x[t] *= q
            fighting = binomial(rng, alive[t], ENGAGE_P)
            if fighting == 0:
                continue
            exposure = fighting * cost[t]
            dealt = exposure * DMG_K * eff[t] * math.exp(rng.gauss(-NOISE_SIGMA * NOISE_SIGMA / 2, NOISE_SIGMA))
            d[t] += dealt
            x[t] += exposure
            alive[t] -= binomial(rng, fighting, DEATH_P)

        # the multiplier, read at the roll
        if adaptive:
            sd, sx = sum(d), sum(x)
            r_ref = sd / sx if sx > 0 else 0.0
            for t in range(TYPES):
                if x[t] <= 0 or r_ref <= 0:
                    m[t] = 1.0
                    continue
                z = min(ZMAX, max(ZMIN, (d[t] / x[t]) / r_ref))
                w = x[t] / (x[t] + k_cost)
                m[t] = min(mmax, max(mmin, 1.0 + g * w * (z - 1.0)))
        hist.append(list(m))

        # production: one roll per affordable item, weights = base x M, then the floor
        bank += INCOME
        while True:
            if pending is None:
                raw = [mm for mm in m]
                total = sum(raw)
                share = [max(FLOOR, r / total) for r in raw]
                pending = rng.choices(range(TYPES), weights=share)[0]
            if bank < cost[pending]:
                break
            bank -= cost[pending]
            alive[pending] += 1
            bought_cost[pending] += cost[pending]
            bought_n[pending] += 1
            value_all += cost[pending] * eff[pending]
            cost_all += cost[pending]
            if SHIFT_STEP <= step < SHIFT_STEP + POST_STEPS:
                value_post += cost[pending] * eff[pending]
                cost_post += cost[pending]
            pending = None

    churn = statistics.fmean(abs(hist[s][t] - hist[s - 10][t]) for s in range(10, STEPS) for t in range(TYPES))
    return {
        "eff_all": value_all / cost_all if cost_all else 0.0,
        "eff_post": value_post / cost_post if cost_post else 0.0,
        "churn": churn,
        "coverage": sum(1 for n in bought_n if n > 0) / TYPES,
    }


def sweep(seeds, k_cost):
    rows = []
    base = [run(s, 0.99, 0.0, (1.0, 1.0), k_cost, adaptive=False) for s in range(seeds)]
    base_cov = statistics.fmean(b["coverage"] for b in base)
    for clamp_name, clamp in CLAMPS.items():
        for q in Q_GRID:
            for g in G_GRID:
                res = [run(s, q, g, clamp, k_cost) for s in range(seeds)]
                gain_all = statistics.fmean(r["eff_all"] / b["eff_all"] for r, b in zip(res, base))
                gain_post = statistics.fmean(r["eff_post"] / b["eff_post"] for r, b in zip(res, base) if b["eff_post"] > 0)
                churn = statistics.fmean(r["churn"] for r in res)
                coverage = statistics.fmean(r["coverage"] for r in res) / base_cov
                score = gain_all + gain_post - CHURN_PENALTY * churn
                rows.append((clamp_name, q, half_life_ticks(q), g, gain_all, gain_post, churn, coverage, score))
    return rows


def main():
    global NOISE_SIGMA
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", type=int, default=200)
    ap.add_argument("--k", type=float, default=4000.0, help="pseudo-cost prior K in credits of exposure")
    ap.add_argument("--csv")
    ap.add_argument("--noise", type=float, default=NOISE_SIGMA, help="lognormal sigma of one type's damage per step (sensitivity)")
    a = ap.parse_args()
    NOISE_SIGMA = a.noise
    rows = sweep(a.seeds, a.k)
    head = "clamp,q,half_life_ticks,gain,gain_all,gain_post_shift,churn_per_250t,coverage_vs_base,score"
    lines = [head] + [f"{c},{q},{h:.0f},{g},{ga:.4f},{gp:.4f},{ch:.4f},{ms:.4f},{sc:.4f}" for c, q, h, g, ga, gp, ch, ms, sc in rows]
    if a.csv:
        with open(a.csv, "w", encoding="utf-8", newline="\n") as f:
            f.write("\n".join(lines) + "\n")
    print("\n".join(lines))
    ok = [r for r in rows if r[6] <= CHURN_CAP]
    best = max(ok or rows, key=lambda r: r[8])
    print(f"RECOMMEND clamp={best[0]} q={best[1]} (half-life {best[2]:.0f} ticks) gain={best[3]} K={a.k:.0f}: "
          f"gain_all {best[4]:.4f}, gain_post_shift {best[5]:.4f}, churn {best[6]:.4f}, coverage_vs_base {best[7]:.4f} "
          f"(seeds {a.seeds}, noise {NOISE_SIGMA}, churn cap {CHURN_CAP}{'' if ok else ', NO row under the cap'})")


if __name__ == "__main__":
    main()
