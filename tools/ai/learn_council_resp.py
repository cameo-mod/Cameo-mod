#!/usr/bin/env python3
"""LEARN_COUNCIL step 4: the response-model slope estimator of the DEV fitter (offline python only).

Binding spec (fleet pending/):
- LEARN_COUNCIL_01_DESIGN_02.md section 3 (sigma_pm, x = LnMicro(v), slope-row conditions, omega = 720720 / admitted seats, group key),
  4.5 (evidence rule) and 10 (rounding C4, determinism);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_01.md: the foreign-shift instrument Z, within-group IV, M1-M4, shrinkage with S0 = 0.0375, the
  sign-blind evidence rule on per-knob `events`;
- Fable's review of addendum 01 (E1: Z_g sums only games in which group g has NO seat in that table; E2/E3 are test conditions; N1 logging);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_02.md: delete-one-bucket jackknife over 32 SHA-256 buckets, M1 needs G >= 16 buckets, build choices 1-6;
- Fable's PASS on addendum 02: C1 (every degenerate leave-out = unmeasured with a reason, never an exception), C2 (a scope count > 16 or a
  lambda denominator outside D gives no slope row, is counted as z_skip, and A's step still runs), C3 (brute-force test), and the
  v_mismatch / z_skip counts on the N1 row.

What this module holds
- admitted_signal(seat): the ONE admitted signal set (C6), the exact value A's step receives.
- sigma_pm(seat): RoundHalfAway(1000 x admitted signal), exact through Fraction(float).
- join_records(records, read_rows): exposure records + read-proof rows (phase "end"; kind "seat" proves the seat wrote its proof, kind
  "knob" carries read / value / value_changed / clamp_hit) -> CouncilSeat lists per knob. Missing events or proof = A-only evidence.
  Record shape (LearnAllExposure.cs): per knob {"knob", "signal": number|null, "events": {"up": int, "down": int}} (note counts; the int
  form is also accepted); per seat "map_features": [{"value": int, "present": bool}, ...] in contract order and "feature_contract":
  {"version": int, "sha256": hex}.
- A null signal is never admitted: it gives no slope row and never counts toward the evidence rule's "events > 0", whatever its events
  say (a balance knob below its evidence floor writes signal null with events > 0; that must not bypass the floor).
- apply_game_council(state, table, game_id, knob, seats, ...): runs fit_learn_all.apply_game ONCE with a sink (so A's real step runs
  exactly as today), then updates the council state: slope rows (pre-game Z) and the E1 Z bookkeeping.
- evaluate(state, knob, ...): kappa_hat, pi_hat, the jackknife variances, F1, M1-M4 by exact rational comparisons, kappa_used.
- diagnostics(state, knob, ...): the N1 rows per (table, knob), plus the pooled decision row (table "*").
- state_to_text / state_from_text / save_state / load_state: the deterministic DEV side file learn_council_state.yaml.

Numbers: Python ints and fractions.Fraction only; no float in any stored or compared value. Signed rounding only through the kit's
floor_div / round_half_away (rule C4). Every collection in the state is keyed by contexts seen (tables, groups, scopes, buckets); there is
no per-game and no per-row storage. A replayed game (its Applied key is already in the fitter's table) leaves the council state untouched.

Interpretations (stated for the code review)
- kappa is ONE slope per knob, pooled over every table (design 02 section 3): the decision row pools all tables' groups. The N1 rows per
  (table, knob) evaluate the same statistics on that table's groups alone, for logging only.
- Evidence (addendum 01 section 5): a game is evidence when some seat read the knob and some admitted seat has events > 0. A seat without
  `events` or without a read proof falls back to design 02's rule (admitted sigma != 0, and not read == false) and is A-only. A
  non-evidence game is an exact hold of the council state (A's own step still runs, unchanged).
- M1 "distinct games with a nonzero Z~ row" is not computable from bounded sums. It is taken as the safe lower bound
  min(games with rows, ceil(sum over groups whose Z varies of the group's game count / the most groups one game ever fed)).
- C2: a stepped table with a scope count > 16 adds nothing to that table's Z totals (the deltas are not integers in D) and gives no row;
  more than 16 admitted seats, or a row lambda outside D, drop that game's rows in the table. Each is one z_skip per (game, table).
- A recorded value outside the LnMicro table (50..20000) gives no row (counted as v_range_skip).
"""
import hashlib
import json
import math
import os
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
M1_GAMES = 30
M1_ROWS = 60
M1_BUCKETS = 16
M3_F1 = 10
M4_T2 = 9  # t >= 3
BUCKETS = 32

