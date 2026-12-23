#!/usr/bin/env python3
"""LEARN_COUNCIL step 2: write the two pinned data files of the integer kit (run once; the outputs are pinned, new versions get new names).

- tools/tests/ln_micro_table_01.json: LnMicro(v) = round(10^6 x ln(v / 1000)), half away from zero, for v = 50..20000, computed with
  python `decimal` at 60 significant digits (never with a float).
- tools/tests/learn_council_golden_01.json: ExpPermille at the 6001 points x = -3,000,000..+3,000,000 step 1000 (from the python integer
  kit, learn_council_kit.py), plus hand-written FloorDiv and RoundHalfAway cases. Both test suites (python and C#) replay it.

The output is deterministic: sorted keys, fixed separators, LF line ends and a trailing newline.
Usage: python tools/ai/gen_learn_council_tables.py [--out-dir DIR]
"""
import argparse
import decimal
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import learn_council_kit as kit  # noqa: E402

GENERATOR = "tools/ai/gen_learn_council_tables.py"
LN_PRECISION = 60
EXP_STEP = 1000

# (num, den, expected floor): written by hand, checked against the kit before anything is written.
FLOOR_DIV_CASES = [
    (0, 1, 0), (0, 7, 0), (1, 1, 1), (-1, 1, -1),
    (7, 2, 3), (-7, 2, -4), (5, 2, 2), (-5, 2, -3),
    (6, 3, 2), (-6, 3, -2), (1, 1000, 0), (-1, 1000, -1),
    (999, 1000, 0), (-999, 1000, -1), (1000, 1000, 1), (-1000, 1000, -1), (-1001, 1000, -2),
    (-4294967296, 1000000, -4295),            # x = -1 micro-log in Q32 (ExpPermille's first step)
    (-12884901888, 1000000, -12885),          # x = -3 x 2^32 (still exact multiples stay exact below)
    (-12884901888000000, 1000000, -12884901888),
    (12884901888000000, 1000000, 12884901888),
    (-12884901888, 2977044472, -5),           # k at the bottom of the range
    (12884901888, 2977044472, 4),             # k at the top of the range
    (9223372036854775807, 1, 9223372036854775807),
    (-9223372036854775808, 1, -9223372036854775808),
    (9223372036854775807, 2, 4611686018427387903),
    (-9223372036854775808, 3, -3074457345618258603),
]

# (num, den, expected round half away from zero).
ROUND_HALF_AWAY_CASES = [
    (0, 1, 0), (0, 2, 0), (0, 1000, 0),
    (5, 2, 3), (-5, 2, -3), (3, 2, 2), (-3, 2, -2), (1, 2, 1), (-1, 2, -1), (7, 2, 4), (-7, 2, -4),
    (1, 3, 0), (-1, 3, 0), (2, 3, 1), (-2, 3, -1), (4, 3, 1), (-4, 3, -1), (5, 3, 2), (-5, 3, -2), (6, 3, 2), (-6, 3, -2),
    (1499, 1000, 1), (-1499, 1000, -1), (1500, 1000, 2), (-1500, 1000, -2),
    (2500, 1000, 3), (-2500, 1000, -3),       # not banker's rounding: python round(2.5) == 2 would be wrong here
    (499999, 1000000, 0), (-499999, 1000000, 0), (500000, 1000000, 1), (-500000, 1000000, -1),
    (10, 1, 10), (-10, 1, -10),
    (4611686018427387903, 1, 4611686018427387903), (-4611686018427387903, 1, -4611686018427387903),
    (4611686018427386500, 1000, 4611686018427387), (-4611686018427386500, 1000, -4611686018427387),
    (4611686018427386499, 1000, 4611686018427386), (-4611686018427386499, 1000, -4611686018427386),
]

# Beyond the long domain (the C# BigInteger overloads), as decimal strings.
FLOOR_DIV_BIG_CASES = [
    ("-1180591620717411303425", "1000000", "-1180591620717412"),
    ("1180591620717411303424", "3", "393530540239137101141"),
    ("-1180591620717411303424", "3", "-393530540239137101142"),
    ("-1180591620717411303424", "1024", "-1152921504606846976"),
]

