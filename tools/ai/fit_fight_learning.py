#!/usr/bin/env python3
"""Fit frozen LEARN-FIGHT rows from anonymous P0 engagement records.

This deliberately has no player identity input.  Rows pool from
faction__vs__faction to faction, family and any; only cells with the published
minimum evidence are emitted.  Runtime consumes threshold rows behind BR_learn_fight.
Calibration/value rows are provenance for the existing tier-1 engagement-prior fit:
fit_engagement_priors.py remains the sole delivery×armour correction writer.

Retreat/engage threshold (Fable finding (a), Orchestrator-approved 12-12): the value is fitted from fight OUTCOMES, never from the bot's own predicted ratio.
Each non-defend engagement is labelled good (enemy_killed_value >= own_lost_value) or bad (own lost more AND at least NOISE_LOSS_PCT of the committed value; smaller
losses are noise and carry no label). The threshold is the 1-D cutoff on the start ratio (percent, 1..100) that classifies most labels (engage at or above, retreat
below). Censor rule: only ratios actually observed are candidates, because a fight below the old threshold was never taken, so the fit cannot walk below observed
support. Evidence floor: MIN_LABELS good and MIN_LABELS bad per scope, else the scope gets NO retreat row (the runtime falls through to the next present scope or the
tier value: no parent pull, no reference substituted). Terra review 01 / Orchestrator 12-12: no faction families, no shrinkage toward a parent, and the labels of every
balance fingerprint are pooled (a balance change never discards learned evidence; the calibration totals below still use one cohort).

Feature: the cutoff is on the start ratio the engagement row logs (seen.start.predicted_ratio_milli). That is the SAME quantity the runtime compares with the threshold
(SquadManagerBotModuleCA.PredictedRatio -> BotCombatPredictor.Predict, gate at RetreatRatioPct), computed only from the seen forces; a cutoff in any other unit would
not mean the same thing at runtime. The outcome labels, not the ratio, drive the fit.
Orchestrator ruling 12-12: keep it; "observed only" applies to the labels and the censoring (outcomes), and the predictor is fog-honest (seen forces only). Producer: OpenRA.Mods.Cameo/Traits/BotModules/EngagementLogBotModule.cs
(BuildEngagement: own_lost_value = lost units + lost buildings, enemy_killed_value, skirmish, close_reason, kind via EngagementRecord.KindOf).
"""
from __future__ import annotations

import argparse
import json
import pathlib
import re
from collections import defaultdict
from dataclasses import dataclass

CALIBRATION_MIN = 200
EFFECTIVE_VALUE_MIN = 250
THRESHOLD_MIN = 150
NEUTRAL = 1000
# Offline fitter statistics for the retreat threshold (not bot behaviour): the smallest loss share of the committed value that makes a lost fight a 'bad' label,
# and the number of good and of bad labels a scope needs before it has a local threshold.
NOISE_LOSS_PCT = 25
# EngagementRecord.KindOf values that are a choice to fight (defend is forced) and the close reasons of a fight that ended on its own (EngagementLogBotModule.Close).
ENGAGE_KINDS = ("field", "attack")
ENDED_REASONS = ("quiet", "side_gone")
MIN_LABELS = 5
REPO = pathlib.Path(__file__).resolve().parents[2]
FINGERPRINT = re.compile(r"[0-9a-fA-F]{8,64}\Z")


@dataclass
class Totals:
    n: int = 0
    predicted: int = 0
    actual: int = 0
    trade: int = 0
    own: int = 0
    wins: int = 0


def read_records(paths: list[pathlib.Path]):
    import capture_provenance
    for path in paths:
        if path.is_dir():
            yield from read_records(sorted(path.rglob("cameo-ai-engagements.jsonl")))
            continue
        # Learned-output ingest is provenance-gated: sentinel captures never
        # fit; unbound/malformed provenance hard-rejects before any output.
        if not path.is_file() or not capture_provenance.gate_ingest(path):
            continue
        try:
            with path.open(encoding="utf-8") as stream:
                for line in stream:
                    try:
                        row = json.loads(line)
                    except json.JSONDecodeError:
                        continue
                    if row.get("record") == "engagement":
                        yield row
        except OSError:
            continue


