#!/usr/bin/env python3
"""LEARN_COUNCIL step 4 with addendum 03: the response-model slope estimator of the DEV fitter (offline python only).

Binding spec (fleet pending/):
- LEARN_COUNCIL_01_DESIGN_02.md section 3 (sigma_pm, x = LnMicro(v), the row conditions, omega = 720720 / admitted seats, the group key),
  4.5 (evidence rule) and 10 (rounding C4, determinism);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_01.md: the foreign-shift instrument Z (section 2) and the sign-blind evidence rule on per-knob
  `events` (section 5). Its section 3 (estimator, M1-M4, shrinkage) is replaced by addendum 03;
- Fable's review of addendum 01 (E1: Z_g sums only games in which group g has NO seat in that table; E2/E3 are test conditions; N1 logging);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_02.md: the delete-one-bucket jackknife over 32 SHA-256 buckets, M1's G >= 16 buckets, build choices
  1-6; Fable's PASS on it: C1 (every degenerate leave-out = unmeasured with a reason, never an exception), C2 (a scope count > 16 or a lambda
  denominator outside D gives no point and is counted as z_skip; A's step still runs), C3 (brute-force test), v_mismatch / z_skip counts;
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_03.md (926d6244): points (game, group), forward deviations over H = 4 points, Z in levels from strictly
  earlier games with E1 kept, admission decided before the window, no row selected by its own signal, bounded state, the jackknife over
  finished points, the new M1-M4, shrinkage on S_xx, and K1-K4 from Fable's interim review (9bc9190a);
- Fable's review of addendum 03 (R_LEARN_COUNCIL_ADDENDUM_03_926D6244_FABLE_01.md): conditions A1-A6, worded below.

What this module holds
- admitted_signal, sigma_pm, bucket_of, join_records, contract_identity / contract_matches, phi_of, row_table, group_key, seat_lambda(_int),
  fitter_value: unchanged from step 4 (bf493b35).
- apply_game_council(state, table, game_id, knob, seats, ...): runs fit_learn_all.apply_game ONCE with a sink (A's real step, unchanged), then
  the council update: the qualifying rows of one group in the game form ONE point (add_point), plus the E1 Z bookkeeping.
- add_point(state, knob, g, game_key, bucket, W, Sx, Ss, Sp, Z): a point arrives, its admission is decided (A1), and the oldest point of the
  group's ring finishes when H later points exist; an admitted finished point adds its contribution to its bucket's exact sums.
- evaluate(state, knob, ...): kappa_hat, pi_hat, V_J of both, F1, M1-M4 by exact rational comparisons, kappa_used.
- diagnostics(state, knob, ...): the N1 rows per (table, knob), plus the pooled decision row (table "*").
- state_to_text / state_from_text / save_state / load_state: the deterministic DEV side file learn_council_state.yaml (format version 3).
- dump_tree / parse_tree: the side-file text grammar, public (Fable 11c6765b choice 10). _dump / _parse_tree stay as aliases;
  learn_council_r.py now calls the public names.

The estimator (addendum 03 sections 2-7). x_f, s_f, phi_f below are the addendum's forward deviations (x, s, phi with the degree sign).
- A point is (game, group) inside one table: W = sum omega, Sx = sum omega x, Ss = sum omega sigma_pm, Sp_j = sum omega phi_j over the
  group's qualifying rows of that game, and Z (one value: the key fixes lambda). Rows of one game are one time point.
- Before points enter their rings, x, s and phi are exactly W-weighted-centred within each table/game: A''_g = C A_g - (C/k_T) k_g A_T,
  C = OMEGA_LCM. A one-group table gives no point; its E1 totals still update and its single_group counter increments.
- Point t is finished when H later points of its group exist. With WF = sum W_u over those H points:
  x_f, s_f, phi_f are their A'' forward deviations; Z is not centred and stays at its pre-game level.
- Exact integer vector: (Z W WF, Sx WF - W SxF, Ss WF - W SsF, Sp_j WF - W SpF_j). Each product is divided by W WF^2; integer
  bins retain that denominator, so nothing stored is a Fraction and no denominator grows with the run.
- kappa_hat = -S_Zs~ / S_Zx~ is scale free after phi partialling. pi_hat and V_J(pi) remove the extra factor C and C^2 respectively.
- The |sigma| < 1000 row filter is REMOVED: a saturated row inside a window enters as data. events > 0, read == true, value_changed ==
  false and clamp_hit != true stay row filters (facts about how the value was played, not outcomes).
- Jackknife: a delete-one bucket drops every contribution stored in that bucket, including outcome cross-products attributed from later
  points. The transform is unchanged; V_J is computed over every bucket cell, including a cell whose count is zero.
- M1: >= 30 games holding an admitted finished point (K1, exact), >= 60 admitted finished points, >= 16 buckets with a positive cell
  count. Foreign attribution can add cells without adding a finished point.
- M2: S_xx~ = S_xx partialled on the kept phi columns >= (0.05 log)^2 x 30 and >= 2 x S0 (A5).
- M3: F1 >= 10 (A2). M4: kappa_hat > 0 and kappa_hat^2 >= M4_T^2 x V_J(kappa) (A4).
- kappa_used = clamp(RoundHalfAway(kappa_hat x (S_xx~ + S0), S_xx~), 1000, 20000); M2 keeps f = (S_xx~ + S0) / S_xx~ <= 1.5 (D2).

Fable's conditions on addendum 03 (wording chosen for the code review)
- A1 (add_point): admission is decided ONCE, when point t arrives, from the K = 4 points of its group immediately before it, finished or
  not, and stored as a flag on the point (ring entry index P_ADMITTED). "Earlier" / "before" = the order in which the fitter applies games,
  the same order Z uses (strictly earlier applied games). The fitter applies games in seq order and a replayed game is an exact no-op, so a
  late or replayed game can never change an old flag. Point t is admitted when its group has at least 2 earlier points and
  |sum of their Ss| <= 600 x (sum of their W), i.e. the W-weighted mean sigma_pm of those (up to K) points is inside the band. The last K
  points' (W, Ss) are kept in their own small ring (GroupState.adm), so the rule also holds for H < K (the H = 1 fallback).
- A2 (evaluate): pi_hat = S_Zx~ / S_ZZ~, both in levels with phi_f partialled out, and F1 = pi_hat^2 / V_J(pi), V_J(pi) the delete-one-bucket
  jackknife of the same ratio (scale free, so levels do no harm). "Undefined" = S_Zx~ == 0 or S_ZZ~ == 0: on the totals the reason is
  "undefined", on any leave-out "undefined_leave_out"; a singular phi_f system gives "phi_singular" / "phi_singular_leave_out"; a zero
  jackknife variance gives "undefined_variance". Each is an unmeasured verdict with its reason (C1), never an exception.
- A3 (TREND_DEFAULT): the trend column (the game seq per point; in this transform seq_f is minus the forward gap in seq) is OFF by default.
  E3 runs with and without it, for both drift signs, and both are reported. If E3 passes only with the column, TREND_DEFAULT becomes True
  by that result (Fable A3), never a looser threshold. This commit does not decide it.
- A4 (M4_T): kappa_hat > 0 and kappa_hat^2 >= M4_T^2 x V_J(kappa), M4_T = 3. Test N runs on P5-a (iii), on a 1v1 null fixture (opponents
  only) and on P5-b. Orchestrator pre-ruling: if N fails anywhere, M4 widens to t >= 4 (M4_T = 4) by that ruling; this commit keeps 3.
- A5 (M2): the two lines are S_xx >= (0.05)^2 x 30 = 3/40 and S_xx >= 2 x S0 = 2 x 3/80 = 3/40. They are EQUAL today (asserted below);
  both stay so the two reasons remain visible, and tuning one alone does not move M2.
- A6 (STATE_VERSION = 2): the side-file layout changed (point rings, admission rings, per-game markers, binned cells). A file of another
  format version is REFUSED like a contract mismatch (StateRefused, see K3): never wiped, never read as the new format, the file untouched.

Conditions K1-K4 (Fable 9bc9190a, built here)
- K1 (add_point, _finish): M1 counts games exactly. A game counts (in its bucket) the first time one of its admitted points finishes. Per
  (table, knob) and per knob (pooled) a marker map: game ordinal -> [counted 0/1, admitted points still unfinished]. The first admitted
  point of a game creates the entry; the entry is removed when its last admitted point finishes. A point that is not admitted can never make
  its game count, so it holds no entry; no point is ever dropped in this build (an unfinished point waits: bounded staleness). So a map holds
  at most groups x H entries. The game ordinal is the knob's evidence-game count, never the game id.
- K2 (evaluate): tables=[t] takes ONE table (anything else is a ValueError); tables=None is the pooled "*" row, whose game count is the
  knob-level marker count, so a game with points in two tables counts once.
- K3 (load_state): an existing side file whose phi contract, contract hash, trend flag, estimator constants (buckets, omega, lambda LCM,
  rate, scale, H, K, band, lag) or format version differ from the run's is REFUSED (StateRefused, REFUSE_EXIT_CODE = 5, the fitter's
  refusal code): never wiped, never overwritten; load_state only reads. A new contract needs a new side-file name, by ruling.
- K4 (CouncilState.ops): a deterministic work counter, not stored: one per seat examined, per qualifying seat row, per point arrival,
  1 + H per finished point, plus H per admitted point for foreign-cell attribution, and one per E1 total updated. The Budgets test asserts the per-game count and the side-file bytes; the wall
  clock is reported only.

Interpretations (stated for the code review)
- kappa is ONE slope per knob, pooled over every table (design 02 section 3). The N1 rows per (table, knob) are for logging only.
- Evidence (addendum 01 section 5): a game is evidence when some seat read the knob and some admitted seat has events > 0. A seat without
  `events` or without a read proof falls back to design 02's rule (admitted sigma != 0, and not read == false) and is A-only. A
  non-evidence game is an exact hold of the council state (A's own step still runs, unchanged).
- A point needs Z defined (the table holds a counted game and an entry for the knob), as step 4's rows did; a game without Z gives no point.
- The order of a group's points is the fitter's application order (A1); points are never re-sorted.
- M2's S_xx is the plain sum W x_f^2 (phi_f not partialled out), the addendum's literal "sum W x^2" of the forward deviation; the
  shrinkage uses the same S_xx.
- evaluate's "rows" = admitted finished points (M1's points); "seat_rows" counts the qualifying seat rows that formed points.
- LAG = 0: the optional lag L (learn.resp.lag) is not built; a nonzero L is set only by ruling (test S) and needs a ring of earlier Z totals.
- C2: a stepped table with a scope count > 16 adds nothing to that table's Z totals and gives no point; more than 16 admitted seats, or a
  lambda outside D, drop that game's points in the table. Each is one z_skip per (game, table).
- A recorded value outside the LnMicro table (50..20000) gives no row (counted as v_range_skip).

Numbers: Python ints and fractions.Fraction only; no float in any stored or compared value. Signed rounding only through the kit's
floor_div / round_half_away (rule C4). Every collection in the state is bounded by the contexts seen (tables, groups, scopes, buckets, bin
denominators) or by groups x (H + K) (rings, markers). A replayed game leaves the council state untouched.
"""
import hashlib
import json
import math
import os
import re
import sys
from fractions import Fraction

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import fit_learn_all as fla  # noqa: E402
import learn_council_kit as kit  # noqa: E402

