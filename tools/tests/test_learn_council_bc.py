"""LEARN_COUNCIL step 6: B (regularised log-space joint fit) and C (the ring bank) in tools/ai/learn_council_bc.py.

Spec: fleet pending/LEARN_COUNCIL_01_DESIGN_02.md sections 4.1, 4.4, 4.5, 4.6 (P1-a/b/c), 6 (C's bank tests), 10 step 6 (Bareiss, ring
bank, the B non-collapse test on a confounded fixture, balanced-fixture sanity); LEARN_COUNCIL_01_DESIGN_01.md 5.2 / 5.3; contract 13;
addendum 01 ruling 3 and section 6 (P1-b: B from games 1-15, C from a ring of games 1-40).

Driver fixtures run the REAL fit_learn_all.apply_game through learn_council_bc.apply_game_bc (which calls
learn_council_resp.apply_game_council exactly once): A4 is played and steps by today's rule, one seat per game unless stated, integer LCG
noise. Every played value is A's pre-game resolve (learn_council_resp.fitter_value), recorded with read = true, events = 1,
value_changed = false, clamp_hit = false.

kappa: learn_council_resp holds every verdict (MEASURE_HOLD), so kappa "from the model" is unmeasured and B and C abstain
(test_b_and_c_abstain_by_default_and_still_learn_every_game pins that). Every test that needs a B or C value FORCES kappa, named in its
docstring: KAPPA_TRUE (2500) for the response-model fixtures, 1000 for the P1-b start-invariance run and the core fixtures.
Run: python -I tools/tests/test_learn_council_bc.py
"""
import json
import os
import re
import sys
import unittest
from fractions import Fraction

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
sys.path.insert(0, HERE)
import fit_learn_all as fla  # noqa: E402
import learn_council_kit as kit  # noqa: E402
import learn_council_resp as lcr  # noqa: E402
import learn_council_r as lr  # noqa: E402
import learn_council_bc as bc  # noqa: E402

KNOB = "wave_role.frontline"
ANY = fla.ANY
MICRO = 10 ** 6
KAPPA_TRUE = 2500
SEEDS = tuple(range(1, 21))
CONTRACT1 = (("m", 0, 1000, 0),)  # phi = the feature value in permille (c = 0, s = 1000)
REPORT = {}


