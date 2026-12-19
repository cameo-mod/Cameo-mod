"""LEARN_COUNCIL step 4 with addendum 03: the response-model slope estimator (tools/ai/learn_council_resp.py) and the fitter's sink hook.

Spec: fleet pending/LEARN_COUNCIL_01_DESIGN_02.md section 3; ADDENDUM_01 (Z, evidence rule, P5-a, P5-d, P5-e) and Fable's review of it (E1,
E2, E3); ADDENDUM_02 (P5-f, P5-g) and Fable's PASS on it (C1, C2, C3); ADDENDUM_03 section 7 (P5-a, E3, P5-b, P5-c, S, G, N, exactness,
C1-C3, K1-K4) and Fable's review of it (A1-A6). Every fixture runs the REAL fit_learn_all.apply_game (through apply_game_council, which calls
it exactly once per game and knob). Noise comes from an integer LCG (no `random`, no float); 20 fixed seeds unless stated.

E2 noise: a shared game part plus a seat part. Allies share +0.8 of the variance, the two teams are opposed (-0.8); the two seats of a 1v1
are opposed. The estimator is evaluated only at checkpoints. Run: python -I tools/tests/test_learn_council_resp.py

Fixture choices the spec leaves open (stated for the review):
- P5-a noise sd 0.5 (T-R2's pure-noise level); P5-b, P5-c and S sd 0.2 (P5-b's value). P5-a (ii) keeps its 2-5 point groups: under
  addendum 03 a group gives a finished admitted point only from its 7th point (2 earlier + the point + H = 4 later), so (ii) is mostly
  "no rows" (Fable N2); its drift check runs only when at least 2 seeds have a kappa_hat.
- P5-b and P5-c run WITHOUT the step-4 group cut. With the cuts (2-5 rows for P5-b, 5 for P5-c) no group reaches 7 points, so P5-b would
  pass vacuously and P5-c would fail "admitted count > 0" by construction. The cut P5-c fixture still runs and is reported (c_cut).
- P5-b: 1x = 2000 games, 4x = 8000 games (the same run continued); checkpoints every 100 games to 2000, then every 500, each with the
  jackknife so "measured" is known there. 16x = 32000 games on seeds 1-5, only with LEARN_COUNCIL_P5B_16X=1 (its result goes in the commit
  message). "Never above 5" binds measured kappa_hat and its kappa_used only (Fable d854c47f section 4).
- P5-c is judged at game 300. "Admitted" is reported twice (points admitted on arrival; admitted points finished into the sums); the
  assert (> 0 in every seed) is on the finished ones, the count the estimator uses, so a pass by admitting nothing shows.
- S: P5-b with the shared game part AR(1), rho 1/2, same stationary variance (innovation sd = sd_shared x sqrt(3/4)); checkpoints at
  500, 1000, 1500 and 2000 games with the jackknife.
- S2 (Fable H1, c682d079): S with the AR(1) shock on every seat with the SAME sign (a group's own noise carries over); same pass rule.
- Budgets H2 (c682d079): bin denominators per cell <= 64 on P5-b; a mixed lobby (1v1 .. 6v6 per game) is reported only.
- N: mean V_J(kappa) >= 0.8 x the across-seed variance of kappa_hat, over the seeds where both exist (at least 10 required), on P5-a (iii),
  on a 1v1 null fixture (two opposed seats, no cut, sd 0.5, 2000 games) and on P5-b at 1x (A4).
- E3: drift +0.2 and -0.2 per 1000 games on P5-a (iii), each with and without the trend column (A3). The variant named by
  lcr.TREND_DEFAULT is asserted; the other is reported. A failure the other variant would pass says so (A3: TREND_DEFAULT flips by it).
- Exactness: exactly linear points fed through add_point recover kappa_hat == 2500 exactly (also with map columns and the trend column).
  The noise-free DRIVER run is reported only: sigma is rounded to permille and the stored value to an integer, so its rows near rest are
  rounding-dominated and cannot give an exact rational 2500.
- K4: the work of one game is CouncilState.ops, asserted <= 64 per seat, with the side-file bytes; the wall clock is reported only.
- Small driver tests that need finished points use "duel3" (1v1 over 3 factions and 2 styles: 18 groups).

MEASURE_HOLD stays True: the statistics fixtures evaluate with hold=False; InterimHold pins the default. Numbers from unslotted runs are not
evidence (Leader 12-19); the fixture numbers that decide addendum 03 come only from the Leader's slot-word runs.
"""
import copy
import hashlib
import math
import os
import re
import sys
import time
import unittest
from fractions import Fraction

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import fit_learn_all as fla  # noqa: E402
import learn_council_kit as kit  # noqa: E402
import learn_council_resp as lcr  # noqa: E402

KNOB = "wave_role.frontline"
SEEDS = tuple(range(1, 21))
MASK = (1 << 64) - 1
FACTIONS = ("f0", "f1", "f2", "f3", "f4", "f5")
STYLES = ("boom", "rush", "turtle")
LINEUPS = (("f0", "f0", "f1", "f1", "f2", "f2"), ("f3", "f3", "f4", "f4", "f5", "f5"), ("f0", "f1", "f2", "f3", "f4", "f5"),
           ("f1", "f1", "f1", "f4", "f4", "f4"))
MAPS = ((("open", 700), ("lanes", 3)), (("open", 300), ("lanes", 3)), (("open", 500), ("lanes", 5)), (("open", 900), ("lanes", 4)))
CONTRACT = (("open", 500, 200), ("lanes", 4, 1))
KAPPA_TRUE = 2500
B_1X, B_4X, B_16X = 2000, 8000, 32000
P5B_16X_ENV = "LEARN_COUNCIL_P5B_16X"
OPS_PER_SEAT = 64
DEN_BINS_PER_CELL = 64  # Fable H2 (c682d079): bin denominators per cell on P5-b
ZUNIT = 10 ** 20
REPORT = []


def report(line):
    REPORT.append(line)


# ---------------------------------------------------------------- the fixture simulator

class Lcg:
    """64-bit LCG (Knuth MMIX constants); outputs the top 31 bits."""

    def __init__(self, seed):
        self.s = (seed * 0x9E3779B97F4A7C15 + 0x632BE59BD9B4E019) & MASK
        for _ in range(4):
            self.next()

    def next(self):
        self.s = (6364136223846793005 * self.s + 1442695040888963407) & MASK
        return self.s >> 33

    def below(self, n):
        return self.next() % n

    def normal(self, sd):
        """An integer draw with standard deviation sd (Irwin-Hall sum of 12 uniforms)."""
        t = 0
        for _ in range(12):
            t += self.next() >> 11
        return kit.round_half_away((t - 6 * (1 << 20)) * sd, 1 << 20)


def _merge(lineup):
    out = {}
    for f in lineup:
        out[f] = out.get(f, 0) + 1
    return sorted(out.items())


def game_contexts(kind, rng):
    """[(own, enemies, main target, observed style, team sign)] for one game of a fixture kind."""
    if kind == "mirror":  # one context: every seat is in one group
        return [("f0", [("f0", 1)], "f0", "boom", 1), ("f0", [("f0", 1)], "f0", "boom", -1)]
    if kind == "duel":  # 1v1, the two seats opposed
        fa, fb = FACTIONS[rng.below(6)], FACTIONS[rng.below(6)]
        sa, sb = STYLES[rng.below(3)], STYLES[rng.below(3)]
        return [(fa, [(fb, 1)], fb, sb, 1), (fb, [(fa, 1)], fa, sa, -1)]
    if kind == "duel3":  # 1v1 over 3 factions and 2 styles: 18 groups, so short runs reach finished points
        fa, fb = FACTIONS[rng.below(3)], FACTIONS[rng.below(3)]
        sa, sb = STYLES[rng.below(2)], STYLES[rng.below(2)]
        return [(fa, [(fb, 1)], fb, sb, 1), (fb, [(fa, 1)], fa, sa, -1)]
    if kind == "mix":  # 6v6, 6 factions, team lineups, a main target per team, styles drawn per game
        la, lb = LINEUPS[rng.below(len(LINEUPS))], LINEUPS[rng.below(len(LINEUPS))]
    elif kind == "lobby":  # Fable H2 (c682d079): a mixed lobby, 1v1 / 2v2 / 3v3 / 6v6 drawn per game, so omega and W vary
        size = (1, 2, 3, 6)[rng.below(4)]
        la = [FACTIONS[rng.below(6)] for _ in range(size)]
        lb = [FACTIONS[rng.below(6)] for _ in range(size)]
    elif kind == "distinct":  # 6v6 where every ally has a different faction (Fable E2, P5-a (iv))
        la = lb = FACTIONS
    else:
        raise ValueError(kind)
    da, db = sorted(set(lb)), sorted(set(la))
    ma, mb = da[rng.below(len(da))], db[rng.below(len(db))]
    sa, sb = STYLES[rng.below(3)], STYLES[rng.below(3)]
    ea, eb = _merge(lb), _merge(la)
    return [(f, ea, ma, sb, 1) for f in la] + [(f, eb, mb, sa, -1) for f in lb]


