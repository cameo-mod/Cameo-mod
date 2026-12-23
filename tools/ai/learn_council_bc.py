#!/usr/bin/env python3
"""LEARN_COUNCIL step 6: the estimators B (regularised log-space joint fit) and C (bounded empirical memory, a ring bank) of the DEV
fitter (offline python only). Shadow only: nothing here is read by a reader, no learnables row is added (those land with the C#
evaluators in step 8).

Binding spec (fleet pending/):
- LEARN_COUNCIL_01_DESIGN_02.md sections 4.1 (the common loss), 4.4 (B), 4.5 (C and the evidence rule), 4.6 (no target anchored on A;
  P1-a/b/c), 6 (C's bank), 10 step 6, the determinism and perf paragraphs;
- LEARN_COUNCIL_01_DESIGN_01.md 5.2 (B's rows and columns, ridge on the deviations only, admitted own x enemy interactions) and 5.3
  (C's graded distance, kernel and abstain floors), with rulings 01 Q5 (identities add distance, never a filter; Q6 d <= 8) and
  rulings 02 (a bounded, deterministic, recency-aware bank so every game can change C);
- contract 13 (EMPIRICAL_MEMORY_CONTRACT.md, the "contract" design 01 5.3 defers to): integer kernel k in 0..1000, one game weighs
  sum k / n through LCM(1..16) = 720720 (ruling 5: 720720 // n above 16 rows), abstain below 3 supported games or a mass of
  2000, tau = 2 game-equivalents at the authored 1000, an unknown context abstains (also for a pair of two unknowns);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_01.md ruling 3 (before kappa is measured B and C abstain and every evidence game still adds to
  the sums), section 4 (labels at f = kappa_used / kappa_true), section 6 P1-b (B from games 1-15, C from a ring of games 1-40), N1, N2.

What this module holds
- Context / context_of(state, seat): the decision context B and C read (own faction, merged enemy weights, main target, style, phi).
- B: BStats (exact integer sums per (table, knob)), b_columns, b_add_rows, bareiss_solve, b_fit, b_log_value / b_value, evaluate_b.
- C: CBank (the ring per (table, knob)), c_admit, c_label, c_distance / c_kernel, c_slot_terms, evaluate_c.
- apply_game_bc(state, cstate, table, game_id, knob, seats, seq, step=None): ONE game of ONE knob. It plans B's and C's rows from the
  seats and the pre-game table, runs the fitter step exactly once (default: learn_council_resp.apply_game_council, which runs
  fit_learn_all.apply_game exactly once; or the caller's `step`, e.g. a lambda around learn_council_r.apply_game_r, so R, the slope
  and A all run in that one call), then commits B and C. fit_learn_all.apply_game is never called twice for one game.
- kappa_for, evaluate, diagnostics / diagnostics_jsonl: V_B and V_C or the abstain reason per context.
- predicted_signal, row_loss, summed_loss: the common loss of design 02 section 4.1 (the blend of step 7 needs it).
- bc_state_to_text / bc_state_from_text / save_bc_state / load_bc_state: the DEV side file learn_council_bc_state.yaml (format
  version 1), refused (BCStateRefused, exit code 5) on another format version, another root (step 4's or step 5a's side file),
  other structural constants or another phi contract: never wiped, never read as this format, never written by a load.

B (design 02 4.4, design 01 5.2)
- Row (per evidence game, per table, per qualifying seat): columns in permille integers, row weight omega = 720720 / (rows of that
  table in that game), label z = x + sigma_pm x 10^6 / kappa_pm in micro-log, x = LnMicro(v).
- Columns (keys, sorted so the matrix order never depends on arrival): ("1",) intercept 1000; ("own", f) 1000 when own == f;
  ("enemy", f) = RoundHalfAway(1000 x E_eff share of f) with E_eff share = 0.5 x weight share + 0.5 x [f == main] when there are
  enemies and a main target, the weight share alone without a main target, [f == main] with a main target and no enemy weights (the
  log-space twin of fit_learn_all's team E_eff); ("style", s) 1000 when the observed style is s; ("phi", "jj") = phi_j; ("pair", f, e)
  = the enemy column of e when own == f (own indicator x enemy column / 1000).
- Statistics (never reset): S_XX upper triangle, S_Xx, S_Xs, per pair column its distinct evidence games. They do not depend on kappa,
  lambda or n_int, so a later change of a learned prior never invalidates the side file.
- Solve (at evaluation): kappa x (S_XX + Lambda) beta = 1000 x (kappa x S_Xx + 10^6 x S_Xs) over the active columns (every column, a pair only
  once it has >= n_int distinct games), Lambda = 0 on the intercept and lambda x 720720 x 1000^2 on every other column; fraction-free
  Bareiss in the sorted column order (first nonzero pivot), integer back substitution; beta_j = RoundHalfAway(num_j, det).
- V_B(c) = ClampStore(ExpPermille(RoundHalfAway(sum_j beta_j x col_j(c), 1000))).
- Abstain: kappa unmeasured; no row; < B_MIN_GAMES evidence games with rows in the table; a context without phi under a non-empty
  contract; a singular system. Reasons in B_REASONS order.

C (design 02 4.5 and 6, design 01 5.3, contract 13)
- Ring per (table, knob): K = 64 game slots, a slot = (seq, game id, 1..MAX_ROWS seat rows), rows in text order (seat id text, then the
  canonical row text). Every evidence game with rows appends one slot; at K + 1 slots the lowest seq is evicted. A replay (applied key,
  or a game id already in the ring) changes nothing.
- Label (at evaluation, from the given kappa): y = ClampStore(RoundHalfAway(v x ExpPermille(RoundHalfAway(sigma x 10^6, kappa)), 1000)).
- Distance in permille (exact Fraction, rounded once): sum_j |phi_j(q) - phi_j(i)| x 1000 / h + delta_f [own differs] + delta_s
  [style differs] + delta_e x (1 - E_eff share overlap). Kernel k = max(0, 1000 - RoundHalfAway(distance)).
- V_C = RoundHalfAway(tau x 720720 x 1000 + sum_g (720720 / n_g) sum_i k_i y_i, tau x 720720 + sum_g (720720 / n_g) sum_i k_i),
  clamped to the store domain. Abstain: unknown query context, kappa unmeasured, < 3 supported games, mass < 2000 game-permille.

Interpretations and priors (Orchestrator rulings 1-5 on 9ef2f0e2, 12-19, are applied)
- I1 Row filter (B and C): the slope's row facts (addendum 03 section 5): an admitted signal, events > 0, read == true, an int value
  in 50..20000, value_changed == false, clamp_hit != true, a usable phi and a matching feature contract. Design 01 5.1 says "all valid
  seats are rows"; a seat with events == 0 saw nothing, and as a row it would say "v is right", an anchor on A, so it is left out
  (ruling 4: confirmed).
  Records without the step-3 fields give no B or C row (they stay A-only evidence, as for the slope).
- I2 Evidence: learn_council_resp.is_evidence (step 4's rule, the one copy; Fable N1). A non-evidence game is an exact hold of B and C.
- I3 Tables (B6): A's targets, each personality present plus `any`; the rows of a table are its group's qualifying seats (every
  admitted seat for `any`), as in learn_council_r. An evidence game with no row in a table changes nothing there (contract 13: an
  empty closure leaves the memory unchanged), so P3 holds for every game that carries a row.
- I4 omega = 720720 // (rows of the table in the game): one game weighs one game in its table (ruling 5: confirmed). Above 16 rows
  the division is an integer division; the remainder (< rows) is logged in DEV (wide_games, omega_remainder) and the per-game sum stays
  within rows of 720720. A table with more than MAX_ROWS = 64 rows in one game is skipped for that game (over_seats).
- I5 "below 20 evidence games in its table" = BStats.games, the evidence games that added rows to the table.
- I6 Pair columns are tracked in the statistics from their first nonzero appearance (all earlier rows had value 0 there, so the sums
  are exact) and enter the solve once they have n_int distinct games; their coefficient is 0 before that.
- I7 Ruling 2: the triangular kernel k = max(0, 1000 - 1000 x d / h), d in permille of a map unit (phi distance plus the identity
  terms); h = 1000 gives 1000 - d, h = 500 contract 13's 1000 - 2d. With h = 2000 the identity terms together (750) can never zero a
  row: Q5 "never a filter" (asserted).
- I8 An unknown context (contract 13) = no own faction, or no enemy weight and no main target, or no phi. A missing style is a value of
  its own ("no style seen"), not unknown. A missing map feature is phi_j = 0 (phi_of), so it adds |phi_j(i)| to the distance.
- I9 C's seq: the fitter's seq (strictly rising; a non-rising seq for a ring raises ValueError BEFORE A's step). seq None (direct
  calls, tests) = the ring's last seq + 1.
- Priors (module constants; registry rows come in step 8): learn.b.lambda = 1 game-equivalent (design 01 5.2, stated), held in micro
  game-equivalents (10^6) so a test can pass a tiny ridge; learn.b.n_int = 8 (design 01 5.2, stated); learn.c.tau = 2000 game-permille
  = 2 game-equivalents (design 01 5.3 and contract 13, stated); learn.c.h = 2000 permille of a map unit (rank 413) and
  learn.c.delta_f / delta_s / delta_e = 250 each (ranks 414-416): starting values by ruling 3, learnable, frozen until the training gate.

Bounds (every collection)
- state.entries: one entry per (knob, table) seen (tables = personalities + any), as step 4 and 5a.
- BStats.cols <= 1 + 16 own + 16 enemy + 16 style + 8 phi + 64 pair = 121 columns (B_MAX_COLUMNS). A new column beyond its kind's cap
  is refused (col_cap counts it; the row still enters on its other columns); the new columns of one game are created in sorted key
  order, so the cap never depends on seat order. S_XX <= 121 x 122 / 2 entries, S_Xx and S_Xs <= 121, pair counts <= 64.
- CBank: <= 64 slots x <= MAX_ROWS = 64 rows; a row's enemy map <= 16 factions (a seat with more is not a row).
- Numbers: Python ints only in the state (Fraction only inside the C distance and the tests' reference solver); signed rounding only
  through learn_council_kit (rule C4). BCState.ops is a deterministic work counter (never stored).
"""
import json
import os
import sys
from fractions import Fraction

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import fit_learn_all as fla  # noqa: E402
import learn_council_kit as kit  # noqa: E402
import learn_council_resp as lcr  # noqa: E402

