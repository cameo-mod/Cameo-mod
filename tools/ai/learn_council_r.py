#!/usr/bin/env python3
"""LEARN_COUNCIL step 5a: R, the fifth (map) scope, in its closed shadow loop (DEV fitter, offline python only).

Binding spec (fleet pending/):
- LEARN_COUNCIL_01_DESIGN_02.md section 5 (R's step 1-7, convergence, T-R1..T-R6), 4.2/4.3 (n = present terms among G, F, E, S;
  A5 = A4 x R^(1/(n+1))), 8 (additive v2 keys, A5's road, history_loss over additive keys), 10 (C4 rounding, determinism);
- LEARN_COUNCIL_01_DESIGN_01.md section 4.3 (phi, EPS prior 10^6, rate prior 40, R in [250, 4000] = |u| <= 1386294 micro-log);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_01.md section 7 D6 (R steps from game 1 in shadow; "distinct evidence maps <= d" diagnostic;
  promote_learn_all.py refuses a Champion: A5 candidate while distinct evidence maps <= d, PR-6) and D7 (the C# trainer stays A-only);
- LEARN_COUNCIL_01_DESIGN_02_ADDENDUM_02.md build choice 2 (the phi contract (name, c_j, s_j[, index]), default EMPTY, missing feature = 0).

What this module holds
- apply_game_r(rstate, cstate, table, game_id, knob, seats, ...): ONE game of ONE knob. It calls learn_council_resp.apply_game_council
  exactly once (which runs fit_learn_all.apply_game exactly once: A's step and the slope sums, unchanged), then steps R on every table A
  stepped. kappa_used is learn_council_resp.evaluate(cstate, knob)["kappa_used"] taken BEFORE the game (prequential), unless the caller
  forces one (tests: "kappa forced to 1000").
- R's state per (table, knob) is fit_learn_all.Axes.mapw (feature id -> int micro-log per normalised unit), written as MapW@<id> in the
  v2 snapshot. Tables are B6 (each personality plus "any"); a new personality table copies "any"'s weights through Axes.clone, which is A's
  own seed rule (design 01 N-2).
- RState: the DEV diagnostics per (table, knob) (u at the last map, anti-windup count, clamp hits, distinct evidence maps vs d, steps and
  holds), kept in the side file learn_council_r_state.yaml (deterministic text, separate from step 4's learn_council_state.yaml).
- a5_refusal(table, rstate): the PR-6 gate promote_learn_all.py applies to a Champion: A5 candidate.
- feature_contract_id(...): the 16-hex FeatureContract of a phi contract.

Rules and interpretations (stated for the code review)
- Integers only; every signed rounding through learn_council_kit.round_half_away (rule C4). No float enters R's state.
- Evidence = step 4's rule (is_evidence IS learn_council_resp.is_evidence, the one copy apply_game_council calls): some seat read
  the knob and some admitted seat has events > 0, or (records without events / read proof) some admitted sigma != 0 and not
  read == false. A null signal is never admitted.
  A non-evidence game, a replay, a game without phi (empty contract, no usable map_features, disagreeing seats, or a record whose
  feature_contract does not match) and a contract mismatch are EXACT holds of every MapW weight and of FeatureContract (T-R6).
- The seats of table T are A's group for T (every admitted seat for "any", the personality's seats otherwise); a seat with events = 0 is in
  the mean, as in A's step. n_s = 3 + (1 when the seat's observed style is held by T's pre-game entry), the R1 reader's term count; a table
  with no entry yet has w = 0, so u = 0 and n does not matter.
- Champion A5 (never written by this step): d_s = 0, as design 02 section 5 step 2 says for a promoted A5.
- FeatureContract (the safe rule): R steps only when the snapshot's FeatureContract equals the run's. A snapshot that holds no MapW weight (with or
  without a FeatureContract) ADOPTS the run's contract at its first R evaluation (nothing learned is re-read against another basis). A
  snapshot holding MapW keys under another contract, or under no FeatureContract at all (a lenient read), is NOT stepped: every weight and the old FeatureContract are kept byte-identical, the
  game counts hold_contract and the diagnostics row shows contract_error = 1 (the reader gives R = 1000 there, so u_last stays). Changing a
  contract that carries weights needs a successor snapshot by ruling; the promoter refuses such a change (history_loss).
- A MapW key is created when its weight first steps away from 0 and is never deleted (it may hold 0 again later), so the promoter's
  presence check never sees a learned key vanish.
- Distinct evidence maps = distinct phi vectors of the evidence games R evaluated for that (table, knob), capped at DISTINCT_CAP = 64
  stored vectors (bounded collection; d <= 8 by design, so the d comparison is never affected by the cap).
- PR-6 checks every (table, knob) of the candidate that carries a MapW key; one without MapW resolves exactly to A4 under A5.
"""
import hashlib
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import fit_learn_all as fla  # noqa: E402
import learn_council_kit as kit  # noqa: E402
import learn_council_resp as lcr  # noqa: E402