# Interim (Fable, pending/LEARN_COUNCIL_STEP4_FIX_DIRECTION_FABLE_01.md d854c47f, point 4; Orchestrator 12-19): the estimator of this step is biased
# low under a real effect (bf493b35: P5-b, P5-c), so until addendum 03 (forward deviations, earlier-signal admission window) is built, every
# evaluation reports UNMEASURED with reason "hold" and kappa_used = KAPPA_MAX. The statistics are still computed and logged; only the verdict
# is held. B and C abstain and R steps with kappa_max, exactly as for any unmeasured knob. Tests of the statistics pass hold=False.
MEASURE_HOLD = True
PHI_CLAMP = 3000
MICRO = 10 ** 6
STATE_ROOT = "learn_council_state"
STATE_VERSION = 1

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


def join_records(records, read_rows=()):
    """Exposure records (one per seat of ONE game) joined with the read-proof rows on game_id + seat. Returns {knob: [CouncilSeat]}.

    A seat has a read proof when the read-proof file holds an end-phase row for it (kind "seat" or "knob"). Then a missing end-phase knob row
    means read = false (the writer lists only the knobs the seat read). No proof row for the seat = read None (A-only)."""
    proof_seats = set()
    knob_rows = {}
    for row in read_rows:
        if not isinstance(row, dict) or row.get("phase") != "end":
            continue
        key = (row.get("game_id"), row.get("seat"))
        if row.get("kind") in ("seat", "knob"):
            proof_seats.add(key)
        if row.get("kind") == "knob" and isinstance(row.get("key"), str):
            knob_rows[key + (row["key"],)] = row
    result = {}
    for rec in records:
        enemies = [(e.get("faction"), int(e.get("weight", 1))) for e in rec.get("enemies", [])]
        seat_key = (rec.get("game_id"), rec.get("seat"))
        has_proof = seat_key in proof_seats
        for k in rec.get("knobs", []):
            read = value = value_changed = clamp_hit = None
            if has_proof:
                row = knob_rows.get(seat_key + (k["knob"],))
                read = bool(row is not None and row.get("read") is True)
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
    """A record's feature contract matches the fitter's when the sha256 agrees and, when both name one, the version agrees. No expected
    contract = every record matches; an expected contract and a record without a readable one = no match (no slope row)."""
    if expected is None:
        return True
    if recorded is None:
        return False
    return expected[1] == recorded[1] and (expected[0] is None or recorded[0] is None or expected[0] == recorded[0])