class Lcg:
    """Integer LCG (64-bit state, 31-bit outputs). normal_pm: Irwin-Hall sum of 12 uniforms (sd 1, bounded at 6 sd), scaled to permille."""
    M = 1 << 64

    def __init__(self, seed):
        self.x = (seed * 0x9E3779B97F4A7C15 + 0x632BE59BD9B4E019) % self.M

    def next31(self):
        self.x = (6364136223846793005 * self.x + 1442695040888963407) % self.M
        return self.x >> 33

    def below(self, n):
        return self.next31() % n

    def signed_bits(self, bits):
        value = 0
        for _ in range(bits // 31 + 1):
            value = (value << 31) | self.next31()
        return value % (1 << bits) - (1 << (bits - 1))

    def normal_pm(self, sd_pm):
        total = sum(self.next31() % 1000000 for _ in range(12)) - 6000000
        return kit.round_half_away(sd_pm * total, 1000000)


def clip_pm(value):
    return max(-1000, min(1000, value))


def mk_seat(own, enemy, sigma, value, personality=None, seat_id="s1", style=None, events=1, read=True, phi=None, enemies=None,
            main=None):
    if enemies is None:
        enemies = [(enemy, 1)]
    if main is None:
        main = enemy
    recorded = value is not None
    return lcr.CouncilSeat(personality, own, enemies, main, style, sigma / 1000.0, seat_id=seat_id, events=events, read=read,
                           value=value, value_changed=False if recorded else None, clamp_hit=False if recorded else None,
                           map_features=None if phi is None else [{"value": p, "present": True} for p in phi])


def duel_ctx(own, enemy, style=None, phi=()):
    return bc.Context(own, [(enemy, 1)], enemy, style, phi)


class Run:
    """One fitter run: a fla.Table (A optionally started at `start`), the council state and the B/C state of one phi contract."""

    def __init__(self, start=None, contract=()):
        self.table = fla.Table()
        if start is not None:
            axes = fla.Axes()
            axes.global_ = start
            self.table.personalities.setdefault(ANY, {})[KNOB] = axes
        self.cstate = lcr.CouncilState(contract)
        self.state = bc.BCState.for_council(self.cstate)
        self.t = 0

    def value(self, own, enemy, personality=None, style=None, enemies=None, main=None):
        probe = mk_seat(own, enemy, 0, None, personality=personality, style=style, enemies=enemies, main=main)
        return lcr.fitter_value(self.table, KNOB, probe)

    def game(self, seats):
        self.t += 1
        return bc.apply_game_bc(self.state, self.cstate, self.table, "g%05d" % self.t, KNOB, seats, seq=self.t)

    def duel(self, own, enemy, theta, kappa_true=KAPPA_TRUE, lcg=None, sd=0):
        """One seat at A's pre-game value v; sigma = clip(kappa_true x ln(theta / v) + noise). Returns (v, sigma)."""
        v = self.value(own, enemy)
        raw = kit.round_half_away(kappa_true * (kit.ln_micro(theta) - kit.ln_micro(v)), MICRO)
        sigma = clip_pm(raw + (lcg.normal_pm(sd) if lcg is not None else 0))
        self.game([mk_seat(own, enemy, sigma, v)])
        return v, sigma

    def text(self):
        return bc.bc_state_to_text(self.state)

    def entry(self, table_name=ANY):
        return self.state.entries[(KNOB, table_name)]


MIX_SPECS = ((None, "f1", [("e1", 1), ("e2", 1)], "e1", "s1", "a"),
             ("rush", "f2", [("e2", 2)], "e2", None, "b"),
             (None, "f3", [("e1", 1), (None, 1)], "e1", "s2", "c"),
             ("rush", "f1", [("e3", 1)], "", None, "d"))


def mix_game(run, lcg, reverse=False):
    """Four seats: two tables (any, rush), three own factions, team enemies, a weight without a faction, a seat without a main target."""
    phi = None
    if run.state.d:
        phi = (lcg.below(3) * 1000 - 1000,)
    seats = []
    for (pers, own, enemies, main, style, sid) in MIX_SPECS:
        sigma = lcg.below(1601) - 800
        probe = mk_seat(own, None, 0, None, personality=pers, style=style, enemies=enemies, main=main)
        v = lcr.fitter_value(run.table, KNOB, probe)
        seats.append(mk_seat(own, None, sigma, v, personality=pers, seat_id=sid, style=style, enemies=enemies, main=main, phi=phi))
    if reverse:
        seats.reverse()
    run.game(seats)


def frac_solve(matrix, rhs):
    """Reference: exact Gauss-Jordan over Fraction (first nonzero pivot). None when singular."""
    n = len(matrix)
    aug = [[Fraction(v) for v in row] + [Fraction(b)] for row, b in zip(matrix, rhs)]
    for c in range(n):
        pivot = next((r for r in range(c, n) if aug[r][c] != 0), None)
        if pivot is None:
            return None
        aug[c], aug[pivot] = aug[pivot], aug[c]
        p = aug[c][c]
        aug[c] = [v / p for v in aug[c]]
        for r in range(n):
            if r != c and aug[r][c] != 0:
                f = aug[r][c]
                aug[r] = [a - f * b for a, b in zip(aug[r], aug[c])]
    return [aug[i][n] for i in range(n)]


def frac_det(matrix):
    n = len(matrix)
    a = [[Fraction(v) for v in row] for row in matrix]
    det = Fraction(1)
    for c in range(n):
        pivot = next((r for r in range(c, n) if a[r][c] != 0), None)
        if pivot is None:
            return Fraction(0)
        if pivot != c:
            a[c], a[pivot] = a[pivot], a[c]
            det = -det
        det *= a[c][c]
        for r in range(c + 1, n):
            f = a[r][c] / a[c][c]
            a[r] = [x - f * y for x, y in zip(a[r], a[c])]
    return det


def within_pct(a, b, pct):
    """|a - b| <= pct % of the smaller of the two (strict, symmetric)."""
    return abs(a - b) * 100 <= pct * min(a, b)


def report(name, value):
    REPORT[name] = value


def tearDownModule():
    sys.stdout.write("\nB/C REPORT\n" + json.dumps(REPORT, indent=1, sort_keys=True) + "\n")


# ---------------------------------------------------------------- Bareiss

class TestBareiss(unittest.TestCase):
    def test_bareiss_equals_fraction_gauss_on_random_integer_systems(self):
        lcg = Lcg(11)
        solved = 0
        for trial in range(300):
            n = 1 + trial % 8
            bits = (5, 12, 64)[trial % 3]
            matrix = [[lcg.signed_bits(bits) for _ in range(n)] for _ in range(n)]
            rhs = [lcg.signed_bits(bits) for _ in range(n)]
            got = bc.bareiss_solve(matrix, rhs)
            ref = frac_solve(matrix, rhs)
            if ref is None:
                self.assertIsNone(got, (matrix, rhs))
                continue
            nums, det = got
            self.assertGreater(det, 0)
            self.assertEqual([Fraction(v, det) for v in nums], ref, (matrix, rhs))
            self.assertEqual(Fraction(det), abs(frac_det(matrix)), "det = |det(matrix)|")
            solved += 1
        self.assertGreater(solved, 250)
        report("Bareiss: random systems solved and equal to Fraction Gauss", solved)

    def test_singular_systems_and_a_pivot_swap(self):
        self.assertIsNone(bc.bareiss_solve([[1, 2], [2, 4]], [3, 6]))
        self.assertIsNone(bc.bareiss_solve([[0, 0], [0, 0]], [0, 0]))
        self.assertIsNone(bc.bareiss_solve([[1, 2, 3], [4, 5, 6], [5, 7, 9]], [1, 1, 1]))
        self.assertEqual(bc.bareiss_solve([[0, 1], [1, 0]], [2, 3]), ([3, 2], 1))
        nums, det = bc.bareiss_solve([[2, 1], [1, 3]], [1, 2])
        self.assertEqual([Fraction(v, det) for v in nums], [Fraction(1, 5), Fraction(3, 5)])
        with self.assertRaises(ValueError):
            bc.bareiss_solve([[1.0]], [1])
        with self.assertRaises(ValueError):
            bc.bareiss_solve([], [])

    def test_b_fit_equals_the_fraction_solve_of_its_own_system(self):
        """The driver's sums, kappa FORCED to KAPPA_TRUE: b_fit's exact solution equals the Fraction solve of the same system."""
        run = Run(contract=CONTRACT1)
        lcg = Lcg(3)
        for _ in range(30):
            mix_game(run, lcg)
        bs = run.entry().b
        fit = bc.b_fit(bs, KAPPA_TRUE)
        self.assertIsNone(fit["reason"])
        active = fit["active"]
        ridge = bc.B_LAMBDA_MICRO * lcr.OMEGA_LCM
        matrix = [[KAPPA_TRUE * (bs.xx.get((a, b) if a <= b else (b, a), 0) + (ridge if a == b and a != bc.INTERCEPT else 0))
                   for b in active] for a in active]
        rhs = [1000 * (KAPPA_TRUE * bs.xx_x.get(a, 0) + MICRO * bs.xs.get(a, 0)) for a in active]
        self.assertEqual([Fraction(v, fit["det"]) for v in fit["nums"]], frac_solve(matrix, rhs))
        self.assertEqual(fit["beta"], {a: kit.round_half_away(v, fit["det"]) for a, v in zip(active, fit["nums"])})


# ---------------------------------------------------------------- the common loss (4.1)

class TestCommonLoss(unittest.TestCase):
    def test_golden_rows(self):
        self.assertEqual(bc.predicted_signal(500, 2000, 1000, 0), 500)
        self.assertEqual(bc.row_loss(500, 2000, 1000, 0), 250000)
        self.assertEqual(bc.predicted_signal(0, 1000, 2000, 0), -693)  # LnMicro(2000) = 693147
        self.assertEqual(bc.row_loss(0, 1000, 2000, 0), 480249)
        self.assertEqual(bc.row_loss(1000, 1000, 2000, 0), 307 * 307)  # saturated +: r = 307 > 0 counts
        self.assertEqual(bc.row_loss(1000, 1000, 4000, 0), 0)  # saturated +: r = -386 < 0 is free (a bound)
        self.assertEqual(bc.row_loss(-1000, 1000, 500, 0), 307 * 307)
        self.assertEqual(bc.row_loss(-1000, 1000, 250, 0), 0)
        with self.assertRaises(ValueError):
            bc.row_loss(0, 1000, 20001, 0)
        with self.assertRaises(ValueError):
            bc.row_loss(0, 999, 1000, 0)

    def test_the_champion_that_was_played_scores_sigma_squared(self):
        for v in (300, 1000, 5000):
            for sigma in (-1000, -400, 0, 650, 1000):
                self.assertEqual(bc.row_loss(sigma, KAPPA_TRUE, v, kit.ln_micro(v)), sigma * sigma)
        rows = [(1000, 300), (1200, -1000)]
        self.assertEqual(bc.summed_loss(rows, KAPPA_TRUE, lambda v, _p: v), 300 * 300 + 1000 * 1000)


# ---------------------------------------------------------------- B

class TestB(unittest.TestCase):
    def test_columns_golden(self):
        ctx = bc.Context("f1", [("e1", 1), ("e2", 2), (None, 1)], "e1", "s", (0, 1500))
        self.assertEqual(bc.b_columns(ctx), {("1",): 1000, ("own", "f1"): 1000, ("enemy", "e1"): 625, ("enemy", "e2"): 250,
                                             ("style", "s"): 1000, ("phi", "01"): 1500, ("pair", "f1", "e1"): 625,
                                             ("pair", "f1", "e2"): 250})
        ctx = bc.Context("f1", [("e1", 1), ("e2", 2)])
        self.assertEqual(bc.b_columns(ctx), {("1",): 1000, ("own", "f1"): 1000, ("enemy", "e1"): 333, ("enemy", "e2"): 667,
                                             ("pair", "f1", "e1"): 333, ("pair", "f1", "e2"): 667})
        self.assertEqual(bc.b_columns(bc.Context(None, [], "e9")), {("1",): 1000, ("enemy", "e9"): 1000})

    def test_a_planted_log_linear_theta_is_recovered(self):
        """Noise-free core fixture, kappa FORCED to 1000 and a ridge of 1 micro game-equivalent (lambda_micro=1, this check only):
        z = x + 1000 sigma equals the planted ln theta exactly on every row, so B's prediction equals it up to the stated integer roundings
        (beta to integers, the final division by 1000), and the unrounded solution is within 1 micro-log."""
        state = bc.BCState(CONTRACT1)
        bs = state.entry(KNOB, ANY).b
        own = {"f1": kit.ln_micro(1200), "f2": kit.ln_micro(900)}
        enemy = {"e1": kit.ln_micro(1100), "e2": kit.ln_micro(950)}
        slope = 40000  # micro-log per normalised map unit
        ctxs = [duel_ctx(o, e, None, (m,)) for o in sorted(own) for e in sorted(enemy) for m in (-1000, 0, 1500)]

        def planted(ctx):
            return own[ctx.own] + enemy[ctx.main] + kit.round_half_away(slope * ctx.phi[0], 1000)

        lcg = Lcg(7)
        for _ in range(60):
            rows = []
            for ctx in ctxs:
                sigma = lcg.below(1801) - 900
                rows.append((ctx, planted(ctx) - 1000 * sigma, sigma))
            bc.b_add_rows(state, bs, rows, lcr.OMEGA_LCM // len(rows))
        fit = bc.b_fit(bs, 1000, lambda_micro=1)
        self.assertIsNone(fit["reason"])
        worst = 0
        for ctx in ctxs:
            cols = bc.b_columns(ctx)
            bound = sum(abs(cols[a]) for a in fit["active"] if a in cols) // 2000 + 1
            u = bc.b_log_value(fit, ctx)
            self.assertLessEqual(abs(u - planted(ctx)), bound, ctx)
            self.assertEqual(bc.b_value(fit, ctx), fla.clamp_store(kit.exp_permille(u)))
            exact = sum(Fraction(n, fit["det"]) * cols.get(a, 0) for a, n in zip(fit["active"], fit["nums"])) / 1000
            self.assertLess(abs(exact - planted(ctx)), 1, ctx)
            worst = max(worst, abs(u - planted(ctx)))
        report("B planted theta: worst |u - planted| micro-log", worst)

    def test_a_pair_enters_the_solve_after_n_int_distinct_games(self):
        state = bc.BCState()
        bs = state.entry(KNOB, ANY).b
        ctx = duel_ctx("f1", "e1")
        pair = ("pair", "f1", "e1")
        for g in range(1, 11):
            bc.b_add_rows(state, bs, [(ctx, 1000 * g, 100), (ctx, -500, -50)], lcr.OMEGA_LCM // 2)  # two rows, one distinct game
            self.assertEqual(bs.pairs[pair], g)
            fit = bc.b_fit(bs, 1000)
            self.assertEqual(pair in fit["active"], g >= bc.B_N_INT)

    def test_column_caps_bound_the_statistics(self):
        state = bc.BCState()
        bs = state.entry(KNOB, ANY).b
        for o in range(9):
            for e in range(8):
                bc.b_add_rows(state, bs, [(duel_ctx("o%d" % o, "x%d" % e), 0, 0)], lcr.OMEGA_LCM)
        self.assertEqual((bs.kind_count("own"), bs.kind_count("enemy"), bs.kind_count("pair"), bs.col_cap), (9, 8, 64, 8))
        for o in range(9, 30):
            bc.b_add_rows(state, bs, [(duel_ctx("o%d" % o, "x0"), 0, 0)], lcr.OMEGA_LCM)
        self.assertEqual((bs.kind_count("own"), bs.kind_count("pair"), bs.col_cap), (16, 64, 8 + 7 + 28))
        self.assertLessEqual(len(bs.cols), bc.B_MAX_COLUMNS)
        self.assertLessEqual(len(bs.xx), bc.B_MAX_COLUMNS * (bc.B_MAX_COLUMNS + 1) // 2)
        self.assertEqual(set(bs.pairs), {c for c in bs.cols if c[0] == "pair"})

    def test_the_trace_names_what_a_cap_refused(self):
        """Fable N4 (12-19): a cap refusal is named in the DEV trace, not only counted. 16 own factions fill the own cap; the 17th game's
        own column and its pair (which needs the own column) are refused and named; the row still enters on its other columns."""
        run = Run()
        for i in range(16):
            run.duel("o%02d" % i, "e1", 1500)
        v = run.value("o16", "e1")
        trace = []
        bc.apply_game_bc(run.state, run.cstate, run.table, "g-cap", KNOB, [mk_seat("o16", "e1", 300, v)], seq=17, trace=trace)
        caps = [t for t in trace if t[0] == "b_col_cap"]
        self.assertEqual(caps, [("b_col_cap", "g-cap", ANY, ('["own","o16"]', '["pair","o16","e1"]'))])
        self.assertEqual((run.entry().b.col_cap, run.entry().b.games), (2, 17))

    def test_new_columns_of_one_game_never_depend_on_row_order(self):
        rows = [(duel_ctx("o%02d" % i, "x0"), 0, 0) for i in range(20)]
        texts = []
        for order in (rows, list(reversed(rows))):
            state = bc.BCState()
            bc.b_add_rows(state, state.entry(KNOB, ANY).b, order, lcr.OMEGA_LCM // 20)
            texts.append(bc.bc_state_to_text(state))
        self.assertEqual(texts[0], texts[1])

    def test_non_collapse_on_a_confounded_fixture(self):
        """Design 01 2.1 / design 02 10 step 6, kappa FORCED to KAPPA_TRUE (B's value and the loss): theta depends on the own faction only
        (f1 1500, f2 700); games 1-100 pair f1 with e1 and f2 with e2 (confounded), games 101-200 play the cross contexts. A's product form
        split the effect between F and E, so it is far off at the cross contexts; B's joint fit separates it from the first cross rows.
        Prequential: B before each game, scored on every row where B does not abstain; A's loss there is sum sigma^2."""
        run = Run()
        theta = {"f1": 1500, "f2": 700}
        phases = ((("f1", "e1"), ("f2", "e2")), (("f1", "e2"), ("f2", "e1")))
        loss_a = loss_b = rows = 0
        for g in range(200):
            own, enemy = phases[g // 100][g % 2]
            v = run.value(own, enemy)
            sigma = clip_pm(kit.round_half_away(KAPPA_TRUE * (kit.ln_micro(theta[own]) - kit.ln_micro(v)), MICRO))
            res = bc.evaluate_b(run.state, KNOB, ANY, duel_ctx(own, enemy), KAPPA_TRUE)
            if res["value"] is not None:
                x = kit.ln_micro(v)
                loss_a += bc.row_loss(sigma, KAPPA_TRUE, v, x)
                loss_b += bc.row_loss(sigma, KAPPA_TRUE, res["value"], x)
                rows += 1
            run.game([mk_seat(own, enemy, sigma, v)])
        self.assertEqual(rows, 200 - bc.B_MIN_GAMES)
        self.assertLess(loss_b, loss_a)
        report("B non-collapse: loss_B / loss_A (permille^2) over %d rows" % rows, [loss_b, loss_a])

    def test_balanced_main_effects_fixture_b_comes_close_to_a(self):
        """Design 01 2.1 sanity, kappa FORCED to KAPPA_TRUE: four contexts in round robin, ln theta additive in own and enemy (1320, 1140,
        990, 855 = 1000 x {1.2, 0.9} x {1.1, 0.95}); after 400 games A has converged and B agrees with A within 2 % everywhere."""
        run = Run()
        theta = {("f1", "e1"): 1320, ("f1", "e2"): 1140, ("f2", "e1"): 990, ("f2", "e2"): 855}
        order = sorted(theta)
        for g in range(400):
            own, enemy = order[g % 4]
            run.duel(own, enemy, theta[(own, enemy)])
        out = {}
        for (own, enemy) in order:
            a = run.value(own, enemy)
            res = bc.evaluate_b(run.state, KNOB, ANY, duel_ctx(own, enemy), KAPPA_TRUE)
            self.assertIsNotNone(res["value"], res)
            self.assertLessEqual(abs(kit.ln_micro(res["value"]) - kit.ln_micro(a)), 20000, (own, enemy, a, res["value"]))
            self.assertTrue(within_pct(res["value"], theta[(own, enemy)], 2))
            out["%s/%s" % (own, enemy)] = [a, res["value"]]
        report("B balanced sanity: [A, V_B] per context", out)

    def test_b_abstain_reasons(self):
        """kappa from the model (held: unmeasured), then FORCED to KAPPA_TRUE for the floors."""
        run = Run()
        for _ in range(19):
            run.duel("f1", "e1", 1500)
        ctx = duel_ctx("f1", "e1")
        res = bc.evaluate(run.state, KNOB, ANY, ctx, cstate=run.cstate)
        self.assertIsNone(res["kappa"])
        self.assertEqual(res["b"]["reason"], "kappa_unmeasured")
        self.assertEqual(bc.evaluate_b(run.state, KNOB, ANY, ctx, KAPPA_TRUE)["reason"], "min_games")
        run.duel("f1", "e1", 1500)
        self.assertIsNotNone(bc.evaluate_b(run.state, KNOB, ANY, ctx, KAPPA_TRUE)["value"])
        self.assertEqual(bc.evaluate_b(run.state, KNOB, "rush", ctx, KAPPA_TRUE)["reason"], "no_rows")
        state = bc.BCState(CONTRACT1)
        res = bc.evaluate_b(state, KNOB, ANY, duel_ctx("f1", "e1", None, None), None)
        self.assertEqual(res["reasons"], ["kappa_unmeasured", "no_rows", "no_phi"])
        self.assertEqual(bc.b_fit(bc.BStats(), 1000)["reason"], "no_rows")


# ---------------------------------------------------------------- C

class TestC(unittest.TestCase):
    def test_label_kernel_and_distance_golden(self):
        self.assertEqual(bc.c_label(1000, 1000, 20000), 1051)  # ExpPermille(50000) = 1051
        self.assertEqual(bc.c_label(2000, -1000, 1000), 736)  # ExpPermille(-10^6) = 368
        self.assertEqual(bc.c_label(1234, 0, 5000), 1234)
        self.assertEqual(bc.c_label(20000, 1000, 1000), 20000)  # clamped
        self.assertEqual(bc.c_label(50, -1000, 1000), 50)  # clamped
        q = duel_ctx("f1", "e1", None, (0,))
        # Ruling 2 (12-19): k = max(0, 1000 - 1000 x d / h), default h = 2000: d 1000 -> 500, 250 -> 875, 750 -> 625, 1750 -> 125, 1 -> 999.
        cases = ((duel_ctx("f1", "e1", None, (1000,)), 500), (duel_ctx("f2", "e1", None, (0,)), 875), (duel_ctx("f1", "e2", None, (0,)), 875),
                 (duel_ctx("f1", "e1", "s", (0,)), 875), (duel_ctx("f2", "e2", "s", (0,)), 625), (duel_ctx("f2", "e2", "s", (1000,)), 125),
                 (duel_ctx("f1", "e1", None, (1,)), 999), (q, 1000))
        for row, k in cases:
            self.assertEqual(bc.c_kernel(q, row), k, row)
        q2 = bc.Context("f1", [("e1", 1), ("e2", 1)], "e1", None, (0,))
        self.assertEqual(bc.c_distance(q2, q), Fraction(125, 2))  # overlap 3/4: 250 x 1/4
        self.assertEqual(bc.c_kernel(q2, q), 969)  # 1000 x 62.5 / 2000 = 31.25 rounds to 31
        unknown = bc.Context(None, [("e1", 1)], "e1", None, (0,))
        self.assertEqual(bc.c_kernel(q, unknown), 0)
        self.assertEqual(bc.c_kernel(unknown, unknown), 0)
        self.assertEqual(bc.c_kernel(bc.Context("f1", [], None, None, (0,)), q), 0)

    def test_contract_13_toy_is_the_same_kernel_at_h_500(self):
        """Ruling 2 (12-19): one formula; h = 500 gives contract 13's 1000 - 2d and h = 1000 gives 1000 - d. The toy calls the kernel directly:
        evaluate_c refuses h = 500 with the 250 deltas (Q5, Fable C1; next test)."""
        q = duel_ctx("f1", "e1", None, (0,))
        toy = dict(bc.C_PARAMS, h=500)
        unit = dict(bc.C_PARAMS, h=1000)
        for row, d in ((duel_ctx("f2", "e1", None, (0,)), 250), (duel_ctx("f2", "e2", None, (0,)), 500),
                       (duel_ctx("f1", "e1", None, (100,)), 100), (duel_ctx("f2", "e2", "s", (0,)), 750), (q, 0)):
            self.assertEqual(bc.c_distance(q, row, toy), d, row)
            self.assertEqual(bc.c_kernel(q, row, toy), max(0, 1000 - 2 * d), row)
            self.assertEqual(bc.c_kernel(q, row, unit), max(0, 1000 - d), row)

    def test_evaluate_c_refuses_identity_terms_that_reach_h(self):
        """Fable C1 (12-19): rulings 01 Q5 (identities never zero a weight) holds for every parameter set, not only the module constants.
        The Orchestrator's bounds (12-19): h in 1000..8000, every delta in 0..1000."""
        run = Run()
        ctx = duel_ctx("f1", "e1")
        for h, deltas in ((750, (250, 250, 250)), (500, (250, 250, 250)), (1, (0, 0, 1)), (1000, (1000, 0, 0)), (999, (0, 0, 0)),
                          (8001, (0, 0, 0)), (8000, (1001, 0, 0)), (1200, (400, 400, 400))):
            params = dict(bc.C_PARAMS, h=h, delta_f=deltas[0], delta_s=deltas[1], delta_e=deltas[2])
            with self.assertRaises(ValueError, msg=(h, deltas)):
                bc.evaluate_c(run.state, KNOB, ANY, ctx, 1000, params)
        ok = dict(bc.C_PARAMS, h=1000)  # the Orchestrator's minimum (12-19); 250 x 3 < 1000
        self.assertEqual(bc.evaluate_c(run.state, KNOB, ANY, ctx, 1000, ok)["reasons"], ["support", "mass"])

    def test_an_append_on_every_evidence_game_and_eviction_of_exactly_the_lowest_seq(self):
        run = Run()
        previous = run.text()
        for g in range(70):
            run.duel("f1", "e1", 1500)
            text = run.text()
            self.assertNotEqual(text, previous, "P3: the bank (and B) change on every evidence game")
            previous = text
            bank = run.entry().c
            self.assertEqual(len(bank.slots), min(g + 1, bc.BANK_K))
            self.assertEqual([s[0] for s in bank.slots], list(range(max(1, g + 2 - bc.BANK_K), g + 2)))
        self.assertEqual((bank.appended, bank.evicted), (70, 70 - bc.BANK_K))
        self.assertEqual(run.entry().b.games, 70, "eviction never undoes B's sums")

    def test_byte_identical_under_seat_permutation(self):
        a = Run(contract=CONTRACT1)
        b = Run(contract=CONTRACT1)
        la, lb = Lcg(5), Lcg(5)
        for _ in range(80):
            mix_game(a, la)
            mix_game(b, lb, reverse=True)
        self.assertEqual(a.text(), b.text())
        self.assertEqual(fla.write_text(a.table), fla.write_text(b.table))
        self.assertEqual(len(a.entry("rush").c.slots), bc.BANK_K)
        self.assertGreater(len(a.entry(ANY).c.slots[-1][2]), 1)

    def test_an_exact_hold_on_a_no_evidence_game_and_on_a_replay(self):
        run = Run()
        for _ in range(25):
            run.duel("f1", "e1", 1500)
        before = run.text()
        a_before = fla.write_text(run.table)
        v = run.value("f1", "e1")
        for seat in (mk_seat("f1", "e1", 300, v, events=0), mk_seat("f1", "e1", 300, v, read=False)):
            run.game([seat])
            self.assertEqual(run.text(), before)
        self.assertNotEqual(fla.write_text(run.table), a_before, "A's own step still ran on the 0.3 signal")
        bc.apply_game_bc(run.state, run.cstate, run.table, "g%05d" % 10, KNOB, [mk_seat("f1", "e1", 500, v)], seq=run.t + 1)
        self.assertEqual(run.text(), before, "a replayed game id changes nothing")

    def test_eviction_never_changes_a_surviving_contribution(self):
        """kappa FORCED to KAPPA_TRUE (the labels)."""
        run = Run()
        for g in range(bc.BANK_K):
            run.duel(("f1", "f2")[g % 2], "e1", (1500, 800)[g % 2])
        bank = run.entry().c
        q = duel_ctx("f1", "e1")
        before = {t[0]: t for t in bc.c_slot_terms(bank, q, KAPPA_TRUE)}
        run.duel("f1", "e1", 1500)
        after = {t[0]: t for t in bc.c_slot_terms(bank, q, KAPPA_TRUE)}
        self.assertNotIn(1, after)
        self.assertIn(bc.BANK_K + 1, after)
        for seq in range(2, bc.BANK_K + 1):
            self.assertEqual(after[seq], before[seq])

    def test_big_integer_sums_on_golden_cases(self):
        """Exact sums against hand values (kappa FORCED to 1000; sigma 0 so y = v). The worst case of a full ring stays below 2^63
        (addendum 01 N1; Int128 on the C# side is headroom)."""
        state = bc.BCState()
        bank = state.entry(KNOB, ANY).c
        ctx = duel_ctx("f1", "e1")
        for seq, values in ((1, [1200]), (2, [900, 1500]), (3, [20000] * 4)):
            bc.c_admit(state, bank, seq, "g%d" % seq, [("s%d" % i, ctx, v, 0) for i, v in enumerate(values)])
        self.assertEqual(bc.c_slot_terms(bank, ctx, 1000),
                         [(1, 720720000, 864864000000), (2, 720720000, 864864000000), (3, 720720000, 14414400000000)])
        res = bc.evaluate_c(state, KNOB, ANY, ctx, 1000)
        self.assertEqual((res["value"], res["support"], res["mass_milli"]), (4880, 3, 3000))  # (2 x 1000 + 1200 + 1200 + 20000) / 5

        state = bc.BCState()
        bank = state.entry(KNOB, ANY).c
        for seq in range(1, bc.BANK_K + 1):
            bc.c_admit(state, bank, seq, "w%d" % seq, [("s%02d" % i, ctx, 20000, 0) for i in range(16)])
        terms = bc.c_slot_terms(bank, ctx, 1000)
        weighted = sum(t[2] for t in terms)
        self.assertEqual(weighted, 922521600000000)
        self.assertLess(weighted + bc.C_TAU_PM * lcr.OMEGA_LCM * bc.C_V_PRIOR, 2 ** 63)
        self.assertEqual(bc.evaluate_c(state, KNOB, ANY, ctx, 1000)["value"], 19424)  # (2000 + 64 x 20000) / 66 = 19424.24
        bc.c_admit(state, bank, bc.BANK_K + 1, "w%d" % (bc.BANK_K + 1), [("s00", ctx, 1000, 0)])
        self.assertEqual(bank.slots[0][0], 2)

    def test_c_abstain_floors(self):
        """kappa FORCED to 1000 unless the case is the unmeasured one."""
        state = bc.BCState()
        bank = state.entry(KNOB, ANY).c
        ctx = duel_ctx("f1", "e1")
        far = duel_ctx("f2", "e2", "s9")  # own, style and enemy differ: d = 750, k = 1000 - 1000 x 750 / 2000 = 625 (never a filter)
        for seq in (1, 2):
            bc.c_admit(state, bank, seq, "g%d" % seq, [("s1", ctx, 1200, 0)])
        self.assertEqual(bc.evaluate_c(state, KNOB, ANY, ctx, 1000)["reasons"], ["support"])
        bc.c_admit(state, bank, 3, "g3", [("s1", ctx, 1200, 0)])
        self.assertEqual(bc.evaluate_c(state, KNOB, ANY, ctx, 1000)["value"], 1120)  # (2 x 1000 + 3 x 1200) / 5
        res = bc.evaluate_c(state, KNOB, ANY, far, 1000)
        self.assertEqual((res["reasons"], res["support"], res["mass_milli"]), (["mass"], 3, 1875))
        for seq in range(4, 9):
            bc.c_admit(state, bank, seq, "g%d" % seq, [("s1", ctx, 1200, 0)])
        self.assertEqual(bc.evaluate_c(state, KNOB, ANY, far, 1000)["value"], 1143)  # (2 x 1000 + 8 x 0.625 x 1200) / (2 + 5) = 1142.86
        self.assertEqual(bc.evaluate_c(state, KNOB, ANY, ctx, 1000)["value"], 1160)
        for unknown in (bc.Context(None, [("e1", 1)], "e1"), bc.Context("f1"), duel_ctx("f1", "e1", None, None)):
            self.assertEqual(bc.evaluate_c(state, KNOB, ANY, unknown, 1000)["reasons"], ["unknown_context"])
        res = bc.evaluate_c(state, KNOB, ANY, ctx, None)
        self.assertEqual((res["reasons"], res["value"], res["support"], res["mass_milli"]), (["kappa_unmeasured"], None, 8, 8000))
        self.assertEqual(bc.evaluate_c(state, KNOB, "rush", ctx, 1000)["reasons"], ["support", "mass"])

    def test_a_falling_seq_is_refused_before_a_steps(self):
        run = Run()
        run.duel("f1", "e1", 1500)
        a_before = fla.write_text(run.table)
        before = run.text()
        v = run.value("f1", "e1")
        with self.assertRaises(ValueError):
            bc.apply_game_bc(run.state, run.cstate, run.table, "late", KNOB, [mk_seat("f1", "e1", 200, v)], seq=0)
        self.assertEqual((fla.write_text(run.table), run.text()), (a_before, before))


# ---------------------------------------------------------------- the driver, defaults, diagnostics

class TestDriver(unittest.TestCase):
    def test_one_fitter_step_per_game_also_composed_with_r(self):
        run = Run()
        rstate = lr.RState.for_council(run.cstate)
        calls = []
        original = fla.apply_game

        def counting(table, game_id, knob, seats, sink=None):
            calls.append(game_id)
            return original(table, game_id, knob, seats, sink=sink)

        fla.apply_game = counting
        try:
            for g in range(1, 4):
                v = run.value("f1", "e1")
                seats = [mk_seat("f1", "e1", 400, v)]
                gid = "r%d" % g
                bc.apply_game_bc(run.state, run.cstate, run.table, gid, KNOB, seats, seq=g,
                                 step=lambda: lr.apply_game_r(rstate, run.cstate, run.table, gid, KNOB, seats, seq=g))
        finally:
            fla.apply_game = original
        self.assertEqual(calls, ["r1", "r2", "r3"])
        self.assertEqual(run.entry().b.games, 3)
        self.assertEqual(len(run.entry().c.slots), 3)

    def test_one_evidence_rule(self):
        """Fable N1 (12-19): learn_council_r and learn_council_bc use learn_council_resp's evidence rule, the one copy."""
        self.assertIs(lr.is_evidence, lcr.is_evidence)
        source = open(os.path.join(HERE, "..", "ai", "learn_council_bc.py"), encoding="utf-8").read()
        self.assertIn("lcr.is_evidence(seats, valid)", source)
        self.assertNotIn("a_only_evidence", source)

    def test_a_step_that_does_not_apply_the_game_is_refused_and_b_c_hold(self):
        """Fable N2 (12-19): B and C commit on the plan's verdict, so a caller step that skips the game is a ValueError, not a drift."""
        run = Run()
        run.duel("f1", "e1", 1500)
        before = run.text()
        v = run.value("f1", "e1")
        seats = [mk_seat("f1", "e1", 400, v)]
        with self.assertRaises(ValueError):
            bc.apply_game_bc(run.state, run.cstate, run.table, "skipped", KNOB, seats, seq=2, step=lambda: False)
        self.assertEqual(run.text(), before)

    def test_seventeen_rows_use_integer_omega_and_log_the_remainder(self):
        """Ruling 5 (12-19): omega = 720720 // rows; above 16 rows the remainder is counted (DEV) and one game weighs within rows of
        720720. 17 rows: omega = 42395, remainder = 720720 - 17 x 42395 = 5."""
        run = Run()
        rows = []
        for i in range(17):
            seat = mk_seat("f1", "e1", 300, 1000, seat_id="s%02d" % i)
            rows.append(bc.row_of(run.state, seat))
        self.assertNotIn(None, rows)
        bc._commit(run.state, KNOB, {"game_id": "g1", "steps": [(ANY, rows, 1)]})
        entry = run.entry()
        omega = bc.OMEGA_LCM // 17
        self.assertEqual((omega, bc.OMEGA_LCM - 17 * omega), (42395, 5))
        self.assertEqual((entry.b.wide_games, entry.b.omega_remainder), (1, 5))
        self.assertLessEqual(bc.OMEGA_LCM - 17 * omega, 17)
        self.assertEqual(entry.b.games, 1)
        self.assertEqual(len(entry.c.slots), 1)
        self.assertEqual(len(entry.c.slots[0][2]), 17)
        terms = bc.c_slot_terms(entry.c, duel_ctx("f1", "e1"), None)
        self.assertEqual(terms[0][1], omega * 17 * 1000)  # every row at d = 0: the slot weighs 720720 - 5 milli-games x 1000
        bc._commit(run.state, KNOB, {"game_id": "g2", "steps": [(ANY, rows[:16], 2)]})
        self.assertEqual((entry.b.wide_games, entry.b.omega_remainder), (1, 5))  # 16 rows divide 720720: nothing logged

    def test_b_and_c_abstain_by_default_and_still_learn_every_game(self):
        """Addendum 01 ruling 3 with today's MEASURE_HOLD: kappa from the model is unmeasured, B and C abstain, every evidence game adds."""
        run = Run()
        for _ in range(30):
            run.duel("f1", "e1", 1500)
        res = bc.evaluate(run.state, KNOB, ANY, duel_ctx("f1", "e1"), cstate=run.cstate)
        self.assertIsNone(res["kappa"])
        self.assertEqual((res["b"]["reason"], res["c"]["reason"]), ("kappa_unmeasured", "kappa_unmeasured"))
        self.assertEqual((run.entry().b.games, len(run.entry().c.slots), res["c"]["support"]), (30, 30, 30))

    def test_rows_need_the_played_value_and_the_step_3_fields(self):
        run = Run()
        v = run.value("f1", "e1")
        seats = [mk_seat("f1", "e1", 300, v, seat_id="a"),
                 mk_seat("f1", "e1", 300, None, seat_id="b"),  # no played value: A-only
                 mk_seat("f1", "e1", 300, v, seat_id="c", events=0),  # saw nothing (I1)
                 lcr.CouncilSeat(None, "f1", [("e1", 1)], "e1", None, 0.3, seat_id="d", events=1, read=True, value=v,
                                 value_changed=True, clamp_hit=False)]
        run.game(seats)
        slot = run.entry().c.slots[0]
        self.assertEqual([r[0] for r in slot[2]], ["a"])
        self.assertEqual(run.entry().b.rows, 1)

    def test_diagnostics_rows(self):
        """kappa FORCED to KAPPA_TRUE."""
        run = Run()
        for _ in range(25):
            run.duel("f1", "e1", 1500)
        rows = bc.diagnostics(run.state, KNOB, [duel_ctx("f1", "e1"), bc.Context(None)], kappa_used=KAPPA_TRUE)
        self.assertEqual([(r["table"], r["context"]) for r in rows], [(ANY, 0), (ANY, 1)])
        self.assertIsNotNone(rows[0]["b_value"])
        self.assertIsNotNone(rows[0]["c_value"])
        self.assertEqual(rows[1]["c_reason"], "unknown_context")  # B has no unknown-context floor: its level answers there
        text = bc.diagnostics_jsonl(run.state, KNOB, [duel_ctx("f1", "e1")], kappa_used=KAPPA_TRUE)
        self.assertEqual(json.loads(text.splitlines()[0])["b_games"], 25)


# ---------------------------------------------------------------- P1 (design 02 4.6, addendum 01 section 6)

def p1_rows(seed, sd):
    """P1-a fixture: theta = 1500, A from 1000, sigma = clip(2.5 ln(1500 / v) + noise) over 50 games. Returns [(v, sigma)]."""
    run = Run()
    lcg = Lcg(seed) if sd else None
    rows = []
    for _ in range(50):
        rows.append(run.duel("f1", "e1", 1500, KAPPA_TRUE, lcg, sd))
    return rows


def p1_loss(rows, expert):
    return bc.summed_loss(rows, KAPPA_TRUE, lambda v, _p: v if expert is None else expert)


def p1b_values(start, kappa_true):
    """B from the rows of games 1-15 (b_fit, the 20-game floor deliberately not applied, as the addendum check asks) and C from a ring of
    games 1-40, both at kappa FORCED to kappa_true."""
    run = Run(start=start)
    ctx = duel_ctx("f1", "e1")
    for _ in range(15):
        run.duel("f1", "e1", 1500, kappa_true)
    b = bc.b_value(bc.b_fit(run.entry().b, kappa_true), ctx)
    for _ in range(25):
        run.duel("f1", "e1", 1500, kappa_true)
    self_check = [s[0] for s in run.entry().c.slots]
    assert self_check == list(range(1, 41))
    c = bc.evaluate_c(run.state, KNOB, ANY, ctx, kappa_true)["value"]
    return b, c


def p1b_b_trajectory(start, kappa_true):
    """B (b_fit at kappa FORCED to kappa_true) after each of games 1-15 where the solve is not singular."""
    run = Run(start=start)
    ctx = duel_ctx("f1", "e1")
    values = []
    for _ in range(15):
        run.duel("f1", "e1", 1500, kappa_true)
        fit = bc.b_fit(run.entry().b, kappa_true)
        if fit["reason"] is None:
            values.append(bc.b_value(fit, ctx))
    return values


class TestP1(unittest.TestCase):
    def test_p1a_an_expert_at_theta_beats_the_champion(self):
        """Scored at kappa FORCED to KAPPA_TRUE (the measured kappa of the addendum is held today): noise-free and 20 seeds of sd 0.2."""
        worst = None
        for seed in (0,) + SEEDS:
            rows = p1_rows(seed, 200 if seed else 0)
            a, e = p1_loss(rows, None), p1_loss(rows, 1500)
            self.assertLess(e, a, seed)
            worst = e * 1000 // a if worst is None else max(worst, e * 1000 // a)
        report("P1-a: worst loss(1500) / loss(A) permille over 21 runs", worst)

    def test_p1c_the_overshooting_expert_loses(self):
        """kappa FORCED to KAPPA_TRUE: the expert at 3000 loses to the expert at 1500 on P1-a's fixture."""
        for seed in (0,) + SEEDS:
            rows = p1_rows(seed, 200 if seed else 0)
            self.assertGreater(p1_loss(rows, 3000), p1_loss(rows, 1500), seed)

    def test_p1b_start_invariance(self):
        """Addendum 01 P1-b, kappa_true = 1.0 and kappa FORCED to it: B (games 1-15) and C (ring of games 1-40) agree within 5 % between
        the runs started at 500 and at 3000, and lie within 10 % of 1500. kappa_true = 2.5 saturates every row of games 1-15 from 500 (see
        the next test), so this fixture is the one where the rows carry the evidence."""
        b1, c1 = p1b_values(500, 1000)
        b2, c2 = p1b_values(3000, 1000)
        report("P1-b (kappa 1.0): B from 500 / 3000, C from 500 / 3000", [b1, b2, c1, c2])
        self.assertTrue(within_pct(b1, b2, 5), (b1, b2))
        self.assertTrue(within_pct(c1, c2, 5), (c1, c2))
        for value in (b1, b2, c1, c2):
            self.assertTrue(within_pct(value, 1500, 10), value)

    def test_p1b_literal_addendum_fixture_is_conservative(self):
        """The addendum's literal fixture (kappa_true = 2.5, kappa FORCED to it). From 500 every row of games 1-15 is saturated (2.5 x
        ln(1500 / v) >= 1 while v <= 1005, and A travels 0.04 log per game), so B's games-1-15 value is a bound, not ln theta: the 5 % / 10 %
        bands cannot hold there by arithmetic. Orchestrator ruling 1 (12-19): keep the bands on the kappa 1.0 fixture; here both estimators
        sit between the start and theta, never past theta, and B never moves away from theta (next test)."""
        b1, c1 = p1b_values(500, KAPPA_TRUE)
        b2, c2 = p1b_values(3000, KAPPA_TRUE)
        report("P1-b literal (kappa 2.5): B from 500 / 3000, C from 500 / 3000", [b1, b2, c1, c2])
        for value in (b1, c1):
            self.assertTrue(500 < value < 1500, value)
        for value in (b2, c2):
            self.assertTrue(1500 < value < 3000, value)

    def test_p1b_literal_b_never_moves_away_from_theta(self):
        """Ruling 1 (12-19), kappa_true = 2.5 and kappa FORCED to it: after every game of 1-15 B lies between the start and theta (never
        past theta) and |ln B - ln 1500| never grows. One context, so B is the omega-weighted mean of the labels ln v + sigma / kappa; each
        label lies between ln v and ln theta and A moves toward theta, so the labels and their mean move toward theta (equal steps allowed:
        the rounding is monotone)."""
        theta = kit.ln_micro(1500)
        for start in (500, 3000):
            values = p1b_b_trajectory(start, KAPPA_TRUE)
            report("P1-b literal (kappa 2.5): B after games 1-15 from %d" % start, values)
            self.assertEqual(len(values), 15, start)
            gaps = []
            for value in values:
                self.assertTrue(min(start, 1500) <= value <= max(start, 1500), (start, value))
                gaps.append(abs(kit.ln_micro(value) - theta))
            self.assertEqual(gaps, sorted(gaps, reverse=True), (start, values))


# ---------------------------------------------------------------- the side file

def mixed_run(games, seed=5):
    run = Run(contract=CONTRACT1)
    lcg = Lcg(seed)
    for _ in range(games):
        mix_game(run, lcg)
    return run, lcg


class TestSideFile(unittest.TestCase):
    def test_round_trip_and_determinism(self):
        a, la = mixed_run(70)
        b, lb = mixed_run(70)
        text = a.text()
        self.assertEqual(b.text(), text, "the same run gives the same text")
        parsed = bc.bc_state_from_text(text)
        self.assertEqual(bc.bc_state_to_text(parsed), text, "parse then write is byte-identical")
        self.assertIsNone(re.search(r"\b\d+\.\d+\b|e[+-]\d", text), "no float in the side file")
        b.state = parsed
        for _ in range(30):
            mix_game(a, la)
            mix_game(b, lb)
        self.assertEqual(b.text(), a.text(), "a run continued from the parsed state is identical")
        path = os.path.join(HERE, "_tmp_learn_council_bc_state_%d.yaml" % os.getpid())
        try:
            bc.save_bc_state(path, a.state)
            with open(path, "rb") as handle:
                raw = handle.read()
            self.assertNotIn(b"\r", raw)
            self.assertEqual(raw.decode("utf-8"), a.text())
            self.assertEqual(bc.bc_state_to_text(bc.load_bc_state(path, CONTRACT1)), a.text())
            self.assertEqual(bc.bc_state_to_text(bc.load_bc_state_for(path, a.cstate)), a.text())
        finally:
            if os.path.exists(path):
                os.remove(path)
        self.assertEqual(bc.bc_state_to_text(bc.load_bc_state(path + ".missing", CONTRACT1)), bc.bc_state_to_text(bc.BCState(CONTRACT1)))

    def test_refusal_leaves_the_file_untouched(self):
        a, _ = mixed_run(40)
        path = os.path.join(HERE, "_tmp_learn_council_bc_refuse_%d.yaml" % os.getpid())
        try:
            bc.save_bc_state(path, a.state)
            with open(path, "rb") as handle:
                raw = handle.read()
            for kwargs in ({}, {"contract": CONTRACT1, "contract_hash": "ab12"}, {"contract": (("other", 0, 1000, 0),)}):
                with self.assertRaises(bc.BCStateRefused, msg=kwargs) as caught:
                    bc.load_bc_state(path, **kwargs)
                self.assertEqual(caught.exception.exit_code, lcr.REFUSE_EXIT_CODE)
                with open(path, "rb") as handle:
                    self.assertEqual(handle.read(), raw)
            variants = [raw.replace(b'"version": 1', b'"version": 2', 1), raw.replace(b'"bank_k": 64', b'"bank_k": 32', 1),
                        lcr.state_to_text(a.cstate).encode("utf-8"), lr.r_state_to_text(lr.RState.for_council(a.cstate)).encode("utf-8")]
            for bad in variants:
                self.assertNotEqual(bad, raw)
                with open(path, "wb") as handle:
                    handle.write(bad)
                with self.assertRaises(bc.BCStateRefused):
                    bc.load_bc_state(path, CONTRACT1)
                with open(path, "rb") as handle:
                    self.assertEqual(handle.read(), bad, "refused, neither wiped nor rewritten")
        finally:
            if os.path.exists(path):
                os.remove(path)

    def test_the_parser_refuses_damage(self):
        a, _ = mixed_run(20)
        text = a.text()
        for bad in (text.replace("[", "[x", 1), text.replace('  "config"', ' "config"', 1), text.replace('"total": ', '"total": -', 1),
                    text.replace('"rows":', '"rowz":', 1)):
            self.assertNotEqual(bad, text)
            with self.assertRaises(lcr.StateError):
                bc.bc_state_from_text(bad)


# ---------------------------------------------------------------- budget (an operation count and side-file bytes, never wall clock)

class TestBudget(unittest.TestCase):
    def test_evaluate_solves_b_once_per_table_with_the_cache(self):
        """Fable N3 (12-19), kappa FORCED to KAPPA_TRUE: with a b_fit_cache, evaluate solves B once for many contexts and returns the
        same values as without it."""
        run = Run()
        for _ in range(25):
            run.duel("f1", "e1", 1500)
        contexts = [duel_ctx("f1", "e1"), duel_ctx("f2", "e1"), duel_ctx("f1", "e2", "s"), duel_ctx("f3", "e3")]
        plain = [bc.evaluate(run.state, KNOB, ANY, c, kappa_used=KAPPA_TRUE) for c in contexts]
        calls = []
        original = bc.b_fit

        def counting(*args, **kwargs):
            calls.append(1)
            return original(*args, **kwargs)

        bc.b_fit = counting
        try:
            cache = {}
            cached = [bc.evaluate(run.state, KNOB, ANY, c, kappa_used=KAPPA_TRUE, b_fit_cache=cache) for c in contexts]
        finally:
            bc.b_fit = original
        self.assertEqual(cached, plain)
        self.assertEqual(len(calls), 1)
        self.assertEqual(len(cache), 1)

    def test_one_full_width_b_solve(self):
        """Fable N3 (12-19): the widest B solve of a d = 0 table, 1 + 16 own + 16 enemy + 16 style + 64 pairs = 113 columns, every pair
        active (n_int = 1, this check only). Reported: active columns and the bit length of the Bareiss determinant (its cost driver).
        evaluate (with the cache) and diagnostics solve once per table, never once per context."""
        state = bc.BCState()
        bs = state.entry(KNOB, ANY).b
        lcg = Lcg(7)
        for o in range(16):
            for e in range(16):
                ctx = duel_ctx("o%02d" % o, "x%02d" % e, "s%02d" % ((o + e) % 16))
                x = kit.ln_micro(500 + lcg.below(3000))
                bc.b_add_rows(state, bs, [(ctx, x, lcg.below(2001) - 1000)], lcr.OMEGA_LCM)
        self.assertEqual((bs.kind_count("own"), bs.kind_count("enemy"), bs.kind_count("style"), bs.kind_count("pair")), (16, 16, 16, 64))
        fit = bc.b_fit(bs, KAPPA_TRUE, n_int=1)
        self.assertIsNone(fit["reason"])
        self.assertEqual(len(fit["active"]), 113)
        report("Budget: one full-width B solve (active columns, determinant bits)", [len(fit["active"]), fit["det"].bit_length()])

    def test_operations_per_game_and_side_file_bytes(self):
        """One seat per game, d = 0: four columns (intercept, own, enemy, pair), so B costs 1 + 10 + 8 = 19 per row, C 1 per row and 1 per
        eviction. The side file is bounded once the ring is full: only integer digits grow."""
        run = Run()
        sizes = {}
        for n in range(1, 201):
            run.duel("f1", "e1", 1500)
            self.assertEqual(run.state.ops, 20 * n + max(0, n - bc.BANK_K), n)
            if n in (100, 200):
                sizes[n] = len(run.text().encode("utf-8"))
        self.assertLess(sizes[200], 45000)
        self.assertLess(abs(sizes[200] - sizes[100]), 1000)
        report("Budget: side-file bytes at 100 / 200 games (one table, one knob)", [sizes[100], sizes[200]])


if __name__ == "__main__":
    unittest.main()
