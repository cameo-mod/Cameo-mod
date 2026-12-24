"""LEARN_COUNCIL step 2: the python integer kit (learn_council_kit.py) replays the golden file the C# kit replays, and the LnMicro table is pinned."""
import decimal
import json
import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import learn_council_kit as kit  # noqa: E402

GOLDEN = json.load(open(os.path.join(HERE, "learn_council_golden_01.json"), encoding="utf-8"))
LN_TABLE_PATH = os.path.join(HERE, "ln_micro_table_01.json")


def exp_points():
    return range(kit.EXP_MIN_MICRO, kit.EXP_MAX_MICRO + 1, 1000)


def ln_micro_at_60_digits(v):
    with decimal.localcontext() as ctx:
        ctx.prec = 60
        value = (decimal.Decimal(v) / decimal.Decimal(1000)).ln() * decimal.Decimal(10 ** 6)
        return int(value.quantize(decimal.Decimal(1), rounding=decimal.ROUND_HALF_UP))


def exp_permille_at_60_digits(x):
    with decimal.localcontext() as ctx:
        ctx.prec = 60
        value = (decimal.Decimal(x) / decimal.Decimal(10 ** 6)).exp() * decimal.Decimal(1000)
        return int(value.quantize(decimal.Decimal(1), rounding=decimal.ROUND_HALF_UP))


class ExpPermille(unittest.TestCase):
    def test_zero_is_exactly_one_thousand(self):
        self.assertEqual(kit.exp_permille(0), 1000)

    def test_monotone_at_every_1000_micro_step(self):
        previous = None
        for x in exp_points():
            value = kit.exp_permille(x)
            if previous is not None:
                self.assertGreaterEqual(value, previous, x)
            previous = value

    def test_monotone_at_every_integer_in_windows(self):
        # Fable N2 (R_LEARN_COUNCIL_KIT_3F1E9E0F_FABLE_01): every integer around 0, both ends, and every k boundary (x = j x ln 2 x 10^6, j != 0).
        windows = [range(kit.EXP_MIN_MICRO, kit.EXP_MIN_MICRO + 5001), range(-5000, 5001), range(kit.EXP_MAX_MICRO - 5000, kit.EXP_MAX_MICRO + 1)]
        windows += [range(j * 693147 - 3000, j * 693147 + 3001) for j in range(-4, 5) if j != 0]
        for window in windows:
            previous = None
            for x in window:
                value = kit.exp_permille(x)
                if previous is not None:
                    self.assertGreaterEqual(value, previous, x)
                previous = value

    def test_an_independent_decimal_exp_sample(self):
        # Fable N1: not from the mirror. Decimal exp at 60 digits, half up (the values are positive), on and off the 1000-micro grid.
        sample = sorted(set(range(kit.EXP_MIN_MICRO, kit.EXP_MAX_MICRO + 1, 37000)) | set(range(kit.EXP_MIN_MICRO + 517, kit.EXP_MAX_MICRO, 7919)) | {0, kit.EXP_MIN_MICRO, kit.EXP_MAX_MICRO})
        for x in sample:
            self.assertEqual(kit.exp_permille(x), exp_permille_at_60_digits(x), x)

    def test_the_input_is_clamped_to_the_range(self):
        self.assertEqual(kit.exp_permille(kit.EXP_MIN_MICRO), 50)
        self.assertEqual(kit.exp_permille(kit.EXP_MAX_MICRO), 20086)
        self.assertEqual(kit.exp_permille(-10 ** 30), 50)
        self.assertEqual(kit.exp_permille(10 ** 30), 20086)

    def test_constants_match_the_golden_file(self):
        self.assertEqual(kit.LN2_Q32, GOLDEN["ln2_q32"])
        self.assertEqual(kit.EXP_TERMS, GOLDEN["exp_terms"])
        self.assertEqual(GOLDEN["exp_range"], {"count": 6001, "max": kit.EXP_MAX_MICRO, "min": kit.EXP_MIN_MICRO, "step": 1000})

    def test_all_6001_golden_points(self):
        points = GOLDEN["exp_permille"]
        self.assertEqual(len(points), 6001)
        self.assertEqual(sorted(int(k) for k in points), list(exp_points()))
        for x in exp_points():
            self.assertEqual(kit.exp_permille(x), points[str(x)], x)

    def test_no_float_input(self):
        with self.assertRaises(TypeError):
            kit.exp_permille(0.0)
        with self.assertRaises(TypeError):
            kit.exp_permille(True)