ANY = fla.ANY
MICRO = 10 ** 6
PERMILLE = 1000
OMEGA_LCM = lcr.OMEGA_LCM
MAX_SEATS = lcr.MAX_SEATS
MAX_ROWS = 64  # rows of one table in one game (ruling 5, 12-19: > 16 rows use integer division); hard bound, above it skipped
SIGMA_FULL = lcr.SIGMA_FULL

# B: learned priors (registry rows land with the C# evaluator in step 8) and structural bounds (never learned).
B_LAMBDA_MICRO = 10 ** 6  # learn.b.lambda prior: 1 game-equivalent (design 01 5.2), in micro game-equivalents; Lambda = this x 720720
B_N_INT = 8  # learn.b.n_int prior (design 01 5.2): a pair enters the solve after 8 distinct evidence games
B_MIN_GAMES = 20  # design 02 4.4 support floor: B abstains below 20 evidence games in its table
B_MAX_OWN = 16
B_MAX_ENEMY = 16
B_MAX_STYLE = 16
B_MAX_PAIRS = 64
PHI_MAX = 8  # rulings 01 Q6: d <= 8
B_MAX_COLUMNS = 1 + B_MAX_OWN + B_MAX_ENEMY + B_MAX_STYLE + PHI_MAX + B_MAX_PAIRS
INTERCEPT = ("1",)
KIND_CAPS = {"own": B_MAX_OWN, "enemy": B_MAX_ENEMY, "style": B_MAX_STYLE, "phi": PHI_MAX, "pair": B_MAX_PAIRS}

# C: learned priors and structural bounds.
BANK_K = 64  # design 02 section 6: game slots per (table, knob); lowered only by ruling
C_V_PRIOR = 1000  # the authored value, not A's (design 02 4.5)
C_TAU_PM = 2000  # learn.c.tau prior: 2 game-equivalents in game-permille (design 01 5.3, contract 13)
C_H_PM = 2000  # learn.c.h (rank 413, Orchestrator 12-19): the kernel bandwidth in permille of a map unit; starting value, learnable
C_H_MIN = 1000  # learn.c.h bounds (Orchestrator 12-19): 1000..8000; a safety bound, never learned past
C_H_MAX = 8000
C_DELTA_MAX = 1000  # learn.c.delta_f/s/e bounds 0..1000
C_DELTA_F = 250  # learn.c.delta_f (rank 414, Orchestrator 12-19): own-faction mismatch distance; starting value, learnable
C_DELTA_S = 250  # learn.c.delta_s (rank 415): observed-style mismatch distance; starting value, learnable
C_DELTA_E = 250  # learn.c.delta_e (rank 416): enemy mismatch distance x (1 - share overlap); starting value, learnable
C_MIN_GAMES = 3  # contract 13 abstain floor: supported games
C_MIN_MASS = 2000  # contract 13 abstain floor: mass in game-permille
C_PARAMS = {"tau": C_TAU_PM, "h": C_H_PM, "delta_f": C_DELTA_F, "delta_s": C_DELTA_S, "delta_e": C_DELTA_E}
assert C_DELTA_F + C_DELTA_S + C_DELTA_E < C_H_PM  # ruling 2: the identity terms alone never zero a kernel weight (Q5)

BC_STATE_ROOT = "learn_council_bc_state"
BC_STATE_VERSION = 1
BC_STATE_FILE = "learn_council_bc_state.yaml"
B_COUNTERS = ("games", "rows", "col_cap", "over_seats", "wide_games", "omega_remainder")
C_COUNTERS = ("appended", "evicted", "over_seats")
B_REASONS = ("kappa_unmeasured", "no_rows", "min_games", "no_phi", "singular")
C_REASONS = ("unknown_context", "kappa_unmeasured", "support", "mass")
CONFIG_KEYS = ("bank_k", "max_enemy", "max_own", "max_pairs", "max_rows", "max_seats", "max_style", "omega_lcm", "phi_max")
CONFIG_VALUES = (BANK_K, B_MAX_ENEMY, B_MAX_OWN, B_MAX_PAIRS, MAX_ROWS, MAX_SEATS, B_MAX_STYLE, OMEGA_LCM, PHI_MAX)


def _is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def _round_fraction(value):
    value = Fraction(value)
    return kit.round_half_away(value.numerator, value.denominator)


def _check_kappa(kappa):
    if not _is_int(kappa) or not lcr.KAPPA_MIN <= kappa <= lcr.KAPPA_MAX:
        raise ValueError("kappa must be an int in %d..%d permille per log unit" % (lcr.KAPPA_MIN, lcr.KAPPA_MAX))


def _check_c_params(params):
    if set(params) != set(C_PARAMS) or not all(_is_int(params[k]) for k in C_PARAMS):
        raise ValueError("C's parameters are the ints %s" % ", ".join(sorted(C_PARAMS)))
    deltas = (params["delta_f"], params["delta_s"], params["delta_e"])
    if params["tau"] < 0 or not C_H_MIN <= params["h"] <= C_H_MAX or min(deltas) < 0 or max(deltas) > C_DELTA_MAX:
        raise ValueError("C's parameters: tau >= 0, h in %d..%d, every delta in 0..%d (Orchestrator 12-19)"
                         % (C_H_MIN, C_H_MAX, C_DELTA_MAX))
    if params["delta_f"] + params["delta_s"] + params["delta_e"] >= params["h"]:
        raise ValueError("C's parameters: delta_f + delta_s + delta_e < h (rulings 01 Q5: identities never zero a weight; Fable C1)")