ANY = fla.ANY
OMEGA_LCM = 720720  # LCM(1..16)
MAX_SEATS = 16
SIGMA_FULL = 1000
KAPPA_MIN = 1000
KAPPA_MAX = 20000
S0_DEFAULT = Fraction(3, 80)  # learn.resp.s0 prior: 0.0375 log^2 per unit row weight
M2_FLOOR = Fraction(3, 40)  # (0.05 log)^2 x 30
assert M2_FLOOR == 2 * S0_DEFAULT  # A5: M2's two lines are equal today; tuning one alone does not move M2
M1_GAMES = 30
M1_ROWS = 60
M1_BUCKETS = 16
M3_F1 = 10
# A4: kappa_hat^2 >= M4_T^2 x V_J(kappa). Orchestrator pre-ruling: if test N fails anywhere, M4 widens to t >= 4 (M4_T = 4) by that ruling.
M4_T = 3
M4_T2 = M4_T * M4_T
BUCKETS = 32
M5_T = None  # learn.resp.m5_t; structural. None fails closed until the selected threshold is reviewed.

H = 4  # learn.resp.h: the forward window (addendum 03 section 3); structural like BUCKETS, never learned. Fallback by ruling: H = 1
K_ADMIT = 4  # K: the earlier points the admission reads (section 5, A1); an estimator safety clamp, never learned
BAND = 600  # learn.resp.band (permille): |W-weighted mean sigma_pm of those points| <= BAND; an estimator safety clamp, never learned
LAG = 0  # learn.resp.lag (section 4): only L = 0 is built; a nonzero L is set only by ruling (test S)
assert H >= 1 and K_ADMIT >= 2 and 0 < BAND < SIGMA_FULL and LAG == 0

# A3: the trend column (seq per point) is off by default. E3 is run with and without it for both drift signs; if E3 passes only with the
# column, this becomes True by that result (Fable A3). It is not decided here.
TREND_DEFAULT = False

# Interim (Fable d854c47f point 4; Orchestrator 12-19): every evaluation reports UNMEASURED with reason "hold" and kappa_used = KAPPA_MAX
# until the Leader's slot-word run shows the addendum-03 tests passing; only the commit that passes them lifts this. The statistics are still
# computed and logged; only the verdict is held. B and C abstain and R steps with kappa_max. Tests of the statistics pass hold=False.
MEASURE_HOLD = True
PHI_CLAMP = 3000
MICRO = 10 ** 6
STATE_ROOT = "learn_council_state"
STATE_VERSION = 4  # COUNCIL-BATCH-01: an open batch and its pending E1 totals
REFUSE_EXIT_CODE = 5  # fit_learn_all.main's refusal exit code; a driver maps StateRefused to it (K3)

RATE_DEN = 25
assert Fraction(fla.RATE).limit_denominator(10 ** 6) == Fraction(1, RATE_DEN), "fit_learn_all.RATE is no longer 1/25"
assert fla.SCALE == 10 ** 9, "fit_learn_all.SCALE is no longer 10^9"
assert math.lcm(*range(1, MAX_SEATS + 1)) == OMEGA_LCM


def _lambda_lcm():
    """The common denominator of every lambda a context with at most 16 enemy players can give: 1/m, w/(m P), w/(2 m P), m in {3, 4}."""
    value = 1
    for m in (3, 4):
        for players in range(1, MAX_SEATS + 1):
            value = math.lcm(value, m, m * players, 2 * m * players)
    return value


LAMBDA_LCM = _lambda_lcm()
D = RATE_DEN * fla.SCALE * OMEGA_LCM * LAMBDA_LCM  # build choice 1
Z_SCALE = MICRO * D  # Z_int = Z (log units) x 10^6 x D


def _is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


# ---------------------------------------------------------------- the admitted signal (C6)

def admitted_signal(seat):
    """The signal A's step receives for this seat: seat_signal (clipped to [-1, 1]) when finite, else None. The one set R, B, C and kappa read."""
    return fla.seat_signal(seat.signal) if fla._finite(seat.signal) else None


def sigma_pm(seat):
    """RoundHalfAway(1000 x admitted signal), exact through Fraction(float). None when the seat has no admitted signal."""
    signal = admitted_signal(seat)
    if signal is None:
        return None
    value = Fraction(signal) * 1000
    return kit.round_half_away(value.numerator, value.denominator)


def bucket_of(game_id):
    """Addendum 02: the first 8 bytes of SHA-256(game_id UTF-8), big-endian, mod 32."""
    return int.from_bytes(hashlib.sha256(game_id.encode("utf-8")).digest()[:8], "big") % BUCKETS


# ---------------------------------------------------------------- records

class CouncilSeat(fla.Seat):
    """A fitter Seat plus the step-3 fields the slope needs. events / read None = not recorded (A-only evidence)."""

    def __init__(self, personality, own_faction, enemies, main_target, main_target_style, signal, seat_id=None, events=None, read=None,
                 value=None, value_changed=None, clamp_hit=None, map_features=None, feature_contract=None):
        super().__init__(personality, own_faction, enemies, main_target, main_target_style, signal)
        self.seat_id = seat_id
        self.events = events
        self.read = read
        self.value = value
        self.value_changed = value_changed
        self.clamp_hit = clamp_hit
        self.map_features = map_features
        self.feature_contract = feature_contract


def parse_events(entry):
    """Per-knob events = up + down: an int >= 0, or {"up": int, "down": int}. Anything else is None (not recorded)."""
    if _is_int(entry):
        return entry if entry >= 0 else None
    if isinstance(entry, dict) and _is_int(entry.get("up")) and _is_int(entry.get("down")) and entry["up"] >= 0 and entry["down"] >= 0:
        return entry["up"] + entry["down"]
    return None


def family_read(families, knob, read_overflow):
    """(read, value, value_changed, clamp_hit) of a knob without a row of its own, from the seat's family rows [(prefix, row)].

    A family row (M904-SUMMARY-ROW-01, key "<prefix>*") counts the reads of one knob per listed type. A type gets a row of its own when the snapshot
    holds it or its value was not neutral, so a type without one was read with the neutral value. Two caps can refuse such a row: own_rows_dropped (the
    family) and read_overflow of the seat row (the common note table). Unless both are 0 (missing or damaged counts too)
    that cannot be told: read None (A-only). No family of the knob = not read."""
    for (prefix, row) in families:
        if len(knob) > len(prefix) and knob.startswith(prefix):
            reads, dropped = row.get("reads"), row.get("own_rows_dropped")
            if not _is_int(reads) or reads < 0 or not _is_int(dropped) or dropped != 0 or not _is_int(read_overflow) or read_overflow != 0:
                return (None, None, None, None)
            return (True, fla.ONE, False, False) if reads > 0 else (False, None, None, None)
    return (False, None, None, None)


def join_records(records, read_rows=()):
    """Exposure records (one per seat of ONE game) joined with the read-proof rows on game_id + seat. Returns {knob: [CouncilSeat]}.

    A seat has a read proof when the read-proof file holds an end-phase row for it (kind "seat" or "knob"). Then a missing end-phase knob row
    means read = false (the writer lists only the knobs the seat read), unless a family row of the seat stands for the knob (family_read).
    No proof row for the seat = read None (A-only)."""
    proof_seats = set()
    knob_rows = {}
    family_rows = {}
    seat_overflow = {}
    for row in read_rows:
        if not isinstance(row, dict) or row.get("phase") != "end":
            continue
        key = (row.get("game_id"), row.get("seat"))
        if row.get("kind") in ("seat", "knob"):
            proof_seats.add(key)
        if row.get("kind") == "seat":
            seat_overflow[key] = row.get("read_overflow")
        if row.get("kind") == "knob" and isinstance(row.get("key"), str):
            knob_rows[key + (row["key"],)] = row
        if row.get("kind") == "family" and isinstance(row.get("key"), str) and row["key"].endswith(".*"):
            family_rows.setdefault(key, []).append((row["key"][:-1], row))
    result = {}
    for rec in records:
        enemies = [(e.get("faction"), int(e.get("weight", 1))) for e in rec.get("enemies", [])]
        seat_key = (rec.get("game_id"), rec.get("seat"))
        has_proof = seat_key in proof_seats
        for k in rec.get("knobs", []):
            read = value = value_changed = clamp_hit = None
            if has_proof:
                row = knob_rows.get(seat_key + (k["knob"],))
                if row is None:
                    read, value, value_changed, clamp_hit = family_read(family_rows.get(seat_key, ()), k["knob"],
                                                                        seat_overflow.get(seat_key))
                else:
                    read = row.get("read") is True
                    if read:
                        value = row.get("value") if _is_int(row.get("value")) else None
                        value_changed = row.get("value_changed") if isinstance(row.get("value_changed"), bool) else None
                        clamp_hit = row.get("clamp_hit") if isinstance(row.get("clamp_hit"), bool) else None
            seat = CouncilSeat(rec.get("personality"), rec.get("own_faction"), enemies, rec.get("main_target"), rec.get("main_target_style"),
                               k.get("signal"), seat_id=rec.get("seat"), events=parse_events(k.get("events")), read=read, value=value,
                               value_changed=value_changed, clamp_hit=clamp_hit, map_features=rec.get("map_features"),
                               feature_contract=rec.get("feature_contract"))
            result.setdefault(k["knob"], []).append(seat)
    return result


def contract_identity(value):
    """(version or None, lower-case sha256) from {"version": int, "sha256": hex}, or from a bare hex string; None when absent or malformed."""
    if isinstance(value, dict):
        sha = value.get("sha256")
        version = value.get("version")
        if not isinstance(sha, str) or not sha or (version is not None and not _is_int(version)):
            return None
        return (version, sha.lower())
    if isinstance(value, str) and value:
        return (None, value.lower())
    return None


def contract_matches(expected, recorded):
    """No expected contract preserves legacy A. A specified contract must have the same explicit version and hash on both sides."""
    if expected is None:
        return True
    if recorded is None or expected[0] is None or recorded[0] is None:
        return False
    return expected[1] == recorded[1] and expected[0] == recorded[0]