def scope_chain(own: str, enemy: str):
    # No faction families (binding learning rule): exact matchup, own faction, any.
    if own and enemy:
        yield f"{own}__vs__{enemy}"
    if own:
        yield own
    yield "any"


def canonical_factions() -> set[str]:
    result = set()
    for path in sorted((REPO / "mods" / "cameo").rglob("*.yaml")):
        try:
            result.update(re.findall(r"^\s*InternalName: ([a-z0-9_.-]+)\s*$", path.read_text(encoding="utf-8-sig"), re.M))
        except OSError:
            continue
    return result


def integer(value):
    return value if type(value) is int else None


def outcome_label(row: dict, own_value: int, killed: int, lost: int) -> int:
    """+1 = the fight was good (killed at least what was lost), -1 = bad (lost more and a material share of the committed value), 0 = no label.

    Unlabelled: a defend fight (forced, says nothing about the engage choice), an unknown kind, a fight the producer itself calls a skirmish (too little value traded or
    too few deaths: a stalemate or a poke), and a fight that was cut off rather than ended (close_reason match_end or anything but quiet / side_gone)."""
    if row.get("kind") not in ENGAGE_KINDS or row.get("close_reason") not in ENDED_REASONS or row.get("skirmish") is not False:
        return 0
    killed, lost = max(0, killed), max(0, lost)
    if killed >= lost:
        return 1
    if lost * 100 >= own_value * NOISE_LOSS_PCT:
        return -1
    return 0


def stump_cutoff(labelled: list[tuple[int, int]]):
    """The cutoff percent (an observed ratio) that classifies most labels: engage at or above it (good), retreat below it (bad).

    None when either label has fewer than MIN_LABELS. Ties go to the cutoff nearest the reference, then the lower one."""
    good = sum(1 for _, label in labelled if label > 0)
    bad = len(labelled) - good
    if good < MIN_LABELS or bad < MIN_LABELS:
        return None
    best = None
    for cutoff in sorted({pct for pct, _ in labelled}):
        score = sum(1 for pct, label in labelled if (pct >= cutoff) == (label > 0))
        key = (-score, abs(cutoff - REFERENCE_RETREAT_PCT), cutoff)
        if best is None or key < best[0]:
            best = (key, cutoff)
    return best[1]


