"""LEARN_COUNCIL step 5a: R's closed shadow loop (tools/ai/learn_council_r.py), the v2 snapshot keys (fit_learn_all.py) and PR-6 (promote_learn_all.py).

Spec: fleet pending/LEARN_COUNCIL_01_DESIGN_02.md section 5 (T-R1..T-R6), 4.2/4.3, 8, 10; LEARN_COUNCIL_01_DESIGN_01.md 4.3; addendum 01 section 7
(D6 PR-6, D7); addendum 02 build choice 2. Every fixture runs the REAL fit_learn_all.apply_game through learn_council_r.apply_game_r (which calls
learn_council_resp.apply_game_council exactly once): A4 is played (the snapshot says Champion: A4) and steps by today's rule, authority 0, integer
LCG noise, 20 fixed seeds, 5000 games unless stated. phi is built directly in normalised units through a contract with c = 0, s = 1000.
kappa: "from the model" = learn_council_resp.evaluate(...)["kappa_used"] before every game (step 4 is held until addendum 03, so it is 20000);
"forced" = the driver's kappa_used argument. The T-R fixtures record no played `value`, so step 4 forms no slope row and evaluate() answers at
once; test_kappa_from_the_model_with_slope_rows pins that value-carrying seats give the same R. The numbers each T-R test measures are printed
at the end of the run (REPORT). Run: python -I tools/tests/test_learn_council_r_03.py
"""
import json
import os
import sys
import tempfile
import time
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
sys.path.insert(0, HERE)
import fit_learn_all as fla  # noqa: E402
import learn_council_kit as kit  # noqa: E402
import learn_council_resp as lcr  # noqa: E402
import learn_council_r as lr  # noqa: E402
import promote_learn_all as p  # noqa: E402
from fitter_receipt import promotion_args  # noqa: E402

KNOB = "wave_role.frontline"
SEEDS = tuple(range(1, 21))
GAMES = 5000
MICRO = 10 ** 6
KAPPA_TRUE = 2500
REPORT = {}

CONTRACT1 = (("f1", 0, 1000, 0),)
CONTRACT2 = (("f1", 0, 1000, 0), ("f2", 0, 1000, 1))
# (own faction, enemy faction = main target, observed style, theta): three contexts, n = 4 once the style is held.
CONTEXTS = (("c0f", "c0e", "s0", 700), ("c1f", "c1e", "s1", 1000), ("c2f", "c2e", "s2", 1500))
# T-R1 maps (phi in permille = normalised units x 1000): ln m = 0.18 phi_1 - 0.10 phi_2, so |ln m| <= 0.18; the map mean of phi and of ln m is 0.
MAPS6 = ((1000, 0), (-1000, 0), (0, 1000), (0, -1000), (500, 500), (-500, -500))
# T-R5: five evidence maps with mean phi (900, 900) != 0, and the unseen opposite map.
MAPS5 = ((1000, 500), (500, 1000), (1000, 1000), (1500, 500), (500, 1500))
OPPOSITE5 = (-900, -900)

V1 = ("BotLearnAll:\n\tVersion: 1\n\tLastSeq: 7\n\tGames:\n\t\tg1: 7\n\tApplied:\n\t\tg1|any|" + KNOB + ":\n\t\tg1|rush|" + KNOB + ":\n"
      "\tKnob@any__" + KNOB + ":\n\t\tGlobal: 1200\n\t\tOwn@gdi: 900\n\t\tEnemy@allies: 700\n\t\tEnemy@nod: 1500\n\t\tStyle@boom: 1100\n"
      "\tKnob@rush__" + KNOB + ":\n\t\tGlobal: 1300\n")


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

    def normal_pm(self, sd_pm):
        total = sum(self.next31() % 1000000 for _ in range(12)) - 6000000
        return kit.round_half_away(sd_pm * total, 1000000)


def clip_pm(value):
    return max(-1000, min(1000, value))


def lnm(phi):
    """ln m in micro-log for the T-R1 map effect: 0.18 x phi_1 / 1000 - 0.10 x phi_2 / 1000."""
    return 180 * phi[0] - 100 * phi[1]


def response_pm(kappa_pm, ln_target, v):
    """sigma = clip(kappa x (ln theta - ln v)) in permille, integers only."""
    return clip_pm(kit.round_half_away(kappa_pm * (ln_target - kit.ln_micro(v)), MICRO))


def features(phi):
    return [{"value": value, "present": True} for value in phi]


def mk_seat(ctx, sigma, phi=None, personality=None, seat_id="s1", read=True, events=1, value=None, fc=None):
    own, enemy, style = ctx[0], ctx[1], ctx[2]
    recorded = value is not None
    return lcr.CouncilSeat(personality, own, [(enemy, 1)], enemy, style, sigma / 1000.0, seat_id=seat_id, events=events, read=read,
                           value=value, value_changed=False if recorded else None, clamp_hit=False if recorded else None,
                           map_features=None if phi is None else features(phi), feature_contract=fc)