class Fixture:
    """One synthetic DEV run of one knob. sigma = clip(kappa x (ln theta - ln v), -1, 1) + noise (+ drift), clipped again by the fitter.

    v is the value the fitter's pre-game table resolves (the runtime reads the latest snapshot), recorded as the read-proof value.
    cut = (lo, hi): a group (base context) is retired after a drawn lo..hi rows, by a generation suffix on the observed style.
    ar = (num, den): the shared game part is AR(1) with rho = num / den at the same stationary variance (test S).
    ar_same: the shared part enters every seat with the SAME sign instead of the team sign (Fable H1, test S2)."""

    def __init__(self, kind, seed, kappa_pm=0, theta=1000, start=1000, sd=500, corr=True, cut=None, drift=0, contract=(), trend=None,
                 overrides=None, personalities=None, shuffle=False, ar=None, ar_same=False):
        self.kind, self.kappa_pm, self.corr, self.cut, self.drift = kind, kappa_pm, corr, cut, drift
        self.rng = Lcg(seed)
        self.seed = seed
        self.lt = kit.ln_micro(theta)
        self.table = fla.Table()
        if start != 1000:
            axes = fla.Axes()
            axes.global_ = start
            self.table.personalities[fla.ANY] = {KNOB: axes}
        self.state = lcr.CouncilState(contract, trend=lcr.TREND_DEFAULT if trend is None else trend)
        self.sd_shared = math.isqrt(sd * sd * 8 // 10) if corr else 0
        self.sd_seat = math.isqrt(sd * sd * 2 // 10) if corr else sd
        self.ar = ar
        self.ar_same = ar_same
        self.prev_shared = None
        if ar is not None:
            num, den = ar
            self.sd_innov = math.isqrt(self.sd_shared * self.sd_shared * (den * den - num * num) // (den * den))
        self.gens = {}
        self.overrides = overrides or {}
        self.personalities = personalities
        self.shuffle = shuffle
        self.with_maps = bool(contract)
        self.t = 0
        self.held = []  # per game: the group keys of its seats (tests only)
        self.seats_log = []  # per game: the seats (tests only, small fixtures)
        self.keep_seats = False

    def _cap(self):
        lo, hi = self.cut
        return lo + self.rng.below(hi - lo + 1)

    def _label(self, base):
        if self.cut is None:
            return base[3]
        gen = self.gens.get(base)
        if gen is None:
            gen = self.gens[base] = [0, 0, self._cap()]
        return "%sg%d" % (base[3], gen[0])

    def _count(self, base):
        if self.cut is None:
            return
        gen = self.gens[base]
        gen[1] += 1
        if gen[1] >= gen[2]:
            gen[0] += 1
            gen[1] = 0
            gen[2] = self._cap()

    def _shared(self):
        if not self.sd_shared:
            return 0
        if self.ar is None:
            return self.rng.normal(self.sd_shared)
        if self.prev_shared is None:
            shared = self.rng.normal(self.sd_shared)
        else:
            shared = kit.round_half_away(self.prev_shared * self.ar[0], self.ar[1]) + self.rng.normal(self.sd_innov)
        self.prev_shared = shared
        return shared

    def step(self, trace=None):
        t = self.t
        ctx = game_contexts(self.kind, self.rng)
        shared = self._shared()
        bases = [(o, tuple(e), m, s) for (o, e, m, s, _team) in ctx]
        labels = [self._label(b) for b in bases]
        features = None
        if self.with_maps:
            features = [{"name": n, "value": v, "present": True} for (n, v) in MAPS[self.rng.below(len(MAPS))]]
        seats = []
        values = {}
        for i, (own, enemies, main, _style, team) in enumerate(ctx):
            pers = self.personalities[i % len(self.personalities)] if self.personalities else None
            probe = fla.Seat(pers, own, enemies, main, labels[i], 0.0)
            key = (pers, own, bases[i][1], main, labels[i])
            v = values.get(key)
            if v is None:
                v = values[key] = lcr.fitter_value(self.table, KNOB, probe)
            base = 0
            if self.kappa_pm:
                base = max(-1000, min(1000, kit.round_half_away(self.kappa_pm * (self.lt - kit.ln_micro(v)), 10 ** 6)))
            total = base + (shared if self.ar_same else team * shared) + self.rng.normal(self.sd_seat)
            if self.drift:
                total += kit.round_half_away(self.drift * t, 1000)
            total = self.overrides.get((t, i), max(-1000, min(1000, total)))
            seats.append(lcr.CouncilSeat(pers, own, enemies, main, labels[i], total / 1000, seat_id="s%d" % i, events=1, read=True, value=v,
                                         value_changed=False, clamp_hit=False, map_features=features))
        for b in bases:
            self._count(b)
        self.held.append([lcr.group_key(lcr.row_table(self.table, s.personality, KNOB), s) for s in seats])
        if self.keep_seats:
            self.seats_log.append(seats)
        order = seats[::-1] if self.shuffle and t % 2 else seats
        lcr.apply_game_council(self.state, self.table, "g%d_%d" % (self.seed, t), KNOB, order, seq=t, trace=trace)
        self.t += 1

    def run(self, until, trace=None):
        while self.t < until:
            self.step(trace)


FIXTURES = {
    "i": dict(kind="mirror", games=2500),
    "ii": dict(kind="duel", games=875, cut=(2, 5)),
    "iii": dict(kind="mix", games=2000),
    "iv": dict(kind="distinct", games=2000),
    "e3": dict(kind="mix", games=2000, drift=200, trend=False),
    "e3n": dict(kind="mix", games=2000, drift=-200, trend=False),
    "e3t": dict(kind="mix", games=2000, drift=200, trend=True),
    "e3nt": dict(kind="mix", games=2000, drift=-200, trend=True),
    "b": dict(kind="mix", games=B_4X, kappa_pm=KAPPA_TRUE, sd=200),
    "c": dict(kind="mix", games=300, kappa_pm=KAPPA_TRUE, sd=200, start=500),
    "c_cut": dict(kind="mix", games=300, kappa_pm=KAPPA_TRUE, sd=200, cut=(5, 5), start=500),
    "d": dict(kind="mirror", games=1000, kappa_pm=KAPPA_TRUE, sd=200, theta=1500),
    "s": dict(kind="mix", games=2000, kappa_pm=KAPPA_TRUE, sd=200, ar=(1, 2)),
    "s2": dict(kind="mix", games=2000, kappa_pm=KAPPA_TRUE, sd=200, ar=(1, 2), ar_same=True),
    "lobby": dict(kind="lobby", games=2000, kappa_pm=KAPPA_TRUE, sd=200),
    "n1v1": dict(kind="duel", games=2000),
}
CHECKPOINTS = {"b": tuple(range(100, B_1X + 1, 100)) + tuple(range(B_1X + 500, B_4X, 500)), "d": tuple(range(100, 1001, 100)),
               "s": (500, 1000, 1500), "s2": (500, 1000, 1500)}
JACKKNIFE_AT_CHECKPOINTS = {"b", "s", "s2"}
E3_VARIANTS = {(False, 1): "e3", (False, -1): "e3n", (True, 1): "e3t", (True, -1): "e3nt"}
_RUNS = {}


def run_fixture(name, seed):
    """One cached run: the final evaluation (with the jackknife), the evaluations at the checkpoints, and for seed 1 the fixture itself."""
    key = (name, seed)
    if key in _RUNS:
        return _RUNS[key]
    cfg = dict(FIXTURES[name])
    games = cfg.pop("games")
    fx = Fixture(seed=seed, **cfg)
    points = []
    jk = name in JACKKNIFE_AT_CHECKPOINTS
    t0 = time.perf_counter()
    for cp in CHECKPOINTS.get(name, ()):
        fx.run(cp)
        points.append((cp, lcr.evaluate(fx.state, KNOB, jackknife=jk, hold=False)))
    fx.run(games)
    sim = time.perf_counter() - t0
    final = lcr.evaluate(fx.state, KNOB, hold=False)
    out = {"final": final, "points": points, "games": games, "sim_seconds": sim, "fixture": fx if seed == SEEDS[0] else None,
           "groups": len(fx.state.knobs[KNOB].groups) if KNOB in fx.state.knobs else 0}
    _RUNS[key] = out
    return out


def at(run, games):
    """The evaluation of a cached run at a checkpoint (or the final one)."""
    if games == run["games"]:
        return run["final"]
    return next(p for cp, p in run["points"] if cp == games)


def kappa_float_text(k):
    return "None" if k is None else "%.3f" % (k / 1000)


def mean_and_se2(values):
    n = len(values)
    mean = sum(values, Fraction(0)) / n
    var = sum(((v - mean) ** 2 for v in values), Fraction(0)) / (n - 1)
    return mean, var / n, var


# ---------------------------------------------------------------- manual points and an independent raw-point estimator (C1, C3)

def feed(state, g, gk, bucket, w, x, s, z, phi=(), trace=None):
    """One manual point of one row of weight w: Sx = w x, Ss = w s, Sp = w phi (+ w x game ordinal when the state has the trend column)."""
    cols = tuple(phi) + ((gk,) if state.trend else ())
    lcr.add_point(state, KNOB, g, gk, bucket, w, w * x, w * s, tuple(w * p for p in cols), z, trace=trace)


def linear_state(noise=0, d_phi=0, trend=False, groups=8, per_group=40, seed=5, trace=None, bucket=None, zfun=None, xconst=False,
                 phifun=None):
    """Points whose signal is EXACTLY linear: x = 400 u micro-log, s = 10 x group - u + sum q (+ noise) permille, phi = 10 q, Z = u x 10^20.
    So s = -2.5 x / 1000 + 0.1 phi + level: kappa_true = 2500 permille per log. Each point is its own game (a fresh ordinal) of weight
    720720 (one row of a one-seat game), bucket = ordinal mod 32 unless bucket(gi, gk) says otherwise. All signals stay inside the band."""
    st = lcr.CouncilState(tuple(("p%d" % j, 0, 1) for j in range(d_phi)), trend=trend)
    rng = Lcg(seed)
    gk = 0
    for _t in range(per_group):
        for gi in range(groups):
            gk += 1
            g = ("any", "m%d" % gi, "", "", "")
            u = 7 * gi if xconst else rng.below(401) - 200
            q = tuple(rng.below(201) - 100 for _ in range(d_phi))
            if phifun is not None:
                q = phifun(gi, gk, q)
            e = rng.below(2 * noise + 1) - noise if noise else 0
            b = gk % lcr.BUCKETS if bucket is None else bucket(gi, gk)
            z = u * ZUNIT if zfun is None else zfun(gi, gk, b, u)
            feed(st, g, gk, b, lcr.OMEGA_LCM, 400 * u, 10 * gi - u + sum(q) + e, z, tuple(10 * v for v in q), trace)
    return st


def trace_points(trace):
    return [e for e in trace if e[0] == "point"]


def forward_rows(points):
    """Independent rebuild of addendum 03 sections 3 and 5 (A1) from the arrival trace ("point", game_id, g, bucket, ordinal, W, Sx, Ss, Sp, Z,
    admitted): per group in arrival order, the admission from the up to K points before (at least 2), and for every point with H later points
    its forward deviations as Fractions. Returns (rows, flags): rows (bucket, W, Z, x_f, s_f, phi_f) of the admitted finished points, and
    flags {(g, ordinal): admitted}."""
    by_g = {}
    for e in points:
        by_g.setdefault(e[2], []).append(e)
    rows, flags = [], {}
    for g in sorted(by_g):
        pts = by_g[g]
        for i, e in enumerate(pts):
            earlier = pts[max(0, i - lcr.K_ADMIT):i]
            adm = i >= 2 and abs(sum(u[7] for u in earlier)) <= lcr.BAND * sum(u[5] for u in earlier)
            flags[(g, e[4])] = adm
            if not adm or i + lcr.H >= len(pts):
                continue
            fwd = pts[i + 1:i + 1 + lcr.H]
            wf = sum(u[5] for u in fwd)
            xo = Fraction(e[6], e[5]) - Fraction(sum(u[6] for u in fwd), wf)
            so = Fraction(e[7], e[5]) - Fraction(sum(u[7] for u in fwd), wf)
            po = [Fraction(e[8][j], e[5]) - Fraction(sum(u[8][j] for u in fwd), wf) for j in range(len(e[8]))]
            rows.append((e[3], e[5], e[9], xo, so, po))
    return rows, flags


def _gauss(matrix, rhs):
    d = len(matrix)
    aug = [list(matrix[i]) + [c[i] for c in rhs] for i in range(d)]
    for c in range(d):
        piv = next((r for r in range(c, d) if aug[r][c] != 0), None)
        if piv is None:
            return None
        aug[c], aug[piv] = aug[piv], aug[c]
        for r in range(d):
            if r != c and aug[r][c] != 0:
                f = aug[r][c] / aug[c][c]
                aug[r] = [a - f * b for a, b in zip(aug[r], aug[c])]
    return [[aug[i][d + j] / aug[i][i] for i in range(d)] for j in range(len(rhs))]


def brute_estimate(rows, d):
    """kappa and pi (raw units) straight from the finished rows (bucket, W, Z, x_f, s_f, phi_f): Z, x_f and s_f residualised on phi_f by their
    own W-weighted normal equations (no constant: the forward transform removed the level), then the IV ratios. (kappa, pi) or a reason."""
    if not rows:
        return "no_rows"
    if d:
        a = [[Fraction(sum(r[1] * r[5][i] * r[5][j] for r in rows)) for j in range(d)] for i in range(d)]
        rhs = [[Fraction(sum(r[1] * r[5][j] * r[k] for r in rows)) for j in range(d)] for k in (2, 3, 4)]
        sol = _gauss(a, rhs)
        if sol is None:
            return "phi_singular"
        bz, bx, bs = sol
        res = [(r[1], r[2] - sum(p * q for p, q in zip(r[5], bz)), r[3] - sum(p * q for p, q in zip(r[5], bx)),
                r[4] - sum(p * q for p, q in zip(r[5], bs))) for r in rows]
    else:
        res = [(r[1], r[2], r[3], r[4]) for r in rows]
    szz = sum(w * z * z for w, z, _x, _s in res)
    szx = sum(w * z * x for w, z, x, _s in res)
    szs = sum(w * z * s for w, z, _x, s in res)
    if szx == 0 or szz == 0:
        return "undefined"
    return (Fraction(-szs) / szx, Fraction(szx) / szz)


def trace_rows(trace):
    return [(e[2], e[4], e[5], e[6], e[7], e[8], e[1], e[3]) for e in trace if e[0] == "row"]


# ---------------------------------------------------------------- unit tests

def mixed_games(n_games, seed=7):
    """Small multi-personality games for the hook and order tests (signals include None and an out-of-range producer value)."""
    rng = Lcg(seed)
    games = []
    for t in range(n_games):
        n = 2 + rng.below(7)
        seats = []
        for i in range(n):
            pers = (None, "rush", "turtle", "any")[rng.below(4)]
            own = FACTIONS[rng.below(6)]
            enemies = [(FACTIONS[rng.below(6)], 1 + rng.below(2)) for _ in range(1 + rng.below(3))]
            main = (None, enemies[0][0])[rng.below(2)]
            style = (None, "boom", "rush")[rng.below(3)]
            r = rng.below(20)
            signal = None if r == 0 else (1.5 if r == 1 else (rng.below(1801) - 900) / 1000)
            seats.append(lcr.CouncilSeat(pers, own, enemies, main, style, signal, seat_id="s%d" % i, events=1 + rng.below(3), read=True,
                                         value=1000, value_changed=False, clamp_hit=False))
        games.append(("m%d" % t, seats))
    return games


class Hook(unittest.TestCase):
    def test_sink_none_and_sink_dict_give_byte_identical_snapshots(self):
        plain, sinked, council = fla.Table(), fla.Table(), fla.Table()
        state = lcr.CouncilState()
        for knob in (KNOB, "army.engage_line_permille"):
            for gid, seats in mixed_games(80):
                fla.apply_game(plain, gid, knob, seats)
                sink = {}
                fla.apply_game(sinked, gid, knob, seats, sink=sink)
                lcr.apply_game_council(state, council, gid, knob, seats)
        text = fla.write_text(plain)
        self.assertEqual(fla.write_text(sinked), text)
        self.assertEqual(fla.write_text(council), text)
        self.assertGreater(state.knob(KNOB).points, 0)

    def test_the_sink_holds_the_quantised_sums_the_step_used(self):
        for gid, seats in mixed_games(30, seed=11):
            table = fla.Table()
            sink = {}
            fla.apply_game(table, gid, KNOB, seats, sink=sink)
            valid = [s for s in seats if fla._finite(s.signal)]
            if not valid:
                self.assertEqual(sink, {})
                continue
            targets = sorted({s.personality for s in valid if s.personality and s.personality != fla.ANY}) + [fla.ANY]
            self.assertEqual(sorted(sink), sorted(targets))
            for target in targets:
                group = valid if target == fla.ANY else [s for s in valid if s.personality == target]
                expect = {("G",): (sum(fla._q(fla.seat_signal(s.signal)) for s in group), len(group))}

                def add(k, c):
                    q, n = expect.get(k, (0, 0))
                    expect[k] = (q + fla._q(c), n + 1)
                for s in group:
                    sig = fla.seat_signal(s.signal)
                    if s.own_faction is not None:
                        add(("own", s.own_faction), sig)
                    en = [e for e in s.enemies if e[1] > 0]
                    total = sum(e[1] for e in en)
                    share = {}
                    for f, w in en:
                        share[f] = share.get(f, 0.0) + float(w) / total
                    for f in share:
                        add(("enemy", f), sig * share[f])
                    if s.main_target_style is not None:
                        add(("style", s.main_target_style), sig)
                self.assertEqual(sink[target], expect)


class Records(unittest.TestCase):
    def records(self):
        return [{"game_id": "r1", "seq": 5, "seat": "0", "personality": "rush", "own_faction": "f0", "main_target": "f1", "main_target_style": None,
                 "enemies": [{"faction": "f1", "weight": 1}], "map_features": [{"value": 700, "present": True}, {"value": 3, "present": False}],
                 "knobs": [{"knob": KNOB, "signal": 0.25, "events": {"up": 2, "down": 1}}, {"knob": "k2", "signal": -0.5, "events": 4}]},
                {"game_id": "r1", "seq": 5, "seat": "1", "personality": None, "own_faction": "f1", "main_target": "f0", "main_target_style": "boom",
                 "enemies": [{"faction": "f0", "weight": 1}], "knobs": [{"knob": KNOB, "signal": -0.25}]}]

    def test_join_on_game_id_and_seat(self):
        read_rows = [{"schema": "cameo-learn-read", "kind": "seat", "phase": "end", "game_id": "r1", "seat": "0"},
                     {"schema": "cameo-learn-read", "kind": "knob", "phase": "end", "game_id": "r1", "seat": "0", "key": KNOB, "read": True,
                      "value": 1040, "value_changed": False, "clamp_hit": False},
                     {"schema": "cameo-learn-read", "kind": "knob", "phase": "load", "game_id": "r1", "seat": "1", "key": KNOB, "read": True,
                      "value": 990, "value_changed": False, "clamp_hit": False}]
        joined = lcr.join_records(self.records(), read_rows)
        a, b = joined[KNOB]
        self.assertEqual((a.seat_id, a.events, a.read, a.value, a.value_changed, a.clamp_hit), ("0", 3, True, 1040, False, False))
        self.assertEqual((b.events, b.read, b.value), (None, None, None), "a load-phase row is no proof; no events = A-only")
        k2 = joined["k2"][0]
        self.assertEqual((k2.events, k2.read, k2.value), (4, False, None), "proof present, knob row absent = not read")
        contract = lcr.CouncilState(CONTRACT).contract
        self.assertEqual(lcr.phi_of(a.map_features, contract), (1000, 0))
        self.assertIsNone(lcr.phi_of(None, contract))
        self.assertEqual(lcr.phi_of(None, ()), ())
        self.assertIsNone(lcr.phi_of([{"name": "lanes", "value": 1, "present": True}], contract), "a name out of contract order")

    def real_records(self, gid, seq, signals, events, fc_sha="ab12", fc_version=3):
        """The LearnAllExposure.cs shape: per knob {knob, signal number|null, events {up, down}}; per seat 57 map features in contract order
        (a missing field = value -1, present false) and feature_contract {version, sha256}."""
        features = [{"value": -1, "present": False} for _ in range(57)]
        features[3] = {"value": 700, "present": True}
        features[40] = {"value": 5, "present": True}
        recs = []
        for i, (sig, ev) in enumerate(zip(signals, events)):
            knob = {"knob": KNOB, "signal": sig}
            if ev is not None:
                knob["events"] = {"up": ev[0], "down": ev[1]}
            recs.append({"game_id": gid, "seq": seq, "seat": str(i), "personality": None, "own_faction": FACTIONS[i % 6], "main_target": "f%d" % ((i + 1) % 6),
                         "main_target_style": None, "enemies": [{"faction": "f%d" % ((i + 1) % 6), "weight": 1}], "knobs": [knob],
                         "map_features": features, "feature_contract": {"version": fc_version, "sha256": fc_sha}})
        return recs

    def read_rows(self, table, recs):
        rows = []
        for r in recs:
            seat = fla.Seat(None, r["own_faction"], [(r["main_target"], 1)], r["main_target"], None, 0)
            rows.append({"kind": "seat", "phase": "end", "game_id": r["game_id"], "seat": r["seat"]})
            rows.append({"kind": "knob", "phase": "end", "game_id": r["game_id"], "seat": r["seat"], "key": KNOB, "read": True,
                         "value": lcr.fitter_value(table, KNOB, seat), "value_changed": False, "clamp_hit": False})
        return rows

    def test_a_null_signal_never_counts_as_evidence_and_never_makes_a_row(self):
        fx = Fixture("duel", 13, sd=300)
        fx.run(30)
        ks = fx.state.knob(KNOB)
        before = lcr.state_to_text(fx.state)
        # Below its evidence floor: signal null with events > 0; the only numeric seat counted nothing (0, 0). Not evidence: an exact hold.
        recs = self.real_records("n1", 100, [None, 0.0], [(3, 1), (0, 0)])
        seats = lcr.join_records(recs, self.read_rows(fx.table, recs))[KNOB]
        plain = copy.deepcopy(fx.table)
        lcr.apply_game_council(fx.state, fx.table, "n1", KNOB, seats)
        fla.apply_game(plain, "n1", KNOB, seats)
        self.assertEqual(lcr.state_to_text(fx.state), before)
        self.assertEqual(fla.write_text(fx.table), fla.write_text(plain))
        # A numeric zero signal with events > 0 is evidence and one interior row (sigma 0), one point; the null seat still gives none.
        recs = self.real_records("n2", 101, [None, 0.0], [(4, 0), (1, 1)])
        trace = []
        points_before = ks.points
        lcr.apply_game_council(fx.state, fx.table, "n2", KNOB, lcr.join_records(recs, self.read_rows(fx.table, recs))[KNOB], trace=trace)
        rows = [e for e in trace if e[0] == "row"]
        self.assertEqual(ks.points, points_before + 1)
        self.assertEqual([e[7] for e in rows], [0])
        self.assertEqual(rows[0][2][1], "f1", "the row is the numeric seat's")

    def test_the_real_record_shape_and_the_feature_contract(self):
        contract = (("open", 500, 200, 3), ("lanes", 4, 1, 40))
        for sha, version, expect in (("AB12", 3, 2), ("ab12", None, 2), ("ffff", 3, 0), ("ab12", 4, 0)):
            fx = Fixture("duel", 14, sd=300)
            fx.state = lcr.CouncilState(contract, {"version": 3, "sha256": "ab12"})
            fx.run(5)
            recs = self.real_records("c1", 200, [0.3, -0.2], [(2, 1), (1, 2)], fc_sha=sha, fc_version=version)
            seats = lcr.join_records(recs, self.read_rows(fx.table, recs))[KNOB]
            self.assertEqual(lcr.phi_of(seats[0].map_features, fx.state.contract), (1000, 1000))
            trace = []
            lcr.apply_game_council(fx.state, fx.table, "c1", KNOB, seats, trace=trace)
            self.assertEqual(len([e for e in trace if e[0] == "row"]), expect, (sha, version))
        text = lcr.state_to_text(fx.state)
        self.assertIn('"contract_sha256": "ab12"', text)
        self.assertEqual(lcr.state_to_text(lcr.state_from_text(text)), text)
        # A missing events key = an old or uncounted record: A-only for the slope.
        fx = Fixture("duel", 15, sd=300)
        fx.run(5)
        recs = self.real_records("o1", 300, [0.3, -0.2], [None, None])
        trace = []
        lcr.apply_game_council(fx.state, fx.table, "o1", KNOB, lcr.join_records(recs, self.read_rows(fx.table, recs))[KNOB], trace=trace)
        self.assertEqual([e for e in trace if e[0] == "row"], [])

    def test_a_only_records_feed_a_and_z_but_give_no_points(self):
        plain, council = fla.Table(), fla.Table()
        state = lcr.CouncilState()
        rng = Lcg(3)
        for t in range(40):
            recs = [{"game_id": "a%d" % t, "seq": t, "seat": str(i), "personality": None, "own_faction": FACTIONS[rng.below(6)],
                     "main_target": None, "main_target_style": None, "enemies": [{"faction": FACTIONS[rng.below(6)], "weight": 1}],
                     "knobs": [{"knob": KNOB, "signal": (rng.below(1601) - 800) / 1000}]} for i in range(4)]
            fla.apply_records(plain, "a%d" % t, recs)
            for knob, seats in lcr.join_records(recs, []).items():
                lcr.apply_game_council(state, council, "a%d" % t, knob, seats)
        self.assertEqual(fla.write_text(council), fla.write_text(plain))
        ks = state.knob(KNOB)
        self.assertEqual(ks.points, 0)
        self.assertEqual(ks.groups, {})
        self.assertEqual(ks.tables[fla.ANY].games, 40, "A-only games still feed the Z totals of other groups")
        self.assertTrue(any(v != 0 for v in ks.tables[fla.ANY].all.values()))

    def test_sigma_pm_is_exact_and_admitted_signal_is_the_step_signal(self):
        cases = [(0.437, 437), (-0.4375, -438), (0.0005, 1), (-0.0005, -1), (1.5, 1000), (-7.0, -1000), (0.9995, 1000)]
        for signal, expect in cases:
            seat = fla.Seat(None, "f0", [], None, None, signal)
            self.assertEqual(lcr.sigma_pm(seat), expect, signal)
            self.assertEqual(lcr.admitted_signal(seat), fla.seat_signal(signal))
        for bad in (None, float("nan"), float("inf"), True, "0.5"):
            self.assertIsNone(lcr.admitted_signal(fla.Seat(None, "f0", [], None, None, bad)))

    def test_a_non_evidence_game_is_an_exact_hold(self):
        fx = Fixture("mix", 4, sd=200)
        fx.run(30)
        before = lcr.state_to_text(fx.state)
        seats = [lcr.CouncilSeat(None, "f0", [("f1", 1)], "f1", "boom", 0.0, seat_id="s0", events=0, read=True, value=1000,
                                 value_changed=False, clamp_hit=False),
                 lcr.CouncilSeat(None, "f1", [("f0", 1)], "f0", "boom", 0.3, seat_id="s1", events=2, read=False)]
        lcr.apply_game_council(fx.state, fx.table, "hold1", KNOB, seats[:1])  # read, but no seat has events > 0
        lcr.apply_game_council(fx.state, fx.table, "hold2", KNOB, seats[1:])  # events > 0, but nobody read the knob
        self.assertEqual(lcr.state_to_text(fx.state), before)

    def test_a_replayed_game_leaves_the_council_state_untouched(self):
        fx = Fixture("duel", 5, sd=200)
        fx.keep_seats = True
        fx.run(20)
        before = lcr.state_to_text(fx.state)
        lcr.apply_game_council(fx.state, fx.table, "g5_19", KNOB, fx.seats_log[-1])
        self.assertEqual(lcr.state_to_text(fx.state), before)


class Determinism(unittest.TestCase):
    def test_seat_order_invariance(self):
        a = Fixture("mix", 9, sd=300, personalities=(None, "rush"))
        b = Fixture("mix", 9, sd=300, personalities=(None, "rush"), shuffle=True)
        a.run(80)
        b.run(80)
        self.assertEqual(lcr.state_to_text(a.state), lcr.state_to_text(b.state))
        self.assertEqual(fla.write_text(a.table), fla.write_text(b.table))
        self.assertGreater(a.state.knob(KNOB).points, 0)
        self.assertEqual(lcr.evaluate(a.state, KNOB), lcr.evaluate(b.state, KNOB))

    def test_side_file_round_trip_and_determinism(self):
        a = Fixture("mix", 12, sd=300, contract=CONTRACT, personalities=(None, "rush"))
        b = Fixture("mix", 12, sd=300, contract=CONTRACT, personalities=(None, "rush"))
        a.run(60)
        b.run(60)
        text = lcr.state_to_text(a.state)
        self.assertEqual(lcr.state_to_text(b.state), text, "the same run gives the same text")
        parsed = lcr.state_from_text(text)
        self.assertEqual(lcr.state_to_text(parsed), text, "parse then write is byte-identical")
        self.assertIsNone(re.search(r"\b\d+\.\d+\b|e[+-]\d", text), "no float in the side file")
        b.state = parsed  # continue the run from the parsed state
        a.run(90)
        b.run(90)
        self.assertEqual(lcr.state_to_text(b.state), lcr.state_to_text(a.state))
        self.assertEqual(lcr.evaluate(a.state, KNOB), lcr.evaluate(b.state, KNOB))
        path = os.path.join(HERE, "_tmp_learn_council_state_%d.yaml" % os.getpid())
        try:
            lcr.save_state(path, a.state)
            with open(path, "rb") as handle:
                raw = handle.read()
            self.assertNotIn(b"\r", raw)
            self.assertEqual(raw.decode("utf-8"), lcr.state_to_text(a.state))
            self.assertEqual(lcr.state_to_text(lcr.load_state(path, CONTRACT)), lcr.state_to_text(a.state))
        finally:
            if os.path.exists(path):
                os.remove(path)

    def test_k3_a6_a_foreign_or_old_side_file_is_refused_and_untouched(self):
        """K3: another contract, contract hash or trend flag is refused, never wiped; A6: an old-format file is refused the same way."""
        fx = Fixture("duel3", 16, sd=300, contract=CONTRACT)
        fx.run(80)
        path = os.path.join(HERE, "_tmp_learn_council_refuse_%d.yaml" % os.getpid())
        try:
            lcr.save_state(path, fx.state)
            with open(path, "rb") as handle:
                raw = handle.read()
            for kwargs in ({}, {"contract": CONTRACT, "contract_hash": "ab12"}, {"contract": CONTRACT, "trend": not lcr.TREND_DEFAULT},
                           {"contract": (("open", 500, 201), ("lanes", 4, 1))}):
                with self.assertRaises(lcr.StateRefused, msg=kwargs) as caught:
                    lcr.load_state(path, **kwargs)
                self.assertEqual(caught.exception.exit_code, lcr.REFUSE_EXIT_CODE)
                with open(path, "rb") as handle:
                    self.assertEqual(handle.read(), raw, "K3: the file is untouched")
            old = raw.replace(b'"version": %d' % lcr.STATE_VERSION, b'"version": 1', 1)
            self.assertNotEqual(old, raw)
            with open(path, "wb") as handle:
                handle.write(old)
            with self.assertRaises(lcr.StateRefused):
                lcr.load_state(path, CONTRACT)
            with open(path, "rb") as handle:
                self.assertEqual(handle.read(), old, "A6: an old-format file is neither wiped nor rewritten")
        finally:
            if os.path.exists(path):
                os.remove(path)

    def test_the_parser_refuses_damage(self):
        fx = Fixture("duel", 2, sd=300)
        fx.run(30)
        text = lcr.state_to_text(fx.state)
        version = '"version": %d' % lcr.STATE_VERSION
        self.assertIn(version, text)
        for bad in (text.replace(version, '"version": 1'), text.replace("[", "[x", 1), text.replace('  "config"', ' "config"', 1),
                    text.replace('"buckets": 32', '"buckets": 31'), text.replace('"h": %d' % lcr.H, '"h": 1')):
            self.assertNotEqual(bad, text)
            with self.assertRaises((lcr.StateError, ValueError, KeyError)):
                lcr.state_from_text(bad)

    def test_the_state_is_bounded(self):
        """Addendum 03 section 6 and K1: rings <= H, admission rings <= K, markers <= groups x H and equal to the admitted unfinished points."""
        fx = Fixture("duel3", 3, sd=300)
        fx.run(300)
        text = lcr.state_to_text(fx.state)
        self.assertNotIn("g3_", text, "no game id is stored")
        ks = fx.state.knob(KNOB)
        groups = len(ks.groups)
        self.assertGreater(ks.rows, 0)
        for gs in ks.groups.values():
            self.assertLessEqual(len(gs.ring), lcr.H)
            self.assertLessEqual(len(gs.adm), lcr.K_ADMIT)
            self.assertLessEqual(len(gs.cells), lcr.BUCKETS)
        self.assertLessEqual(len(ks.markers), groups * lcr.H)
        for tz in ks.tables.values():
            self.assertLessEqual(len(tz.markers), groups * lcr.H)
        unfinished = sum(p[lcr.P_ADMITTED] for gs in ks.groups.values() for p in gs.ring)
        self.assertEqual(sum(m[1] for m in ks.markers.values()), unfinished)
        self.assertLessEqual(set(ks.tables[fla.ANY].own), set(g for held in fx.held for g in held))


# ---------------------------------------------------------------- P5-a, E3, P5-b, P5-c, S, G, N, exactness

class P5aNoise(unittest.TestCase):
    """P5-a (addendum 03 section 7: rules unchanged): pure noise (sd 0.5, E2-correlated), A stepping: measured in at most 1 of 20 seeds; no
    drift of kappa_hat (|mean| <= 3 standard errors)."""

    def check(self, name, strict_all=False, drift="all"):
        finals = [run_fixture(name, s)["final"] for s in SEEDS]
        measured = [s for s, f in zip(SEEDS, finals) if f["measured"]]
        kappas = [f["kappa_hat"] for f in finals if f["kappa_hat"] is not None]
        line = "P5-a(%s): measured %d/20 (seeds %s); reasons %s" % (name, len(measured), measured, sorted({f["reason"] for f in finals}))
        mean = se2 = None
        if drift is not None and len(kappas) >= 2:
            mean, se2, _var = mean_and_se2(kappas)
            line += "; mean kappa_hat %s (se %.3f, n=%d)" % (kappa_float_text(mean), math.sqrt(se2) / 1000, len(kappas))
        elif drift is not None:
            line += "; drift check skipped: kappa_hat in %d seeds (Fable N2: groups under 7 points give nothing)" % len(kappas)
        line += "; sim %.1fs/seed" % (sum(run_fixture(name, s)["sim_seconds"] for s in SEEDS) / 20)
        report(line)
        if strict_all:
            self.assertEqual(measured, [], line)
        self.assertLessEqual(len(measured), 1, line)
        if drift == "all":
            self.assertEqual(len(kappas), 20, line)
        if mean is not None:
            self.assertLessEqual(mean * mean, 9 * se2, line)

    def test_i_one_group_never_measured(self):
        self.check("i", strict_all=True, drift=None)
        for s in SEEDS:
            self.assertIn(run_fixture("i", s)["final"]["reason"], ("undefined",))

    def test_ii_500_small_groups(self):
        self.check("ii", drift="available")
        report("P5-a(ii): groups per seed %s; with the cut 2..5 a group never reaches an admitted finished point (it needs 7 points), so"
               " this test can only pass (Fable c682d079 point 1)" % sorted({run_fixture("ii", s)["groups"] for s in SEEDS})[:3])

    def test_iii_6v6_mix(self):
        self.check("iii")

    def test_iv_6v6_every_ally_a_different_faction(self):
        self.check("iv")


class E3Drift(unittest.TestCase):
    """Fable E3 with A3: drift +-0.2 per 1000 games on P5-a (iii), with and without the trend column; false measured <= 1 in 20 per sign.
    The variant named by lcr.TREND_DEFAULT is asserted; the other is reported only."""

    def variant(self, trend):
        out = []
        for sign in (1, -1):
            name = E3_VARIANTS[(trend, sign)]
            finals = [run_fixture(name, s)["final"] for s in SEEDS]
            measured = [s for s, f in zip(SEEDS, finals) if f["measured"]]
            signs = sorted({(f["kappa_hat"] > 0) - (f["kappa_hat"] < 0) for f in finals if f["kappa_hat"] is not None})
            line = "E3 (trend column %s, drift %+.1f per 1000 games): false measured %d/20 (seeds %s); kappa_hat signs %s; reasons %s" % (
                "on" if trend else "off", 0.2 * sign, len(measured), measured, signs, sorted({str(f["reason"]) for f in finals}))
            out.append((Fraction(len(measured), 20) <= Fraction(1, 20), line))
        return out

    def judge(self, trend):
        mine = self.variant(trend)
        for _ok, line in mine:
            report(line + ("" if trend == lcr.TREND_DEFAULT else " (reported only: not the default variant)"))
        if trend != lcr.TREND_DEFAULT or all(ok for ok, _line in mine):
            return
        other = self.variant(not trend)
        if all(ok for ok, _line in other):
            hint = "A3: E3 passes only with the trend column %s: TREND_DEFAULT becomes %s by this result" % ("on" if not trend else "off", not trend)
        else:
            hint = "E3 fails with and without the trend column"
        self.fail("; ".join(line for _ok, line in mine) + " -- " + hint)

    def test_e3_without_the_trend_column(self):
        self.judge(False)

    def test_e3_with_the_trend_column(self):
        self.judge(True)


class P5bRealEffect(unittest.TestCase):
    """Addendum 03 section 7 P5-b (Fable d854c47f section 4): A at rest at theta, kappa_true 2.5, E2 noise sd 0.2, no group cut. Pass at 1x
    and 4x (and 16x behind the flag): unmeasured or within 15 % of 2.5; never measured below 0.85 x 2.5 at any checkpoint; a measured
    kappa_hat and its kappa_used never above 5."""

    def judge(self, seed, evals, sizes):
        problems = []
        for games, p in evals:
            if not p["measured"]:
                continue
            k = p["kappa_hat"]
            if k * 100 < 85 * KAPPA_TRUE:
                problems.append("seed %d game %d: measured %s < 0.85 x 2.5" % (seed, games, kappa_float_text(k)))
            if k > 5000 or p["kappa_used"] > 5000:
                problems.append("seed %d game %d: measured %s / kappa_used %d above 5" % (seed, games, kappa_float_text(k), p["kappa_used"]))
            if games in sizes and abs(k - KAPPA_TRUE) * 100 > 15 * KAPPA_TRUE:
                problems.append("seed %d game %d: measured %s not within 15 %%" % (seed, games, kappa_float_text(k)))
        return problems

    def test_a_resting_at_theta_1x_and_4x(self):
        problems, lines = [], []
        for s in SEEDS:
            r = run_fixture("b", s)
            problems += self.judge(s, r["points"] + [(B_4X, r["final"])], (B_1X, B_4X))
            one, four = at(r, B_1X), r["final"]
            lines.append("%d:%s%s/%s%s" % (s, kappa_float_text(one["kappa_hat"]), "*" if one["measured"] else "",
                                           kappa_float_text(four["kappa_hat"]), "*" if four["measured"] else ""))
        report("P5-b: kappa_hat at 1x/4x per seed (* = measured, hold off): %s; problems %s" % (" ".join(lines), problems))
        self.assertEqual(problems, [])

    @unittest.skipUnless(os.environ.get(P5B_16X_ENV) == "1", "the 16x run (5 seeds x 32000 games) runs only with %s=1" % P5B_16X_ENV)
    def test_16x_five_seeds(self):
        cfg = dict(FIXTURES["b"])
        cfg.pop("games")
        problems, lines = [], []
        for s in SEEDS[:5]:
            fx = Fixture(seed=s, **cfg)
            evals = []
            for cp in range(1000, B_16X + 1, 1000):
                fx.run(cp)
                evals.append((cp, lcr.evaluate(fx.state, KNOB, hold=False)))
            problems += self.judge(s, evals, (B_1X, B_4X, B_16X))
            last = evals[-1][1]
            lines.append("%d:%s%s (%s)" % (s, kappa_float_text(last["kappa_hat"]), "*" if last["measured"] else "", last["reason"]))
        report("P5-b 16x (seeds 1-5, 32000 games): kappa_hat %s; problems %s" % (" ".join(lines), problems))
        self.assertEqual(problems, [])


class P5cRecovery(unittest.TestCase):
    """Addendum 03 section 7 P5-c: from theta / 2, kappa_true 2.5, sd 0.2, no group cut: at game 300 within 15 % of 2.5 or unmeasured, and the
    admitted finished-point count > 0 in every seed (reported, so a pass by admitting nothing shows)."""

    def test_recovery_by_game_300(self):
        finals = [run_fixture("c", s)["final"] for s in SEEDS]
        bad = [s for s, f in zip(SEEDS, finals) if f["measured"] and abs(f["kappa_hat"] - KAPPA_TRUE) * 100 > 15 * KAPPA_TRUE]
        empty = [s for s, f in zip(SEEDS, finals) if f["rows"] == 0]
        report("P5-c: measured at game 300 in %d/20; kappa_hat %s; admitted on arrival %s; admitted finished points %s; reasons %s; failing %s"
               % (len([f for f in finals if f["measured"]]), " ".join(kappa_float_text(f["kappa_hat"]) for f in finals),
                  [f["admitted"] for f in finals], [f["rows"] for f in finals], sorted({str(f["reason"]) for f in finals}), bad))
        cut = [run_fixture("c_cut", s)["final"] for s in SEEDS]
        report("P5-c with the step-4 cut of 5 rows (reported only): admitted finished points %s; reasons %s"
               % ([f["rows"] for f in cut], sorted({str(f["reason"]) for f in cut})))
        self.assertEqual(empty, [], "the admitted-point count must be > 0 by game 300")
        self.assertEqual(bad, [])


class SSerialCorrelation(unittest.TestCase):
    """Addendum 03 section 7 S: P5-b with an AR(1) shared game part (rho 0.5) at kappa 2.5: never measured below 0.85 x true (admission on,
    Fable N4)."""

    def check(self, name, label):
        bad, lines = [], []
        for s in SEEDS:
            r = run_fixture(name, s)
            for cp, p in r["points"] + [(r["games"], r["final"])]:
                if p["measured"] and p["kappa_hat"] * 100 < 85 * KAPPA_TRUE:
                    bad.append("seed %d game %d: %s" % (s, cp, kappa_float_text(p["kappa_hat"])))
            f = r["final"]
            lines.append("%d:%s%s" % (s, kappa_float_text(f["kappa_hat"]), "*" if f["measured"] else ""))
        report("%s, L = 0: kappa_hat at 2000 per seed (* = measured): %s; measured below 0.85 x: %s" % (label, " ".join(lines), bad))
        self.assertEqual(bad, [], "%s fails at L = 0: report it and ask for a ruling on the lag L (addendum 03 section 4)" % label)

    def test_ar1_game_part_never_measured_low(self):
        # Fable c682d079 point 5: a mild test, because team sign flips per game cancel the carry-over inside a group.
        self.check("s", "S (AR(1) rho 0.5, team sign)")

    def test_s2_same_sign_ar1_shock_never_measured_low(self):
        """Fable H1 (c682d079): the AR(1) shared shock enters every seat with the SAME sign (rho 0.5), so a group's own noise carries over
        across games; same pass rule as S. Required before MEASURE_HOLD is lifted."""
        self.check("s2", "S2 (AR(1) rho 0.5, same sign on every seat)")


class GSameGame(unittest.TestCase):
    """Addendum 03 section 7 G: Z_t of a point (and its admission flag, A1) is byte-identical when any seat of the point's own game, or of a
    later game, changes."""

    T = 60

    def run_g(self, overrides=None):
        trace = []
        fx = Fixture("duel3", 61, sd=300, overrides=overrides)
        fx.run(120, trace)
        return {(e[1], e[2]): (e[9], e[10]) for e in trace_points(trace)}

    def test_z_ignores_the_points_own_game_and_later_games(self):
        def game(k):
            return int(k[0].split("_")[1])
        base = self.run_g()
        mine = {k: v for k, v in base.items() if game(k) <= self.T}
        self.assertTrue(any(game(k) == self.T for k in mine), "game T holds a point")
        moved_later = False
        for over in ({(self.T, 0): -1000}, {(self.T, 0): 1000}, {(self.T, 1): 0}, {(self.T, 1): 900}, {(self.T + 1, 0): 1000},
                     {(self.T + 3, 1): -1000}):
            got = self.run_g(over)
            self.assertEqual({k: v for k, v in got.items() if game(k) <= self.T}, mine, over)
            if (self.T, 0) in over or (self.T, 1) in over:
                moved_later = moved_later or any(got.get(k, (None,))[0] != v[0] for k, v in base.items() if game(k) > self.T)
        self.assertTrue(moved_later, "a change in game T moves Z of a later point (the test can see a change)")


class NVarianceSide(unittest.TestCase):
    """Addendum 03 section 7 N with A4: mean V_J(kappa) >= 0.8 x the across-seed variance of kappa_hat. If it fails anywhere, the
    Orchestrator pre-ruling widens M4 to t >= 4."""

    def check(self, label, evals):
        pairs = [(f["kappa_hat"], f["vj_kappa"]) for f in evals if f["kappa_hat"] is not None and f["vj_kappa"] is not None]
        line = "N on %s: kappa_hat and V_J in %d/20 seeds" % (label, len(pairs))
        mean_vj = var = None
        if len(pairs) >= 2:
            _mean, _se2, var = mean_and_se2([k for k, _v in pairs])
            mean_vj = sum((v for _k, v in pairs), Fraction(0)) / len(pairs)
            line += "; mean V_J %.4f vs across-seed var %.4f (kappa units^2), ratio %s" % (
                mean_vj / 10 ** 6, var / 10 ** 6, "%.3f" % (mean_vj / var) if var else "inf")
        report(line)
        self.assertGreaterEqual(len(pairs), 10, line)
        self.assertGreaterEqual(mean_vj * 5, var * 4, line + " -- A4 pre-ruling: M4 widens to t >= 4")

    def test_n_on_p5a_iii(self):
        self.check("P5-a(iii)", [run_fixture("iii", s)["final"] for s in SEEDS])

    def test_n_on_a_1v1_null_fixture(self):
        self.check("1v1 null (opponents only)", [run_fixture("n1v1", s)["final"] for s in SEEDS])

    def test_n_on_p5b(self):
        self.check("P5-b at 1x", [at(run_fixture("b", s), B_1X) for s in SEEDS])


class Exactness(unittest.TestCase):
    """Addendum 03 section 7 exactness (a regression of the algebra)."""

    def test_noise_free_points_recover_2500_exactly(self):
        for d_phi, trend in ((0, False), (1, False), (2, True)):
            res = lcr.evaluate(linear_state(d_phi=d_phi, trend=trend), KNOB, hold=False)
            self.assertEqual(res["kappa_hat"], Fraction(KAPPA_TRUE), (d_phi, trend))
            self.assertEqual(res["reason"], "undefined_variance", "noise free: every leave-out is exactly 2.5 too, so V_J = 0")
        report("Exactness: exactly linear points through add_point give kappa_hat == 2500 exactly (d = 0; one map column; two + seq)")

    def test_noise_free_driver_run_is_reported(self):
        fx = Fixture("duel3", 51, kappa_pm=KAPPA_TRUE, sd=0, start=300)
        fx.run(400)
        res = lcr.evaluate(fx.state, KNOB, hold=False)
        report("Exactness (driver, reported only): noise-free duel3 run from 300 toward theta 1000, 400 games: kappa_hat %s, rows %d, reason %s"
               % (kappa_float_text(res["kappa_hat"]), res["rows"], res["reason"]))
        self.assertGreater(res["rows"], 0)


class InterimHold(unittest.TestCase):
    def test_the_default_verdict_is_held_and_the_statistics_are_unchanged(self):
        self.assertTrue(lcr.MEASURE_HOLD)
        st = linear_state(noise=5)
        free = lcr.evaluate(st, KNOB, hold=False)
        held = lcr.evaluate(st, KNOB)
        self.assertTrue(free["measured"], free["reasons"])
        self.assertFalse(held["measured"])
        self.assertEqual((held["reason"], held["reasons"], held["kappa_used"]), ("hold", ["hold"], lcr.KAPPA_MAX))
        for k in ("kappa_hat", "pi_hat", "vj_kappa", "vj_pi", "f1", "s_zz", "s_xx", "rows", "games", "buckets"):
            self.assertEqual(held[k], free[k], k)

    def test_an_already_unmeasured_knob_keeps_its_own_reason(self):
        f = run_fixture("d", SEEDS[0])["final"]
        self.assertFalse(f["measured"])
        self.assertNotEqual(f["reason"], "hold")


class P5dSingleContext(unittest.TestCase):
    def test_no_foreign_shift_is_honest_unmeasured(self):
        for s in SEEDS:
            r = run_fixture("d", s)
            for cp, p in r["points"] + [(1000, r["final"])]:
                self.assertFalse(p["measured"], (s, cp))
                self.assertEqual(p["kappa_used"], lcr.KAPPA_MAX, (s, cp))
            self.assertEqual(r["final"]["reason"], "undefined")
        report("P5-d: single context with a real effect: unmeasured at every checkpoint in 20/20 seeds, kappa_used 20000")


class P5eZExactness(unittest.TestCase):
    def run_null(self, overrides=None):
        trace = []
        fx = Fixture("mix", 21, sd=300, overrides=overrides)
        fx.run(70, trace)
        return fx, trace

    def test_z_ignores_every_seat_of_a_game_that_holds_a_g_seat(self):
        fx, trace = self.run_null()
        rows = trace_rows(trace)
        by_group = {}
        for r in rows:
            by_group.setdefault(r[0], []).append(r)
        g = max(by_group, key=lambda k: (len(by_group[k]), k))
        first_game = int(by_group[g][0][6].split("_")[1])
        held = fx.held[first_game]
        own_seat = held.index(g)
        foreign_seat = next(i for i, h in enumerate(held) if h != g)
        base = {r[6]: r[3] for r in by_group[g]}
        for seat in (own_seat, foreign_seat):
            for value in (-900, 0, 750):
                _fx2, trace2 = self.run_null({(first_game, seat): value})
                got = {r[6]: r[3] for r in trace_rows(trace2) if r[0] == g}
                common = set(base) & set(got)
                self.assertGreaterEqual(len(common), len(base) - 1)
                for gid in common:
                    self.assertEqual(got[gid], base[gid], (seat, value, gid))
        # Sanity: a seat of a game WITHOUT a g seat does move Z_g of the later rows.
        later = int(by_group[g][-1][6].split("_")[1])
        free = next(t for t in range(first_game + 1, later) if g not in fx.held[t])
        _fx3, trace3 = self.run_null({(free, 0): 1000 if base else 0})
        moved = {r[6]: r[3] for r in trace_rows(trace3) if r[0] == g}
        self.assertTrue(any(moved.get(gid) != base[gid] for gid in base if int(gid.split("_")[1]) > free))

    def test_z_is_the_exact_sum_of_the_foreign_quantised_deltas(self):
        trace = []
        fx = Fixture("mix", 22, sd=300, personalities=(None, "rush"))
        fx.keep_seats = True
        pre_tables = []
        for t in range(50):
            pre_tables.append(copy.deepcopy(fx.table))
            fx.step(trace)
        all_tot, own_tot = {}, {}
        game_rows = {}
        sinks = {}
        for e in trace:
            if e[0] == "sink":
                sinks[e[1]] = e[2]
            elif e[0] == "row":
                game_rows.setdefault(e[1], []).append(e)
        checked = 0
        for t in range(50):
            gid = "g22_%d" % t
            table = pre_tables[t]
            seats = fx.seats_log[t]
            for e in game_rows.get(gid, []):
                g = e[2]
                seat = next(s for s in seats if lcr.group_key(lcr.row_table(table, s.personality, KNOB), s) == g)
                lam = lcr.seat_lambda(table.find(seat.personality, KNOB), seat)
                self.assertEqual(sum(lam.values()), 1)
                self.assertEqual(lcr.seat_lambda_int(table.find(seat.personality, KNOB), seat), lcr.lambda_int(lam))
                expect = sum((w * (all_tot.get((g[0], k), 0) - own_tot.get((g, k), 0)) for k, w in lam.items()), Fraction(0))
                self.assertEqual(Fraction(e[6], lcr.Z_SCALE), expect, (gid, g))
                checked += 1
            held = {}
            for s in seats:
                tname = lcr.row_table(table, s.personality, KNOB)
                held.setdefault(tname, set()).add(lcr.group_key(tname, s))
            for tname, rec in sinks.get(gid, {}).items():
                for k, (q, n) in rec.items():
                    delta = Fraction(q, lcr.RATE_DEN * n * fla.SCALE)  # RATE x sum_q / (n x SCALE)
                    all_tot[(tname, k)] = all_tot.get((tname, k), 0) + delta
                    for g in held.get(tname, ()):
                        own_tot[(g, k)] = own_tot.get((g, k), 0) + delta
        self.assertGreater(checked, 100)
        report("P5-e: Z equal to the Fraction sum of the foreign per-scope deltas on %d rows; E1 own-game exclusion and seat order checked" % checked)


class P5fBuckets(unittest.TestCase):
    def test_bucket_pins(self):
        pins = {"a": 10, "game_001": 18, "0123456789abcdef": 24, "c14f6bbc9": 19, "learn-council.step4": 12, "G_2026_12_19": 23, "x": 4,
                "ZZZ": 17, "uid-00000000-0000": 18, "g1_0": 3}
        for gid, b in pins.items():
            self.assertEqual(int.from_bytes(hashlib.sha256(gid.encode("utf-8")).digest()[:8], "big") % 32, b, gid)
            self.assertEqual(lcr.bucket_of(gid), b, gid)

    def test_points_buckets_totals_and_order(self):
        """Every row and point of a game is in its game's bucket; the totals equal the finished points summed directly; adding the finished
        contributions in another order (bucket by bucket, newest first) gives the same cells and the same evaluation (V_J included)."""
        trace = []
        fx = Fixture("duel3", 31, sd=300)
        fx.run(200, trace)
        for e in trace:
            if e[0] in ("row", "point"):
                self.assertEqual(e[3], lcr.bucket_of(e[1]), e[1])
        finishes = [e for e in trace if e[0] == "finish"]
        self.assertGreater(len(finishes), 30)
        res = lcr.evaluate(fx.state, KNOB, hold=False)
        size = fx.state.layout.size
        self.assertEqual(res["raw"]["sums"], [sum((Fraction(e[6][i], e[5]) for e in finishes), Fraction(0)) for i in range(size)])
        cells = {g: gs.cells for g, gs in fx.state.knob(KNOB).groups.items()}

        def rebuild(order):
            st = copy.deepcopy(fx.state)
            k2 = st.knob(KNOB)
            for gs in k2.groups.values():
                gs.cells = {}
            for e in order:
                lcr._cell_add(k2.groups[e[1]].cells, e[2], e[4], e[5], e[6])
            return st
        forward = rebuild(finishes)
        permuted = rebuild(sorted(finishes, key=lambda e: (e[2], -e[3])))
        self.assertEqual({g: gs.cells for g, gs in forward.knob(KNOB).groups.items()}, cells)
        self.assertEqual({g: gs.cells for g, gs in permuted.knob(KNOB).groups.items()}, cells)
        self.assertEqual(lcr.evaluate(permuted, KNOB), lcr.evaluate(fx.state, KNOB))


class P5gJackknife(unittest.TestCase):
    def test_vj_within_a_factor_of_2_of_the_across_seed_variance(self):
        evals = [at(run_fixture("b", s), B_1X) for s in SEEDS]
        ks = [f["kappa_hat"] for f in evals]
        vjs = [f["vj_kappa"] for f in evals]
        self.assertTrue(all(k is not None for k in ks) and all(v is not None for v in vjs), "P5-b at 1x")
        _mean, _se2, var = mean_and_se2(ks)
        mean_vj = sum(vjs, Fraction(0)) / len(vjs)
        r = mean_vj / var
        report("P5-g: fixture P5-b at 1x: mean V_J(kappa) %.4f vs across-seed var %.4f (kappa units^2), ratio %.3f" % (mean_vj / 10 ** 6, var / 10 ** 6, r))
        self.assertTrue(Fraction(1, 2) <= r <= 2, float(r))
        pairs = [(f["kappa_hat"], f["vj_kappa"]) for f in (run_fixture("c", s)["final"] for s in SEEDS)
                 if f["kappa_hat"] is not None and f["vj_kappa"] is not None]
        if len(pairs) >= 2:
            _m, _s, varc = mean_and_se2([k for k, _v in pairs])
            vjc = sum((v for _k, v in pairs), Fraction(0)) / len(pairs)
            report("P5-g: fixture P5-c (reported only, %d seeds): mean V_J %.4f vs across-seed var %.4f" % (len(pairs), vjc / 10 ** 6, varc / 10 ** 6))


class C1Degenerate(unittest.TestCase):
    """C1 (addendum 02; kept by addendum 03 section 6; A2 defines 'undefined'): every degenerate total or leave-out is unmeasured with a
    reason, never an exception."""

    def test_leave_outs_equal_the_brute_force_on_manual_points(self):
        trace = []
        st = linear_state(noise=7, d_phi=1, trace=trace)
        points = trace_points(trace)
        rows, flags = forward_rows(points)
        self.assertEqual({(e[2], e[4]): bool(e[10]) for e in points}, flags, "A1")
        res = lcr.evaluate(st, KNOB, hold=False)
        self.assertEqual(res["rows"], len(rows))
        self.assertEqual(brute_estimate(rows, 1), (res["raw"]["kappa"], res["raw"]["pi"]))
        for b in sorted({r[0] for r in rows}):
            self.assertEqual(res["raw"]["leave_out"][b], brute_estimate([r for r in rows if r[0] != b], 1), b)

    def test_singular_phi_is_unmeasured_not_an_exception(self):
        res = lcr.evaluate(linear_state(d_phi=1, phifun=lambda gi, gk, q: (0,)), KNOB, hold=False)
        self.assertFalse(res["measured"])
        self.assertEqual(res["reason"], "phi_singular")
        # A one-group fixture with a constant map feature, through the driver: same answer.
        fx = Fixture("mirror", 6, sd=300, contract=(("open", 500, 200),))
        global MAPS
        saved = MAPS
        try:
            MAPS = ((("open", 600),),)
            fx.run(80)
        finally:
            MAPS = saved
        self.assertEqual(lcr.evaluate(fx.state, KNOB, hold=False)["reason"], "phi_singular")

    def test_phi_singular_only_on_a_leave_out(self):
        st = linear_state(d_phi=1, phifun=lambda gi, gk, q: (0,), bucket=lambda gi, gk: 10 if gk % 32 == 9 else gk % 32)
        rng = Lcg(9)
        for t in range(20):
            u, q = rng.below(401) - 200, rng.below(201) - 100
            feed(st, ("any", "lone", "", "", ""), 10000 + t, 9, lcr.OMEGA_LCM, 400 * u, q - u, u * ZUNIT, (10 * q,))
        res = lcr.evaluate(st, KNOB, hold=False)
        self.assertIsNotNone(res["kappa_hat"])
        self.assertIn("phi_singular_leave_out", res["reasons"])
        self.assertFalse(res["measured"])

    def test_zero_s_zx_and_zero_s_zz_are_undefined(self):
        res = lcr.evaluate(linear_state(xconst=True), KNOB, hold=False)
        self.assertEqual(res["reason"], "undefined")  # x constant in every group: x_f = 0, S_Zx = 0
        res = lcr.evaluate(linear_state(zfun=lambda gi, gk, b, u: 0), KNOB, hold=False)
        self.assertEqual(res["reason"], "undefined")  # Z = 0 everywhere: S_ZZ = 0 (a constant nonzero Z is NOT degenerate in levels)

    def test_z_spread_only_in_one_bucket_is_undefined_on_that_leave_out(self):
        res = lcr.evaluate(linear_state(zfun=lambda gi, gk, b, u: u * ZUNIT if b == 3 else 0), KNOB, hold=False)
        self.assertIsNotNone(res["kappa_hat"])
        self.assertIn("undefined_leave_out", res["reasons"])
        self.assertFalse(res["measured"])


class C2Skips(unittest.TestCase):
    def test_more_than_16_seats_and_a_lambda_outside_d(self):
        fx = Fixture("mix", 8, sd=300)
        fx.run(10)
        plain = copy.deepcopy(fx.table)
        ks = fx.state.knob(KNOB)
        games_before, points_before = ks.tables[fla.ANY].games, ks.points
        big = [lcr.CouncilSeat(None, FACTIONS[i % 6], [("f1", 1)], "f1", "boom", 0.1 * ((i % 5) - 2), seat_id="s%d" % i, events=1, read=True,
                               value=lcr.fitter_value(fx.table, KNOB, fla.Seat(None, FACTIONS[i % 6], [("f1", 1)], "f1", "boom", 0)),
                               value_changed=False, clamp_hit=False) for i in range(17)]
        lcr.apply_game_council(fx.state, fx.table, "big17", KNOB, big)
        fla.apply_game(plain, "big17", KNOB, big)
        self.assertEqual(fla.write_text(fx.table), fla.write_text(plain), "A's step still runs, unchanged")
        self.assertEqual(ks.points, points_before)
        self.assertEqual(ks.tables[fla.ANY].games, games_before, "a scope count > 16 adds nothing to the integer Z totals")
        self.assertEqual(ks.tables[fla.ANY].z_skip, 1)

        enemies = [("f1", 1), ("f2", 16)]  # 17 players: lambda = w / (2 x 3 x 17), outside D
        odd = [lcr.CouncilSeat(None, "f0", enemies, "f1", None, 0.4, seat_id="s0", events=1, read=True,
                               value=lcr.fitter_value(fx.table, KNOB, fla.Seat(None, "f0", enemies, "f1", None, 0)), value_changed=False,
                               clamp_hit=False),
               lcr.CouncilSeat(None, "f3", [("f0", 1)], "f0", None, -0.2, seat_id="s1", events=1, read=True,
                               value=lcr.fitter_value(fx.table, KNOB, fla.Seat(None, "f3", [("f0", 1)], "f0", None, 0)), value_changed=False,
                               clamp_hit=False)]
        lcr.apply_game_council(fx.state, fx.table, "odd", KNOB, odd)
        fla.apply_game(plain, "odd", KNOB, odd)
        self.assertEqual(fla.write_text(fx.table), fla.write_text(plain))
        self.assertEqual(ks.points, points_before, "the whole game gives no point in that table")
        self.assertEqual(ks.tables[fla.ANY].z_skip, 2)
        self.assertEqual(ks.tables[fla.ANY].games, games_before + 1, "integer deltas still feed the totals")
        diag = lcr.diagnostics(fx.state, KNOB)
        self.assertEqual(diag[0]["z_skip"], 2)
        self.assertEqual(diag[0]["table"], "*")
        self.assertEqual(set(diag[0]), {"table", "knob", "games_in_z", "v_mismatch", "v_range_skip", "z_skip", "seat_rows", "points", "admitted",
                                        "rows", "games", "buckets", "s_zz_micro", "s_xx_micro", "s_xx_partialled_micro", "f1_milli", "kappa_hat_pm",
                                        "measured", "reason", "kappa_used"})

    def test_the_integer_lambda_equals_the_fraction_lambda_on_odd_contexts(self):
        axes = fla.Axes()
        axes.enemy = {"f1": 900}
        axes.own = {"f0": 1100}
        axes.style = {"boom": 1000}
        cases = [([("f1", 1), ("f2", 16)], "f1", "boom"), ([("f2", 1), ("f3", 16)], "f2", None), ([("f1", 1), ("f2", 16)], None, None),
                 ([("f1", 5), ("f1", 2), (None, 3)], "f1", "boom"), ([], "f9", None), ([], None, "rush"), ([("f2", 64)], "f1", "boom")]
        for enemies, main, style in cases:
            seat = fla.Seat(None, "f0", enemies, main, style, 0.1)
            lam = lcr.seat_lambda(axes, seat)
            self.assertEqual(sum(lam.values()), 1)
            self.assertEqual(lcr.seat_lambda_int(axes, seat), lcr.lambda_int(lam), (enemies, main, style))
        self.assertIsNone(lcr.seat_lambda_int(axes, fla.Seat(None, "f0", [("f1", 1), ("f2", 16)], "f1", None, 0.1)))
        self.assertIsNotNone(lcr.seat_lambda_int(axes, fla.Seat(None, "f0", [("f2", 1), ("f3", 16)], "f2", None, 0.1)),
                             "17 players that all read G: the summed lambda is inside D")

    def test_v_mismatch_is_counted_never_used(self):
        fx = Fixture("duel", 4, sd=300)
        fx.run(20)
        ks = fx.state.knob(KNOB)
        points_before = ks.points
        seats = [lcr.CouncilSeat(None, "f0", [("f1", 1)], "f1", "boom", 0.2, seat_id="s0", events=1, read=True, value=777, value_changed=False,
                                 clamp_hit=False),
                 lcr.CouncilSeat(None, "f1", [("f0", 1)], "f0", "boom", -0.2, seat_id="s1", events=1, read=True, value=20001,
                                 value_changed=False, clamp_hit=False)]
        trace = []
        lcr.apply_game_council(fx.state, fx.table, "mm", KNOB, seats, trace=trace)
        self.assertEqual(ks.tables[fla.ANY].v_mismatch, 2)
        self.assertEqual(ks.tables[fla.ANY].v_range_skip, 1)
        self.assertEqual(ks.points, points_before + 1)
        self.assertEqual([e[5] for e in trace if e[0] == "row"], [kit.ln_micro(777)], "the row uses the RECORDED value")


class C3BruteForce(unittest.TestCase):
    """C3 (addendum 03 section 6): the estimate and V_J from the bucket sums == the brute force over the raw finished points (forward
    deviations and admission rebuilt independently from the arrival trace) minus one bucket, exact, every bucket; with and without seq."""

    def check(self, trend):
        trace = []
        fx = Fixture("duel3", 41, kappa_pm=KAPPA_TRUE, sd=250, start=700, contract=CONTRACT, trend=trend)
        fx.run(200, trace)
        d = fx.state.d
        points = trace_points(trace)
        rows, flags = forward_rows(points)
        self.assertEqual({(e[2], e[4]): bool(e[10]) for e in points}, flags, "A1: the module's admission flags")
        self.assertGreater(len(rows), 60)
        res = lcr.evaluate(fx.state, KNOB, hold=False)
        self.assertEqual(res["rows"], len(rows))
        self.assertEqual(brute_estimate(rows, d), (res["raw"]["kappa"], res["raw"]["pi"]))
        self.assertEqual(res["raw"]["s_xx"], sum((r[1] * r[3] * r[3] for r in rows), Fraction(0)))
        buckets = sorted({r[0] for r in rows})
        self.assertEqual(res["buckets"], len(buckets))
        outs = []
        for b in buckets:
            got = brute_estimate([r for r in rows if r[0] != b], d)
            self.assertEqual(res["raw"]["leave_out"][b], got, b)
            outs.append(got)
        if all(not isinstance(o, str) for o in outs):
            g = len(buckets)
            for idx, key in ((0, "vj_kappa"), (1, "vj_pi")):
                vals = [o[idx] for o in outs]
                mean = sum(vals, Fraction(0)) / g
                self.assertEqual(res["raw"][key], Fraction(g - 1, g) * sum(((v - mean) ** 2 for v in vals), Fraction(0)))
        return len(buckets), len(rows), d

    def test_vj_from_bucket_sums_equals_leaving_the_raw_points_out(self):
        g, n, d = self.check(trend=False)
        g2, n2, d2 = self.check(trend=True)
        report("C3: estimate and V_J from bucket sums == raw finished points minus one bucket, exact, every bucket: d=%d (%d buckets, %d points)"
               " and d=%d with seq (%d, %d)" % (d, g, n, d2, g2, n2))


class K1K2Games(unittest.TestCase):
    """K1: M1's game count is exact (a game counts once its first admitted point finishes). K2: one table, or the pooled row without double
    counting a game that has points in two tables."""

    def test_games_are_counted_exactly_and_once_across_tables(self):
        trace = []
        fx = Fixture("duel3", 17, sd=300, personalities=(None, "rush"))
        fx.run(250, trace)
        finishes = [e for e in trace if e[0] == "finish"]
        per_table = {}
        for e in finishes:
            per_table.setdefault(e[1][0], set()).add(e[3])
        self.assertGreaterEqual(len(per_table), 2)
        pooled = lcr.evaluate(fx.state, KNOB, hold=False)
        self.assertEqual(pooled["games"], len({e[3] for e in finishes}))
        for t_name, keys in per_table.items():
            self.assertEqual(lcr.evaluate(fx.state, KNOB, tables=[t_name], hold=False)["games"], len(keys), t_name)
        self.assertLess(pooled["games"], sum(len(v) for v in per_table.values()), "a game with points in two tables counts once")
        with self.assertRaises(ValueError):
            lcr.evaluate(fx.state, KNOB, tables=sorted(per_table))
        report("K1/K2: pooled games %d; per table %s" % (pooled["games"], {t: len(v) for t, v in sorted(per_table.items())}))


class Budgets(unittest.TestCase):
    """K4: the work per game (CouncilState.ops) and the side-file bytes are asserted; the wall clock is reported only."""

    def test_side_file_bytes_and_per_game_operations(self):
        fx = run_fixture("b", SEEDS[0])["fixture"]
        text = lcr.state_to_text(fx.state)
        size = len(text.encode("utf-8"))
        ks = fx.state.knob(KNOB)
        report("Budget: side file %.2f MB for P5-b seed 1 (%d 6v6 games, %d groups, %d cells, %d scopes)" % (
            size / 1e6, fx.t, len(ks.groups), sum(len(gs.cells) for gs in ks.groups.values()), len(ks.tables[fla.ANY].all)))
        self.assertLess(size, 50 * 10 ** 6)
        per_game = []
        t0 = time.perf_counter()
        for _ in range(100):
            before = fx.state.ops
            fx.step()
            per_game.append(fx.state.ops - before)
        game_seconds = (time.perf_counter() - t0) / 100
        t1 = time.perf_counter()
        lcr.evaluate(fx.state, KNOB)
        lcr.diagnostics(fx.state, KNOB)
        eval_seconds = time.perf_counter() - t1
        report("Budget (K4): ops per 12-seat game over 100 games: max %d, mean %.1f (bound %d); wall clock, reported only: %.4f s per game,"
               " %.2f s for one evaluation + N1 rows" % (max(per_game), sum(per_game) / 100, OPS_PER_SEAT * 12, game_seconds, eval_seconds))
        self.assertGreater(min(per_game), 0)
        self.assertLessEqual(max(per_game), OPS_PER_SEAT * 12)
        groups = len(ks.groups)
        self.assertLessEqual(len(ks.markers), groups * lcr.H)
        for gs in ks.groups.values():
            self.assertLessEqual(len(gs.ring), lcr.H)
            self.assertLessEqual(len(gs.adm), lcr.K_ADMIT)

    def test_bin_denominators_per_cell_stay_bounded(self):
        """Fable H2 (c682d079): the exact bins are keyed by the denominator W x WF^2 with W = 720720 k / n, so their number per cell depends on
        the group-size combinations, never on the game count. Asserted on P5-b (<= DEN_BINS_PER_CELL); the mixed lobby (1v1 .. 6v6 per game)
        is reported, and its bound is set from the slot-word run."""
        def widest(name):
            fx = run_fixture(name, SEEDS[0])["fixture"]
            ks = fx.state.knob(KNOB)
            sizes = [len(cell[2]) for gs in ks.groups.values() for cell in gs.cells.values()]
            return (max(sizes) if sizes else 0), len(sizes), fx.t
        b_max, b_cells, b_games = widest("b")
        l_max, l_cells, l_games = widest("lobby")
        report("Budget (H2): bin denominators per cell: P5-b max %d over %d cells (%d games, bound %d); mixed lobby max %d over %d cells"
               " (%d games, reported only)" % (b_max, b_cells, b_games, DEN_BINS_PER_CELL, l_max, l_cells, l_games))
        self.assertLessEqual(b_max, DEN_BINS_PER_CELL)


if __name__ == "__main__":
    started = time.perf_counter()
    program = unittest.main(exit=False, verbosity=2)
    print("\n".join(REPORT))
    print("total runtime %.1f s" % (time.perf_counter() - started))
    sys.exit(0 if program.result.wasSuccessful() else 1)