ANY = fla.ANY
MICRO = 10 ** 6
U_MAX = 1386294  # round(10^6 x ln 4): the R clamp [250, 4000] in micro-log
R_MIN = 250
R_MAX = 4000
W_MAX = fla.MAPW_MAX  # |w_j| <= 10^9 (safety)
RATE_PM_PRIOR = 40  # learn.map.rate prior (permille); safety bound 0..50
RATE_PM_MAX = 50
EPS_PRIOR = 10 ** 6  # learn.map.eps prior (one normalised unit squared, in permille^2)
SIGMA_FULL = 1000
DISTINCT_CAP = 64
R_STATE_ROOT = "learn_council_r_state"
R_STATE_VERSION = 1
R_STATE_FILE = "learn_council_r_state.yaml"
COUNTERS = ("evidence_games", "steps", "zero_steps", "antiwindup", "clamp_hits", "w_clamp_hits", "hold_no_evidence", "hold_no_phi", "hold_contract", "hold_no_entry")
CONTRACT_TEXT_HEAD = "learn_council_phi_contract_v1"


class RStateError(Exception):
    pass


class RStateRefused(RStateError, lcr.StateRefused):
    """An existing R side file of another root, format version, distinct-map cap or FeatureContract: refused, never wiped, never
    overwritten; a driver exits with learn_council_resp.REFUSE_EXIT_CODE (5). Also a learn_council_resp.StateRefused, so one
    except clause catches the refusals of all three council side files (the load_state wiring, Fable N1 on c682d079)."""


# ---------------------------------------------------------------- the feature contract

def feature_contract_id(contract, contract_hash=None):
    """The 16-hex FeatureContract of a phi contract: the first 16 hex digits of SHA-256 over a canonical UTF-8 text of the recorder's
    feature-contract identity (version, sha256) and every (name, c_j, s_j, index) in contract order. None for an EMPTY contract (d = 0).
    contract_hash is the (version or None, sha256) pair learn_council_resp.contract_identity returns (CouncilState.contract_hash)."""
    if not contract:
        return None
    lines = [CONTRACT_TEXT_HEAD]
    if contract_hash is None:
        lines.append("recorder=")
    else:
        lines.append("recorder=%s" % contract_hash[1])
        lines.append("recorder_version=%s" % ("" if contract_hash[0] is None else "%d" % contract_hash[0]))
    for (name, center, spread, index) in contract:
        lines.append("%s\t%d\t%d\t%d" % (name, center, spread, index))
    return hashlib.sha256(("\n".join(lines) + "\n").encode("utf-8")).hexdigest()[:16]


def contract_names(contract):
    return tuple(entry[0] for entry in contract)


# ---------------------------------------------------------------- state

class REntry:
    """DEV diagnostics of one (table, knob)."""

    def __init__(self):
        self.counters = {c: 0 for c in COUNTERS}
        self.u_last = 0
        self.maps = set()

    def add_map(self, phi):
        if phi in self.maps or len(self.maps) < DISTINCT_CAP:
            self.maps.add(phi)