class Run:
    def __init__(self, seed, contract=CONTRACT2):
        self.seed = seed
        self.lcg = Lcg(seed)
        self.table = fla.Table()
        self.cstate = lcr.CouncilState(contract)
        self.rstate = lr.RState.for_council(self.cstate)
        self.names = lr.contract_names(self.cstate.contract)
        self.t = 0

    def game(self, seats, kappa_used=None, trace=None):
        gid = "s%d_g%d" % (self.seed, self.t)
        changed = lr.apply_game_r(self.rstate, self.cstate, self.table, gid, KNOB, seats, seq=self.t, kappa_used=kappa_used, trace=trace)
        self.t += 1
        return changed

    def axes(self, table_name="any"):
        return self.table.personalities.get(table_name, {}).get(KNOB)

    def w(self, table_name="any"):
        axes = self.axes(table_name)
        return dict(axes.mapw) if axes is not None else {}

    def u(self, phi, table_name="any"):
        return lr.u_at(self.w(table_name), self.names, phi)

    def total(self, counter):
        return sum(e.counters[counter] for e in self.rstate.entries.values())

    def a5_log_signed_error(self, ctx, phi):
        """LnMicro(A5) - ln(theta_c x m), signed micro-log, at this (context, map)."""
        probe = mk_seat(ctx, 0, phi)
        a4 = lcr.fitter_value(self.table, KNOB, probe)
        n = lr.present_terms(self.axes(), probe)
        a5 = lr.a5_value(a4, lr.r_permille(self.u(phi)), n)
        return kit.ln_micro(a5) - (kit.ln_micro(ctx[3]) + lnm(phi))

    def a5_log_error(self, ctx, phi):
        """|LnMicro(A5) - ln(theta_c x m)| in micro-log, at this (context, map)."""
        return abs(self.a5_log_signed_error(ctx, phi))

    def mapw_state(self):
        return ({(pers, knob): dict(axes.mapw) for pers, knobs in self.table.personalities.items() for knob, axes in knobs.items()},
                self.table.feature_contract)


def report(name, value):
    REPORT[name] = value


def tearDownModule():
    sys.stdout.write("\nT-R REPORT (micro-log unless stated)\n" + json.dumps(REPORT, indent=1, sort_keys=True) + "\n")


# ---------------------------------------------------------------- T-R1..T-R6

def run_tr1(seed, kappa_used):
    run = Run(seed, CONTRACT2)
    err_sample = {(c, m): 0 for c in range(3) for m in range(6)}
    err_all = {(c, m): 0 for c in range(3) for m in range(6)}
    signed = {(c, m): 0 for c in range(3) for m in range(6)}
    usum = [0] * 6
    samples = signed_samples = 0
    start = GAMES - 1000
    for t in range(GAMES):
        ctx = CONTEXTS[run.lcg.below(3)]
        phi = MAPS6[run.lcg.below(6)]
        v = lcr.fitter_value(run.table, KNOB, mk_seat(ctx, 0, phi))
        sigma = clip_pm(response_pm(KAPPA_TRUE, kit.ln_micro(ctx[3]) + lnm(phi), v) + run.lcg.normal_pm(200))
        run.game([mk_seat(ctx, sigma, phi)], kappa_used)
        if t >= start:
            signed_samples += 1
            for c in range(3):
                for m in range(6):
                    delta = run.a5_log_signed_error(CONTEXTS[c], MAPS6[m])
                    signed[(c, m)] += delta
                    err_all[(c, m)] += abs(delta)
                    if (t - start) % 10 == 9:  # keep the prior decimated diagnostic and its sample count
                        err_sample[(c, m)] += abs(delta)
            if (t - start) % 10 == 9:
                samples += 1
                for m in range(6):
                    usum[m] += run.u(MAPS6[m])
    return run, err_sample, err_all, signed, usum, samples, signed_samples


class TR1MapEffectConverges(unittest.TestCase):
    def test_tr1_at_kappa_true(self):
        """T-R1 with kappa_used = kappa_true = 2.5 (design 02: 'With kappa_used = kappa_true, A5 sits on theta'). Fable 6.5(a):
        use every game in the final 1000-game window for the signed mean at each (context, map). Pass: no anti-windup, R never at the
        clamp, signed mean error <= 0.01 and mean absolute error <= 0.03 at every (context, map) over all of those games."""
        started = time.time()
        worst = []
        signed_worst = []
        absolute_worst = []
        for seed in SEEDS:
            run, err_sample, err_all, signed, _usum, samples, signed_samples = run_tr1(seed, KAPPA_TRUE)
            worst.append(kit.round_half_away(max(err_sample.values()), samples))
            absolute_worst.append(max(kit.round_half_away(total, signed_samples) for total in err_all.values()))
            self.assertEqual(run.total("antiwindup"), 0, seed)
            self.assertEqual(run.total("clamp_hits"), 0, seed)
            for cell, total in err_sample.items():
                self.assertLessEqual(total, 30000 * samples, "seed %d cell %s sampled absolute error %d micro" %
                                     (seed, cell, kit.round_half_away(total, samples)))
            for cell, total in err_all.items():
                self.assertLessEqual(total, 30000 * signed_samples,
                                     "seed %d cell %s absolute mean error %d micro over last 1000 games" %
                                     (seed, cell, kit.round_half_away(total, signed_samples)))
            for cell, total in signed.items():
                self.assertLessEqual(abs(total), 10000 * signed_samples,
                                     "seed %d cell %s signed mean error %d micro over last 1000 games" %
                                     (seed, cell, kit.round_half_away(total, signed_samples)))
            signed_worst.append(max(abs(kit.round_half_away(total, signed_samples)) for total in signed.values()))
        report("T-R1 kappa_true: preserved every-10th absolute-error diagnostic per seed", worst)
        report("T-R1 kappa_true: mean absolute error over every game in the last 1000 per context/map (0.03 bound)", absolute_worst)
        report("T-R1 kappa_true: worst absolute signed mean per context/map over every game in the last 1000 per seed (0.01 bound)", signed_worst)
        report("T-R1 kappa_true: seconds", round(time.time() - started, 1))

    def test_tr1_with_the_held_kappa(self):
        """T-R1 with kappa from the model (20000 while step 4 is held). The fixed point is u*/(n+1) = (kappa_true / kappa_used) x (ln theta - ln A4) =
        ln m / 8, so A5 moves 1/8 of the way and never overshoots. Pass: no anti-windup, R never at the clamp, and the mean u over the last 1000 games
        is within 0.01 of 5 x ln m / 8 at every map. The 0.03 criterion is reported, not asserted: it cannot hold at kappa_used = 8 x kappa_true."""
        started = time.time()
        worst = []
        for seed in SEEDS:
            run, err_sample, _err_all, _signed, usum, samples, _signed_samples = run_tr1(seed, None)
            worst.append(kit.round_half_away(max(err_sample.values()), samples))
            self.assertEqual(run.total("antiwindup"), 0, seed)
            self.assertEqual(run.total("clamp_hits"), 0, seed)
            self.assertEqual(lcr.evaluate(run.cstate, KNOB)["kappa_used"], lcr.KAPPA_MAX)
            for m, phi in enumerate(MAPS6):
                # mean u = usum / samples; expected 0.625 x lnm. Integers: |1000 usum - 625 lnm samples| <= 10^7 samples.
                self.assertLessEqual(abs(1000 * usum[m] - 625 * lnm(phi) * samples), 10 ** 7 * samples, "seed %d map %s mean u %d" % (seed, phi, kit.round_half_away(usum[m], samples)))
        report("T-R1 held kappa 20000: worst cell mean |ln A5 - ln theta m| per seed (not asserted)", worst)
        report("T-R1 held kappa: seconds", round(time.time() - started, 1))