# ---------------------------------------------------------------- the common loss (design 02 section 4.1)

def predicted_signal(sigma_pm, kappa_pm, value_pm, x):
    """r_X = sigma_pm - RoundHalfAway(kappa_pm x (LnMicro(V_X) - x), 10^6): the signal the response model predicts at X's value."""
    _check_kappa(kappa_pm)
    if not (_is_int(sigma_pm) and -SIGMA_FULL <= sigma_pm <= SIGMA_FULL and _is_int(x)):
        raise ValueError("sigma_pm is an int in -1000..1000 and x an int micro-log")
    return sigma_pm - kit.round_half_away(kappa_pm * (kit.ln_micro(value_pm) - x), MICRO)


def row_loss(sigma_pm, kappa_pm, value_pm, x):
    """loss_X of one row: r^2 for an interior row; the one-sided hinge max(0, r)^2 at sigma = +1000 and min(0, r)^2 at sigma = -1000.
    The champion that was played (V = v) has r = sigma, so its loss is sigma^2."""
    r = predicted_signal(sigma_pm, kappa_pm, value_pm, x)
    if sigma_pm == SIGMA_FULL:
        r = max(0, r)
    elif sigma_pm == -SIGMA_FULL:
        r = min(0, r)
    return r * r


def summed_loss(rows, kappa_pm, value_of):
    """sum loss_X over rows (v, sigma_pm, payload); value_of(v, payload) = V_X for that row (an int in 50..20000)."""
    total = 0
    for row in rows:
        v, sigma = row[0], row[1]
        total += row_loss(sigma, kappa_pm, value_of(v, row[2] if len(row) > 2 else None), kit.ln_micro(v))
    return total


# ---------------------------------------------------------------- contexts

class Context:
    """One decision context as B and C read it. enemies: (faction, weight) pairs; weights <= 0 are dropped, a weight without a faction
    counts in the shares' denominator only (as fit_learn_all's step). main_target None or "" = no main target. phi: a tuple of ints, or
    None when the record gave no usable feature vector."""

    __slots__ = ("own", "enemies", "total", "main", "style", "phi")

    def __init__(self, own_faction, enemies=(), main_target=None, style=None, phi=()):
        merged = {}
        total = 0
        for (faction, weight) in enemies:
            if not _is_int(weight):
                raise ValueError("an enemy weight is an int")
            if weight <= 0:
                continue
            total += weight
            if faction is not None:
                merged[str(faction)] = merged.get(str(faction), 0) + weight
        self.own = None if own_faction is None else str(own_faction)
        self.enemies = tuple(sorted(merged.items()))
        self.total = total
        self.main = str(main_target) if main_target else None
        self.style = None if style is None else str(style)
        if phi is not None:
            phi = tuple(phi)
            if not all(_is_int(p) for p in phi):
                raise ValueError("phi is a tuple of ints")
        self.phi = phi

    def key(self):
        return (self.own, self.enemies, self.total, self.main, self.style, self.phi)

    def __eq__(self, other):
        return isinstance(other, Context) and self.key() == other.key()

    def __hash__(self):
        return hash(self.key())

    def __repr__(self):
        return "Context%r" % (self.key(),)

    def known(self):
        """I8 / contract 13: no own faction, no enemy at all or no phi = unknown (abstains, also against an identical unknown)."""
        return self.own is not None and (self.total > 0 or self.main is not None) and self.phi is not None


def enemy_shares(ctx):
    """The E_eff share vector, faction -> Fraction: 0.5 x weight share + 0.5 x [f == main] with enemies and a main target, the weight
    share alone without a main target, [f == main] without enemy weights (fit_learn_all's team E_eff in log space)."""
    out = {}
    if ctx.total > 0:
        for faction, weight in ctx.enemies:
            out[faction] = Fraction(weight, ctx.total)
        if ctx.main is not None:
            out = {f: s / 2 for f, s in out.items()}
            out[ctx.main] = out.get(ctx.main, Fraction(0)) + Fraction(1, 2)
    elif ctx.main is not None:
        out[ctx.main] = Fraction(1)
    return out


def _seat_text(seat_id):
    return "" if seat_id is None else str(seat_id)


def context_of(state, seat):
    """The context of a seat under the state's phi contract: phi None when the record has no usable features or its feature contract does
    not match. None when the seat's enemy list is malformed."""
    phi = lcr.phi_of(getattr(seat, "map_features", None), state.contract)
    if phi is not None and not lcr.contract_matches(state.contract_hash, lcr.contract_identity(getattr(seat, "feature_contract", None))):
        phi = None
    try:
        return Context(seat.own_faction, seat.enemies, seat.main_target, seat.main_target_style, phi)
    except (TypeError, ValueError):
        return None


def row_of(state, seat):
    """I1: the B and C row of one seat, (seat id text, Context, v, sigma_pm), or None when the seat gives no row."""
    sp = lcr.sigma_pm(seat)
    events = getattr(seat, "events", None)
    value = getattr(seat, "value", None)
    if sp is None or not _is_int(events) or events <= 0 or getattr(seat, "read", None) is not True:
        return None
    if not _is_int(value) or not kit.LN_MICRO_MIN_V <= value <= kit.LN_MICRO_MAX_V:
        return None
    if getattr(seat, "value_changed", None) is not False or getattr(seat, "clamp_hit", None) is True:
        return None
    ctx = context_of(state, seat)
    if ctx is None or ctx.phi is None or len(ctx.enemies) > MAX_SEATS:
        return None
    return (_seat_text(getattr(seat, "seat_id", None)), ctx, value, sp)


# ---------------------------------------------------------------- state

class BStats:
    """B's exact sums of one (table, knob). cols = the tracked columns; xx[(a, b)] (a <= b) = sum omega c_a c_b; xx_x[a] = sum omega c_a x;
    xs[a] = sum omega c_a sigma_pm; pairs[p] = distinct evidence games in which pair column p was nonzero."""

    def __init__(self):
        self.cols = set()
        self.xx = {}
        self.xx_x = {}
        self.xs = {}
        self.pairs = {}
        for name in B_COUNTERS:
            setattr(self, name, 0)

    def kind_count(self, kind):
        return sum(1 for c in self.cols if c[0] == kind)


class CBank:
    """C's ring of one (table, knob): slots = [seq, game id, rows] in seq order, rows = ((seat id text, Context, v, sigma_pm), ...) in
    text order; last_seq = the seq of the last admitted slot (None before the first)."""

    def __init__(self):
        self.slots = []
        self.last_seq = None
        for name in C_COUNTERS:
            setattr(self, name, 0)


class BCEntry:
    def __init__(self):
        self.b = BStats()
        self.c = CBank()


class BCState:
    """The B/C side-file state for one run: the phi contract (the council state's, C6) and one BCEntry per (knob, table)."""

    def __init__(self, contract=(), contract_hash=None):
        probe = lcr.CouncilState(contract, contract_hash)  # the council state's validation and normal form (C6: one phi contract)
        if len(probe.contract) > PHI_MAX:
            raise ValueError("rulings 01 Q6: the phi contract holds at most %d features" % PHI_MAX)
        self.contract = probe.contract
        self.contract_hash = probe.contract_hash
        self.entries = {}  # (knob, table) -> BCEntry
        self.ops = 0  # deterministic work counter (never stored)

    @classmethod
    def for_council(cls, cstate):
        h = cstate.contract_hash
        return cls(cstate.contract, None if h is None else {"version": h[0], "sha256": h[1]})

    @property
    def d(self):
        return len(self.contract)

    def entry(self, knob, table_name):
        e = self.entries.get((knob, table_name))
        if e is None:
            e = self.entries[(knob, table_name)] = BCEntry()
        return e