class RState:
    """The R side-file state for one run contract: feature_contract (16 hex or None) and d (contract length)."""

    def __init__(self, feature_contract=None, d=0):
        if feature_contract is not None and not fla.FEATURE_CONTRACT_HEX.match(feature_contract):
            raise ValueError("feature_contract must be 16 lower-case hex digits")
        if isinstance(d, bool) or not isinstance(d, int) or d < 0:
            raise ValueError("d must be an int >= 0")
        if (feature_contract is None) != (d == 0):
            raise ValueError("a feature contract exists exactly when d > 0")
        self.feature_contract = feature_contract
        self.d = d
        self.entries = {}  # (knob, table) -> REntry

    @classmethod
    def for_council(cls, cstate):
        """The R state for step 4's CouncilState: its phi contract is the run's one contract (C6: one admitted signal set, one phi)."""
        names = contract_names(cstate.contract)
        if len(set(names)) != len(names):
            raise ValueError("the phi contract repeats a feature name")
        for name in names:
            if not fla._mapw_id_ok(name):
                raise ValueError("feature name %r is not a valid MapW@ id ([A-Za-z0-9_.-]+)" % (name,))
        return cls(feature_contract_id(cstate.contract, cstate.contract_hash), len(cstate.contract))

    def entry(self, knob, table_name):
        e = self.entries.get((knob, table_name))
        if e is None:
            e = self.entries[(knob, table_name)] = REntry()
        return e


# ---------------------------------------------------------------- evidence, phi, terms

is_evidence = lcr.is_evidence  # step 4's evidence rule: the one copy lives in learn_council_resp (Fable N1, 12-19)


def game_phi(seats, cstate):
    """The game's phi (the map is static, every seat recorded the same one): the phi of every seat whose feature_contract matches and whose
    map_features give a usable vector. None when no seat gives one, when two seats disagree, or when the contract is empty."""
    if not cstate.contract:
        return None
    found = None
    for s in seats:
        if not lcr.contract_matches(cstate.contract_hash, lcr.contract_identity(getattr(s, "feature_contract", None))):
            continue
        phi = lcr.phi_of(getattr(s, "map_features", None), cstate.contract)
        if phi is None:
            continue
        if found is None:
            found = phi
        elif phi != found:
            return None
    return found


def present_terms(axes, seat):
    """n = the present terms among G, F, E, S of the R1 resolve on this entry: 3, plus 1 when the seat's observed style is held (> 0)."""
    if axes is None:
        return 0
    style = seat.main_target_style
    return 4 if style is not None and axes.style.get(style, 0) > 0 else 3


def u_raw_at(w, names, phi):
    """RoundHalfAway(sum_j w_j x phi_j, 1000) in micro-log, before the clamp (a feature with phi_j = 0 is not read)."""
    return kit.round_half_away(sum(w.get(name, 0) * p for name, p in zip(names, phi) if p != 0), 1000)


def clamp_u(u_raw):
    return max(-U_MAX, min(U_MAX, u_raw))


def u_at(w, names, phi):
    return clamp_u(u_raw_at(w, names, phi))


def r_permille(u):
    """R = clamp(ExpPermille(u), 250, 4000)."""
    return max(R_MIN, min(R_MAX, kit.exp_permille(u)))


def a5_value(a4, r_pm, n):
    """A5 on the R1 reader (design 02 section 4.2, C2): clamp(RootRounded(FloorDiv(A4^(n+1) x R, 1000), n+1), 50, 20000); R == 1000 short-circuits."""
    if isinstance(n, bool) or not isinstance(n, int) or not 1 <= n <= 4:
        raise ValueError("n is the present-term count, 1..4 (as LearnCouncilR.A5R1)")
    a4 = fla.clamp_store(a4)
    if r_pm == 1000:
        return a4
    radicand = kit.floor_div(a4 ** (n + 1) * r_pm, 1000)
    return fla.clamp_store(fla._root_rounded(radicand, n + 1))


def _pre_axes(table, target, knob):
    existing = table.personalities.get(target, {}).get(knob)
    if existing is not None:
        return existing
    if target != ANY:
        return table.personalities.get(ANY, {}).get(knob)
    return None


# ---------------------------------------------------------------- the driver

def apply_game_r(rstate, cstate, table, game_id, knob, seats, seq=None, kappa_used=None, rate_pm=RATE_PM_PRIOR, eps=EPS_PRIOR, trace=None):
    """ONE game of ONE knob: A's real step and the slope sums (learn_council_resp.apply_game_council, called exactly once), then R's closed-loop
    step (design 02 section 5) on every table A stepped. Returns what fit_learn_all.apply_game returns.

    kappa_used: None = learn_council_resp.evaluate(cstate, knob)["kappa_used"] before the game (prequential); an int forces it (tests).
    trace (tests only): receives ("r", table, outcome, u, r_bar, step) per evaluated table."""
    if isinstance(rate_pm, bool) or not isinstance(rate_pm, int) or not 0 <= rate_pm <= RATE_PM_MAX:
        raise ValueError("learn.map.rate must be an int in 0..%d permille" % RATE_PM_MAX)
    if isinstance(eps, bool) or not isinstance(eps, int) or eps <= 0:
        raise ValueError("learn.map.eps must be a positive int")
    if rstate.d != len(cstate.contract) or rstate.feature_contract != feature_contract_id(cstate.contract, cstate.contract_hash):
        raise ValueError("the R state belongs to another feature contract than the council state")
    plan = _plan(rstate, cstate, table, game_id, knob, seats, kappa_used, rate_pm, eps, trace)
    changed = lcr.apply_game_council(cstate, table, game_id, knob, seats, seq=seq, trace=trace)
    if plan is not None:
        _commit(rstate, table, knob, plan)
    return changed