def phi_of(map_features, contract):
    """Normalize present fields; no present field means no phi, not evidence of a zero map.

    Empty contract remains (); absent individual fields remain zero when at least one field is observed.
    """
    if not contract:
        return ()
    if not isinstance(map_features, list):
        return None
    out = []
    any_present = False
    for (name, center, spread, index) in contract:
        entry = map_features[index] if index < len(map_features) else None
        if entry is None:
            out.append(0)
            continue
        if not isinstance(entry, dict) or ("name" in entry and entry["name"] != name):
            return None
        if entry.get("present") is not True:
            out.append(0)
            continue
        value = entry.get("value")
        if not _is_int(value):
            return None
        any_present = True
        out.append(max(-PHI_CLAMP, min(PHI_CLAMP, kit.round_half_away((value - center) * 1000, spread))))
    return tuple(out) if any_present else None



def agreed_game_phi(seats, state):
    """One game-level vector: each supplied seat must match raw fields and presence masks.

    This cannot establish that every required seat supplied a receipt; that needs the game receipt contract.
    """
    if not state.contract or not seats:
        return None
    found_phi = None
    found_raw = None
    for s in seats:
        if not contract_matches(state.contract_hash, contract_identity(getattr(s, "feature_contract", None))):
            return None
        features = getattr(s, "map_features", None)
        phi = phi_of(features, state.contract)
        if phi is None:
            return None
        raw = []
        for name, center, spread, index in state.contract:
            entry = features[index] if index < len(features) else None
            present = entry is not None and entry.get("present") is True
            raw.append((present, entry["value"] if present else None))
        raw = tuple(raw)
        if found_raw is None:
            found_raw, found_phi = raw, phi
        elif raw != found_raw or phi != found_phi:
            return None
    return found_phi
# ---------------------------------------------------------------- contexts: table, group key, lambda, fitter value

def row_table(table, personality, knob):
    """The table name Table.find reads for this seat before the game: the personality's own table when it holds the knob, else 'any'."""
    if personality is not None and personality in table.personalities and knob in table.personalities[personality]:
        return personality
    return ANY


def _merged_enemies(seat):
    merged = {}
    for (faction, weight) in seat.enemies:
        if weight > 0:
            merged[faction] = merged.get(faction, 0) + weight
    return merged


def group_key(table_name, seat):
    """g = (table, own faction, main target or "", style or "", sorted enemy faction:weight list)."""
    merged = _merged_enemies(seat)
    enemies = ",".join("%s:%d" % (f, merged[f]) for f in sorted(merged, key=lambda f: "" if f is None else f))
    return (table_name, seat.own_faction or "", seat.main_target or "", seat.main_target_style or "", enemies)


def group_scopes(seat):
    """Every scope a row of this seat's group can weight (G, own, each enemy faction, the main target, the style): the E1 own-game totals
    need nothing else."""
    scopes = {("G",)}
    if seat.own_faction is not None:
        scopes.add(("own", seat.own_faction))
    for faction in _merged_enemies(seat):
        if faction is not None:
            scopes.add(("enemy", faction))
    if seat.main_target:
        scopes.add(("enemy", seat.main_target))
    if seat.main_target_style is not None:
        scopes.add(("style", seat.main_target_style))
    return scopes


def seat_lambda(axes, seat):
    """Build choice 4: lambda_k of ln v at read time, from the row's context on the row's table (the R1 geometric means and the E_eff split).
    A scope key the table does not hold reads G, so its weight goes to G. Returns {scope: Fraction}."""
    style = seat.main_target_style
    has_style = style is not None and style in axes.style
    m = 4 if has_style else 3
    lam = {}

    def put(scope, weight):
        lam[scope] = lam.get(scope, 0) + weight

    def enemy_scope(faction):
        return ("enemy", faction) if faction is not None and faction in axes.enemy else ("G",)

    put(("G",), Fraction(1, m))
    own = seat.own_faction
    put(("own", own) if own is not None and own in axes.own else ("G",), Fraction(1, m))
    merged = _merged_enemies(seat)
    players = sum(merged.values())
    has_main = bool(seat.main_target)
    if players == 0:
        put(enemy_scope(seat.main_target) if has_main else ("G",), Fraction(1, m))
    elif has_main:
        for faction, weight in merged.items():
            put(enemy_scope(faction), Fraction(weight, 2 * m * players))
        put(enemy_scope(seat.main_target), Fraction(1, 2 * m))
    else:
        for faction, weight in merged.items():
            put(enemy_scope(faction), Fraction(weight, m * players))
    if has_style:
        put(("style", style), Fraction(1, m))
    return lam