# ---------------------------------------------------------------- B

def b_columns(ctx):
    """The permille columns of a context, nonzero only: {column key: int}."""
    cols = {INTERCEPT: PERMILLE}
    if ctx.own is not None:
        cols[("own", ctx.own)] = PERMILLE
    enemy = {}
    for faction, share in sorted(enemy_shares(ctx).items()):
        value = _round_fraction(share * PERMILLE)
        if value:
            enemy[faction] = value
            cols[("enemy", faction)] = value
    if ctx.style is not None:
        cols[("style", ctx.style)] = PERMILLE
    for j, p in enumerate(ctx.phi or ()):
        if p:
            cols[("phi", "%02d" % j)] = p
    if ctx.own is not None:
        for faction, value in enemy.items():
            cols[("pair", ctx.own, faction)] = value
    return cols


def b_add_rows(state, bs, rows, omega, refused=None):
    """Add the rows of ONE evidence game of one table to B's exact sums. rows = [(Context, x micro-log, sigma_pm)], omega = the row weight
    (720720 / rows). New columns are created in sorted key order under the caps (a pair needs its own and enemy columns); integer adds.
    refused: an optional list that receives every column key a cap refused in this game (Fable N4, 12-19: DEV says which)."""
    if not rows or not _is_int(omega) or omega <= 0:
        raise ValueError("b_add_rows takes >= 1 row and an int omega > 0")
    full = []
    for (ctx, x, s) in rows:
        if not (_is_int(x) and _is_int(s) and -SIGMA_FULL <= s <= SIGMA_FULL):
            raise ValueError("a B row is (Context, int x, int sigma_pm in -1000..1000)")
        full.append((b_columns(ctx), x, s))
    counts = {kind: bs.kind_count(kind) for kind in KIND_CAPS}
    for key in sorted({k for cols, _x, _s in full for k in cols if k not in bs.cols}):
        if key == INTERCEPT:
            bs.cols.add(key)
            continue
        kind = key[0]
        if kind == "pair" and (("own", key[1]) not in bs.cols or ("enemy", key[2]) not in bs.cols):
            bs.col_cap += 1
            if refused is not None:
                refused.append(key)
            continue
        if counts[kind] >= KIND_CAPS[kind]:
            bs.col_cap += 1
            if refused is not None:
                refused.append(key)
            continue
        bs.cols.add(key)
        counts[kind] += 1
    present = set()
    ops = 0
    for cols, x, s in full:
        keys = sorted(k for k in cols if k in bs.cols)
        for i, a in enumerate(keys):
            wa = omega * cols[a]
            for b in keys[i:]:
                bs.xx[(a, b)] = bs.xx.get((a, b), 0) + wa * cols[b]
            bs.xx_x[a] = bs.xx_x.get(a, 0) + wa * x
            bs.xs[a] = bs.xs.get(a, 0) + wa * s
            if a[0] == "pair":
                present.add(a)
        nz = len(keys)
        ops += 1 + nz * (nz + 1) // 2 + 2 * nz
    for key in present:
        bs.pairs[key] = bs.pairs.get(key, 0) + 1
    bs.games += 1
    bs.rows += len(rows)
    state.ops += ops


def _exact_div(num, den):
    """num / den for an exact division (Bareiss guarantees it), through floor_div on a positive divisor (rule C4)."""
    if den < 0:
        num, den = -num, -den
    q = kit.floor_div(num, den)
    if q * den != num:
        raise ArithmeticError("Bareiss: an inexact division")
    return q


def bareiss_solve(matrix, rhs):
    """Solve matrix x = rhs exactly for an n x n integer matrix (n >= 1): fraction-free Bareiss elimination in a fixed order (pivot = the
    first nonzero entry at or below the diagonal), then integer back substitution. Returns (nums, det) with det > 0 and x_i = nums_i / det
    exactly (det = |the last pivot| = |det(matrix)|), or None when the matrix is singular."""
    n = len(matrix)
    if n == 0 or len(rhs) != n or any(len(row) != n for row in matrix):
        raise ValueError("bareiss_solve takes an n x n matrix (n >= 1) and n right-hand sides")
    m = [list(row) + [b] for row, b in zip(matrix, rhs)]
    if not all(_is_int(v) for row in m for v in row):
        raise ValueError("bareiss_solve takes integers only")
    prev = 1
    for k in range(n):
        pivot = None
        for r in range(k, n):
            if m[r][k] != 0:
                pivot = r
                break
        if pivot is None:
            return None
        if pivot != k:
            m[k], m[pivot] = m[pivot], m[k]
        row_k = m[k]
        pk = row_k[k]
        for i in range(k + 1, n):
            row_i = m[i]
            mik = row_i[k]
            for j in range(k + 1, n + 1):
                row_i[j] = _exact_div(row_i[j] * pk - mik * row_k[j], prev)
            row_i[k] = 0
        prev = pk
    det = m[n - 1][n - 1]
    nums = [0] * n
    for i in range(n - 1, -1, -1):
        acc = det * m[i][n]
        for j in range(i + 1, n):
            acc -= m[i][j] * nums[j]
        nums[i] = _exact_div(acc, m[i][i])
    if det < 0:
        det = -det
        nums = [-v for v in nums]
    return nums, det


def b_fit(bs, kappa, lambda_micro=B_LAMBDA_MICRO, n_int=B_N_INT):
    """B's exact ridge solve at kappa (no support floor; evaluate_b applies them). Returns {"reason": None, "active": [column keys],
    "beta": {key: int}, "nums": [...], "det": int} (the log value is sum_j beta_j c_j / 1000 micro-log) or {"reason": "no_rows" |
    "singular", ...}."""
    _check_kappa(kappa)
    if not _is_int(lambda_micro) or lambda_micro < 0 or not _is_int(n_int) or n_int < 1:
        raise ValueError("learn.b.lambda is an int >= 0 (micro game-equivalents), learn.b.n_int an int >= 1")
    if bs is None or bs.games == 0 or not bs.cols:
        return {"reason": "no_rows", "active": []}
    active = [c for c in sorted(bs.cols) if c[0] != "pair" or bs.pairs.get(c, 0) >= n_int]
    ridge = lambda_micro * OMEGA_LCM  # lambda x 720720 x 1000^2, lambda in micro game-equivalents
    matrix = []
    for a in active:
        row = []
        for b in active:
            value = bs.xx.get((a, b) if a <= b else (b, a), 0)
            if a == b and a != INTERCEPT:
                value += ridge
            row.append(kappa * value)
        matrix.append(row)
    # x 1000: the prediction is sum_j beta_j c_j / 1000 (b_log_value), so sum_b xx_ab beta_b = 1000 x sum omega c_a z with the label
    # z = x + 10^6 sigma / kappa (units fix 12-19: without it beta came out 1000 times too small)
    rhs = [PERMILLE * (kappa * bs.xx_x.get(a, 0) + MICRO * bs.xs.get(a, 0)) for a in active]
    solved = bareiss_solve(matrix, rhs)
    if solved is None:
        return {"reason": "singular", "active": active}
    nums, det = solved
    beta = {a: kit.round_half_away(num, det) for a, num in zip(active, nums)}
    return {"reason": None, "active": active, "beta": beta, "nums": nums, "det": det}


def b_log_value(fit, ctx):
    """RoundHalfAway(sum_j beta_j x col_j(c), 1000) in micro-log over the active columns."""
    cols = b_columns(ctx)
    return kit.round_half_away(sum(fit["beta"][a] * cols[a] for a in fit["active"] if a in cols), PERMILLE)


def b_value(fit, ctx):
    """V_B(c) = ClampStore(ExpPermille(b_log_value))."""
    return fla.clamp_store(kit.exp_permille(b_log_value(fit, ctx)))