def _plan(rstate, cstate, table, game_id, knob, seats, kappa_used, rate_pm, eps, trace):
    """Everything R needs from the PRE-game table, or None for a hold (the hold counters are written here; no weight is touched)."""
    if game_id is None or knob is None or not seats:
        return None
    valid = [s for s in seats if lcr.admitted_signal(s) is not None]
    if not valid:
        return None
    targets = sorted({s.personality for s in valid if s.personality and s.personality != ANY}) + [ANY]
    if any(table.is_applied("%s|%s|%s" % (game_id, t, knob)) for t in targets):
        return None  # a replay: idempotent, nothing at all changes

    def hold(counter):
        for t in targets:
            rstate.entry(knob, t).counters[counter] += 1
        return None

    if not is_evidence(seats, valid):
        return hold("hold_no_evidence")
    fc = rstate.feature_contract
    phi = game_phi(seats, cstate) if fc is not None else None
    if phi is None:
        return hold("hold_no_phi")
    adopt = False
    if table.feature_contract != fc:
        if table.has_mapw():
            return hold("hold_contract")
        adopt = True
    if kappa_used is None:
        kappa_used = lcr.evaluate(cstate, knob)["kappa_used"]
    if isinstance(kappa_used, bool) or not isinstance(kappa_used, int) or not lcr.KAPPA_MIN <= kappa_used <= lcr.KAPPA_MAX:
        raise ValueError("kappa_used must be an int in %d..%d" % (lcr.KAPPA_MIN, lcr.KAPPA_MAX))

    names = contract_names(cstate.contract)
    sumphi2 = sum(p * p for p in phi)
    den = sumphi2 + eps
    promoted = table.champion == "A5"
    steps = []
    for target in targets:
        group = valid if target == ANY else [s for s in valid if s.personality == target]
        axes = _pre_axes(table, target, knob)
        w_pre = dict(axes.mapw) if axes is not None else {}
        u_raw = u_raw_at(w_pre, names, phi)
        u = clamp_u(u_raw)
        r_sum = 0
        for s in group:
            sp = lcr.sigma_pm(s)
            d_s = 0 if promoted else kit.round_half_away(u, present_terms(axes, s) + 1)
            r_s = sp - kit.round_half_away(kappa_used * d_s, MICRO)
            if (sp == SIGMA_FULL and r_s < 0) or (sp == -SIGMA_FULL and r_s > 0):
                r_s = 0  # saturated hinge: a bound cannot say which way to correct
            r_sum += max(-SIGMA_FULL, min(SIGMA_FULL, r_s))
        r_bar = kit.round_half_away(r_sum, len(group))
        step = rate_pm * r_bar  # micro-log
        w_new = dict(w_pre)
        w_clamps = 0
        if (u == U_MAX and step > 0) or (u == -U_MAX and step < 0):
            outcome = "antiwindup"
        elif step == 0:
            outcome = "zero_step"
        else:
            outcome = "step"
            for name, p in zip(names, phi):
                if p == 0:
                    continue  # a missing feature is neither read nor stepped
                inc = kit.round_half_away(step * p * 1000, den)
                if inc == 0:
                    continue
                value = w_new.get(name, 0) + inc
                if value > W_MAX or value < -W_MAX:
                    value = W_MAX if value > 0 else -W_MAX
                    w_clamps += 1
                w_new[name] = value
        if trace is not None:
            trace.append(("r", target, outcome, u, r_bar, step))
        steps.append((target, w_new, outcome, abs(u_raw) >= U_MAX, w_clamps, u_at(w_new, names, phi)))
    return {"phi": phi, "fc": fc, "adopt": adopt, "steps": steps}