def run_tr2(seed, kappa_used):
    run = Run(seed, CONTRACT2)
    max_u = 0
    tail_sum = tail_n = 0
    per_map = [0] * 6
    per_map_n = [0] * 6
    for t in range(GAMES):
        ctx = CONTEXTS[run.lcg.below(3)]
        m = run.lcg.below(6)
        phi = MAPS6[m]
        u_pre = run.u(phi)  # u of step 1 at this game's map
        sigma = clip_pm(run.lcg.normal_pm(500))
        run.game([mk_seat(ctx, sigma, phi)], kappa_used)
        if t >= GAMES - 2500:
            tail_sum += u_pre
            tail_n += 1
            per_map[m] += u_pre
            per_map_n[m] += 1
        w = run.w()
        for each in MAPS6:
            max_u = max(max_u, abs(lr.u_at(w, run.names, each)))
    return run, max_u, tail_sum, tail_n, [kit.round_half_away(per_map[i], per_map_n[i]) if per_map_n[i] else 0 for i in range(6)]


class TR2PureNoise(unittest.TestCase):
    def test_tr2a_kappa_from_the_model(self):
        """T-R2 (a), addendum 01 restatement: max |u| <= 0.2 at every visited map on every seed where kappa is unmeasured; a measured seed gets (b)'s 0.8."""
        started = time.time()
        maxima, measured_seeds = [], []
        for seed in SEEDS:
            run, max_u, _s, _n, _pm = run_tr2(seed, None)
            maxima.append(max_u)
            measured = lcr.evaluate(run.cstate, KNOB)["measured"]
            if measured:
                measured_seeds.append(seed)
            self.assertLessEqual(max_u, 800000 if measured else 200000, seed)
            self.assertEqual(run.total("clamp_hits"), 0, seed)
        report("T-R2a: max |u| per seed", maxima)
        report("T-R2a: seeds with kappa measured", measured_seeds)
        report("T-R2a: seconds", round(time.time() - started, 1))

    def test_tr2b_kappa_forced_to_1000(self):
        """T-R2 (b): max |u| <= 0.8, |mean u over the last 2500 games| <= 0.1 (u = step 1's ln R at each game's own map), no clamp hit."""
        started = time.time()
        maxima, means, per_map = [], [], []
        for seed in SEEDS:
            run, max_u, tail_sum, tail_n, pm = run_tr2(seed, 1000)
            maxima.append(max_u)
            means.append(kit.round_half_away(tail_sum, tail_n))
            per_map.append(pm)
            self.assertLessEqual(max_u, 800000, seed)
            self.assertLessEqual(abs(tail_sum), 100000 * tail_n, seed)
            self.assertEqual(run.total("clamp_hits"), 0, seed)
            self.assertEqual(run.total("antiwindup"), 0, seed)
        report("T-R2b: max |u| per seed", maxima)
        report("T-R2b: mean u over the last 2500 games per seed", means)
        report("T-R2b: per-map mean u over the last 2500 games (not asserted)", per_map)
        report("T-R2b: seconds", round(time.time() - started, 1))


class TR3StartUpOffsetDecays(unittest.TestCase):
    def test_tr3(self):
        """T-R3: 20 games at sigma = +1, then alternating +-0.05 (evidence games), kappa forced to 1000. One map, phi = 3 units (rho = 0.9).
        Pass: |u| <= 0.01 after 1000 more games (design: about 0.0003)."""
        phi = (3000,)
        after20, final = [], []
        for seed in SEEDS:
            run = Run(seed, CONTRACT1)
            for _ in range(20):
                run.game([mk_seat(CONTEXTS[run.lcg.below(3)], 1000, phi)], 1000)
            after20.append(run.u(phi))
            for t in range(1000):
                run.game([mk_seat(CONTEXTS[run.lcg.below(3)], 50 if t % 2 == 0 else -50, phi)], 1000)
            final.append(run.u(phi))
            self.assertLessEqual(abs(run.u(phi)), 10000, seed)
        report("T-R3: u after the 20 saturated games per seed", after20)
        report("T-R3: u after 1000 more games per seed", final)