def evaluate_b(state, knob, table_name, ctx, kappa, lambda_micro=B_LAMBDA_MICRO, n_int=B_N_INT, min_games=B_MIN_GAMES, fit=None):
    """V_B for one context, or the abstain reasons (B_REASONS order). kappa None = unmeasured. fit: a b_fit result at this kappa (reuse)."""
    entry = state.entries.get((knob, table_name))
    bs = entry.b if entry is not None else None
    res = {"value": None, "log_value": None, "reason": None, "reasons": [], "games": bs.games if bs else 0,
           "columns": len(bs.cols) if bs else 0, "active": 0}
    reasons = []
    if kappa is None:
        reasons.append("kappa_unmeasured")
    if bs is None or bs.games == 0:
        reasons.append("no_rows")
    elif bs.games < min_games:
        reasons.append("min_games")
    if ctx.phi is None or len(ctx.phi) != state.d:
        reasons.append("no_phi")
    if not reasons:
        if fit is None:
            fit = b_fit(bs, kappa, lambda_micro, n_int)
        if fit["reason"] is not None:
            reasons.append(fit["reason"])
        else:
            res["active"] = len(fit["active"])
            res["log_value"] = b_log_value(fit, ctx)
            res["value"] = fla.clamp_store(kit.exp_permille(res["log_value"]))
    res["reasons"] = [r for r in B_REASONS if r in reasons]
    res["reason"] = res["reasons"][0] if res["reasons"] else None
    return res


# ---------------------------------------------------------------- C

def _row_sort_key(row):
    seat, ctx, v, s = row
    return (seat, json.dumps([ctx.key(), v, s], separators=(",", ":")))


def c_admit(state, bank, seq, game_id, rows):
    """Append one slot (the game's rows, text order); evict the lowest seq at K + 1. A game id already in the ring is a replay: no change
    (returns False). A seq not above the ring's last seq raises ValueError (the driver checks it before A's step)."""
    if not rows or len(rows) > MAX_ROWS or not _is_int(seq) or not isinstance(game_id, str):
        raise ValueError("a slot is (int seq, str game id, 1..%d rows)" % MAX_ROWS)
    if any(slot[1] == game_id for slot in bank.slots):
        return False
    if bank.last_seq is not None and seq <= bank.last_seq:
        raise ValueError("C's ring admits a rising seq only (%d after %d)" % (seq, bank.last_seq))
    bank.slots.append([seq, game_id, tuple(sorted(rows, key=_row_sort_key))])
    bank.last_seq = seq
    bank.appended += 1
    state.ops += len(rows)
    if len(bank.slots) > BANK_K:
        low = min(range(len(bank.slots)), key=lambda i: bank.slots[i][0])
        del bank.slots[low]
        bank.evicted += 1
        state.ops += 1
    return True


def c_label(v, sigma_pm, kappa):
    """y = ClampStore(RoundHalfAway(v x ExpPermille(RoundHalfAway(sigma x 10^6, kappa)), 1000))."""
    _check_kappa(kappa)
    return fla.clamp_store(kit.round_half_away(v * kit.exp_permille(kit.round_half_away(sigma_pm * MICRO, kappa)), PERMILLE))


def c_distance(query, row, params=C_PARAMS):
    """The graded distance d in permille of a map unit, an exact Fraction: sum |dphi_j| (phi is in permille of a map unit), plus delta_f
    [own differs], delta_s [style differs], delta_e x (1 - E_eff share overlap). Both contexts known and of one phi length. The bandwidth h
    enters the kernel, not the distance (Orchestrator ruling 2, 12-19)."""
    d = Fraction(sum(abs(a - b) for a, b in zip(query.phi, row.phi)))
    if query.own != row.own:
        d += params["delta_f"]
    if query.style != row.style:
        d += params["delta_s"]
    qa = enemy_shares(query)
    ra = enemy_shares(row)
    overlap = sum((min(qa[f], ra[f]) for f in sorted(qa) if f in ra), Fraction(0))
    d += params["delta_e"] * (1 - overlap)
    return d


def c_kernel(query, row, params=C_PARAMS):
    """The triangular kernel with bandwidth h (Orchestrator ruling 2, 12-19): k = max(0, 1000 - RoundHalfAway(1000 x d / h)) in 0..1000;
    0 when either context is unknown (contract 13). h = 1000 gives 1000 - d; h = 500 gives contract 13's 1000 - 2d: one formula
    (the kernel itself takes any h > 0; evaluate_c accepts learn.c.h in 1000..8000 only, Orchestrator 12-19)."""
    if not query.known() or not row.known() or len(query.phi) != len(row.phi):
        return 0
    return max(0, PERMILLE - _round_fraction(c_distance(query, row, params) * PERMILLE / params["h"]))


def c_slot_terms(bank, query, kappa, params=C_PARAMS):
    """Per slot, in ring order: (seq, (720720 // n) x sum k_i, (720720 // n) x sum k_i y_i); the y term is 0 when kappa is None."""
    out = []
    for seq, _gid, rows in bank.slots:
        factor = OMEGA_LCM // len(rows)
        w = 0
        wy = 0
        for (_seat, ctx, v, s) in rows:
            k = c_kernel(query, ctx, params)
            if k:
                w += k
                if kappa is not None:
                    wy += k * c_label(v, s, kappa)
        out.append((seq, factor * w, factor * wy))
    return out


def evaluate_c(state, knob, table_name, ctx, kappa, params=C_PARAMS):
    """V_C for one context, or the abstain reasons (C_REASONS order). kappa None = unmeasured (support and mass are still reported)."""
    _check_c_params(params)
    if kappa is not None:
        _check_kappa(kappa)
    entry = state.entries.get((knob, table_name))
    bank = entry.c if entry is not None else None
    res = {"value": None, "reason": None, "reasons": [], "support": 0, "mass_milli": 0, "slots": len(bank.slots) if bank else 0}
    reasons = []
    if not ctx.known() or len(ctx.phi) != state.d:
        reasons.append("unknown_context")
    if kappa is None:
        reasons.append("kappa_unmeasured")
    if "unknown_context" not in reasons:
        terms = c_slot_terms(bank, ctx, kappa, params) if bank is not None else []
        support = sum(1 for t in terms if t[1] > 0)
        mass = sum(t[1] for t in terms)
        weighted = sum(t[2] for t in terms)
        res["support"] = support
        res["mass_milli"] = kit.floor_div(mass, OMEGA_LCM)
        if support < C_MIN_GAMES:
            reasons.append("support")
        if mass < C_MIN_MASS * OMEGA_LCM:
            reasons.append("mass")
        if not reasons:
            tau = params["tau"]
            res["value"] = fla.clamp_store(kit.round_half_away(tau * OMEGA_LCM * C_V_PRIOR + weighted, tau * OMEGA_LCM + mass))
    res["reasons"] = [r for r in C_REASONS if r in reasons]
    res["reason"] = res["reasons"][0] if res["reasons"] else None
    return res


# ---------------------------------------------------------------- the driver

def apply_game_bc(state, cstate, table, game_id, knob, seats, seq=None, step=None, trace=None):
    """ONE game of ONE knob: plan B's and C's rows (pre-game table: replay keys and targets), run the fitter step exactly once, then commit.

    step: None = learn_council_resp.apply_game_council(cstate, table, game_id, knob, seats, seq=seq, trace=trace); else a zero-argument
    callable that runs the step once and returns its result (for example lambda: learn_council_r.apply_game_r(rstate, cstate, table,
    game_id, knob, seats, seq=seq)). A replay or a non-evidence game is an exact hold of B and C. Returns what the step returns.
    B and C commit on the PLAN's verdict (pre-game), so the step must apply the game: after it, every planned table's applied key
    "game|table|knob" must be set, else ValueError and B and C hold (Fable N2, 12-19; a caller bug, never a silent drift)."""
    if cstate is None and step is None:
        raise ValueError("apply_game_bc needs the council state or a step")
    if cstate is not None and (cstate.contract != state.contract or cstate.contract_hash != state.contract_hash):
        raise ValueError("C6: the B/C state and the council state carry one phi contract")
    plan = None if state.contract and lcr.agreed_game_phi(seats, state) is None else _plan(state, table, game_id, knob, seats, seq)
    if step is None:
        changed = lcr.apply_game_council(cstate, table, game_id, knob, seats, seq=seq, trace=trace)
    else:
        changed = step()
    if plan is not None:
        missing = [t for (t, _rows, _seq) in plan["steps"] if not table.is_applied("%s|%s|%s" % (game_id, t, knob))]
        if missing:
            raise ValueError("N2: the step did not apply game %s for %s; B and C hold" % (game_id, ", ".join(missing)))
        _commit(state, knob, plan, trace)
    return changed