class Rounding(unittest.TestCase):
    def test_floor_div_golden_cases(self):
        for c in GOLDEN["floor_div"]:
            self.assertEqual(kit.floor_div(c["num"], c["den"]), c["expect"], c)
        for c in GOLDEN["floor_div_big"]:
            self.assertEqual(kit.floor_div(int(c["num"]), int(c["den"])), int(c["expect"]), c)

    def test_round_half_away_golden_cases(self):
        for c in GOLDEN["round_half_away"]:
            self.assertEqual(kit.round_half_away(c["num"], c["den"]), c["expect"], c)
        for c in GOLDEN["round_half_away_big"]:
            self.assertEqual(kit.round_half_away(int(c["num"]), int(c["den"])), int(c["expect"]), c)

    def test_exact_halves_round_away_from_zero(self):
        self.assertEqual(kit.round_half_away(5, 2), 3)
        self.assertEqual(kit.round_half_away(-5, 2), -3)
        self.assertEqual(kit.round_half_away(0, 2), 0)

    def test_round_half_away_is_its_floor_div_definition_on_a_signed_grid(self):
        for num in range(-25, 26):
            for den in range(1, 9):
                sign = (num > 0) - (num < 0)
                self.assertEqual(kit.round_half_away(num, den), sign * kit.floor_div(2 * abs(num) + den, 2 * den), (num, den))
                self.assertEqual(kit.round_half_away(-num, den), -kit.round_half_away(num, den), (num, den))

    def test_floor_div_is_the_floor_on_a_signed_grid(self):
        for num in range(-25, 26):
            for den in range(1, 9):
                q = kit.floor_div(num, den)
                self.assertTrue(q * den <= num < (q + 1) * den, (num, den, q))

    def test_a_non_positive_divisor_is_refused(self):
        for f in (kit.floor_div, kit.round_half_away):
            with self.assertRaises(ValueError):
                f(1, 0)
            with self.assertRaises(ValueError):
                f(1, -2)


class LnMicroTable(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.table = kit.load_ln_micro(LN_TABLE_PATH)

    def test_the_table_has_every_v_from_50_to_20000(self):
        self.assertEqual(len(self.table), 19951)
        self.assertEqual(sorted(self.table), list(range(50, 20001)))

    def test_the_header_names_the_generator_and_precision(self):
        doc = json.load(open(LN_TABLE_PATH, encoding="utf-8"))
        self.assertEqual(doc["generator"], "tools/ai/gen_learn_council_tables.py")
        self.assertGreaterEqual(doc["precision"], 60)
        self.assertEqual(doc["rounding"], "half_away_from_zero")

    def test_ln_micro_of_1000_is_zero(self):
        self.assertEqual(kit.ln_micro(1000, self.table), 0)
        self.assertEqual(kit.ln_micro(1000), 0)

    def test_a_deterministic_sample_matches_decimal_at_60_digits(self):
        sample = sorted(set(range(50, 20001, 37)) | {50, 1000, 20000})
        for v in sample:
            self.assertEqual(kit.ln_micro(v, self.table), ln_micro_at_60_digits(v), v)

    def test_the_ends_are_odd_symmetric(self):
        self.assertEqual(kit.ln_micro(50, self.table), -kit.ln_micro(20000, self.table), "ln(1/20) = -ln(20)")

    def test_out_of_range_v_is_refused(self):
        for v in (49, 20001, 0, -1000):
            with self.assertRaises(ValueError):
                kit.ln_micro(v, self.table)
        with self.assertRaises(TypeError):
            kit.ln_micro(1000.0, self.table)


if __name__ == "__main__":
    unittest.main()