class TR4ConstantSignalSettlesInside(unittest.TestCase):
    PHI = (1000,)  # sumphi2 = EPS, so rho = 0.5

    def settle(self, sigma, kappa_used, target, tolerance, label):
        finals = []
        for seed in SEEDS:
            run = Run(seed, CONTRACT1)
            for t in range(GAMES):
                run.game([mk_seat(CONTEXTS[run.lcg.below(3)], sigma, self.PHI)], kappa_used)
                if t >= GAMES - 1000:
                    self.assertLessEqual(abs(run.u(self.PHI) - target), tolerance, "%s seed %d game %d" % (label, seed, t))
            finals.append(run.u(self.PHI))
            self.assertEqual(run.total("clamp_hits"), 0, seed)
        report("T-R4 %s: final u per seed" % label, finals)

    def test_tr4a_kappa_unmeasured(self):
        """sigma = 0.25, kappa from the model (20000): u settles within 0.002 of 0.0625 (checked on every game of the last 1000)."""
        self.settle(250, None, 62500, 2000, "kappa 20000")

    def test_tr4b_kappa_forced_to_1000(self):
        """sigma = 0.25, kappa forced to 1000: u settles within 0.01 of 1.25."""
        self.settle(250, 1000, 1250000, 10000, "kappa 1000")

    def test_tr4c_beyond_the_clamp_anti_windup_holds(self):
        """sigma = +1, kappa forced to 1000: the fixed point 5.0 is beyond the clamp. Pass: max |w_j| never exceeds its value at first clamp contact
        plus one step."""
        contacts = []
        for seed in SEEDS:
            run = Run(seed, CONTRACT1)
            contact = None
            last_inc = 0
            max_w = 0
            for _ in range(GAMES):
                w_before = run.w().get("f1", 0)
                if contact is None and run.u(self.PHI) == lr.U_MAX:
                    contact = abs(w_before)
                run.game([mk_seat(CONTEXTS[run.lcg.below(3)], 1000, self.PHI)], 1000)
                w_after = run.w().get("f1", 0)
                if contact is None and w_after != w_before:
                    last_inc = abs(w_after - w_before)
                max_w = max(max_w, abs(w_after))
            self.assertIsNotNone(contact, seed)
            self.assertLessEqual(max_w, contact + last_inc, seed)
            self.assertGreater(run.total("antiwindup"), 0, seed)
            self.assertLessEqual(abs(run.w().get("f1", 0)), lr.W_MAX)
            contacts.append([contact, last_inc, max_w, run.total("antiwindup")])
        report("T-R4c: [|w| at first contact, last step, max |w|, anti-windup holds] per seed", contacts)


class TR5SignTrapIsATransient(unittest.TestCase):
    def test_tr5(self):
        """T-R5: 5 evidence maps with mean phi != 0; sigma = +0.3 for 200 games, then zero-mean noise (sd 0.2, the T-R1 noise) for 3000 games, kappa from
        the model. Pass: at the unseen opposite map, |u| <= 0.05 at the end."""
        trap, final = [], []
        for seed in SEEDS:
            run = Run(seed, CONTRACT2)
            for _ in range(200):
                run.game([mk_seat(CONTEXTS[run.lcg.below(3)], 300, MAPS5[run.lcg.below(5)])])
            trap.append(run.u(OPPOSITE5))
            for _ in range(3000):
                ctx = CONTEXTS[run.lcg.below(3)]
                phi = MAPS5[run.lcg.below(5)]
                run.game([mk_seat(ctx, clip_pm(run.lcg.normal_pm(200)), phi)])
            final.append(run.u(OPPOSITE5))
            self.assertLessEqual(abs(run.u(OPPOSITE5)), 50000, seed)
        report("T-R5: u at the opposite map after the 200 trap games per seed", trap)
        report("T-R5: u at the opposite map at the end per seed", final)


class TR6Holds(unittest.TestCase):
    def primed(self):
        run = Run(7, CONTRACT2)
        for _ in range(30):
            run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        self.assertNotEqual(run.w(), {})
        return run

    def test_tr6_holds_leave_w_byte_identical(self):
        run = self.primed()
        cases = {
            "all-zero game (events recorded, 0)": [mk_seat(CONTEXTS[0], 0, (1000, 0), events=0), mk_seat(CONTEXTS[1], 0, (1000, 0), seat_id="s2", events=0)],
            "all-zero game (no step-3 fields)": [fla.Seat(None, "c0f", [("c0e", 1)], "c0e", "s0", 0.0)],
            "knob not read": [mk_seat(CONTEXTS[0], 400, (1000, 0), read=False, events=3)],
            "record without phi": [mk_seat(CONTEXTS[0], 400, None)],
            "null signal only": [mk_seat(CONTEXTS[0], 0, (1000, 0), events=5)],
        }
        cases["null signal only"][0].signal = None
        for name, seats in cases.items():
            before = run.mapw_state()
            text_before = fla.write_text(run.table)
            run.game(seats, 1000)
            self.assertEqual(run.mapw_state(), before, name)
            mapw_lines = lambda text: [ln for ln in text.split("\n") if "MapW@" in ln or "FeatureContract" in ln]  # noqa: E731
            self.assertEqual(mapw_lines(fla.write_text(run.table)), mapw_lines(text_before), name)
        self.assertGreater(run.total("hold_no_evidence"), 0)
        self.assertGreater(run.total("hold_no_phi"), 0)

    def test_a_read_game_still_steps_a(self):
        run = self.primed()
        before = run.axes().global_
        run.game([mk_seat(CONTEXTS[0], 400, (1000, 0), read=False, events=3)], 1000)
        self.assertNotEqual(run.axes().global_, before, "A's step runs on a game R holds")

    def test_a_replay_changes_nothing(self):
        run = self.primed()
        seats = [mk_seat(CONTEXTS[0], 300, (1000, 0))]
        gid = "replay"
        lr.apply_game_r(run.rstate, run.cstate, run.table, gid, KNOB, seats, kappa_used=1000)
        text = fla.write_text(run.table)
        side = lr.r_state_to_text(run.rstate)
        lr.apply_game_r(run.rstate, run.cstate, run.table, gid, KNOB, seats, kappa_used=1000)
        self.assertEqual(fla.write_text(run.table), text)
        self.assertEqual(lr.r_state_to_text(run.rstate), side)

    def test_a_zero_signal_evidence_game_restores_toward_zero(self):
        """P3: events > 0 and sigma = 0 is evidence (addendum 01 N3); with u != 0 the predicted signal at A5 is not 0, so w moves back."""
        run = self.primed()
        u0 = run.u((1000, 0))
        run.game([mk_seat(CONTEXTS[0], 0, (1000, 0), events=2)], 1000)
        self.assertLess(abs(run.u((1000, 0))), abs(u0))

    def test_empty_contract_holds_and_writes_v1(self):
        run = Run(3, ())
        plain = fla.Table()
        for t in range(40):
            seats = [mk_seat(CONTEXTS[t % 3], 300, (1000, 0))]
            run.game(seats)
            fla.apply_game(plain, "s3_g%d" % t, KNOB, seats)
        self.assertEqual(fla.write_text(run.table), fla.write_text(plain), "d = 0: R never steps, the snapshot is the v1 bytes of A alone")
        self.assertTrue(fla.write_text(run.table).startswith("BotLearnAll:\n\tVersion: 1\n"))
        self.assertEqual(run.total("hold_no_phi"), 40)