def _plan(state, table, game_id, knob, seats, seq):
    """B's and C's rows per target table from the seats, or None for a hold. Nothing is written here."""
    if game_id is None or knob is None or not seats:
        return None
    valid = [s for s in seats if lcr.admitted_signal(s) is not None]
    if not valid:
        return None
    targets = sorted({s.personality for s in valid if s.personality and s.personality != ANY}) + [ANY]
    if any(table.is_applied("%s|%s|%s" % (game_id, t, knob)) for t in targets):
        return None  # a replay: idempotent
    if not lcr.is_evidence(seats, valid):
        return None  # the evidence rule: an exact hold of B's statistics and C's bank
    if seq is not None and not _is_int(seq):
        raise ValueError("seq is an int or None")
    if not isinstance(game_id, str):
        raise ValueError("game_id is a str")
    steps = []
    for target in targets:
        group = valid if target == ANY else [s for s in valid if s.personality == target]
        rows = [r for r in (row_of(state, s) for s in group) if r is not None]
        if not rows:
            continue  # I3: no row in this table, nothing changes there
        entry = state.entries.get((knob, target))
        bank = entry.c if entry is not None else None
        if bank is not None and any(slot[1] == game_id for slot in bank.slots):
            continue  # already in the ring: a replay for this table
        if len(rows) > MAX_ROWS:
            steps.append((target, None, None))
            continue
        if seq is None:
            slot_seq = 1 if bank is None or bank.last_seq is None else bank.last_seq + 1
        else:
            if bank is not None and bank.last_seq is not None and seq <= bank.last_seq:
                raise ValueError("I9: seq %d does not rise above %d for (%s, %s); nothing was applied" % (seq, bank.last_seq, knob, target))
            slot_seq = seq
        steps.append((target, rows, slot_seq))
    return {"game_id": game_id, "steps": steps}


def _commit(state, knob, plan, trace=None):
    """Write one planned game. trace (DEV and tests, never stored) receives ("b_col_cap", game_id, table, (column texts)) when a cap
    refused columns: which own / enemy / style factions, phi features or pairs B could not take (Fable N4, 12-19)."""
    for (target, rows, slot_seq) in plan["steps"]:
        entry = state.entry(knob, target)
        if rows is None:
            entry.b.over_seats += 1
            entry.c.over_seats += 1
            continue
        omega = OMEGA_LCM // len(rows)  # ruling 5: integer division; 720720 divides every n <= 16 exactly
        remainder = OMEGA_LCM - omega * len(rows)
        if remainder:
            entry.b.wide_games += 1  # DEV log: a game whose row weights sum to 720720 - remainder (remainder < rows)
            entry.b.omega_remainder += remainder
        refused = []
        b_add_rows(state, entry.b, [(ctx, kit.ln_micro(v), s) for (_seat, ctx, v, s) in rows], omega, refused)
        if trace is not None and refused:
            trace.append(("b_col_cap", plan["game_id"], target, tuple(_col_text(k) for k in refused)))
        c_admit(state, entry.c, slot_seq, plan["game_id"], rows)


# ---------------------------------------------------------------- evaluation and diagnostics

def kappa_for(cstate, knob, kappa_used=None):
    """The kappa B and C use: kappa_used when given (forced; tests), else learn_council_resp.evaluate(cstate, knob)["kappa_used"] when
    measured, else None (unmeasured: B and C abstain; MEASURE_HOLD keeps it so today)."""
    if kappa_used is not None:
        _check_kappa(kappa_used)
        return kappa_used
    if cstate is None:
        return None
    res = lcr.evaluate(cstate, knob)
    return res["kappa_used"] if res["measured"] else None


def evaluate(state, knob, table_name, ctx, cstate=None, kappa_used=None, lambda_micro=B_LAMBDA_MICRO, n_int=B_N_INT,
             min_games=B_MIN_GAMES, c_params=C_PARAMS, b_fit_cache=None):
    """{"kappa": int or None, "b": evaluate_b(...), "c": evaluate_c(...)} for one (knob, table, context).
    b_fit_cache: an optional dict the caller keeps across the contexts of ONE unchanged state (Fable N3, 12-19): B's solve depends on
    the table, kappa, lambda and n_int only, so it runs once per key, not once per context. The caller drops the dict after any game."""
    kappa = kappa_for(cstate, knob, kappa_used)
    fit = None
    entry = state.entries.get((knob, table_name))
    if b_fit_cache is not None and kappa is not None and entry is not None and entry.b.games >= max(1, min_games):
        key = (knob, table_name, kappa, lambda_micro, n_int, entry.b.games, entry.b.rows)
        if key not in b_fit_cache:
            b_fit_cache[key] = b_fit(entry.b, kappa, lambda_micro, n_int)
        fit = b_fit_cache[key]
    return {"kappa": kappa,
            "b": evaluate_b(state, knob, table_name, ctx, kappa, lambda_micro, n_int, min_games, fit=fit),
            "c": evaluate_c(state, knob, table_name, ctx, kappa, c_params)}


def shadow_blend(legacy, weights, authority, predict_b, predict_c):
    """Calculate an offline B/C comparison against the supplied champion value.

    The zero-authority path never calls the predictors. Positive authority is
    for synthetic or calibration scoring only. The caller supplies lazy readers
    for the same knob, context and snapshot; None denotes an abstention.
    """
    if not _is_int(authority) or not 1 <= authority <= PERMILLE:
        return legacy
    if (not isinstance(weights, (tuple, list)) or len(weights) != 3
            or any(not _is_int(w) or not 0 <= w <= PERMILLE for w in weights)
            or sum(weights) != PERMILLE):
        return legacy

    a, b, c = weights
    total = a * legacy
    for weight, predict in ((b, predict_b), (c, predict_c)):
        if not weight:
            continue
        value = predict() if predict is not None else None
        if not _is_int(value) or not fla.STORE_MIN <= value <= fla.STORE_MAX:
            return legacy
        total += weight * value

    mixed = kit.round_half_away(total, PERMILLE)
    return legacy + kit.round_half_away((mixed - legacy) * authority, PERMILLE)


def diagnostics(state, knob, contexts=(), cstate=None, kappa_used=None, lambda_micro=B_LAMBDA_MICRO, n_int=B_N_INT,
                min_games=B_MIN_GAMES, c_params=C_PARAMS):
    """DEV rows per table of the knob (and per given context): B's games, rows, columns, cap and seat skips; C's slots, rows, appended,
    evicted; V_B / V_C or the abstain reason, C's support and mass. Ints, strings and None only."""
    kappa = kappa_for(cstate, knob, kappa_used)
    out = []
    for (k, t_name) in sorted(state.entries):
        if k != knob:
            continue
        entry = state.entries[(k, t_name)]
        fit = None
        if kappa is not None and entry.b.games:
            fit = b_fit(entry.b, kappa, lambda_micro, n_int)
        base = {"knob": knob, "table": t_name, "kappa": kappa, "b_games": entry.b.games, "b_rows": entry.b.rows,
                "b_columns": len(entry.b.cols), "b_active": len(fit["active"]) if fit is not None else 0, "b_col_cap": entry.b.col_cap,
                "b_over_seats": entry.b.over_seats, "b_wide_games": entry.b.wide_games, "b_omega_remainder": entry.b.omega_remainder,
                "c_slots": len(entry.c.slots), "c_rows": sum(len(s[2]) for s in entry.c.slots),
                "c_appended": entry.c.appended, "c_evicted": entry.c.evicted, "c_over_seats": entry.c.over_seats}
        if not contexts:
            out.append(base)
        for i, ctx in enumerate(contexts):
            rb = evaluate_b(state, knob, t_name, ctx, kappa, lambda_micro, n_int, min_games, fit=fit)
            rc = evaluate_c(state, knob, t_name, ctx, kappa, c_params)
            row = dict(base)
            row.update({"context": i, "b_value": rb["value"], "b_reason": rb["reason"], "c_value": rc["value"], "c_reason": rc["reason"],
                        "c_support": rc["support"], "c_mass_milli": rc["mass_milli"]})
            out.append(row)
    return out