def seat_lambda_int(axes, seat):
    """seat_lambda scaled by LAMBDA_LCM in pure ints (the driver's fast path; equal to lambda_int(seat_lambda(...)), pinned by the tests).
    None when a lambda denominator is outside D (C2)."""
    style = seat.main_target_style
    has_style = style is not None and style in axes.style
    m = 4 if has_style else 3
    lam = {}
    terms = [(("G",), 1, m)]
    own = seat.own_faction
    terms.append((("own", own) if own is not None and own in axes.own else ("G",), 1, m))
    merged = _merged_enemies(seat)
    players = sum(merged.values())
    main = seat.main_target

    def enemy_scope(faction):
        return ("enemy", faction) if faction is not None and faction in axes.enemy else ("G",)

    if players == 0:
        terms.append((enemy_scope(main) if main else ("G",), 1, m))
    elif main:
        terms.extend((enemy_scope(f), w, 2 * m * players) for f, w in merged.items())
        terms.append((enemy_scope(main), 1, 2 * m))
    else:
        terms.extend((enemy_scope(f), w, m * players) for f, w in merged.items())
    if has_style:
        terms.append((("style", style), 1, m))
    for scope, num, den in terms:  # exact per-scope sums as reduced (num, den) pairs: the C2 test applies to the summed lambda_k
        if scope in lam:
            n0, d0 = lam[scope]
            num, den = n0 * den + num * d0, d0 * den
        g = math.gcd(num, den)
        lam[scope] = (num // g, den // g)
    out = {}
    for scope, (num, den) in lam.items():
        if LAMBDA_LCM % den:
            return None
        out[scope] = num * (LAMBDA_LCM // den)
    return out


def lambda_int(lam):
    """lambda_k x LAMBDA_LCM as ints, or None when a denominator is outside D (C2)."""
    out = {}
    for scope, weight in lam.items():
        if LAMBDA_LCM % weight.denominator:
            return None
        out[scope] = weight.numerator * (LAMBDA_LCM // weight.denominator)
    return out


def fitter_value(table, knob, seat):
    """The value the fitter's pre-game table resolves for this seat (one entry per enemy player, as the runtime reader sees it)."""
    expanded = []
    for (faction, weight) in seat.enemies:
        if weight > 0:
            expanded.extend([faction] * weight)
    return table.resolve(seat.personality, knob, seat.own_faction, expanded, seat.main_target, seat.main_target_style)


# ---------------------------------------------------------------- state

class Layout:
    """Index layout of the exact sums of one bin, for d partialled columns phi_f (the map features, plus the optional seq column):
    S_ZZ, S_Zx, S_Zs, then per j (S_Zphi_j, S_xphi_j, S_sphi_j), then S_phiphi over the pairs i <= j, then S_xx. Every sum is
    sum over admitted finished points of W x a x b (forward-deviated x, s and phi; Z in levels). _partialled reads this order."""

    ZZ, ZX, ZS = 0, 1, 2

    def __init__(self, d):
        self.d = d
        self.pairs = [(i, j) for i in range(d) for j in range(i, d)]
        self.xx = 3 + 3 * d + len(self.pairs)
        self.size = self.xx + 1

    def products(self, vec):
        """The bin numerators of one point from its integer vector (Z W WF, X, S, P_0, ..): every pairwise product the sums need."""
        z, x, s = vec[0], vec[1], vec[2]
        p = vec[3:]
        out = [z * z, z * x, z * s]
        for pj in p:
            out += [z * pj, x * pj, s * pj]
        for (i, j) in self.pairs:
            out.append(p[i] * p[j])
        out.append(x * x)
        return out


# A ring entry (one unfinished point): [game ordinal, bucket, admitted 0/1, W, Sx, Ss, Z, Sp_0, .., Sp_(d-1)].
P_GAME, P_BUCKET, P_ADMITTED, P_W, P_SX, P_SS, P_Z, P_SP = range(8)
POINT_BASE = P_SP

TABLE_COUNTERS = ("games", "seat_rows", "points", "admitted", "rows", "v_mismatch", "v_range_skip", "z_skip", "single_group")
KNOB_COUNTERS = ("evidence_games", "seat_rows", "points", "admitted", "finished", "rows")


class ZTotals:
    def __init__(self):
        self.all = {}
        self.own = {}
        self.games = 0


class CouncilBatch:
    def __init__(self, batch_id, first_seq, size, position, origin, baseline_text):
        self.id = batch_id
        self.first_seq = first_seq
        self.size = size
        self.position = position
        self.origin = origin
        self.baseline_text = baseline_text
        self.baseline = fla.parse_text_strict(baseline_text) if baseline_text else fla.Table()


class TableZ:
    """One (table, knob): the E1 bookkeeping (cumulative per-scope delta totals of every counted game, and per group the totals of the games
    that held a seat of that group, only the group's own scopes), the K1 game count per bucket and marker map, and the N1 counters.
    `games` = the games counted in the Z totals; `rows` = admitted finished points."""

    def __init__(self):
        self.all = {}
        self.own = {}
        self.pending = None  # optional E1 totals written only while a batch is open
        self.m1_games = {}  # bucket -> games counted for M1 (K1)
        self.markers = {}  # game ordinal -> [counted 0/1, admitted points still unfinished] (K1)
        for name in TABLE_COUNTERS:
            setattr(self, name, 0)


class GroupState:
    """One group of one knob: adm = the last K_ADMIT points' [W, Ss], oldest first (A1); ring = the last H points, all unfinished, oldest
    first (ring entries as P_*); cells = bucket -> [admitted finished points, sum W, {denominator W WF^2: [Layout sums]}]."""

    def __init__(self):
        self.adm = []
        self.ring = []
        self.cells = {}


class KnobState:
    def __init__(self, layout):
        self.layout = layout
        self.tables = {}
        self.groups = {}  # group key -> GroupState
        self.m1_games = {}  # bucket -> games counted for M1, pooled over tables (K1, K2)
        self.markers = {}  # game ordinal -> [counted 0/1, admitted points still unfinished], pooled over tables (K1, K2)
        for name in KNOB_COUNTERS:
            setattr(self, name, 0)

    def table(self, name):
        tz = self.tables.get(name)
        if tz is None:
            tz = self.tables[name] = TableZ()
        return tz

    def group(self, g):
        gs = self.groups.get(g)
        if gs is None:
            gs = self.groups[g] = GroupState()
        return gs


def _add_totals(dst, src):
    for scope, value in src.items():
        dst[scope] = dst.get(scope, 0) + value


class CouncilState:
    """The DEV side-file state. contract = ((name, c_j, s_j[, index]), ...), default EMPTY (d = 0); index = the feature's position in the
    record's map_features list, default the entry's own position. trend adds the per-point game-seq column (E3, A3)."""

    def __init__(self, contract=(), contract_hash=None, trend=TREND_DEFAULT):
        """contract_hash: the feature contract the phi contract belongs to, {"version": int, "sha256": hex} or a hex string (None = not checked)."""
        entries = []
        for j, entry in enumerate(contract):
            name, center, spread = entry[0], entry[1], entry[2]
            index = entry[3] if len(entry) > 3 else j
            if not (_is_int(center) and _is_int(spread) and _is_int(index)) or spread <= 0 or index < 0:
                raise ValueError("a contract entry is (name, int c_j, positive int s_j[, int index >= 0])")
            entries.append((str(name), center, spread, index))
        self.contract = tuple(entries)
        self.contract_hash = contract_identity(contract_hash) if contract_hash is not None else None
        if contract_hash is not None and self.contract_hash is None:
            raise ValueError("contract_hash must be {\"version\": int, \"sha256\": hex} or a hex string")
        self.trend = bool(trend)
        self.layout = Layout(len(self.contract) + (1 if self.trend else 0))
        self.knobs = {}
        self.ops = 0  # K4: deterministic work counter (never stored)
        self.batch = None

    def close_batch(self, commit=True):
        if self.batch is None:
            return

        for ks in self.knobs.values():
            for tz in ks.tables.values():
                pending = tz.pending
                if pending is None:
                    continue

                if commit:
                    _add_totals(tz.all, pending.all)
                    self.ops += len(pending.all)
                    for group, values in pending.own.items():
                        _add_totals(tz.own.setdefault(group, {}), values)
                        self.ops += len(values)
                    tz.games += pending.games

                tz.pending = None
        self.batch = None

    def before_game(self, batch, seq, baseline_text, actual_origin):
        """Latch the snapshot actually played. Position is a schedule index, not a clock."""
        if batch is None or batch[2] == 1:
            self.close_batch()
            return

        batch_id, position, size, origin = batch
        previous = self.batch
        if previous is not None and batch_id == previous.id:
            if (size, origin) != (previous.size, previous.origin) or position <= previous.position:
                raise StateRefused("batch size or origin changed, or its position is not increasing")
            previous.position = position
            return

        if actual_origin != origin:
            raise StateRefused("batch origin SHA-256 does not match the pre-game snapshot")

        self.close_batch()
        self.batch = CouncilBatch(batch_id, seq, size, position, origin, baseline_text)

    def after_game(self):
        if self.batch is not None and self.batch.position == self.batch.size:
            self.close_batch()

    @property
    def d(self):
        return self.layout.d

    def knob(self, name):
        ks = self.knobs.get(name)
        if ks is None:
            ks = self.knobs[name] = KnobState(self.layout)
        return ks


# ---------------------------------------------------------------- points

def _marker_add(markers, game_key):
    entry = markers.get(game_key)
    if entry is None:
        markers[game_key] = [0, 1]
    else:
        entry[1] += 1


def _marker_finish(markers, games, game_key, bucket):
    """K1: the game counts in its bucket the first time one of its admitted points finishes; the entry goes with its last admitted point."""
    entry = markers[game_key]
    if not entry[0]:
        entry[0] = 1
        games[bucket] = games.get(bucket, 0) + 1
    entry[1] -= 1
    if entry[1] == 0:
        del markers[game_key]


def _cell_add(cells, bucket, w, den, nums, record_point=True):
    """Add Layout numerators to a bucket cell; only the owning point increments its count and weight."""
    cell = cells.get(bucket)
    if cell is None:
        cell = cells[bucket] = [0, 0, {}]
    if record_point:
        cell[0] += 1
        cell[1] += w
    acc = cell[2].get(den)
    if acc is None:
        cell[2][den] = list(nums)
    else:
        for i, n in enumerate(nums):
            acc[i] += n


def add_point(state, knob, g, game_key, bucket, w, sx, ss, sp, z, trace=None, game_id=None, admission_ss=None):
    """One point (game, group) arrives: g = the group key (g[0] is its table), game_key = the knob's evidence-game ordinal of the game (a fresh
    ordinal per game; the driver passes ks.evidence_games), bucket = bucket_of(game id), w = sum omega, sx / ss / sp = the omega-weighted sums
    of x, sigma_pm and the phi columns (with seq when the state has the trend column), z = Z_int of the group before the game.

    A1: the admission flag is decided now, from the up to K points before it in this group (application order), and never changes.
    Then the point joins the ring; when the ring holds H + 1 points its oldest one has H later points and finishes (_finish).
    trace (tests only) receives ("point", game_id, g, bucket, game_key, w, sx, ss, sp, z, admitted) and _finish's ("finish", ...)."""
    layout = state.layout
    sp = tuple(sp)
    if not (_is_int(game_key) and game_key > 0 and _is_int(bucket) and 0 <= bucket < BUCKETS and _is_int(w) and w > 0 and _is_int(sx)
            and _is_int(ss) and _is_int(z) and len(sp) == layout.d and all(_is_int(p) for p in sp)
            and (admission_ss is None or _is_int(admission_ss))):
        raise ValueError("a point is (game ordinal > 0, bucket, W > 0, int Sx, Ss, Sp[d], Z)")
    ks = state.knob(knob)
    tz = ks.table(g[0])
    gs = ks.group(g)
    admitted = 0
    if len(gs.adm) >= 2 and abs(sum(e[1] for e in gs.adm)) <= BAND * sum(e[0] for e in gs.adm):
        admitted = 1
    gs.adm.append([w, ss if admission_ss is None else admission_ss])
    del gs.adm[:-K_ADMIT]
    gs.ring.append([game_key, bucket, admitted, w, sx, ss, z] + list(sp))
    ks.points += 1
    tz.points += 1
    if admitted:
        ks.admitted += 1
        tz.admitted += 1
        _marker_add(ks.markers, game_key)
        _marker_add(tz.markers, game_key)
    if trace is not None:
        trace.append(("point", game_id, g, bucket, game_key, w, sx, ss, sp, z, admitted))
    state.ops += 1
    if len(gs.ring) > H:
        _finish(state, ks, tz, gs, g, trace)


def _finish(state, ks, tz, gs, g, trace):
    """The oldest ring point has H later points: it is finished and leaves the ring. Admitted: its forward-deviation contribution goes to
    its own game's bucket (exact integers, bin denominator W WF^2), and the K1 markers move. Not admitted: it only leaves the ring."""
    layout = state.layout
    point = gs.ring.pop(0)
    ks.finished += 1
    state.ops += 1 + H
    if not point[P_ADMITTED]:
        return
    fwd = gs.ring[:H]
    w = point[P_W]
    wf = sum(u[P_W] for u in fwd)
    z = point[P_Z] * w * wf
    x_parts = [point[P_SX] * wf] + [-w * u[P_SX] for u in fwd]
    s_parts = [point[P_SS] * wf] + [-w * u[P_SS] for u in fwd]
    phi = [point[P_SP + j] * wf - w * sum(u[P_SP + j] for u in fwd) for j in range(layout.d)]
    vec = [z, sum(x_parts), sum(s_parts)] + phi
    den = w * wf * wf
    nums = layout.products(vec)
    bucket = point[P_BUCKET]
    own_nums = list(nums)
    own_nums[Layout.ZX] = z * x_parts[0]
    own_nums[Layout.ZS] = z * s_parts[0]
    for j, p in enumerate(phi):
        own_nums[4 + 3 * j] = x_parts[0] * p
        own_nums[5 + 3 * j] = s_parts[0] * p
    _cell_add(gs.cells, bucket, w, den, own_nums)
    for u, x_u, s_u in zip(fwd, x_parts[1:], s_parts[1:]):
        foreign = [0] * layout.size
        foreign[Layout.ZX] = z * x_u
        foreign[Layout.ZS] = z * s_u
        for j, p in enumerate(phi):
            foreign[4 + 3 * j] = x_u * p
            foreign[5 + 3 * j] = s_u * p
        _cell_add(gs.cells, u[P_BUCKET], 0, den, foreign, record_point=False)
    state.ops += H
    ks.rows += 1
    tz.rows += 1
    _marker_finish(ks.markers, ks.m1_games, point[P_GAME], bucket)
    _marker_finish(tz.markers, tz.m1_games, point[P_GAME], bucket)
    if trace is not None:
        trace.append(("finish", g, bucket, point[P_GAME], w, den, tuple(nums)))


# ---------------------------------------------------------------- the driver

def _z_int(tz, g, lam):
    own = tz.own.get(g, {})
    return MICRO * sum(a * (tz.all.get(k, 0) - own.get(k, 0)) for k, a in lam.items())


def is_evidence(seats, valid):
    """The evidence rule (addendum 01 section 5; design 02 rule for seats without the step-3 fields), the ONE copy: apply_game_council,
    learn_council_r and learn_council_bc all call it (Fable N1, 12-19). valid = the seats with an admitted signal. Evidence when some seat
    read the knob and some admitted seat recorded events > 0, or (a seat without events / read proof) an admitted sigma != 0 and not
    read == false."""
    read_any = False
    events_any = False
    for s in seats:
        if getattr(s, "read", None) is True:
            read_any = True
    a_only_evidence = False
    for s in valid:
        events = getattr(s, "events", None)
        if events is not None and getattr(s, "read", None) is not None:
            if events > 0:
                events_any = True
        elif sigma_pm(s) != 0 and getattr(s, "read", None) is not False:
            a_only_evidence = True
    return (read_any and events_any) or a_only_evidence


def _centering_factor_base(k_t):
    """Fail closed unless the exact table row count divides the common centring scale."""
    if not _is_int(k_t) or k_t <= 0 or OMEGA_LCM % k_t != 0:
        raise StateError("game centring row count must divide OMEGA_LCM")
    return OMEGA_LCM // k_t


def _centered_sum(factor_base, k_g, a_g, a_total):
    """Exact integer C*A_g - (C/k_T)*k_g*A_T."""
    return OMEGA_LCM * a_g - factor_base * k_g * a_total

def apply_game_council(state, table, game_id, knob, seats, seq=None, trace=None):
    """ONE game of ONE knob: A's real step (fit_learn_all.apply_game, called exactly once, with a sink), then the council update.

    The qualifying rows of one group in this game form ONE point (addendum 03 section 2); the points are added in group-key order.
    trace (tests only, never stored): a list that receives ("row", game_id, g, bucket, omega, x, z, sigma_pm, cols) per qualifying row,
    ("sink", game_id, sink) per game, and add_point's "point" / "finish" entries. Returns what apply_game returns."""
    if game_id is None or knob is None or not seats:
        return fla.apply_game(table, game_id, knob, seats)
    phi_agrees = not state.contract or agreed_game_phi(seats, state) is not None
    valid = [s for s in seats if admitted_signal(s) is not None]
    if not valid:
        return fla.apply_game(table, game_id, knob, seats)
    targets = sorted({s.personality for s in valid if s.personality and s.personality != ANY}) + [ANY]
    if any(table.is_applied("%s|%s|%s" % (game_id, t, knob)) for t in targets):
        return fla.apply_game(table, game_id, knob, seats)  # a replay: idempotent, the council state is untouched

    if not is_evidence(seats, valid):
        return fla.apply_game(table, game_id, knob, seats)  # exact hold of the council state
    ks = state.knob(knob)

    # A still steps on the live merge table. Played values and scope weights are read from the batch origin.
    evidence_table = state.batch.baseline if state.batch is not None else table
    n_admitted = len(valid)
    omega = OMEGA_LCM // n_admitted if n_admitted <= MAX_SEATS else 0
    present = {}  # table -> {group: scopes}
    cache = {}
    candidates = []
    lambda_bad = set()
    ops = 0
    for s in seats:
        ops += 1
        t_name = row_table(evidence_table, s.personality, knob)
        g = group_key(t_name, s)
        present.setdefault(t_name, {}).setdefault(g, group_scopes(s))
        if not phi_agrees:
            continue  # preserve present groups for the A-only Z bookkeeping
        sp = sigma_pm(s)
        if sp is None or getattr(s, "events", None) is None or getattr(s, "read", None) is not True:
            continue
        tz = ks.table(t_name)
        entry = cache.get(g)
        if entry is None:
            entry = cache[g] = [fitter_value(evidence_table, knob, s), evidence_table.find(s.personality, knob), None, False]
        v_fit, axes = entry[0], entry[1]
        v = s.value
        if not _is_int(v):
            continue
        if v != v_fit:
            tz.v_mismatch += 1
        if s.events <= 0 or s.value_changed is not False or s.clamp_hit is True:
            continue  # addendum 03 section 5: events, value_changed and clamp_hit stay row filters; no |sigma| filter (sigma 0 and +-1000 enter)
        if not kit.LN_MICRO_MIN_V <= v <= kit.LN_MICRO_MAX_V:
            tz.v_range_skip += 1
            continue
        if tz.games == 0 or axes is None:
            continue  # Z is not defined before the table's first counted game
        phi = phi_of(s.map_features, state.contract)
        if phi is None or not contract_matches(state.contract_hash, contract_identity(s.feature_contract)):
            continue
        if state.trend:
            if not _is_int(seq):
                continue
            phi = phi + (state.batch.first_seq if state.batch is not None else seq,)
        if not entry[3]:
            entry[2], entry[3] = seat_lambda_int(axes, s), True
        lam = entry[2]
        if lam is None:
            lambda_bad.add(t_name)
            continue
        candidates.append((t_name, g, kit.ln_micro(v), _z_int(tz, g, lam), sp, phi))

    sink = {}
    changed = fla.apply_game(table, game_id, knob, seats, sink=sink)
    if trace is not None:
        trace.append(("sink", game_id, sink))
    ks.evidence_games += 1
    game_key = ks.evidence_games

    over = {t for t, rec in sink.items() if any(n > MAX_SEATS for (_q, n) in rec.values())}
    dropped = set(over) | lambda_bad
    if omega == 0:
        dropped |= set(sink) | {c[0] for c in candidates}
    for t_name in sorted(dropped):
        ks.table(t_name).z_skip += 1

    # One point per (game, group): the group's qualifying rows of this game (one Z: the key fixes lambda).
    b = bucket_of(game_id)
    d = state.layout.d
    points = {}
    for (t_name, g, x, z, sp, cols) in candidates:
        if t_name in dropped:
            continue
        ops += 1
        pt = points.get(g)
        if pt is None:
            pt = points[g] = [0, 0, 0, [0] * d, z, 0]
        pt[0] += omega
        pt[1] += omega * x
        pt[2] += omega * sp
        pt[5] += 1
        for j, p in enumerate(cols):
            pt[3][j] += omega * p
        ks.seat_rows += 1
        ks.table(t_name).seat_rows += 1
        if trace is not None:
            trace.append(("row", game_id, g, b, omega, x, z, sp, cols))
    state.ops += ops
    by_table = {}
    for g, pt in points.items():
        by_table.setdefault(g[0], []).append((g, pt))
    for t_name in sorted(by_table):
        table_points = sorted(by_table[t_name], key=lambda item: item[0])
        if len(table_points) == 1:
            ks.table(t_name).single_group += 1
            continue
        k_t = sum(pt[5] for _g, pt in table_points)
        factor_base = _centering_factor_base(k_t)
        total_sx = sum(pt[1] for _g, pt in table_points)
        total_ss = sum(pt[2] for _g, pt in table_points)
        total_sp = [sum(pt[3][j] for _g, pt in table_points) for j in range(d)]
        for g, pt in table_points:
            sx = _centered_sum(factor_base, pt[5], pt[1], total_sx)
            ss = _centered_sum(factor_base, pt[5], pt[2], total_ss)
            sp = tuple(_centered_sum(factor_base, pt[5], pt[3][j], total_sp[j]) for j in range(d))
            add_point(state, knob, g, game_key, b, pt[0], sx, ss, sp, pt[4], trace=trace, game_id=game_id,
                      admission_ss=pt[2])

    # E1 bookkeeping (build choice 5): every counted game adds to the table totals; a game that held a g seat adds to g's own totals.
    ops = 0
    for t_name in sorted(sink):
        if t_name in over:
            continue
        rec = sink[t_name]
        tz = ks.table(t_name)
        inc = {k: q * (OMEGA_LCM // n) for k, (q, n) in rec.items()}
        totals = tz
        if state.batch is not None:
            if tz.pending is None:
                tz.pending = ZTotals()
            totals = tz.pending
        _add_totals(totals.all, inc)
        ops += len(inc)
        totals.games += 1
        for g, scopes in present.get(t_name, {}).items():
            own = totals.own.setdefault(g, {})
            for k in scopes:
                if k in inc:
                    own[k] = own.get(k, 0) + inc[k]
                    ops += 1
    state.ops += ops
    return changed


def group_z(state, knob, table_name, g, axes, seat):
    """Z_int a point of group g would get now (tests and diagnostics): sum_k lambda_k(c) x (all - own-game totals), x 10^6 x D."""
    tz = state.knob(knob).table(table_name)
    lam = lambda_int(seat_lambda(axes, seat))
    return None if lam is None else _z_int(tz, g, lam)


def _marker_drop(markers, game_key):
    """One admitted point of the game leaves unfinished (a gap closes it): the marker loses it; the entry goes with its last point."""
    entry = markers[game_key]
    entry[1] -= 1
    if entry[1] == 0:
        del markers[game_key]


def gap_restart(state):
    """A gap (games A applied without the council; hook plan 02, Fable C3 and 1f6b1f29 item 3): the slope sums restart from the
    state of a council that starts now, and keep every finished point.
    - Every open ring point is closed as undefined (its forward window would span A steps the council never saw). An admitted
      point leaves its markers; a game whose first point already finished keeps its M1 count. The admission windows are cleared.
    - Z is read as a LEVEL (_finish: Z W WF enters S_ZZ, S_Zx, S_Zs, S_Zphi), and the E1 totals miss the gap games' deltas. They
      restart at zero with the table's Z game count, exactly as at first use, whose baseline is the council's start: Z is undefined
      until the table's next counted game (apply_game_council, tz.games == 0), then measured from the new baseline.
    So the sums a gap and N later games add equal the sums a fresh state gets from the same N games (tested). Cells, M1 game
    counts and the counters other than the table's Z game count are kept. Returns the number of ring points closed."""
    closed = 0
    for name in sorted(state.knobs):
        ks = state.knobs[name]
        for g in sorted(ks.groups):
            gs = ks.groups[g]
            for point in gs.ring:
                if point[P_ADMITTED]:
                    _marker_drop(ks.markers, point[P_GAME])
                    _marker_drop(ks.tables[g[0]].markers, point[P_GAME])
                closed += 1
            gs.ring = []
            gs.adm = []
        for t_name in sorted(ks.tables):
            tz = ks.tables[t_name]
            tz.all = {}
            tz.own = {}
            tz.games = 0
    state.ops += closed
    return closed


# ---------------------------------------------------------------- the estimator

def _bin_fractions(bins, size):
    """The exact sums of one bucket: sum over the bin denominators (in a fixed order) of numerator / denominator."""
    out = [Fraction(0)] * size
    for den in sorted(bins):
        nums = bins[den]
        for i in range(size):
            if nums[i]:
                out[i] += Fraction(nums[i], den)
    return out


def _solve(matrix, rhs_columns):
    """Exact Gauss-Jordan in a fixed order (pivot = first nonzero row). Returns the solution columns, or None when singular."""
    d = len(matrix)
    k = len(rhs_columns)
    aug = [list(matrix[i]) + [col[i] for col in rhs_columns] for i in range(d)]
    for c in range(d):
        pivot = next((r for r in range(c, d) if aug[r][c] != 0), None)
        if pivot is None:
            return None
        aug[c], aug[pivot] = aug[pivot], aug[c]
        p = aug[c][c]
        aug[c] = [v / p for v in aug[c]]
        for r in range(d):
            if r != c and aug[r][c] != 0:
                f = aug[r][c]
                aug[r] = [a - f * bv for a, bv in zip(aug[r], aug[c])]
    return [[aug[i][d + j] for i in range(d)] for j in range(k)]


def _partialled(sums, layout):
    """Partial phi_f (and seq_f) out: (S_ZZ~, S_Zx~, S_Zs~), or None when the phi_f system is singular. sums are Fractions in Layout order."""
    czz, czx, czs = sums[Layout.ZZ], sums[Layout.ZX], sums[Layout.ZS]
    d = layout.d
    if d == 0:
        return czz, czx, czs
    bz = [sums[3 + 3 * j] for j in range(d)]
    bx = [sums[4 + 3 * j] for j in range(d)]
    bs = [sums[5 + 3 * j] for j in range(d)]
    a = [[Fraction(0)] * d for _ in range(d)]
    for n, (i, j) in enumerate(layout.pairs):
        a[i][j] = a[j][i] = sums[3 + 3 * d + n]
    sol = _solve(a, [bz, bx, bs])
    if sol is None:
        return None
    uz, ux, us = sol
    return (czz - sum(p * q for p, q in zip(bz, uz)), czx - sum(p * q for p, q in zip(bz, ux)), czs - sum(p * q for p, q in zip(bz, us)))


def _partialled_xx(sums, layout):
    """S_xx with the phi_f (and seq_f) columns partialled out, S_xx - b_x' A^-1 b_x; None when the phi_f system is singular."""
    xx = sums[layout.xx]
    d = layout.d
    if d == 0:
        return xx
    bx = [sums[4 + 3 * j] for j in range(d)]
    a = [[Fraction(0)] * d for _ in range(d)]
    for n, (i, j) in enumerate(layout.pairs):
        a[i][j] = a[j][i] = sums[3 + 3 * d + n]
    sol = _solve(a, [bx])
    if sol is None:
        return None
    return xx - sum(p * q for p, q in zip(bx, sol[0]))


def _phi_support(layout, contract, trend, fractions):
    names = [entry[0] for entry in contract] + (["seq"] if trend else [])
    pair_index = {pair: i for i, pair in enumerate(layout.pairs)}
    kept, dropped, thin = [], [], []
    for j, name in enumerate(names):
        diagonal = 3 + 3 * layout.d + pair_index[(j, j)]
        support = sum(1 for sums in fractions.values() if sums[diagonal] > 0)
        if support >= 2:
            kept.append(j)
        elif support == 1:
            thin.append(name)
        else:
            dropped.append(name)
    return kept, dropped, thin


def _project_sums(sums, layout, kept, projected):
    out = [0] * projected.size
    out[:3] = sums[:3]
    pair_index = {pair: i for i, pair in enumerate(layout.pairs)}
    for new_j, old_j in enumerate(kept):
        for field in range(3):
            out[3 + 3 * new_j + field] = sums[3 + 3 * old_j + field]
    for n, (i, j) in enumerate(projected.pairs):
        old_pair = pair_index[(kept[i], kept[j])]
        out[3 + 3 * projected.d + n] = sums[3 + 3 * layout.d + old_pair]
    out[projected.xx] = sums[layout.xx]
    return out


def _jackknife_variance(values):
    g = len(values)
    mean = sum(values, Fraction(0)) / g
    return Fraction(g - 1, g) * sum(((v - mean) ** 2 for v in values), Fraction(0))


REASON_ORDER = ("no_rows", "phi_singular", "undefined", "M1", "M2", "phi_singular_leave_out", "undefined_leave_out", "undefined_variance",
                "variance_not_evaluated", "M3", "M4", "M5")


def _ratios(sums, layout):
    """(kappa_raw, pi_raw) from exact sums, or the reason "phi_singular" / "undefined" (A2)."""
    part = _partialled(sums, layout)
    if part is None:
        return "phi_singular", None
    szz, szx, szs = part
    if szx == 0 or szz == 0:
        return "undefined", part
    return (-szs / szx, szx / szz), part


def evaluate(state, knob, s0=S0_DEFAULT, tables=None, jackknife=True, hold=None, m5_t=None):
    """The slope estimate of one knob from the bucket sums of the admitted finished points: pooled over every table (tables=None, the "*"
    row), or over ONE table (tables=[name], K2). All values exact.

    Returns a dict: measured, reason (the first failing check in REASON_ORDER, or "hold"; None when measured), reasons, rows (admitted finished
    points), points and admitted (points arrived / admitted on arrival), games (K1, exact), buckets (G), kappa_hat (Fraction, permille per
    log unit), pi_hat (Fraction, log per log), vj_kappa, vj_pi (same units squared), f1, s_zz (S_ZZ~, log^2 per unit row weight), s_xx (M2's
    S_xx, log^2 per unit row weight), kappa_used (int), and raw (the scale-free internals the C3 test compares)."""
    table_name = None
    if tables is not None:
        tables = list(tables)
        if len(tables) != 1:
            raise ValueError("K2: evaluate(tables=...) takes ONE table; the pooled row is tables=None")
        table_name = tables[0]
    s0 = Fraction(s0)
    layout = state.layout
    size = layout.size
    res = {"measured": False, "reason": None, "reasons": [], "rows": 0, "points": 0, "admitted": 0, "games": 0, "buckets": 0, "m1_buckets": 0,
           "kappa_hat": None, "pi_hat": None, "vj_kappa": None, "vj_pi": None, "f1": None, "s_zz": None, "s_xx": None, "s_xx_partialled": None,
           "m5_q": None,
           "kappa_used": KAPPA_MAX, "raw": {}}
    ks = state.knobs.get(knob)
    by_bucket = {}
    games = 0
    if ks is not None:
        if table_name is None:
            res["points"], res["admitted"] = ks.points, ks.admitted
            games = sum(ks.m1_games.values())
        elif table_name in ks.tables:
            tz = ks.tables[table_name]
            res["points"], res["admitted"] = tz.points, tz.admitted
            games = sum(tz.m1_games.values())
        for g, gs in ks.groups.items():
            if table_name is not None and g[0] != table_name:
                continue
            for b, cell in gs.cells.items():
                acc = by_bucket.get(b)
                if acc is None:
                    acc = by_bucket[b] = [0, 0, {}]
                acc[0] += cell[0]
                acc[1] += cell[1]
                for den, nums in cell[2].items():
                    cur = acc[2].get(den)
                    if cur is None:
                        acc[2][den] = list(nums)
                    else:
                        for i, n in enumerate(nums):
                            cur[i] += n
    rows = sum(acc[0] for acc in by_bucket.values())
    res["rows"] = rows
    res["games"] = games
    res["buckets"] = len(by_bucket)
    m1_buckets = sum(1 for acc in by_bucket.values() if acc[0] > 0)
    res["m1_buckets"] = m1_buckets
    reasons = []
    frac = {b: _bin_fractions(by_bucket[b][2], size) for b in sorted(by_bucket)}
    kept, phi_dropped, phi_dropped_thin = _phi_support(layout, state.contract, state.trend, frac)
    phi_names = [entry[0] for entry in state.contract] + (["seq"] if state.trend else [])
    res["phi_kept"] = [phi_names[j] for j in kept]
    res["phi_dropped"] = phi_dropped
    res["phi_dropped_thin"] = phi_dropped_thin
    if rows == 0:
        res["reason"] = "no_rows"
        res["reasons"] = ["no_rows"]
        return res
    total = [Fraction(0)] * size
    for b in sorted(frac):
        for i in range(size):
            total[i] += frac[b][i]
    res["raw"]["sums"] = total
    eval_layout = Layout(len(kept))
    eval_total = _project_sums(total, layout, kept, eval_layout)
    s_xx = total[layout.xx] / (OMEGA_LCM * OMEGA_LCM * OMEGA_LCM * MICRO * MICRO)
    res["s_xx"] = s_xx
    res["raw"]["s_xx"] = total[layout.xx]
    pxx = _partialled_xx(eval_total, eval_layout)
    if pxx is not None:
        res["s_xx_partialled"] = pxx / (OMEGA_LCM * OMEGA_LCM * OMEGA_LCM * MICRO * MICRO)
    ratios, part = _ratios(eval_total, eval_layout)
    kappa_raw = pi_raw = None
    if part is not None:
        szz, szx, szs = part
        res["s_zz"] = szz / (OMEGA_LCM * Z_SCALE * Z_SCALE)
        res["raw"].update({"s_zz": szz, "s_zx": szx, "s_zs": szs})
    if isinstance(ratios, str):
        reasons.append(ratios)
    else:
        kappa_raw, pi_raw = ratios
        res["kappa_hat"] = kappa_raw * MICRO
        res["pi_hat"] = pi_raw * D / OMEGA_LCM
        res["raw"].update({"kappa": kappa_raw, "pi": pi_raw})
    if games < M1_GAMES or rows < M1_ROWS or m1_buckets < M1_BUCKETS:
        reasons.append("M1")
    decision_xx = res["s_xx_partialled"]
    if decision_xx is not None and (decision_xx < M2_FLOOR or decision_xx < 2 * s0):  # A5: the two lines are equal today
        reasons.append("M2")

    if jackknife and kappa_raw is not None and len(by_bucket) >= 2:
        leave_out = {}
        failed = None
        for b in sorted(by_bucket):
            rest = [t - f for t, f in zip(total, frac[b])]
            rest_eval = _project_sums(rest, layout, kept, eval_layout)
            got, _part_b = _ratios(rest_eval, eval_layout)
            leave_out[b] = got
            if isinstance(got, str) and failed is None:
                failed = got + "_leave_out"
        res["raw"]["leave_out"] = leave_out
        if failed is not None:
            reasons.append(failed)
        else:
            vk = _jackknife_variance([leave_out[b][0] for b in sorted(leave_out)])
            vp = _jackknife_variance([leave_out[b][1] for b in sorted(leave_out)])
            res["raw"].update({"vj_kappa": vk, "vj_pi": vp})
            res["vj_kappa"] = vk * MICRO * MICRO
            res["vj_pi"] = vp * D * D / (OMEGA_LCM * OMEGA_LCM)
            if vk == 0 or vp == 0:
                reasons.append("undefined_variance")
            else:
                res["f1"] = pi_raw * pi_raw / vp  # A2: F1 = pi_hat^2 / V_J(pi), scale free
                if res["f1"] < M3_F1:
                    reasons.append("M3")
                if not (kappa_raw > 0 and kappa_raw * kappa_raw >= M4_T2 * vk):  # A4
                    reasons.append("M4")
    elif kappa_raw is not None:
        reasons.append("undefined_variance" if jackknife else "variance_not_evaluated")

    m5_threshold = M5_T if m5_t is None else m5_t
    if m5_threshold is not None and (not _is_int(m5_threshold) or m5_threshold <= 0):
        raise ValueError("m5_t must be None or a positive integer")
    if kappa_raw is not None:
        vj_kappa = res["raw"].get("vj_kappa")
        if vj_kappa is not None and vj_kappa > 0:
            res["m5_q"] = kappa_raw * kappa_raw / vj_kappa
            res["raw"]["m5_q"] = res["m5_q"]
    if m5_threshold is None or res["m5_q"] is None or res["m5_q"] < m5_threshold * m5_threshold:
        reasons.append("M5")
    reasons = [r for r in REASON_ORDER if r in reasons]
    if not reasons and (MEASURE_HOLD if hold is None else hold):
        reasons = ["hold"]
    res["reasons"] = reasons
    res["reason"] = reasons[0] if reasons else None
    if not reasons:
        res["measured"] = True
        f = res["kappa_hat"] * (decision_xx + s0) / decision_xx
        res["kappa_used"] = max(KAPPA_MIN, min(KAPPA_MAX, kit.round_half_away(f.numerator, f.denominator)))
    return res


def _milli(value, scale=1000):
    if value is None:
        return None
    v = Fraction(value) * scale
    return kit.round_half_away(v.numerator, v.denominator)


def diagnostics(state, knob, s0=S0_DEFAULT):
    """The N1 rows: the pooled decision row (table "*") and one row per table of the knob. Integers only (exact values rounded half away)."""
    ks = state.knobs.get(knob)
    out = []
    names = [None] + (sorted(ks.tables) if ks is not None else [])
    for name in names:
        res = evaluate(state, knob, s0=s0, tables=None if name is None else [name])
        if name is None:
            picked = list(ks.tables.values()) if ks is not None else []
        else:
            picked = [ks.tables[name]]
        row = {"table": "*" if name is None else name, "knob": knob,
               "games_in_z": sum(tz.games for tz in picked),
                "single_group": sum(tz.single_group for tz in picked),
               "v_mismatch": sum(tz.v_mismatch for tz in picked),
               "v_range_skip": sum(tz.v_range_skip for tz in picked),
               "z_skip": sum(tz.z_skip for tz in picked),
               "seat_rows": sum(tz.seat_rows for tz in picked),
               "points": res["points"], "admitted": res["admitted"],
               "phi_kept": res["phi_kept"], "phi_dropped": res["phi_dropped"], "phi_dropped_thin": res["phi_dropped_thin"],
               "rows": res["rows"], "games": res["games"], "buckets": res["buckets"], "m1_buckets": res["m1_buckets"],
               "s_zz_micro": _milli(res["s_zz"], MICRO), "s_xx_micro": _milli(res["s_xx"], MICRO),
               "s_xx_partialled_micro": _milli(res["s_xx_partialled"], MICRO), "m5_q_micro": _milli(res["m5_q"], MICRO), "f1_milli": _milli(res["f1"]),
               "kappa_hat_pm": _milli(res["kappa_hat"], 1), "measured": res["measured"], "reason": res["reason"],
               "kappa_used": res["kappa_used"]}
        out.append(row)
    return out


def diagnostics_jsonl(state, knob, s0=S0_DEFAULT):
    return "".join(json.dumps(row, sort_keys=True) + "\n" for row in diagnostics(state, knob, s0))


# ---------------------------------------------------------------- the DEV side file (learn_council_state.yaml)

def _scope_text(scope):
    return json.dumps(list(scope), separators=(",", ":"))


def _group_text(g):
    return json.dumps(list(g), separators=(",", ":"))


def _seq_tree(items):
    return {"%03d" % i: list(item) for i, item in enumerate(items)}


def _state_tree(state):
    contract = {"%03d" % i: {"name": n, "c": c, "s": s, "index": x} for i, (n, c, s, x) in enumerate(state.contract)}
    config = {"band": BAND, "buckets": BUCKETS, "contract": contract, "d_lambda_lcm": LAMBDA_LCM, "h": H, "k": K_ADMIT, "lag": LAG,
              "omega_lcm": OMEGA_LCM, "rate_den": RATE_DEN, "scale": fla.SCALE, "trend": 1 if state.trend else 0, "centred": 1}
    if state.contract_hash is not None:
        config["contract_sha256"] = state.contract_hash[1]
        if state.contract_hash[0] is not None:
            config["contract_version"] = state.contract_hash[0]
    knobs = {}
    for name, ks in state.knobs.items():
        tables = {}
        for t_name, tz in ks.tables.items():
            tables[t_name] = {"counters": {c: getattr(tz, c) for c in TABLE_COUNTERS},
                              "all": {_scope_text(k): v for k, v in tz.all.items()},
                              "own": {_group_text(g): {_scope_text(k): v for k, v in own.items()} for g, own in tz.own.items()},
                              "games": {"%02d" % b: n for b, n in tz.m1_games.items()},
                              "markers": {"%d" % k: list(m) for k, m in tz.markers.items()}}
            if tz.pending is not None:
                pn = tz.pending
                tables[t_name]["pending"] = {
                    "games": pn.games,
                    "all": {_scope_text(k): v for k, v in pn.all.items()},
                    "own": {_group_text(g): {_scope_text(k): v for k, v in values.items()} for g, values in pn.own.items()},
                }
        groups = {}
        for g, gs in ks.groups.items():
            cells = {}
            for b, cell in gs.cells.items():
                cells["%02d" % b] = {"bins": {"%d" % den: list(nums) for den, nums in cell[2].items()}, "n": cell[0], "w": cell[1]}
            groups[_group_text(g)] = {"adm": _seq_tree(gs.adm), "ring": _seq_tree(gs.ring), "cells": cells}
        knobs[name] = {"counters": {c: getattr(ks, c) for c in KNOB_COUNTERS},
                       "games": {"%02d" % b: n for b, n in ks.m1_games.items()},
                       "markers": {"%d" % k: list(m) for k, m in ks.markers.items()},
                       "tables": tables, "groups": groups}
    body = {"version": STATE_VERSION, "config": config, "knobs": knobs}
    if state.batch is not None:
        b = state.batch
        body["batch"] = {"id": b.id, "first_seq": b.first_seq, "size": b.size,
                         "position": b.position, "origin": b.origin, "baseline": b.baseline_text}
    return {STATE_ROOT: body}


def dump_tree(tree, depth, out):
    """The side-file grammar (public; learn_council_r.py uses it too): one `"key": value` line per entry, keys sorted, two spaces per level;
    values are ints, lowest-terms fractions n/d, int lists, JSON strings or nested mappings ({} when empty). No bool, no float."""
    pad = "  " * depth
    for key in sorted(tree):
        value = tree[key]
        head = pad + json.dumps(key) + ":"
        if isinstance(value, dict):
            if value:
                out.append(head + "\n")
                dump_tree(value, depth + 1, out)
            else:
                out.append(head + " {}\n")
        elif isinstance(value, bool) or isinstance(value, float):
            raise TypeError("no bool or float in the council state (%s)" % key)
        elif isinstance(value, int):
            out.append("%s %d\n" % (head, value))
        elif isinstance(value, Fraction):
            out.append("%s %d/%d\n" % (head, value.numerator, value.denominator))
        elif isinstance(value, list):
            out.append(head + " [" + ",".join("%d" % v for v in value) + "]\n")
        elif isinstance(value, str):
            out.append(head + " " + json.dumps(value) + "\n")
        else:
            raise TypeError("unsupported value in the council state: %r" % (value,))


_dump = dump_tree  # the step-4 name, kept as an alias


def state_to_text(state):
    out = []
    dump_tree(_state_tree(state), 0, out)
    return "".join(out)


class StateError(Exception):
    pass


class StateRefused(StateError):
    """K3 / A6: the side file exists but belongs to another contract, constants or format version. Never wiped, never read, never
    overwritten; the fitter exits with REFUSE_EXIT_CODE."""

    exit_code = REFUSE_EXIT_CODE


def _parse_value(text, where):
    if text == "{}":
        return {}
    if text.startswith("["):
        if not text.endswith("]"):
            raise StateError("%s: bad list" % where)
        body = text[1:-1]
        return [_parse_int(p, where) for p in body.split(",")] if body else []
    if text.startswith('"'):
        return json.loads(text)
    if "/" in text:
        num, den = text.split("/", 1)
        f = Fraction(_parse_int(num, where), _parse_int(den, where))
        if "%d/%d" % (f.numerator, f.denominator) != text:
            raise StateError("%s: fraction not in lowest terms" % where)
        return f
    return _parse_int(text, where)


def _parse_int(text, where):
    try:
        v = int(text)
    except ValueError:
        raise StateError("%s: not an integer: %r" % (where, text))
    if "%d" % v != text:
        raise StateError("%s: not a canonical integer: %r" % (where, text))
    return v


def parse_tree(text):
    """The inverse of dump_tree (public; learn_council_r.py uses it too). Strict: StateError on any deviation from the grammar."""
    decoder = json.JSONDecoder()
    root = {}
    stack = [(-1, root)]
    for n, line in enumerate(text.split("\n"), 1):
        if not line:
            continue
        stripped = line.lstrip(" ")
        indent = len(line) - len(stripped)
        if indent % 2:
            raise StateError("line %d: odd indentation" % n)
        depth = indent // 2
        try:
            key, end = decoder.raw_decode(stripped)
        except json.JSONDecodeError:
            raise StateError("line %d: the key is not a JSON string" % n)
        if not isinstance(key, str) or stripped[end:end + 1] != ":":
            raise StateError("line %d: malformed entry" % n)
        rest = stripped[end + 1:]
        while stack and stack[-1][0] >= depth:
            stack.pop()
        if not stack or stack[-1][0] != depth - 1:
            raise StateError("line %d: indentation jumps" % n)
        parent = stack[-1][1]
        if key in parent:
            raise StateError("line %d: duplicate key %r" % (n, key))
        if rest == "":
            child = {}
            parent[key] = child
            stack.append((depth, child))
        elif rest.startswith(" "):
            parent[key] = _parse_value(rest[1:], "line %d" % n)
        else:
            raise StateError("line %d: malformed value" % n)
    return root


_parse_tree = parse_tree  # the step-4 name, kept as an alias


def _need_dict(value, where):
    if not isinstance(value, dict):
        raise StateError("%s: not a mapping" % where)
    return value


def _need_int(value, where, lo=None):
    if not _is_int(value) or (lo is not None and value < lo):
        raise StateError("%s: not an integer%s: %r" % (where, "" if lo is None else " >= %d" % lo, value))
    return value


def _need_ints(value, where, length):
    if not isinstance(value, list) or len(value) != length or not all(_is_int(v) for v in value):
        raise StateError("%s: not a list of %d integers" % (where, length))
    return list(value)


def _seq_items(tree, where, limit):
    """The entries of a "000", "001", ... keyed mapping in order; at most limit entries."""
    _need_dict(tree, where)
    keys = sorted(tree)
    if keys != ["%03d" % i for i in range(len(keys))] or len(keys) > limit:
        raise StateError("%s: the entries are not 000..%03d (at most %d)" % (where, len(keys) - 1, limit))
    return [tree[k] for k in keys]


def _bucket_key(text, where):
    b = _parse_int(text.lstrip("0") or "0", where)
    if "%02d" % b != text or not 0 <= b < BUCKETS:
        raise StateError("%s: bad bucket key %r" % (where, text))
    return b


def _positive_key(text, where):
    v = _parse_int(text, where)
    if v <= 0:
        raise StateError("%s: bad key %r" % (where, text))
    return v


def _games_from(tree, where):
    return {_bucket_key(b, where): _need_int(n, where, 1) for b, n in _need_dict(tree, where).items()}


def _markers_from(tree, where):
    out = {}
    for text, value in _need_dict(tree, where).items():
        key = _positive_key(text, where)
        counted, left = _need_ints(value, where, 2)
        if counted not in (0, 1) or left < 1:
            raise StateError("%s: bad marker %s: %r" % (where, text, value))
        out[key] = [counted, left]
    return out


def _state_from_body(body):
    config = _need_dict(body.get("config"), "config")
    constants = tuple(config.get(k) for k in ("buckets", "omega_lcm", "d_lambda_lcm", "rate_den", "scale", "h", "k", "band", "lag"))
    if constants != (BUCKETS, OMEGA_LCM, LAMBDA_LCM, RATE_DEN, fla.SCALE, H, K_ADMIT, BAND, LAG):
        raise StateRefused("the state was written under other constants (buckets, omega, lambda LCM, rate, scale, H, K, band or lag)")
    if config.get("centred") != 1:
        raise StateRefused("the state was written without game centring")
    contract = [(e["name"], e["c"], e["s"], e["index"]) for _k, e in sorted(_need_dict(config.get("contract", {}), "contract").items())]
    identity = None
    if "contract_sha256" in config:
        identity = {"version": config.get("contract_version"), "sha256": config["contract_sha256"]}
    if config.get("trend") not in (0, 1):
        raise StateError("config.trend is not 0 or 1")
    state = CouncilState(contract, identity, config.get("trend") == 1)
    if "batch" in body:
        b = _need_dict(body["batch"], "batch")
        if set(b) != {"id", "first_seq", "size", "position", "origin", "baseline"}:
            raise StateError("batch: unexpected entries")
        if not isinstance(b["id"], str) or not fla.GAME_ID.fullmatch(b["id"]) or not isinstance(b["baseline"], str):
            raise StateError("batch: invalid id or baseline")
        first = _need_int(b["first_seq"], "batch.first_seq", 0)
        size = _need_int(b["size"], "batch.size", 2)
        position = _need_int(b["position"], "batch.position", 1)
        origin = b["origin"]
        if position >= size or not isinstance(origin, str) or not re.fullmatch(r"[0-9a-f]{64}", origin):
            raise StateError("batch: invalid position or origin hash")
        try:
            state.batch = CouncilBatch(b["id"], first, size, position, origin, b["baseline"])
        except fla.SnapshotError as exc:
            raise StateError("batch: bad baseline: %s" % exc) from exc
    layout = state.layout
    for name, kb in _need_dict(body.get("knobs", {}), "knobs").items():
        where = "knob %s" % name
        kb = _need_dict(kb, where)
        if set(kb) != {"counters", "games", "markers", "tables", "groups"}:
            raise StateError("%s: the entries are not counters, games, markers, tables, groups" % where)
        ks = state.knob(name)
        counters = _need_dict(kb["counters"], where + ".counters")
        if set(counters) != set(KNOB_COUNTERS):
            raise StateError("%s: the counters are not %s" % (where, ", ".join(KNOB_COUNTERS)))
        for c in KNOB_COUNTERS:
            setattr(ks, c, _need_int(counters[c], where + "." + c, 0))
        ks.m1_games = _games_from(kb["games"], where + ".games")
        ks.markers = _markers_from(kb["markers"], where + ".markers")
        for t_name, tb in _need_dict(kb["tables"], where + ".tables").items():
            tw = "%s/%s" % (where, t_name)
            tb = _need_dict(tb, tw)
            fields = {"counters", "all", "own", "games", "markers"}
            if not fields <= set(tb) or set(tb) - fields - {"pending"}:
                raise StateError("%s: unexpected table entries" % tw)
            tz = ks.table(t_name)
            tc = _need_dict(tb["counters"], tw + ".counters")
            if set(tc) != set(TABLE_COUNTERS):
                raise StateError("%s: the counters are not %s" % (tw, ", ".join(TABLE_COUNTERS)))
            for c in TABLE_COUNTERS:
                setattr(tz, c, _need_int(tc[c], tw + "." + c, 0))
            tz.all = {tuple(json.loads(k)): _need_int(v, tw + ".all") for k, v in _need_dict(tb["all"], tw + ".all").items()}
            tz.own = {tuple(json.loads(g)): {tuple(json.loads(k)): _need_int(v, tw + ".own") for k, v in _need_dict(own, tw + ".own").items()}
                      for g, own in _need_dict(tb["own"], tw + ".own").items()}
            if "pending" in tb:
                if state.batch is None:
                    raise StateError("%s: pending totals without a batch" % tw)
                pending = _need_dict(tb["pending"], tw + ".pending")
                if set(pending) != {"games", "all", "own"}:
                    raise StateError("%s: unexpected pending totals entries" % tw)
                pz = tz.pending = ZTotals()
                pz.games = _need_int(pending["games"], tw + ".pending.games", 1)
                if pz.games > state.batch.position:
                    raise StateError("%s: too many pending games" % tw)
                pz.all = {tuple(json.loads(k)): _need_int(v, tw + ".pending.all")
                          for k, v in _need_dict(pending["all"], tw + ".pending.all").items()}
                pz.own = {tuple(json.loads(g)): {tuple(json.loads(k)): _need_int(v, tw + ".pending.own")
                                                for k, v in _need_dict(own, tw + ".pending.own").items()}
                          for g, own in _need_dict(pending["own"], tw + ".pending.own").items()}
            tz.m1_games = _games_from(tb["games"], tw + ".games")
            tz.markers = _markers_from(tb["markers"], tw + ".markers")
        expect_knob, expect_table = {}, {}
        for gtext, gb in _need_dict(kb["groups"], where + ".groups").items():
            g = json.loads(gtext)
            if not isinstance(g, list) or len(g) != 5 or not all(isinstance(p, str) for p in g):
                raise StateError("%s: bad group key %r" % (where, gtext))
            g = tuple(g)
            gw = "%s group %s" % (where, gtext)
            gb = _need_dict(gb, gw)
            if set(gb) != {"adm", "ring", "cells"}:
                raise StateError("%s: the entries are not adm, ring, cells" % gw)
            gs = ks.group(g)
            for e in _seq_items(gb["adm"], gw + ".adm", K_ADMIT):
                e = _need_ints(e, gw + ".adm", 2)
                if e[0] <= 0:
                    raise StateError("%s.adm: W <= 0" % gw)
                gs.adm.append(e)
            for p in _seq_items(gb["ring"], gw + ".ring", H):
                p = _need_ints(p, gw + ".ring", POINT_BASE + layout.d)
                if not (p[P_GAME] >= 1 and 0 <= p[P_BUCKET] < BUCKETS and p[P_ADMITTED] in (0, 1) and p[P_W] > 0):
                    raise StateError("%s.ring: bad point %r" % (gw, p))
                gs.ring.append(p)
                if p[P_ADMITTED]:
                    expect_knob[p[P_GAME]] = expect_knob.get(p[P_GAME], 0) + 1
                    per = expect_table.setdefault(g[0], {})
                    per[p[P_GAME]] = per.get(p[P_GAME], 0) + 1
            for btext, cb in _need_dict(gb["cells"], gw + ".cells").items():
                b = _bucket_key(btext, gw + ".cells")
                cb = _need_dict(cb, gw + ".cells")
                if set(cb) != {"bins", "n", "w"}:
                    raise StateError("%s.cells: the entries are not bins, n, w" % gw)
                bins = {}
                for dtext, nums in _need_dict(cb["bins"], gw + ".bins").items():
                    bins[_positive_key(dtext, gw + ".bins")] = _need_ints(nums, gw + ".bins", layout.size)
                count = _need_int(cb["n"], gw + ".n", 0)
                weight = _need_int(cb["w"], gw + ".w", 0)
                if (count == 0) != (weight == 0):
                    raise StateError("%s.cells: point count and weight must both be zero or both be positive" % gw)
                gs.cells[b] = [count, weight, bins]
        # K1: every marker counts exactly the admitted ring points of its game (per knob and per table).
        if {k: m[1] for k, m in ks.markers.items()} != expect_knob:
            raise StateError("%s: the game markers disagree with the point rings (K1)" % where)
        for t_name in set(ks.tables) | set(expect_table):
            tz = ks.tables.get(t_name)
            if tz is None or {k: m[1] for k, m in tz.markers.items()} != expect_table.get(t_name, {}):
                raise StateError("%s/%s: the game markers disagree with the point rings (K1)" % (where, t_name))
    return state


def state_from_text(text):
    """The side file's state. StateRefused (a StateError) when it is of another format version (A6) or other constants; StateError when damaged."""
    tree = parse_tree(text)
    if len(tree) != 1 or not isinstance(next(iter(tree.values())), dict):
        raise StateError("the side file has not exactly one root mapping")
    if STATE_ROOT not in tree:
        # another council side file (R, B/C) under this name: refused like R and B/C refuse a foreign root (the load wiring, 12-19)
        raise StateRefused("root %r is not %s: refused, neither wiped nor read" % (next(iter(tree)), STATE_ROOT))
    body = tree[STATE_ROOT]
    if set(body) - {"version", "config", "knobs", "batch"}:
        raise StateError("unknown entries under %s" % STATE_ROOT)
    version = body.get("version")
    if version != STATE_VERSION:
        raise StateRefused("side-file format version %r, this fitter reads version %d: refused (A6); the file is neither wiped nor read"
                           % (version, STATE_VERSION))
    try:
        return _state_from_body(body)
    except StateError:
        raise
    except (KeyError, TypeError, ValueError, AttributeError, IndexError) as exc:
        raise StateError("malformed side file: %r" % (exc,))


def save_state(path, state):
    """Atomic write of the side file (temp + replace), LF line ends."""
    text = state_to_text(state)
    tmp = "%s.tmp.%d" % (path, os.getpid())
    with open(tmp, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(tmp, path)


def load_state(path, contract=(), contract_hash=None, trend=TREND_DEFAULT):
    """The side file for this run, or a new empty state when it does not exist yet. Read only: the file is never written here.

    K3 / A6: an existing file of another format version, other estimator constants, another phi contract, another contract hash or another
    trend flag is REFUSED with StateRefused (exit code REFUSE_EXIT_CODE): never wiped, never overwritten, never mixed. A damaged file raises
    StateError. A new contract needs a new side-file name, by ruling."""
    expected = CouncilState(contract, contract_hash, trend)
    if not os.path.exists(path):
        return expected
    with open(path, "r", encoding="utf-8", newline="") as handle:
        state = state_from_text(handle.read())
    if state.contract != expected.contract or state.contract_hash != expected.contract_hash or state.trend != expected.trend:
        raise StateRefused("%s was written for contract %r / %r, trend %d; the run has %r / %r, trend %d: refused (K3), the file is untouched"
                           % (path, state.contract, state.contract_hash, state.trend, expected.contract, expected.contract_hash,
                              expected.trend))
    return state