# ---------------------------------------------------------------- driver properties

def multi_games(seed, count, phis=MAPS6):
    lcg = Lcg(seed)
    games = []
    for _ in range(count):
        phi = phis[lcg.below(len(phis))]
        seats = []
        for i in range(3):
            ctx = CONTEXTS[lcg.below(3)]
            seats.append(mk_seat(ctx, clip_pm(lcg.normal_pm(300) + 100), phi, personality=(None, "rush", "turtle")[lcg.below(3)], seat_id="s%d" % i))
        games.append(seats)
    return games


class DriverProperties(unittest.TestCase):
    def play(self, games, reverse=False, kappa_used=None, seed=11):
        run = Run(seed, CONTRACT2)
        for seats in games:
            run.game(list(reversed(seats)) if reverse else list(seats), kappa_used)
        return run

    def test_a_step_is_byte_identical(self):
        games = multi_games(5, 300)
        run = self.play(games)
        plain = fla.Table()
        for t, seats in enumerate(games):
            fla.apply_game(plain, "s11_g%d" % t, KNOB, seats)
        self.assertEqual(fla.stored_values(run.table), fla.stored_values(plain))
        self.assertEqual(run.table.applied, plain.applied)
        self.assertTrue(run.table.has_mapw())

    def test_seat_order_invariance_and_determinism(self):
        games = multi_games(6, 200)
        a, b, c = self.play(games), self.play(games, reverse=True), self.play(games)
        self.assertEqual(fla.write_text(a.table), fla.write_text(b.table))
        self.assertEqual(lr.r_state_to_text(a.rstate), lr.r_state_to_text(b.rstate))
        self.assertEqual(fla.write_text(a.table), fla.write_text(c.table))
        self.assertEqual(lr.r_state_to_text(a.rstate), lr.r_state_to_text(c.rstate))

    def test_a_new_personality_table_seeds_r_from_any(self):
        run = Run(12, CONTRACT2)
        for _ in range(50):
            run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        self.assertNotIn("rush", run.table.personalities)
        trace = []
        run.game([mk_seat(CONTEXTS[1], -200, (1000, 0), personality="rush")], 1000, trace=trace)
        u = {row[1]: row[3] for row in trace if row[0] == "r"}
        self.assertEqual(set(u), {"rush", "any"})
        self.assertNotEqual(u["any"], 0)
        self.assertEqual(u["rush"], u["any"], "the new table's pre-game weights are 'any''s (A's seed rule)")

    def test_kappa_from_the_model_with_slope_rows(self):
        """Value-carrying seats make step-4 slope rows; evaluate() before every game still gives kappa_max while step 4 is held, so R is identical
        to a forced 20000."""
        def play(kappa_used):
            run = Run(13, CONTRACT2)
            for _ in range(150):
                first = run.lcg.below(len(CONTEXTS))
                second = (first + 1 + run.lcg.below(len(CONTEXTS) - 1)) % len(CONTEXTS)
                contexts = (CONTEXTS[first], CONTEXTS[second])
                phi = MAPS6[run.lcg.below(6)]
                seats = []
                for i, ctx in enumerate(contexts):
                    probe = mk_seat(ctx, 0, phi)
                    v = lcr.fitter_value(run.table, KNOB, probe)
                    sigma = clip_pm(response_pm(KAPPA_TRUE, kit.ln_micro(ctx[3]) + lnm(phi), v) + run.lcg.normal_pm(200))
                    seats.append(mk_seat(ctx, sigma, phi, seat_id="s%d" % i, value=v))
                run.game(seats, kappa_used)
            return run
        model, forced = play(None), play(lcr.KAPPA_MAX)
        self.assertGreater(lcr.evaluate(model.cstate, KNOB)["rows"], 0)
        self.assertEqual(lcr.evaluate(model.cstate, KNOB)["kappa_used"], lcr.KAPPA_MAX)
        self.assertEqual(fla.write_text(model.table), fla.write_text(forced.table))
        self.assertEqual(lr.r_state_to_text(model.rstate), lr.r_state_to_text(forced.rstate))

    def test_counters_add_up_and_side_file_round_trips(self):
        run = self.play(multi_games(8, 120))
        for row in lr.diagnostics(run.rstate, run.table):
            self.assertEqual(row["steps"] + row["zero_steps"] + row["antiwindup"], row["evidence_games"], row)
            self.assertEqual(row["d"], 2)
            self.assertEqual(row["maps_above_d"], 1 if row["distinct_maps"] > 2 else 0)
            self.assertEqual(row["contract_error"], 0)
        text = lr.r_state_to_text(run.rstate)
        self.assertEqual(lr.r_state_to_text(lr.r_state_from_text(text)), text)
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, lr.R_STATE_FILE)
            lr.save_r_state(path, run.rstate)
            self.assertEqual(lr.r_state_to_text(lr.load_r_state(path, run.cstate)), text)
            other = lcr.CouncilState(CONTRACT1)
            with self.assertRaises(lr.RStateError):
                lr.load_r_state(path, other)
        for bad in (text.replace('"distinct_cap": 64', '"distinct_cap": 65'), text.replace('"version": 1', '"version": 2'), text + '"extra": 1\n'):
            with self.assertRaises(lr.RStateError):
                lr.r_state_from_text(bad)

    def test_the_r_state_must_match_the_council_contract(self):
        run = Run(14, CONTRACT2)
        with self.assertRaises(ValueError):
            lr.apply_game_r(lr.RState.for_council(lcr.CouncilState(CONTRACT1)), run.cstate, run.table, "g", KNOB, [mk_seat(CONTEXTS[0], 300, (1000, 0))])
        with self.assertRaises(ValueError):
            lr.apply_game_r(run.rstate, run.cstate, run.table, "g", KNOB, [mk_seat(CONTEXTS[0], 300, (1000, 0))], rate_pm=51)

    def test_a5_rejects_a_term_count_outside_1_to_4(self):
        # Fable N1 on 212a7618: the same range check as LearnCouncilR.A5R1.
        for n in (0, 5, -1, True):
            with self.assertRaises(ValueError):
                lr.a5_value(1000, 2000, n)

    def test_a5_equals_a4_bit_exact_at_r_1000(self):
        for a4 in range(50, 20001, 7):
            for n in range(1, 5):
                self.assertEqual(lr.a5_value(a4, 1000, n), a4)
                self.assertEqual(fla._root_rounded(kit.floor_div(a4 ** (n + 1) * 1000, 1000), n + 1), a4, (a4, n))
        self.assertEqual(lr.r_permille(0), 1000)
        self.assertEqual(lr.r_permille(lr.U_MAX), 4000)
        self.assertEqual(lr.r_permille(-lr.U_MAX), 250)
        self.assertLess(lr.a5_value(1000, 900, 4), lr.a5_value(1000, 1000, 4))
        self.assertGreater(lr.a5_value(1000, 1100, 4), 1000)