def _commit(rstate, table, knob, plan):
    """After A's step: write R's weights and the diagnostics. A creates every target entry today; a target whose entry is missing anyway is
    a visible hold (hold_no_entry, Fable N1 on 11c6765b) instead of a KeyError that stops the fitter mid-run."""
    if plan["adopt"]:
        table.feature_contract = plan["fc"]
    for (target, w_new, outcome, at_clamp, w_clamps, u_post) in plan["steps"]:
        axes = table.personalities.get(target, {}).get(knob)
        if axes is None:
            rstate.entry(knob, target).counters["hold_no_entry"] += 1
            continue
        if axes.mapw != w_new:
            axes.mapw = w_new
        e = rstate.entry(knob, target)
        c = e.counters
        c["evidence_games"] += 1
        c[{"step": "steps", "zero_step": "zero_steps", "antiwindup": "antiwindup"}[outcome]] += 1
        if at_clamp:
            c["clamp_hits"] += 1
        c["w_clamp_hits"] += w_clamps
        e.u_last = u_post
        e.add_map(plan["phi"])


# ---------------------------------------------------------------- diagnostics (DEV)

def diagnostics(rstate, table=None):
    """One row per (table, knob): u at the last evidence map (micro-log), anti-windup count, clamp hits (u at the R clamp; w at 10^9), distinct
    evidence maps vs d, steps taken and holds. With the snapshot table given, contract_error = 1 when its FeatureContract differs from the run's
    while it holds MapW weights (R = 1000 for the reader there)."""
    error = 0
    if table is not None and table.feature_contract != rstate.feature_contract and table.has_mapw():
        error = 1
    rows = []
    for (knob, t_name) in sorted(rstate.entries):
        e = rstate.entries[(knob, t_name)]
        row = {"knob": knob, "table": t_name, "u_last": e.u_last, "d": rstate.d, "distinct_maps": len(e.maps),
               "distinct_capped": 1 if len(e.maps) >= DISTINCT_CAP else 0, "maps_above_d": 1 if len(e.maps) > rstate.d else 0,
               "contract_error": error}
        row.update(e.counters)
        rows.append(row)
    return rows


def diagnostics_jsonl(rstate, table=None):
    return "".join(json.dumps(row, sort_keys=True) + "\n" for row in diagnostics(rstate, table))


# ---------------------------------------------------------------- PR-6

def a5_refusal(table, rstate):
    """PR-6: None when the candidate is not Champion: A5, or when every (table, knob) carrying MapW has more than d distinct evidence maps in the
    R side file of the candidate's FeatureContract. Else the reason."""
    if table.champion != "A5":
        return None
    if table.feature_contract is None:
        return "Champion: A5 without a FeatureContract"
    if rstate is None:
        return "no R side file"
    if rstate.feature_contract != table.feature_contract:
        return "the R side file belongs to FeatureContract %s, the candidate to %s" % (rstate.feature_contract, table.feature_contract)
    for personality in sorted(table.personalities):
        for knob in sorted(table.personalities[personality]):
            if not table.personalities[personality][knob].mapw:
                continue
            e = rstate.entries.get((knob, personality))
            distinct = len(e.maps) if e is not None else 0
            if distinct <= rstate.d:
                return "(%s, %s) has %d distinct evidence maps <= d = %d" % (personality, knob, distinct, rstate.d)
    return None


# ---------------------------------------------------------------- the side file (learn_council_r_state.yaml)

def _tree(rstate):
    config = {"d": rstate.d, "distinct_cap": DISTINCT_CAP}
    if rstate.feature_contract is not None:
        config["feature_contract"] = rstate.feature_contract
    entries = {}
    for (knob, t_name), e in rstate.entries.items():
        maps = {"%03d" % i: list(phi) for i, phi in enumerate(sorted(e.maps))}
        entries.setdefault(knob, {})[t_name] = {"counters": dict(e.counters), "maps": maps, "u_last": e.u_last}
    return {R_STATE_ROOT: {"version": R_STATE_VERSION, "config": config, "entries": entries}}


def r_state_to_text(rstate):
    out = []
    lcr.dump_tree(_tree(rstate), 0, out)
    return "".join(out)


def _int(value, where, lo=None, hi=None):
    if isinstance(value, bool) or not isinstance(value, int) or (lo is not None and value < lo) or (hi is not None and value > hi):
        raise RStateError("%s: not an integer in range: %r" % (where, value))
    return value