def facts(row: dict, allowed_factions: set[str]):
    seen = row.get("seen") or {}
    start = seen.get("start") or {}
    outcome = row.get("outcome") or {}
    own, enemy = row.get("faction") or "", row.get("enemy_faction") or ""
    balance = row.get("balance") or {}
    record_id = row.get("record_id")
    if row.get("schema") != "engagement/2" or not isinstance(record_id, str) or not record_id:
        return None
    fingerprint = balance.get("fingerprint")
    if not isinstance(fingerprint, str) or FINGERPRINT.fullmatch(fingerprint) is None:
        return None
    # The fitter accepts only faction vocabulary from the reviewed rules. An
    # undisclosed Random enemy is deliberately pooled above exact matchup scope.
    if own not in allowed_factions:
        return None
    if not row.get("enemy_faction_public") or enemy not in allowed_factions:
        enemy = ""
    own_units, own_defences = integer(start.get("own_committed_value")), integer(start.get("own_defence_value"))
    enemy_value, predicted, ratio = integer(start.get("enemy_unit_value")), integer(start.get("predicted_enemy_surviving_permille")), integer(start.get("predicted_ratio_milli"))
    killed, lost = integer(outcome.get("enemy_killed_value")), integer(outcome.get("own_lost_value"))
    if None in (own_units, own_defences, enemy_value, predicted, ratio, killed, lost):
        return None
    own_value = own_units + own_defences
    if own_value <= 0 or enemy_value <= 0 or not 0 <= predicted <= 1000 or not 0 <= ratio <= 2000:
        return None
    expected = max(1, enemy_value * (1000 - predicted) // 1000)
    actual = min(enemy_value, max(0, killed))
    return record_id, fingerprint.lower(), own, enemy, expected, actual, actual - min(own_value, max(0, lost)), own_value, ratio, outcome_label(row, own_value, killed, lost)


# TIER-01 D1: the runtime default tier retreat value (SquadManagerBotModuleCA DefaultRetreatRatioPct, BotLimits default).
REFERENCE_RETREAT_PCT = 50


def fit(records):
    totals = defaultdict(Totals)
    labelled = defaultdict(list)
    allowed_factions = canonical_factions()
    unique, seen_ids = [], set()
    for row in records:
        item = facts(row, allowed_factions)
        if item is None or item[0] in seen_ids:
            continue
        seen_ids.add(item[0])
        unique.append(item)

    # Balance versions are never silently pooled. Select the largest compatible
    # cohort deterministically; offline release tooling may review it as one fit.
    if not unique:
        return {}
    fingerprint = sorted({item[1] for item in unique}, key=lambda f: (-sum(x[1] == f for x in unique), f))[0]
    for _, row_fingerprint, own, enemy, expected, actual, trade, own_value, ratio, label in unique:
        # The outcome labels of every balance fingerprint count (a rebalance never discards learned evidence).
        if label:
            for scope in scope_chain(own, enemy):
                labelled[scope].append((max(1, min(100, ratio // 10)), label))

        if row_fingerprint != fingerprint:
            continue
        for scope in scope_chain(own, enemy):
            total = totals[scope]
            total.n += 1
            total.predicted += expected
            total.actual += actual
            total.trade += trade
            total.own += own_value
            if trade >= 0:
                total.wins += 1

    eligible = {scope for scope, total in totals.items() if total.n >= THRESHOLD_MIN}

    rows = {}
    for scope, total in sorted(totals.items()):
        if scope not in eligible:
            continue
        calibration = (max(500, min(2000, total.actual * NEUTRAL // max(1, total.predicted)))
                       if total.n >= CALIBRATION_MIN else None)
        # Trade per committed own value, neutral at 1000. Unlike the former
        # win-count formula this has one milli scaling operation and remains useful
        # throughout its range instead of saturating after a single good trade.
        effective = (max(500, min(2000, NEUTRAL + total.trade * NEUTRAL // max(1, total.own)))
                     if total.n >= EFFECTIVE_VALUE_MIN else None)
        # TIER-01 D1: the runtime reads the learned retreat as a multiplier of the tier value (percent, 100 = 1.00, 0..200).
        # The fitted absolute percent is expressed against REFERENCE_RETREAT_PCT, the runtime default tier value.
        # A scope without enough outcome labels gets no retreat/engage row (None): the runtime falls through.
        local = stump_cutoff(labelled[scope])
        retreat = engage = None
        if local is not None:
            retreat = max(0, min(200, local * 100 // REFERENCE_RETREAT_PCT))
            # Preserve hysteresis: the former 150 + (absolute - 50) in multiplier form; a multiplier of 100 gives the default 150.
            engage = max(100, min(300, 100 + retreat * REFERENCE_RETREAT_PCT // 100))
        rows[scope] = (total.n, calibration, effective, retreat, engage)
    return rows


def render(rows):
    out = [
        "# GENERATED by tools/ai/fit_fight_learning.py --write; do not edit by hand.",
        "# Anonymous scopes only; runtime uses reviewed integer rows and falls back when a row is absent.",
        "BotFightLearning:",
        "\tSchema: 1",
        f"\tCalibrationMinimumSamples: {CALIBRATION_MIN}",
        f"\tThresholdMinimumSamples: {THRESHOLD_MIN}",
    ]
    for scope, (n, calibration, effective, retreat, engage) in rows.items():
        out.append(f"\tEvidence@{scope}: {n}")
        if calibration is not None:
            out.append(f"\tCalibrationMilli@{scope}: {calibration}")
            out.append(f"\tEffectiveValueMilli@{scope}: {effective}")
        if retreat is not None:
            out += [f"\tRetreatMultPct@{scope}: {retreat}", f"\tEngageMarginPct@{scope}: {engage}"]
    return "\n".join(out) + "\n"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("paths", nargs="+", type=pathlib.Path)
    parser.add_argument("--write", type=pathlib.Path)
    args = parser.parse_args()
    rows = fit(read_records(args.paths))
    text = render(rows)
    if args.write:
        args.write.parent.mkdir(parents=True, exist_ok=True)
        args.write.write_text(text, encoding="utf-8")
    else:
        print(text, end="")


if __name__ == "__main__":
    main()