class FeatureContractRule(unittest.TestCase):
    def test_a_foreign_contract_with_weights_holds(self):
        run = Run(15, CONTRACT2)
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        run.table.feature_contract = "0123456789abcdef"
        before = run.mapw_state()
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        self.assertEqual(run.mapw_state(), before, "no mix: the weights and the old contract are kept byte-identical")
        self.assertEqual(run.total("hold_contract"), 1)
        self.assertEqual({row["contract_error"] for row in lr.diagnostics(run.rstate, run.table)}, {1})

    def test_weights_without_a_contract_hold(self):
        # Fable 11c6765b docstring note: MapW read without a FeatureContract (a lenient read) is a contract hold, never an adoption.
        run = Run(15, CONTRACT2)
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        if not run.table.has_mapw():
            self.skipTest("the first game learned no weight")
        run.table.feature_contract = None
        before = run.mapw_state()
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        self.assertEqual(run.mapw_state(), before)
        self.assertIsNone(run.table.feature_contract)
        self.assertEqual(run.total("hold_contract"), 1)

    def test_a_missing_target_entry_is_a_visible_hold(self):
        # Fable N1 on 11c6765b: _commit never raises KeyError on a target A did not create; it counts hold_no_entry.
        rstate = lr.RState("0123456789abcdef", 2)
        table = fla.Table()
        plan = {"phi": (1, 0), "fc": "0123456789abcdef", "adopt": False,
                "steps": [("any", {"m.a": 5}, "step", False, 0, 0)]}
        lr._commit(rstate, table, "k.x", plan)
        counters = rstate.entry("k.x", "any").counters
        self.assertEqual(counters["hold_no_entry"], 1)
        self.assertEqual(counters["evidence_games"], 0)
        self.assertEqual(table.personalities, {})

    def test_a_contract_without_weights_is_adopted(self):
        run = Run(16, CONTRACT2)
        run.table.feature_contract = "0123456789abcdef"
        run.game([mk_seat(CONTEXTS[0], 300, (1000, 0))], 1000)
        self.assertEqual(run.table.feature_contract, run.rstate.feature_contract)
        self.assertTrue(run.table.has_mapw())

    def test_the_contract_id_covers_every_field(self):
        base = lr.feature_contract_id(CONTRACT2)
        self.assertRegex(base, r"^[0-9a-f]{16}$")
        self.assertIsNone(lr.feature_contract_id(()))
        for other in ((("f1", 0, 1000, 0), ("f2", 0, 1001, 1)), (("f1", 1, 1000, 0), ("f2", 0, 1000, 1)), (("f1", 0, 1000, 0), ("g2", 0, 1000, 1)),
                      (("f1", 0, 1000, 0), ("f2", 0, 1000, 2))):
            self.assertNotEqual(lr.feature_contract_id(other), base)
        self.assertNotEqual(lr.feature_contract_id(CONTRACT2, (1, "ab")), base)
        self.assertNotEqual(lr.feature_contract_id(CONTRACT2, (1, "ab")), lr.feature_contract_id(CONTRACT2, (2, "ab")))


# ---------------------------------------------------------------- snapshot v2

def close_games(table):
    """Give every applied game a Games sequence (the fitter's main() does this per game), so the strict parser accepts the text."""
    table.games = {g: i for i, g in enumerate(sorted({k.split("|", 1)[0] for k in table.applied}))}
    table.last_seq = max(table.games.values()) if table.games else None
    return table


def stepped_run(maps=((1000, 0), (0, 1000), (500, 500)), games=12):
    run = Run(21, CONTRACT2)
    for t in range(games):
        run.game([mk_seat(CONTEXTS[t % 3], 300, maps[t % len(maps)])], 1000)
    close_games(run.table)
    return run