def diagnostics_jsonl(state, knob, contexts=(), cstate=None, kappa_used=None):
    return "".join(json.dumps(row, sort_keys=True) + "\n" for row in diagnostics(state, knob, contexts, cstate, kappa_used))


# ---------------------------------------------------------------- the DEV side file (learn_council_bc_state.yaml)

class BCStateError(lcr.StateError):
    """A damaged B/C side file."""


class BCStateRefused(lcr.StateRefused, BCStateError):
    """Another format version, another root, other structural constants or another phi contract: never wiped, never read as this format,
    never overwritten; a driver exits with learn_council_resp.REFUSE_EXIT_CODE (5)."""


def _col_text(key):
    return json.dumps(list(key), separators=(",", ":"))


def _row_tree(row):
    seat, ctx, v, s = row
    tree = {"seat": seat, "enemies": {f: w for f, w in ctx.enemies}, "total": ctx.total, "phi": list(ctx.phi), "v": v, "sigma": s}
    if ctx.own is not None:
        tree["own"] = ctx.own
    if ctx.main is not None:
        tree["main"] = ctx.main
    if ctx.style is not None:
        tree["style"] = ctx.style
    return tree


def _b_tree(bs):
    xx = {}
    for (a, b), value in bs.xx.items():
        xx.setdefault(_col_text(a), {})[_col_text(b)] = value
    return {"counters": {c: getattr(bs, c) for c in B_COUNTERS}, "pairs": {_col_text(k): n for k, n in bs.pairs.items()},
            "xs": {_col_text(k): v for k, v in bs.xs.items()}, "xx": xx, "xx_x": {_col_text(k): v for k, v in bs.xx_x.items()}}


def _c_tree(bank):
    slots = {}
    for i, (seq, gid, rows) in enumerate(bank.slots):
        slots["%03d" % i] = {"game_id": gid, "seq": seq, "rows": {"%03d" % j: _row_tree(r) for j, r in enumerate(rows)}}
    tree = {"counters": {c: getattr(bank, c) for c in C_COUNTERS}, "slots": slots}
    if bank.last_seq is not None:
        tree["last_seq"] = bank.last_seq
    return tree


def _bc_tree(state):
    contract = {"%03d" % i: {"name": n, "c": c, "s": s, "index": x} for i, (n, c, s, x) in enumerate(state.contract)}
    config = dict(zip(CONFIG_KEYS, CONFIG_VALUES))
    config["contract"] = contract
    if state.contract_hash is not None:
        config["contract_sha256"] = state.contract_hash[1]
        if state.contract_hash[0] is not None:
            config["contract_version"] = state.contract_hash[0]
    tables = {}
    for (knob, t_name), entry in state.entries.items():
        tables.setdefault(knob, {})[t_name] = {"b": _b_tree(entry.b), "c": _c_tree(entry.c)}
    return {BC_STATE_ROOT: {"version": BC_STATE_VERSION, "config": config, "tables": tables}}


def bc_state_to_text(state):
    out = []
    lcr.dump_tree(_bc_tree(state), 0, out)
    return "".join(out)


def _need_dict(value, where):
    if not isinstance(value, dict):
        raise BCStateError("%s: not a mapping" % where)
    return value


def _need_int(value, where, lo=None, hi=None):
    if not _is_int(value) or (lo is not None and value < lo) or (hi is not None and value > hi):
        raise BCStateError("%s: not an integer in range: %r" % (where, value))
    return value


def _need_str(value, where):
    if not isinstance(value, str):
        raise BCStateError("%s: not a string: %r" % (where, value))
    return value


def _seq_items(tree, where, limit):
    _need_dict(tree, where)
    keys = sorted(tree)
    if keys != ["%03d" % i for i in range(len(keys))] or len(keys) > limit:
        raise BCStateError("%s: the entries are not 000..%03d (at most %d)" % (where, len(keys) - 1, limit))
    return [tree[k] for k in keys]


def _col_from(text, where, d):
    key = json.loads(text)
    if not isinstance(key, list) or not key or not all(isinstance(p, str) for p in key):
        raise BCStateError("%s: bad column %r" % (where, text))
    key = tuple(key)
    kind = key[0]
    ok = (key == INTERCEPT or (kind in ("own", "enemy", "style") and len(key) == 2)
          or (kind == "pair" and len(key) == 3) or (kind == "phi" and len(key) == 2 and key[1] in {"%02d" % j for j in range(d)}))
    if not ok:
        raise BCStateError("%s: bad column %r" % (where, text))
    return key


def _b_from(bs, tree, where, d):
    tree = _need_dict(tree, where)
    if set(tree) != {"counters", "pairs", "xs", "xx", "xx_x"}:
        raise BCStateError("%s: the entries are not counters, pairs, xs, xx, xx_x" % where)
    counters = _need_dict(tree["counters"], where + ".counters")
    if set(counters) != set(B_COUNTERS):
        raise BCStateError("%s: the counters are not %s" % (where, ", ".join(B_COUNTERS)))
    for c in B_COUNTERS:
        setattr(bs, c, _need_int(counters[c], where + "." + c, 0))
    for a_text, inner in _need_dict(tree["xx"], where + ".xx").items():
        a = _col_from(a_text, where + ".xx", d)
        for b_text, value in _need_dict(inner, where + ".xx").items():
            b = _col_from(b_text, where + ".xx", d)
            if not a <= b:
                raise BCStateError("%s.xx: the pair %r, %r is not in key order" % (where, a, b))
            bs.xx[(a, b)] = _need_int(value, where + ".xx")
    cols = {a for (a, b) in bs.xx if a == b}
    if any(a not in cols or b not in cols for (a, b) in bs.xx) or any(bs.xx[(c, c)] <= 0 for c in cols):
        raise BCStateError("%s: a cross product names a column without a positive diagonal" % where)
    if (cols and INTERCEPT not in cols) or (bool(cols) != (bs.games > 0)):
        raise BCStateError("%s: the columns disagree with the game count" % where)
    for kind, cap in KIND_CAPS.items():
        if sum(1 for c in cols if c[0] == kind) > cap:
            raise BCStateError("%s: more than %d %s columns" % (where, cap, kind))
    if len(cols) > B_MAX_COLUMNS:
        raise BCStateError("%s: more than %d columns" % (where, B_MAX_COLUMNS))
    for c in cols:
        if c[0] == "pair" and (("own", c[1]) not in cols or ("enemy", c[2]) not in cols):
            raise BCStateError("%s: pair column %r without its own and enemy columns" % (where, c))
    bs.cols = cols
    for name in ("xx_x", "xs"):
        target = getattr(bs, name)
        for text, value in _need_dict(tree[name], where + "." + name).items():
            key = _col_from(text, where + "." + name, d)
            if key not in cols:
                raise BCStateError("%s.%s: %r is not a column" % (where, name, key))
            target[key] = _need_int(value, where + "." + name)
    for text, value in _need_dict(tree["pairs"], where + ".pairs").items():
        key = _col_from(text, where + ".pairs", d)
        if key[0] != "pair" or key not in cols:
            raise BCStateError("%s.pairs: %r is not a pair column" % (where, key))
        bs.pairs[key] = _need_int(value, where + ".pairs", 1, bs.games)
    if set(bs.pairs) != {c for c in cols if c[0] == "pair"}:
        raise BCStateError("%s: every pair column carries its game count" % where)