def phi_of(map_features, contract):
    """Build choice 2: phi_j = clamp(RoundHalfAway((v_j - c_j) x 1000, s_j), -3000, 3000); a missing or absent field gives 0.
    contract entries are (name, c_j, s_j, index): index = the feature's position in the record's map_features list (the feature contract's
    order). Returns () for an empty contract, None when a non-empty contract has no usable feature list (no slope row)."""
    if not contract:
        return ()
    if not isinstance(map_features, list):
        return None
    out = []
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
        out.append(max(-PHI_CLAMP, min(PHI_CLAMP, kit.round_half_away((value - center) * 1000, spread))))
    return tuple(out)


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
    """Index layout of one exact-sum cell for d partialled columns (phi, plus the optional seq column): row and game counts, then omega,
    omega x, omega Z, omega sigma and every cross-product among (x, Z, sigma, phi). kappa, pi and the jackknife read the Z rows and phi."""

    ROWS, GAMES, W, SX, SZ, SS, SZZ, SZX, SZS, SXX, SSS, SXS = range(12)
    BASE = 12

    def __init__(self, d):
        self.d = d
        self.sp = self.BASE
        self.szp = self.BASE + d
        self.sxp = self.BASE + 2 * d
        self.ssp = self.BASE + 3 * d
        self.spp = self.BASE + 4 * d
        self.pairs = [(i, j) for i in range(d) for j in range(i, d)]
        self.size = self.spp + len(self.pairs)
        ent = [(self.SZZ, self.SZ, self.SZ), (self.SZX, self.SZ, self.SX), (self.SZS, self.SZ, self.SS)]
        for j in range(d):
            ent += [(self.szp + j, self.SZ, self.sp + j), (self.sxp + j, self.SX, self.sp + j), (self.ssp + j, self.SS, self.sp + j)]
        for n, (i, j) in enumerate(self.pairs):
            ent.append((self.spp + n, self.sp + i, self.sp + j))
        self.entries = ent

    def add_row(self, cell, omega, x, z, s, cols):
        cell[self.ROWS] += 1
        cell[self.W] += omega
        cell[self.SX] += omega * x
        cell[self.SZ] += omega * z
        cell[self.SS] += omega * s
        cell[self.SZZ] += omega * z * z
        cell[self.SZX] += omega * z * x
        cell[self.SZS] += omega * z * s
        cell[self.SXX] += omega * x * x
        cell[self.SSS] += omega * s * s
        cell[self.SXS] += omega * x * s
        for j, p in enumerate(cols):
            cell[self.sp + j] += omega * p
            cell[self.szp + j] += omega * z * p
            cell[self.sxp + j] += omega * x * p
            cell[self.ssp + j] += omega * s * p
        for n, (i, j) in enumerate(self.pairs):
            cell[self.spp + n] += omega * cols[i] * cols[j]


TABLE_COUNTERS = ("games", "rows", "row_games", "max_groups", "v_mismatch", "v_range_skip", "z_skip")
KNOB_COUNTERS = ("evidence_games", "hold_games", "row_games", "max_groups", "rows")


class TableZ:
    """E1 bookkeeping of one (table, knob): cumulative per-scope delta totals of every counted game, and per group the totals of the games
    that held a seat of that group (only the group's own scopes). Plus the N1 counters."""

    def __init__(self):
        self.all = {}
        self.own = {}
        for name in TABLE_COUNTERS:
            setattr(self, name, 0)


class KnobState:
    def __init__(self, layout):
        self.layout = layout
        self.tables = {}
        self.cells = {}  # group key -> {bucket: [exact sums]}
        for name in KNOB_COUNTERS:
            setattr(self, name, 0)

    def table(self, name):
        tz = self.tables.get(name)
        if tz is None:
            tz = self.tables[name] = TableZ()
        return tz

    def add_row(self, g, bucket, omega, x, z, s, cols, new_game):
        cell = self.cells.setdefault(g, {}).get(bucket)
        if cell is None:
            cell = self.cells[g][bucket] = [0] * self.layout.size
        self.layout.add_row(cell, omega, x, z, s, cols)
        if new_game:
            cell[Layout.GAMES] += 1


class CouncilState:
    """The DEV side-file state. contract = ((name, c_j, s_j[, index]), ...), default EMPTY (d = 0); index = the feature's position in the
    record's map_features list, default the entry's own position. trend adds the per-group game-seq column (E3)."""

    def __init__(self, contract=(), contract_hash=None, trend=False):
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

    @property
    def d(self):
        return self.layout.d

    def knob(self, name):
        ks = self.knobs.get(name)
        if ks is None:
            ks = self.knobs[name] = KnobState(self.layout)
        return ks


# ---------------------------------------------------------------- the driver

def _z_int(tz, g, lam):
    own = tz.own.get(g, {})
    return MICRO * sum(a * (tz.all.get(k, 0) - own.get(k, 0)) for k, a in lam.items())