ROUND_HALF_AWAY_BIG_CASES = [
    ("2361183241434822606848", "4096", "576460752303423488"),
    ("1180591620717411303936", "1024", "1152921504606846977"),
    ("-1180591620717411303936", "1024", "-1152921504606846977"),
    ("1180591620717411303935", "1024", "1152921504606846976"),
    ("-1180591620717411303935", "1024", "-1152921504606846976"),
]


def ln_micro_exact(v, precision=LN_PRECISION):
    """round(10^6 x ln(v / 1000)), half away from zero, in decimal at `precision` significant digits."""
    with decimal.localcontext() as ctx:
        ctx.prec = precision
        value = (decimal.Decimal(v) / decimal.Decimal(1000)).ln() * decimal.Decimal(10 ** 6)
        return int(value.quantize(decimal.Decimal(1), rounding=decimal.ROUND_HALF_UP))


def ln_micro_doc():
    values = {str(v): ln_micro_exact(v) for v in range(kit.LN_MICRO_MIN_V, kit.LN_MICRO_MAX_V + 1)}
    return {
        "definition": "round(10^6 x ln(v / 1000)), v = 50..20000",
        "generator": GENERATOR,
        "precision": LN_PRECISION,
        "rounding": "half_away_from_zero",
        "values": values,
    }


def golden_doc():
    for num, den, expect in FLOOR_DIV_CASES:
        assert kit.floor_div(num, den) == expect, (num, den, expect)
    for num, den, expect in ROUND_HALF_AWAY_CASES:
        assert kit.round_half_away(num, den) == expect, (num, den, expect)
        assert kit.round_half_away(num, den) == kit._sign(num) * kit.floor_div(2 * abs(num) + den, 2 * den)
    for num, den, expect in FLOOR_DIV_BIG_CASES:
        assert kit.floor_div(int(num), int(den)) == int(expect), (num, den, expect)
    for num, den, expect in ROUND_HALF_AWAY_BIG_CASES:
        assert kit.round_half_away(int(num), int(den)) == int(expect), (num, den, expect)

    points = {}
    previous = None
    for x in range(kit.EXP_MIN_MICRO, kit.EXP_MAX_MICRO + 1, EXP_STEP):
        y = kit.exp_permille(x)
        assert previous is None or y >= previous, ("not monotone", x)
        points[str(x)] = y
        previous = y
    assert len(points) == 6001 and points["0"] == 1000

    return {
        "exp_permille": points,
        "exp_range": {"count": len(points), "max": kit.EXP_MAX_MICRO, "min": kit.EXP_MIN_MICRO, "step": EXP_STEP},
        "exp_terms": kit.EXP_TERMS,
        "floor_div": [{"den": d, "expect": e, "num": n} for n, d, e in FLOOR_DIV_CASES],
        "floor_div_big": [{"den": d, "expect": e, "num": n} for n, d, e in FLOOR_DIV_BIG_CASES],
        "format": "learn_council_golden_01",
        "generator": GENERATOR,
        "ln2_q32": kit.LN2_Q32,
        "round_half_away": [{"den": d, "expect": e, "num": n} for n, d, e in ROUND_HALF_AWAY_CASES],
        "round_half_away_big": [{"den": d, "expect": e, "num": n} for n, d, e in ROUND_HALF_AWAY_BIG_CASES],
    }


def dump(doc):
    return json.dumps(doc, sort_keys=True, indent=1, separators=(",", ": "), ensure_ascii=True) + "\n"


def write(path, text):
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out-dir", default=os.path.normpath(os.path.join(HERE, "..", "tests")))
    args = parser.parse_args(argv)
    write(os.path.join(args.out_dir, "ln_micro_table_01.json"), dump(ln_micro_doc()))
    write(os.path.join(args.out_dir, "learn_council_golden_01.json"), dump(golden_doc()))
    kit.load_ln_micro(os.path.join(args.out_dir, "ln_micro_table_01.json"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