def r_state_from_text(text):
    try:
        tree = lcr.parse_tree(text)
    except lcr.StateError as exc:
        raise RStateError(str(exc))
    if len(tree) != 1 or not isinstance(next(iter(tree.values())), dict):
        raise RStateError("the side file has not exactly one root mapping")
    if R_STATE_ROOT not in tree:
        raise RStateRefused("root %r is not %s: refused, neither wiped nor read" % (next(iter(tree)), R_STATE_ROOT))
    body = tree[R_STATE_ROOT]
    if body.get("version") != R_STATE_VERSION:
        raise RStateRefused("R side-file format version %r, this fitter reads version %d: refused, neither wiped nor read"
                            % (body.get("version"), R_STATE_VERSION))
    if set(body) - {"version", "config", "entries"}:
        raise RStateError("unknown R state entry")
    config = body.get("config")
    if not isinstance(config, dict) or set(config) - {"d", "distinct_cap", "feature_contract"}:
        raise RStateError("malformed config")
    d = _int(config.get("d"), "config.d", 0)
    if config.get("distinct_cap") != DISTINCT_CAP:
        raise RStateRefused("the state was written under another distinct-map cap: refused, the file is untouched")
    fc = config.get("feature_contract")
    if fc is not None and (not isinstance(fc, str) or not fla.FEATURE_CONTRACT_HEX.match(fc)):
        raise RStateError("config.feature_contract is not 16 lower-case hex digits")
    try:
        rstate = RState(fc, d)
    except ValueError as exc:
        raise RStateError(str(exc))
    entries = body.get("entries", {})
    if not isinstance(entries, dict):
        raise RStateError("malformed entries")
    for knob, tables in entries.items():
        if not isinstance(tables, dict):
            raise RStateError("malformed entries of %s" % knob)
        for t_name, eb in tables.items():
            where = "%s/%s" % (knob, t_name)
            if not isinstance(eb, dict) or set(eb) != {"counters", "maps", "u_last"}:
                raise RStateError("%s: malformed entry" % where)
            counters = eb["counters"]
            if not isinstance(counters, dict) or set(counters) != set(COUNTERS):
                raise RStateError("%s: the counters are not %s" % (where, ", ".join(COUNTERS)))
            e = rstate.entry(knob, t_name)
            for c in COUNTERS:
                e.counters[c] = _int(counters[c], where + "." + c, 0)
            e.u_last = _int(eb["u_last"], where + ".u_last", -U_MAX, U_MAX)
            maps = eb["maps"]
            if not isinstance(maps, dict) or len(maps) > DISTINCT_CAP:
                raise RStateError("%s: malformed maps" % where)
            for key, phi in maps.items():
                if not isinstance(phi, list) or len(phi) != d:
                    raise RStateError("%s: map %s does not have %d features" % (where, key, d))
                e.maps.add(tuple(_int(p, where + ".maps", -lcr.PHI_CLAMP, lcr.PHI_CLAMP) for p in phi))
            if len(e.maps) != len(maps):
                raise RStateError("%s: a map is listed twice" % where)
    return rstate


def save_r_state(path, rstate):
    """Atomic write of the side file (temp + replace), LF line ends."""
    text = r_state_to_text(rstate)
    tmp = "%s.tmp.%d" % (path, os.getpid())
    with open(tmp, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(tmp, path)


def load_r_state_file(path):
    """The side file as written (OSError when it does not exist, RStateError when it is not a valid one)."""
    with open(path, "r", encoding="utf-8", newline="") as handle:
        return r_state_from_text(handle.read())


def load_r_state(path, cstate):
    """The side file for this run's council state, or a new empty one when it does not exist yet. A file of another feature contract is refused
    (a new contract starts a new side file under a successor name, never a silent mix)."""
    if not os.path.exists(path):
        return RState.for_council(cstate)
    rstate = load_r_state_file(path)
    if rstate.feature_contract != feature_contract_id(cstate.contract, cstate.contract_hash) or rstate.d != len(cstate.contract):
        raise RStateRefused("%s belongs to FeatureContract %s, the run to %s: refused, the file is untouched"
                            % (path, rstate.feature_contract, feature_contract_id(cstate.contract, cstate.contract_hash)))
    return rstate