def apply_game_council(state, table, game_id, knob, seats, seq=None, trace=None):
    """ONE game of ONE knob: A's real step (fit_learn_all.apply_game, called exactly once, with a sink), then the council update.

    trace (tests only, never stored): a list that receives ("row", game_id, g, bucket, omega, x, z, sigma_pm, cols) per slope row and
    ("sink", game_id, sink) per game. Returns what apply_game returns."""
    if game_id is None or knob is None or not seats:
        return fla.apply_game(table, game_id, knob, seats)
    valid = [s for s in seats if admitted_signal(s) is not None]
    if not valid:
        return fla.apply_game(table, game_id, knob, seats)
    targets = sorted({s.personality for s in valid if s.personality and s.personality != ANY}) + [ANY]
    if any(table.is_applied("%s|%s|%s" % (game_id, t, knob)) for t in targets):
        return fla.apply_game(table, game_id, knob, seats)  # a replay: idempotent, the council state is untouched

    # Evidence (addendum 01 section 5; design 02 rule for seats without the step-3 fields).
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
    evidence = (read_any and events_any) or a_only_evidence
    if not evidence:
        return fla.apply_game(table, game_id, knob, seats)  # exact hold of the council state
    ks = state.knob(knob)

    # Pre-game context of every seat (before A's step mutates the table).
    n_admitted = len(valid)
    omega = OMEGA_LCM // n_admitted if n_admitted <= MAX_SEATS else 0
    present = {}  # table -> {group: scopes}
    cache = {}
    candidates = []
    lambda_bad = set()
    for s in seats:
        t_name = row_table(table, s.personality, knob)
        g = group_key(t_name, s)
        present.setdefault(t_name, {}).setdefault(g, group_scopes(s))
        sp = sigma_pm(s)
        if sp is None or getattr(s, "events", None) is None or getattr(s, "read", None) is not True:
            continue
        tz = ks.table(t_name)
        entry = cache.get(g)
        if entry is None:
            entry = cache[g] = [fitter_value(table, knob, s), table.find(s.personality, knob), None, False]
        v_fit, axes = entry[0], entry[1]
        v = s.value
        if not _is_int(v):
            continue
        if v != v_fit:
            tz.v_mismatch += 1
        if s.events <= 0 or s.value_changed is not False or s.clamp_hit is True or abs(sp) >= SIGMA_FULL:
            continue  # only a real numeric signal with events > 0 makes a row (sigma 0 included)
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
            phi = phi + (seq,)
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

    over = {t for t, rec in sink.items() if any(n > MAX_SEATS for (_q, n) in rec.values())}
    dropped = set(over) | lambda_bad
    if omega == 0:
        dropped |= set(sink) | {c[0] for c in candidates}
    for t_name in sorted(dropped):
        ks.table(t_name).z_skip += 1

    b = bucket_of(game_id)
    groups_fed = {}
    for (t_name, g, x, z, sp, cols) in candidates:
        if t_name in dropped:
            continue
        fed = groups_fed.setdefault(t_name, set())
        ks.add_row(g, b, omega, x, z, sp, cols, g not in fed)
        fed.add(g)
        ks.table(t_name).rows += 1
        ks.rows += 1
        if trace is not None:
            trace.append(("row", game_id, g, b, omega, x, z, sp, cols))
    for t_name, fed in groups_fed.items():
        tz = ks.table(t_name)
        tz.row_games += 1
        tz.max_groups = max(tz.max_groups, len(fed))
    if groups_fed:
        ks.row_games += 1
        ks.max_groups = max(ks.max_groups, sum(len(f) for f in groups_fed.values()))

    # E1 bookkeeping (build choice 5): every counted game adds to the table totals; a game that held a g seat adds to g's own totals.
    for t_name in sorted(sink):
        if t_name in over:
            continue
        rec = sink[t_name]
        tz = ks.table(t_name)
        inc = {k: q * (OMEGA_LCM // n) for k, (q, n) in rec.items()}
        for k, value in inc.items():
            tz.all[k] = tz.all.get(k, 0) + value
        tz.games += 1
        for g, scopes in present.get(t_name, {}).items():
            own = tz.own.setdefault(g, {})
            for k in scopes:
                if k in inc:
                    own[k] = own.get(k, 0) + inc[k]
    return changed


def group_z(state, knob, table_name, g, axes, seat):
    """Z_int a row of group g would get now (tests and diagnostics): sum_k lambda_k(c) x (all - own-game totals), x 10^6 x D."""
    tz = state.knob(knob).table(table_name)
    lam = lambda_int(seat_lambda(axes, seat))
    return None if lam is None else _z_int(tz, g, lam)


# ---------------------------------------------------------------- the estimator

def _contrib(cell, entries):
    w = cell[Layout.W]
    return w, [w * cell[ab] - cell[a] * cell[b2] for (ab, a, b2) in entries]


def _bin_add(bins, w, nums, sign):
    acc = bins.get(w)
    if acc is None:
        acc = bins[w] = [0] * len(nums)
    for i, n in enumerate(nums):
        acc[i] += sign * n


def _pooled(bins, n):
    out = [Fraction(0)] * n
    for w in sorted(bins):
        acc = bins[w]
        for i in range(n):
            if acc[i]:
                out[i] += Fraction(acc[i], w)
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


def _partialled(pooled, layout):
    """Partial phi (and seq) out of the within-group sums: (S_ZZ~, S_Zx~, S_Zs~), or None when the phi system is singular."""
    czz, czx, czs = pooled[0], pooled[1], pooled[2]
    d = layout.d
    if d == 0:
        return czz, czx, czs
    bz = [pooled[3 + 3 * j] for j in range(d)]
    bx = [pooled[4 + 3 * j] for j in range(d)]
    bs = [pooled[5 + 3 * j] for j in range(d)]
    a = [[Fraction(0)] * d for _ in range(d)]
    for n, (i, j) in enumerate(layout.pairs):
        a[i][j] = a[j][i] = pooled[3 + 3 * d + n]
    sol = _solve(a, [bz, bx, bs])
    if sol is None:
        return None
    uz, ux, us = sol
    return (czz - sum(p * q for p, q in zip(bz, uz)), czx - sum(p * q for p, q in zip(bz, ux)), czs - sum(p * q for p, q in zip(bz, us)))


def _jackknife_variance(values):
    g = len(values)
    mean = sum(values, Fraction(0)) / g
    return Fraction(g - 1, g) * sum(((v - mean) ** 2 for v in values), Fraction(0))


REASON_ORDER = ("no_rows", "phi_singular", "undefined", "M1", "M2", "phi_singular_leave_out", "undefined_leave_out", "undefined_variance",
                "variance_not_evaluated", "M3", "M4")


def evaluate(state, knob, s0=S0_DEFAULT, tables=None, jackknife=True, hold=None):
    """The slope estimate of one knob from the bucket sums (pooled over every table, or over `tables` only). All values exact.

    Returns a dict: measured, reason (the first failing check in REASON_ORDER, None when measured), reasons, rows, games (M1 lower bound),
    buckets (G), kappa_hat (Fraction, permille per log unit), pi_hat (Fraction, log per log), vj_kappa, vj_pi (same units squared), f1,
    s_zz (Fraction, log^2 per unit row weight), kappa_used (int), and raw (the scale-free internals the C3 test compares)."""
    s0 = Fraction(s0)
    layout = state.layout
    entries = layout.entries
    n_ent = len(entries)
    res = {"measured": False, "reason": None, "reasons": [], "rows": 0, "games": 0, "buckets": 0, "kappa_hat": None, "pi_hat": None,
           "vj_kappa": None, "vj_pi": None, "f1": None, "s_zz": None, "kappa_used": KAPPA_MAX, "raw": {}}
    ks = state.knobs.get(knob)
    reasons = []
    totals = {}
    by_bucket = {}
    if ks is not None:
        for g, bmap in ks.cells.items():
            if tables is not None and g[0] not in tables:
                continue
            tot = None
            for b, cell in bmap.items():
                by_bucket.setdefault(b, []).append((g, cell))
                tot = list(cell) if tot is None else [p + q for p, q in zip(tot, cell)]
            totals[g] = tot
    rows = sum(t[Layout.ROWS] for t in totals.values())
    res["rows"] = rows
    res["buckets"] = len(by_bucket)
    if rows == 0:
        res["reason"] = "no_rows"
        res["reasons"] = ["no_rows"]
        return res

    if tables is None:
        row_games, max_groups = ks.row_games, ks.max_groups
    else:
        picked = [ks.tables[t] for t in tables if t in ks.tables]
        row_games = sum(tz.row_games for tz in picked)
        max_groups = max([tz.max_groups for tz in picked] or [0])
    contrib = {}
    bins = {}
    varying_games = 0
    for g, tot in totals.items():
        w, nums = _contrib(tot, entries)
        contrib[g] = (w, nums)
        _bin_add(bins, w, nums, 1)
        if nums[0] > 0:
            varying_games += tot[Layout.GAMES]
    games = min(row_games, kit.floor_div(varying_games + max_groups - 1, max_groups)) if max_groups > 0 else 0
    res["games"] = games

    part = _partialled(_pooled(bins, n_ent), layout)
    kappa_raw = pi_raw = None
    if part is None:
        reasons.append("phi_singular")
    else:
        szz, szx, szs = part
        res["s_zz"] = szz / (OMEGA_LCM * Z_SCALE * Z_SCALE)
        res["raw"].update({"s_zz": szz, "s_zx": szx, "s_zs": szs})
        if szx == 0 or szz == 0:
            reasons.append("undefined")
        else:
            kappa_raw = -szs / szx
            pi_raw = szx / szz
            res["kappa_hat"] = kappa_raw * MICRO
            res["pi_hat"] = pi_raw * D
            res["raw"].update({"kappa": kappa_raw, "pi": pi_raw})
    if games < M1_GAMES or rows < M1_ROWS or len(by_bucket) < M1_BUCKETS:
        reasons.append("M1")
    if res["s_zz"] is not None and (res["s_zz"] < M2_FLOOR or res["s_zz"] < 2 * s0):
        reasons.append("M2")

    if jackknife and kappa_raw is not None and len(by_bucket) >= 2:
        k_out, p_out = {}, {}
        failed = None
        for b in sorted(by_bucket):
            lb = {w: list(acc) for w, acc in bins.items()}
            for (g, cell) in by_bucket[b]:
                w0, nums0 = contrib[g]
                _bin_add(lb, w0, nums0, -1)
                rest = [p - q for p, q in zip(totals[g], cell)]
                if rest[Layout.W] > 0:
                    w1, nums1 = _contrib(rest, entries)
                    _bin_add(lb, w1, nums1, 1)
            part_b = _partialled(_pooled(lb, n_ent), layout)
            if part_b is None:
                failed = "phi_singular_leave_out"
                break
            bzz, bzx, bzs = part_b
            if bzx == 0 or bzz == 0:
                failed = "undefined_leave_out"
                break
            k_out[b] = -bzs / bzx
            p_out[b] = bzx / bzz
        if failed is not None:
            reasons.append(failed)
        else:
            vk = _jackknife_variance([k_out[b] for b in sorted(k_out)])
            vp = _jackknife_variance([p_out[b] for b in sorted(p_out)])
            res["raw"].update({"leave_out": {b: (k_out[b], p_out[b]) for b in k_out}, "vj_kappa": vk, "vj_pi": vp})
            res["vj_kappa"] = vk * MICRO * MICRO
            res["vj_pi"] = vp * D * D
            if vk == 0 or vp == 0:
                reasons.append("undefined_variance")
            else:
                res["f1"] = pi_raw * pi_raw / vp
                if res["f1"] < M3_F1:
                    reasons.append("M3")
                if not (kappa_raw > 0 and kappa_raw * kappa_raw >= M4_T2 * vk):
                    reasons.append("M4")
    elif kappa_raw is not None:
        reasons.append("undefined_variance" if jackknife else "variance_not_evaluated")

    reasons = [r for r in REASON_ORDER if r in reasons]
    if not reasons and (MEASURE_HOLD if hold is None else hold):
        reasons = ["hold"]
    res["reasons"] = reasons
    res["reason"] = reasons[0] if reasons else None
    if not reasons:
        res["measured"] = True
        f = res["kappa_hat"] * (res["s_zz"] + s0) / res["s_zz"]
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
               "v_mismatch": sum(tz.v_mismatch for tz in picked),
               "v_range_skip": sum(tz.v_range_skip for tz in picked),
               "z_skip": sum(tz.z_skip for tz in picked),
               "rows": res["rows"], "games": res["games"], "buckets": res["buckets"],
               "s_zz_micro": _milli(res["s_zz"], MICRO), "f1_milli": _milli(res["f1"]),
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


def _state_tree(state):
    contract = {"%03d" % i: {"name": n, "c": c, "s": s, "index": x} for i, (n, c, s, x) in enumerate(state.contract)}
    config = {"buckets": BUCKETS, "contract": contract, "d_lambda_lcm": LAMBDA_LCM, "omega_lcm": OMEGA_LCM, "rate_den": RATE_DEN,
              "scale": fla.SCALE, "trend": 1 if state.trend else 0}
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
                              "own": {_group_text(g): {_scope_text(k): v for k, v in own.items()} for g, own in tz.own.items()}}
        cells = {}
        for g, bmap in ks.cells.items():
            cells[_group_text(g)] = {"%02d" % b: list(cell) for b, cell in bmap.items()}
        knobs[name] = {"counters": {c: getattr(ks, c) for c in KNOB_COUNTERS}, "tables": tables, "cells": cells}
    return {STATE_ROOT: {"version": STATE_VERSION, "config": config, "knobs": knobs}}


def _dump(tree, depth, out):
    pad = "  " * depth
    for key in sorted(tree):
        value = tree[key]
        head = pad + json.dumps(key) + ":"
        if isinstance(value, dict):
            if value:
                out.append(head + "\n")
                _dump(value, depth + 1, out)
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


def state_to_text(state):
    out = []
    _dump(_state_tree(state), 0, out)
    return "".join(out)


class StateError(Exception):
    pass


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


def _parse_tree(text):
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


def state_from_text(text):
    tree = _parse_tree(text)
    if set(tree) != {STATE_ROOT}:
        raise StateError("the root is not %s" % STATE_ROOT)
    body = tree[STATE_ROOT]
    if body.get("version") != STATE_VERSION:
        raise StateError("unknown state version %r" % (body.get("version"),))
    config = body["config"]
    if (config.get("buckets"), config.get("omega_lcm"), config.get("d_lambda_lcm"), config.get("rate_den"), config.get("scale")) != (
            BUCKETS, OMEGA_LCM, LAMBDA_LCM, RATE_DEN, fla.SCALE):
        raise StateError("the state was written under other constants (buckets, omega, lambda LCM, rate or scale)")
    contract = [(e["name"], e["c"], e["s"], e["index"]) for _k, e in sorted(config.get("contract", {}).items())]
    identity = None
    if "contract_sha256" in config:
        identity = {"version": config.get("contract_version"), "sha256": config["contract_sha256"]}
    state = CouncilState(contract, identity, config.get("trend") == 1)
    for name, kb in body.get("knobs", {}).items():
        ks = state.knob(name)
        for c in KNOB_COUNTERS:
            setattr(ks, c, kb["counters"][c])
        for t_name, tb in kb.get("tables", {}).items():
            tz = ks.table(t_name)
            for c in TABLE_COUNTERS:
                setattr(tz, c, tb["counters"][c])
            tz.all = {tuple(json.loads(k)): v for k, v in tb.get("all", {}).items()}
            tz.own = {tuple(json.loads(g)): {tuple(json.loads(k)): v for k, v in own.items()} for g, own in tb.get("own", {}).items()}
        for gtext, bmap in kb.get("cells", {}).items():
            g = tuple(json.loads(gtext))
            cells = ks.cells[g] = {}
            for btext, cell in bmap.items():
                if len(cell) != state.layout.size:
                    raise StateError("a cell of %s has %d sums, expected %d" % (gtext, len(cell), state.layout.size))
                cells[int(btext)] = list(cell)
    return state


def save_state(path, state):
    """Atomic write of the side file (temp + replace), LF line ends."""
    text = state_to_text(state)
    tmp = "%s.tmp.%d" % (path, os.getpid())
    with open(tmp, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(tmp, path)


def load_state(path, contract=(), contract_hash=None, trend=False):
    """The side file, or a new empty state when it does not exist yet."""
    if not os.path.exists(path):
        return CouncilState(contract, contract_hash, trend)
    with open(path, "r", encoding="utf-8", newline="") as handle:
        return state_from_text(handle.read())
