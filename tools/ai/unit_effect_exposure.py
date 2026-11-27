#!/usr/bin/env python3
"""UNIT-EFFECT-PORT: one DEV game's unit-effect evidence as LEARN-ALL-02 exposure records (knobs unit_effect.<type>), the input of tools/ai/fit_learn_all.py.

    python -I -B tools/ai/unit_effect_exposure.py --unit-roll <game>/Logs/unit_roll.csv --game-id G --seq N --out <game>/unit_effect_exposure.jsonl
    python -I -B tools/ai/fit_learn_all.py --exposures <game>/unit_effect_exposure.jsonl

Replaces tools/ai/fit_unit_effect_centres.py (Opus R2): the centres are LearnAll knobs, stepped by the one LearnAll learner (one bounded log step per axis per
game, all seats of the game combined, per own personality plus the global table; nothing ever resets). DEV only: the release never runs this.

Input: the LAST `ub_unit_effect_total` row of every seat in unit_roll.csv (UnitBuilderBotModuleCA.UnitEffectLog, every 1500 ticks; the match totals are
undecayed, milli-credits): `tick,seat,ub_unit_effect_total,,,own=<f>;personality=<p>;enemies=<f>|<f>...;main=<f>;totals=<type>:<TotalD>:<TotalX>:<TotalN>|...`
(TotalN = exposures: one own instance in one 250-tick combat window).
Factions are the public (lobby-visible) ones; "" (a Random pick) is no faction. One enemies entry per enemy PLAYER (the team aggregate counts per player).

Signal per (seat, type) (LA02 P2 arming plan, Knob 2; deviation 3 ruled by Opus 11-27: a flat K = 4000 credits):
  y = (TotalD / TotalX of the type) / (sum TotalD / sum TotalX over the seat's scored types), clipped to 0.5..2.0;
  signal = log2(y) in [-1, 1] (a type twice as effective as the seat's average steps up by the full bounded step, half as effective steps down by it);
  evidence only if TotalX >= K = 4000 credits AND TotalN >= 3 distinct exposures (Opus ruling: one expensive unit in one fight never steps its type);
  else signal null (the estimate is kept, never a zero step). A row without TotalN carries no evidence.
main_target = the seat's main target in its last row (the decision's main target at the end of the match); main_target_style = null (no observed-style
classifier yet: S_obs takes no step and the decision value is the three-axis result, LA02 FIX 66B4FF2E record format).
"""
import argparse
import json
import math
import re
import sys

K_MILLI = 4000 * 1000
N_MIN = 3
Y_MIN, Y_MAX = 0.5, 2.0
KNOB = "unit_effect."
GAME_ID = re.compile(r"^[A-Za-z0-9_.\-]+\Z")


def parse_row(line):
    """(tick, seat, fields) of one ub_unit_effect_total row, or None."""
    parts = line.rstrip("\r\n").split(",", 5)
    if len(parts) < 6 or parts[2] != "ub_unit_effect_total":
        return None
    try:
        tick, seat = int(parts[0]), int(parts[1])
    except ValueError:
        return None
    fields = {}
    for item in parts[5].split(";"):
        key, sep, value = item.partition("=")
        if sep:
            fields[key] = value
    return tick, seat, fields


def totals_of(text):
    """type -> (TotalD, TotalX, TotalN) in milli-credits and exposures (TotalN None when the row has no 4th field); malformed entries are dropped."""
    out = {}
    for entry in (text or "").split("|"):
        bits = entry.split(":")
        if len(bits) < 3 or not bits[0]:
            continue
        try:
            out[bits[0]] = (int(bits[1]), int(bits[2]), int(bits[3]) if len(bits) > 3 else None)
        except ValueError:
            continue
    return out


def signals(totals):
    """type -> signal (log2 of the clipped relative effectiveness) or None (below the evidence floor)."""
    sum_d = sum(v[0] for v in totals.values())
    sum_x = sum(v[1] for v in totals.values())
    out = {}
    for t in sorted(totals):
        d, x, n = totals[t]
        if x < K_MILLI or n is None or n < N_MIN or sum_d <= 0 or sum_x <= 0:
            out[t] = None
            continue
        y = (d / x) / (sum_d / sum_x)
        out[t] = math.log2(min(Y_MAX, max(Y_MIN, y))) if y > 0 else -1.0
    return out


def records(lines, game_id, seq):
    last = {}
    for line in lines:
        row = parse_row(line)
        if row is not None and (row[1] not in last or row[0] >= last[row[1]][0]):
            last[row[1]] = row
    out = []
    for seat in sorted(last):
        _tick, _seat, f = last[seat]
        enemies = [{"faction": e or None, "weight": 1} for e in f.get("enemies", "").split("|")] if f.get("enemies", "") != "" else []
        knobs = [{"knob": KNOB + t, "signal": s} for t, s in signals(totals_of(f.get("totals"))).items()]
        if not knobs:
            continue
        out.append({"game_id": game_id, "seq": seq, "seat": "seat_%d" % seat, "personality": f.get("personality") or "any", "own_faction": f.get("own") or None,
                    "main_target": f.get("main") or None, "main_target_style": None, "enemies": enemies, "knobs": knobs})
    return out


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--unit-roll", required=True, help="the game's Logs/unit_roll.csv (DEV build)")
    ap.add_argument("--game-id", required=True)
    ap.add_argument("--seq", type=int, required=True, help="the game's order number (fit_learn_all.py refuses a seq not above the snapshot's LastSeq)")
    ap.add_argument("--out", required=True)
    a = ap.parse_args(argv)
    if not GAME_ID.match(a.game_id) or a.seq < 0:
        print("refused: game id must be [A-Za-z0-9_.-]+ and seq >= 0", file=sys.stderr)
        return 5
    with open(a.unit_roll, encoding="utf-8", errors="replace") as h:
        recs = records(h, a.game_id, a.seq)
    with open(a.out, "w", encoding="utf-8", newline="\n") as h:
        for r in recs:
            h.write(json.dumps(r, sort_keys=True) + "\n")
    print("%d seat records, %d knob signals (%d with evidence) -> %s" % (len(recs), sum(len(r["knobs"]) for r in recs),
                                                                         sum(1 for r in recs for k in r["knobs"] if k["signal"] is not None), a.out))
    return 0


if __name__ == "__main__":
    sys.exit(main())