class SnapshotV2(unittest.TestCase):
    def test_v2_round_trip(self):
        run = stepped_run()
        text = fla.write_text(run.table)
        self.assertTrue(text.startswith("BotLearnAll:\n\tVersion: 2\n"))
        self.assertIn("\tChampion: A4\n", text)
        self.assertIn("\tFeatureContract: %s\n" % run.rstate.feature_contract, text)
        self.assertLess(text.index("\tChampion: A4\n"), text.index("\tFeatureContract: "), "sorted top-level keys")
        block = text[text.index("\tKnob@any__" + KNOB + ":\n"):]
        self.assertLess(block.index("\t\tStyle@"), block.index("\t\tMapW@f1: "))
        self.assertLess(block.index("\t\tMapW@f1: "), block.index("\t\tMapW@f2: "))
        for parse in (fla.parse_text, fla.parse_text_strict):
            t = parse(text)
            self.assertEqual(fla.write_text(t), text, parse.__name__)
            self.assertEqual(t.version, 2)
            self.assertEqual(t.champion, "A4")
            self.assertEqual(t.personalities["any"][KNOB].mapw, run.w())
            self.assertEqual(t.extra_count(), 0)

    def test_a_v1_file_reads_exactly_as_before(self):
        for parse in (fla.parse_text, fla.parse_text_strict):
            t = parse(V1)
            self.assertEqual(fla.write_text(t), V1, parse.__name__)
            self.assertEqual((t.version, t.champion, t.feature_contract, t.has_mapw()), (1, None, None, False))
        lenient = fla.parse_text(V1.replace("\t\tStyle@boom: 1100\n", "\t\tStyle@boom: 1100\n\t\tMapW@f1: 5\n") + "\tChampion: A5\n\tFeatureContract: 0123456789abcdef\n")
        self.assertEqual(fla.write_text(lenient), V1, "in a v1 file the v2 keys are unknown: ignored leniently")
        for text in (V1 + "\tChampion: A4\n", V1 + "\tFeatureContract: 0123456789abcdef\n", V1.replace("\t\tGlobal: 1300\n", "\t\tGlobal: 1300\n\t\tMapW@f1: 5\n")):
            with self.assertRaises(fla.SnapshotError, msg=text):
                fla.parse_text_strict(text)
        self.assertTrue(fla.write_text(fla.Table()).startswith("BotLearnAll:\n\tVersion: 1\n"), "no v2 content: the v1 bytes")

    def test_a_v2_file_in_the_lenient_and_strict_parsers(self):
        run = stepped_run()
        base = fla.write_text(run.table)
        fc = run.rstate.feature_contract
        unknown = base + "\tCouncil@wave_role:\n\t\tA: 1000\n"
        with self.assertRaises(fla.SnapshotError):
            fla.parse_text_strict(unknown)  # PR-4 at the fitter's own version 2: an unknown key is damage
        self.assertEqual(fla.write_text(fla.parse_text(unknown)), base, "lenient at the same version: ignored, as the C# reader at its own version")
        mapw_line = "\t\tMapW@f1: %d\n" % run.w()["f1"]
        bad = {
            "champion A6": base.replace("Champion: A4", "Champion: A6"),
            "duplicate champion": base + "\tChampion: A5\n",
            "champion with a child": base.replace("\tChampion: A4\n", "\tChampion: A4\n\t\tX: 1\n"),
            "feature contract not hex": base.replace(fc, "XYZ"),
            "feature contract upper case": base.replace(fc, fc.upper()) if fc.upper() != fc else base.replace(fc, "ABCDEF0123456789"),
            "duplicate feature contract": base + "\tFeatureContract: %s\n" % fc,
            "mapw over 10^9": base.replace(mapw_line, "\t\tMapW@f1: 1000000001\n"),
            "mapw not an integer": base.replace(mapw_line, "\t\tMapW@f1: x\n"),
            "mapw duplicate": base.replace(mapw_line, mapw_line + mapw_line),
            "mapw bad id": base.replace(mapw_line, "\t\tMapW@f 1: 5\n"),
            "mapw without a feature contract": base.replace("\tFeatureContract: %s\n" % fc, ""),
        }
        for name, text in bad.items():
            self.assertNotEqual(text, base, name)
            with self.assertRaises(fla.SnapshotError, msg=name):
                fla.parse_text_strict(text)
        zero = fla.parse_text_strict(base.replace(mapw_line, "\t\tMapW@f1: 0\n"))
        self.assertEqual(zero.personalities["any"][KNOB].mapw["f1"], 0, "a kept key may hold 0")
        # The writer's order: top-level v2 keys and opaque entries sorted together (Champion < Council@ < FeatureContract).
        three = base.replace("\tVersion: 2\n", "\tVersion: 3\n").replace("\tFeatureContract: ", "\tCouncil@wave_role:\n\t\tA: 1000\n\tFeatureContract: ")
        for parse in (fla.parse_text, fla.parse_text_strict):
            t = parse(three)
            self.assertEqual(sorted(t.extra), ["Council@wave_role"], "a newer version keeps its unknown keys opaque")
            self.assertEqual(t.personalities["any"][KNOB].mapw, run.w(), "the v2 keys are known in v3")
            self.assertEqual(fla.write_text(t), three)


# ---------------------------------------------------------------- promoter: history_loss over the additive keys, PR-6

