#!/usr/bin/env python3
"""LEARN_COUNCIL step 2: the integer kit of the learning council (design 02 section 10, Fable C3 and C4).

This is the python mirror of OpenRA.Mods.Cameo/Traits/BotModules/LearnAll/LearnCouncilKit.cs. Both sides replay
tools/tests/learn_council_golden_01.json, so the DEV fitter and the C# readers cannot drift apart.

- floor_div(num, den): the mathematical floor of num / den for den > 0.
- round_half_away(num, den): num / den rounded half away from zero, = sign(num) x floor_div(2|num| + den, 2 den).
- exp_permille(x): e^(x / 10^6) in permille from a micro-log input, in exact integer arithmetic (Q32 range reduction,
  13-term Taylor series, one final rounding).
- load_ln_micro(path) / ln_micro(v): LnMicro(v) = round(10^6 x ln(v / 1000)) for v = 50..20000, read from the pinned table
  tools/tests/ln_micro_table_01.json (generated once at 60 digits by gen_learn_council_tables.py). The fitter only; the C#
  side never takes a logarithm.

Rule C4: no `//` and no `round` on signed values in council code. floor_div is the one place `//` implements the floor.
No float is used anywhere in this module.
"""
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_LN_MICRO_TABLE = os.path.normpath(os.path.join(HERE, "..", "tests", "ln_micro_table_01.json"))

LN2_Q32 = 2977044472  # round(ln 2 x 2^32)
Q = 32
ONE_Q32 = 1 << Q
MICRO = 10 ** 6
EXP_MIN_MICRO = -3000000
EXP_MAX_MICRO = 3000000
EXP_TERMS = 13  # term_0 = 2^32 (the 1) through term_12

LN_MICRO_MIN_V = 50
LN_MICRO_MAX_V = 20000
LN_MICRO_COUNT = LN_MICRO_MAX_V - LN_MICRO_MIN_V + 1  # 19951


def _require_int(name, value):
    if isinstance(value, bool) or not isinstance(value, int):
        raise TypeError("%s must be an int, got %r" % (name, type(value).__name__))


def floor_div(num, den):
    """The mathematical floor of num / den, for den > 0."""
    _require_int("num", num)
    _require_int("den", den)
    if den <= 0:
        raise ValueError("floor_div needs a positive divisor, got %d" % den)
    # The one place `//` is the implementation: python's integer `//` is already the floor.
    return num // den


def _sign(n):
    return (n > 0) - (n < 0)


def round_half_away(num, den):
    """num / den rounded to the nearest integer, an exact half away from zero, for den > 0 (rule C4)."""
    _require_int("num", num)
    _require_int("den", den)
    if den <= 0:
        raise ValueError("round_half_away needs a positive divisor, got %d" % den)
    return _sign(num) * floor_div(2 * abs(num) + den, 2 * den)


def exp_permille(x):
    """e^(x / 10^6) x 1000, rounded, for a micro-log x clamped to [-3,000,000, +3,000,000]. exp_permille(0) == 1000 exactly."""
    _require_int("x", x)
    x = min(max(x, EXP_MIN_MICRO), EXP_MAX_MICRO)

    # Range reduction in Q32: y = x / 10^6 in Q32, y = k ln 2 + r with r in [0, ln 2).
    y = floor_div(x * ONE_Q32, MICRO)
    k = floor_div(y, LN2_Q32)
    r = y - k * LN2_Q32
    assert 0 <= r < LN2_Q32 and -5 <= k <= 4

    # e^r by the Taylor series in Q32: 13 terms, term_0 = 2^32, term_i = floor(term_(i-1) x r / (i x 2^32)), all non-negative.
    term = ONE_Q32
    total = term
    for i in range(1, EXP_TERMS):
        term = floor_div(term * r, i * ONE_Q32)
        total += term

    # permille = round(1000 x total / 2^s) with s = 32 - k in [28, 37]; every value is positive, so half rounds up.
    s = Q - k
    return (1000 * total + (1 << (s - 1))) >> s


def load_ln_micro(path=DEFAULT_LN_MICRO_TABLE):
    """Read and validate the pinned LnMicro table. Returns {v: micro-log} for v = 50..20000 (19951 entries)."""
    with open(path, encoding="utf-8") as fh:
        doc = json.load(fh)
    if not isinstance(doc, dict) or not isinstance(doc.get("generator"), str) or not isinstance(doc.get("precision"), int):
        raise ValueError("%s: missing generator/precision header" % path)
    raw = doc.get("values")
    if not isinstance(raw, dict) or len(raw) != LN_MICRO_COUNT:
        raise ValueError("%s: expected %d values" % (path, LN_MICRO_COUNT))
    table = {}
    for key, value in raw.items():
        v = int(key)
        if str(v) != key or not LN_MICRO_MIN_V <= v <= LN_MICRO_MAX_V:
            raise ValueError("%s: bad key %r" % (path, key))
        if isinstance(value, bool) or not isinstance(value, int):
            raise ValueError("%s: value of %s is not an int" % (path, key))
        table[v] = value
    if len(table) != LN_MICRO_COUNT:
        raise ValueError("%s: duplicate keys" % path)
    if table[1000] != 0:
        raise ValueError("%s: LnMicro(1000) must be 0" % path)
    for v in range(LN_MICRO_MIN_V + 1, LN_MICRO_MAX_V + 1):
        if table[v] <= table[v - 1]:
            raise ValueError("%s: not strictly increasing at v=%d" % (path, v))
    return table


_DEFAULT_TABLE = None


def ln_micro(v, table=None):
    """LnMicro(v) = round(10^6 x ln(v / 1000)), half away from zero, for an int v in [50, 20000]. Reads the pinned table."""
    global _DEFAULT_TABLE
    _require_int("v", v)
    if not LN_MICRO_MIN_V <= v <= LN_MICRO_MAX_V:
        raise ValueError("ln_micro: v=%d outside [%d, %d]" % (v, LN_MICRO_MIN_V, LN_MICRO_MAX_V))
    if table is None:
        if _DEFAULT_TABLE is None:
            _DEFAULT_TABLE = load_ln_micro()
        table = _DEFAULT_TABLE
    return table[v]