def _row_from(tree, where, d):
    tree = _need_dict(tree, where)
    required = {"seat", "enemies", "total", "phi", "v", "sigma"}
    if not required <= set(tree) or set(tree) - required - {"own", "main", "style"}:
        raise BCStateError("%s: bad row entries %r" % (where, sorted(tree)))
    enemies = _need_dict(tree["enemies"], where + ".enemies")
    if len(enemies) > MAX_SEATS:
        raise BCStateError("%s: more than %d enemy factions" % (where, MAX_SEATS))
    pairs = [(f, _need_int(w, where + ".enemies", 1)) for f, w in sorted(enemies.items())]
    named = sum(w for _f, w in pairs)
    total = _need_int(tree["total"], where + ".total", named)
    if total > named:
        pairs.append((None, total - named))
    phi = tree["phi"]
    if not isinstance(phi, list) or len(phi) != d:
        raise BCStateError("%s: phi does not have %d features" % (where, d))
    phi = tuple(_need_int(p, where + ".phi", -lcr.PHI_CLAMP, lcr.PHI_CLAMP) for p in phi)
    main = tree.get("main")
    if main is not None and (not isinstance(main, str) or not main):
        raise BCStateError("%s: bad main target" % where)
    own = _need_str(tree["own"], where + ".own") if "own" in tree else None
    style = _need_str(tree["style"], where + ".style") if "style" in tree else None
    ctx = Context(own, pairs, main, style, phi)
    v = _need_int(tree["v"], where + ".v", kit.LN_MICRO_MIN_V, kit.LN_MICRO_MAX_V)
    s = _need_int(tree["sigma"], where + ".sigma", -SIGMA_FULL, SIGMA_FULL)
    return (_need_str(tree["seat"], where + ".seat"), ctx, v, s)


def _c_from(bank, tree, where, d):
    tree = _need_dict(tree, where)
    if set(tree) - {"last_seq"} != {"counters", "slots"}:
        raise BCStateError("%s: the entries are not counters, slots[, last_seq]" % where)
    counters = _need_dict(tree["counters"], where + ".counters")
    if set(counters) != set(C_COUNTERS):
        raise BCStateError("%s: the counters are not %s" % (where, ", ".join(C_COUNTERS)))
    for c in C_COUNTERS:
        setattr(bank, c, _need_int(counters[c], where + "." + c, 0))
    prev = None
    ids = set()
    for slot in _seq_items(tree["slots"], where + ".slots", BANK_K):
        slot = _need_dict(slot, where + ".slots")
        if set(slot) != {"game_id", "rows", "seq"}:
            raise BCStateError("%s: a slot is game_id, rows, seq" % where)
        seq = _need_int(slot["seq"], where + ".seq")
        gid = _need_str(slot["game_id"], where + ".game_id")
        if (prev is not None and seq <= prev) or gid in ids:
            raise BCStateError("%s: the slots are not in rising seq order with distinct game ids" % where)
        prev = seq
        ids.add(gid)
        rows = [_row_from(r, where + ".rows", d) for r in _seq_items(slot["rows"], where + ".rows", MAX_ROWS)]
        if not rows or rows != sorted(rows, key=_row_sort_key):
            raise BCStateError("%s: a slot's rows are empty or not in text order" % where)
        bank.slots.append([seq, gid, tuple(rows)])
    if "last_seq" in tree:
        bank.last_seq = _need_int(tree["last_seq"], where + ".last_seq")
        if prev is not None and bank.last_seq < prev:
            raise BCStateError("%s: last_seq below the newest slot" % where)
    elif bank.slots:
        raise BCStateError("%s: slots without last_seq" % where)
    if len(bank.slots) > bank.appended:
        raise BCStateError("%s: more slots than appended games" % where)


def _bc_from_body(body):
    config = _need_dict(body.get("config"), "config")
    if tuple(config.get(k) for k in CONFIG_KEYS) != CONFIG_VALUES:
        raise BCStateRefused("the B/C state was written under other structural constants (%s): refused, the file is untouched"
                             % ", ".join(CONFIG_KEYS))
    if set(config) - set(CONFIG_KEYS) - {"contract", "contract_sha256", "contract_version"}:
        raise BCStateError("config: unknown entries")
    contract = [(e["name"], e["c"], e["s"], e["index"]) for _k, e in sorted(_need_dict(config.get("contract", {}), "contract").items())]
    identity = None
    if "contract_sha256" in config:
        identity = {"version": config.get("contract_version"), "sha256": config["contract_sha256"]}
    state = BCState(contract, identity)
    d = state.d
    for knob, tables in _need_dict(body.get("tables", {}), "tables").items():
        for t_name, eb in _need_dict(tables, "tables/" + knob).items():
            where = "%s/%s" % (knob, t_name)
            eb = _need_dict(eb, where)
            if set(eb) != {"b", "c"}:
                raise BCStateError("%s: the entries are not b, c" % where)
            entry = state.entry(knob, t_name)
            _b_from(entry.b, eb["b"], where + ".b", d)
            _c_from(entry.c, eb["c"], where + ".c", d)
    return state


def bc_state_from_text(text):
    """The side file's state. BCStateRefused for another root, format version or structural constants; BCStateError when damaged."""
    try:
        tree = lcr.parse_tree(text)
    except lcr.StateError as exc:
        raise BCStateError(str(exc))
    if len(tree) != 1 or not isinstance(next(iter(tree.values())), dict):
        raise BCStateError("the side file has not exactly one root mapping")
    root = next(iter(tree))
    if root != BC_STATE_ROOT:
        raise BCStateRefused("root %r is not a B/C side file (%s): refused, neither wiped nor read" % (root, BC_STATE_ROOT))
    body = tree[root]
    if set(body) - {"version", "config", "tables"}:
        raise BCStateError("unknown entries under %s" % BC_STATE_ROOT)
    version = body.get("version")
    if version != BC_STATE_VERSION:
        raise BCStateRefused("B/C side-file format version %r, this fitter reads version %d: refused, neither wiped nor read"
                             % (version, BC_STATE_VERSION))
    try:
        return _bc_from_body(body)
    except lcr.StateError:
        raise
    except (KeyError, TypeError, ValueError, AttributeError, IndexError) as exc:
        raise BCStateError("malformed B/C side file: %r" % (exc,))


def save_bc_state(path, state):
    """Atomic write of the side file (temp + replace), LF line ends."""
    text = bc_state_to_text(state)
    tmp = "%s.tmp.%d" % (path, os.getpid())
    with open(tmp, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(tmp, path)


def load_bc_state(path, contract=(), contract_hash=None):
    """The side file for this run, or a new empty state when it does not exist yet. Read only: the file is never written here. Another
    phi contract or contract hash is refused (BCStateRefused): a new contract needs a successor side-file name, by ruling."""
    expected = BCState(contract, contract_hash)
    if not os.path.exists(path):
        return expected
    with open(path, "r", encoding="utf-8", newline="") as handle:
        state = bc_state_from_text(handle.read())
    if state.contract != expected.contract or state.contract_hash != expected.contract_hash:
        raise BCStateRefused("%s was written for contract %r / %r; the run has %r / %r: refused, the file is untouched"
                             % (path, state.contract, state.contract_hash, expected.contract, expected.contract_hash))
    return state


def load_bc_state_for(path, cstate):
    """load_bc_state under the council state's phi contract (C6)."""
    h = cstate.contract_hash
    return load_bc_state(path, cstate.contract, None if h is None else {"version": h[0], "sha256": h[1]})