class PromoterV2(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)
        self.work = os.path.join(self.dir.name, "work")
        os.makedirs(self.work)

    def write(self, path, text):
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)

    def snapshot(self, run, champion="A4"):
        table = fla.parse_text_strict(fla.write_text(close_games(run.table)))
        table.champion = champion
        return fla.write_text(table)

    def test_history_loss_covers_the_additive_keys(self):
        run = stepped_run()
        old = fla.parse_text_strict(self.snapshot(run))
        self.assertIsNone(p.history_loss(old, fla.parse_text_strict(self.snapshot(run, "A5"))), "A4 -> A5 is not a loss")
        new = fla.parse_text_strict(self.snapshot(run))
        new.personalities["any"][KNOB].mapw["f1"] += 7
        self.assertIsNone(p.history_loss(old, new), "a changed weight is not a loss")
        cases = []
        dropped = fla.parse_text_strict(self.snapshot(run))
        del dropped.personalities["any"][KNOB].mapw["f1"]
        cases.append(("a dropped MapW key", dropped))
        no_champion = fla.parse_text_strict(self.snapshot(run))
        no_champion.champion = None
        no_champion.version = 2
        cases.append(("a dropped Champion", fla.parse_text_strict(fla.write_text(no_champion).replace("\tChampion: A4\n", ""))))
        no_fc = fla.parse_text_strict(self.snapshot(run))
        no_fc.feature_contract = None
        cases.append(("a dropped FeatureContract", no_fc))
        moved = fla.parse_text_strict(self.snapshot(run))
        moved.feature_contract = "0123456789abcdef"
        cases.append(("a changed FeatureContract with weights", moved))
        for name, table in cases:
            self.assertIsNotNone(p.history_loss(old, table), name)
        bare = fla.parse_text_strict(self.snapshot(run))
        for knobs in bare.personalities.values():
            for axes in knobs.values():
                axes.mapw = {}
        rebased = fla.parse_text_strict(fla.write_text(bare))
        rebased.feature_contract = "0123456789abcdef"
        self.assertIsNone(p.history_loss(fla.parse_text_strict(fla.write_text(bare)), rebased), "no weight learned: the contract may change")

    def promote(self, text, r_state=None, extra=()):
        cand = os.path.join(self.work, "learn_all.yaml")
        accepted = os.path.join(self.dir.name, "accepted.yaml")
        if os.path.exists(accepted):
            os.remove(accepted)
        self.write(cand, text)
        args = promotion_args(cand, accepted) + list(extra)
        if r_state is not None:
            args += ["--r-state", r_state]
        code = p.main(args)
        return code, os.path.exists(accepted)

    def test_pr6_refuses_an_a5_candidate_while_maps_are_at_most_d(self):
        two = stepped_run(maps=((1000, 0), (0, 1000)), games=12)
        three = stepped_run(maps=((1000, 0), (0, 1000), (500, 500)), games=12)
        self.assertEqual(lr.diagnostics(two.rstate)[0]["distinct_maps"], 2)
        self.assertEqual(lr.diagnostics(three.rstate)[0]["distinct_maps"], 3)
        side_two = os.path.join(self.dir.name, "r_two.yaml")
        side_three = os.path.join(self.dir.name, "r_three.yaml")
        lr.save_r_state(side_two, two.rstate)
        lr.save_r_state(side_three, three.rstate)
        self.assertEqual(self.promote(self.snapshot(two, "A5"), side_two), (5, False), "2 distinct evidence maps <= d = 2")
        self.assertEqual(self.promote(self.snapshot(three, "A5"), side_three), (0, True), "3 distinct evidence maps > d = 2")
        self.assertEqual(self.promote(self.snapshot(three, "A5"), os.path.join(self.dir.name, "missing.yaml")), (5, False), "no side file")
        self.assertEqual(self.promote(self.snapshot(three, "A5")), (5, False), "no side file next to the candidate")
        foreign = lr.RState("0123456789abcdef", 2)
        foreign.entries = three.rstate.entries
        side_foreign = os.path.join(self.dir.name, "r_foreign.yaml")
        lr.save_r_state(side_foreign, foreign)
        self.assertEqual(self.promote(self.snapshot(three, "A5"), side_foreign), (5, False), "a side file of another contract")
        self.assertEqual(self.promote(self.snapshot(two, "A4")), (0, True), "an A4 candidate never reads the side file")
        self.assertIsNotNone(lr.a5_refusal(fla.parse_text_strict(self.snapshot(two, "A5")), two.rstate))
        self.assertIsNone(lr.a5_refusal(fla.parse_text_strict(self.snapshot(three, "A5")), three.rstate))


class RReaderGolden(unittest.TestCase):
    """LEARN_COUNCIL step 5b: the python mirror (u_at, r_permille, a5_value) replays the hand-derived golden file the C# reader
    (LearnCouncilR, LearnCouncilRTest) replays."""

    @classmethod
    def setUpClass(cls):
        with open(os.path.join(HERE, "learn_council_r_golden_01.json"), encoding="utf-8") as f:
            cls.golden = json.load(f)

    def test_constants_match_the_golden_file(self):
        self.assertEqual(lr.U_MAX, self.golden["u_max"])
        self.assertEqual(lr.R_MIN, self.golden["r_min"])
        self.assertEqual(lr.R_MAX, self.golden["r_max"])

    def test_u_and_r_match_the_golden_vectors(self):
        for v in self.golden["u"]:
            names = tuple("f%d" % j for j in range(len(v["phi"])))
            w = dict(zip(names, v["w"]))
            u = lr.u_at(w, names, tuple(v["phi"]))
            self.assertEqual(u, v["u"], v)
            if v["r"] is not None:
                self.assertEqual(lr.r_permille(u), v["r"], v)

    def test_r_clamp(self):
        for v in self.golden["r_clamp"]:
            self.assertEqual(lr.r_permille(v["u"]), v["r"], v)

    def test_a5_on_r1_matches_the_golden_vectors(self):
        for v in self.golden["a5_r1"]:
            self.assertEqual(lr.a5_value(v["a4"], v["r"], v["n"]), v["a5"], v)


class Council04PinnedImportTests(unittest.TestCase):
    def test_original_pinned_test_modules_still_import(self):
        import importlib
        pinned_resp = importlib.import_module("test_learn_council_resp")
        pinned_r = importlib.import_module("test_learn_council_r")
        self.assertTrue(hasattr(pinned_resp, "Records"))
        self.assertTrue(hasattr(pinned_r, "TR1MapEffectConverges"))

    def test_r_arm_uses_shared_empty_contract_behavior(self):
        state = lcr.CouncilState()
        self.assertIsNone(lr.game_phi([], state))

if __name__ == "__main__":
    unittest.main()
