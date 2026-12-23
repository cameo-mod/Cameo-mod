"""R6 addendum 06 section 3, including the configured shift for rank 344.

This checks the registry contract. Training stays gated. No switch changes:
restraint/capability/neutral delta 0/0/0, standalone base 96/99/65.
"""

import json
import pathlib
import unittest

import _bootstrap  # noqa: F401
import miniyaml

ROOT = pathlib.Path(__file__).resolve().parents[2]
GRACE = "bb.prod_headroom_grace_ticks"
WINDOW = "bb.econ_window_ticks"


def field(node, name, default=None):
    values = [child.value for child in node.children if child.key == name]
    if not values and default is not None:
        return default
    if len(values) != 1 or not values[0]:
        raise ValueError(f"{node.key} requires one {name}")
    return values[0]


def native(row):
    bounds = dict(pair.split("=", 1) for pair in field(row, "bounds").split(","))
    return int(bounds["min"]), int(bounds["max"]), int(field(row, "prior"))


def endpoints(low, high, prior, shift):
    """Last factor rounding to min, first rounding to max, clipped to R6 store."""
    base = prior + shift
    if base <= 0 or shift < 0 or not low <= prior <= high or low >= high:
        raise ValueError("invalid native bounds or nonpositive shifted prior")
    lo = (1000 * (low + shift) + 500 - 1) // base
    hi = (1000 * (high + shift) - 500 + base - 1) // base
    return max(50, min(20000, lo)), max(50, min(20000, hi))


def expected(row, registry, blocks):
    low, high, prior = native(row)
    shift = field(row, "shift", "")
    if not shift:
        return endpoints(low, high, prior, 0)
    # A whole-number shift is fixed in code (RefineryLearn.ResolveShifted), so it needs no builder configuration.
    if shift.isdigit():
        return endpoints(low, high, prior, int(shift))
    if row.key != GRACE or shift != "prior of " + WINDOW:
        raise ValueError(f"unrecognised shift on {row.key}")
    window = registry[WINDOW]
    wmin, wmax, wprior = native(window)
    if not blocks or not wmin <= wprior <= wmax or not low <= prior <= high:
        raise ValueError("missing builder configuration or invalid prior")
    # Keep configured pairs together. A learned window never contributes.
    pairs = []
    for block in blocks:
        w = int(field(block, field(window, "knob"), str(wprior)))
        g = int(field(block, field(row, "knob"), str(prior)))
        pairs.append(endpoints(low, high, max(low, min(high, g)), max(wmin, min(wmax, w))))
    return min(pair[0] for pair in pairs), max(pair[1] for pair in pairs)


class ShiftedBoundTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        roots = miniyaml.load(ROOT / "tools/ai/learnables.yaml")
        mapping, = [node for node in roots if node.key == "learnables"]
        cls.rows = {node.key: node for node in mapping.children}
        if len(cls.rows) != len(mapping.children):
            raise ValueError("duplicate learnable key")
        actors = miniyaml.load(ROOT / "mods/cameo/ai/ai.yaml")
        cls.blocks = [block for actor in actors for block in actor.children
                      if block.key.split("@", 1)[0] == "BaseBuilderBotModuleCA"]

    def test_native_defaults_and_shift_source(self):
        row = self.rows[GRACE]
        self.assertEqual(field(row, "rank"), "344")
        self.assertEqual(field(row, "knob"), "EconHeadroomGraceTicks")
        self.assertEqual(native(row), (0, 3000, 0))
        self.assertEqual(field(row, "bounds"), "min=0,max=3000,safety_floor=0,unit=ticks")
        self.assertEqual(field(row, "shift"), "prior of " + WINDOW)
        self.assertEqual(field(row, "bounds_permille"), "[1000, 5000]")
        self.assertEqual(field(row, "state"), "frozen_until_training_gate")
        self.assertEqual(field(row, "switch"), "unscheduled")
        self.assertIn("BaseBuilderQueueManagerCA.EconState01.cs", field(row, "owner"))
        self.assertIn("Masked or unobserved evidence is null", field(row, "name"))
        self.assertEqual(field(self.rows[WINDOW], "knob"), "EconWindowTicks")
        self.assertEqual(native(self.rows[WINDOW]), (250, 3000, 750))
        self.assertTrue(self.blocks)

    def test_declared_factor_pairs_match_the_consumer(self):
        for row in self.rows.values():
            if row.child("bounds_permille") is None and row.child("shift") is None:
                continue
            with self.subTest(key=row.key):
                pair = json.loads(field(row, "bounds_permille"))
                self.assertIsInstance(pair, list)
                self.assertTrue(all(type(value) is int for value in pair))
                self.assertEqual(tuple(pair), expected(row, self.rows, self.blocks))

    def test_multiple_configured_windows_use_outermost_bounds(self):
        blocks = miniyaml.load_text("A:\n    EconWindowTicks: 250\nB:\n    EconWindowTicks: 3000\n")
        self.assertEqual(expected(self.rows[GRACE], self.rows, blocks), (1000, 12998))
        # A nonzero grace must enter the base alongside its own configured shift.
        block = miniyaml.load_text("A:\n    EconWindowTicks: 750\n    EconHeadroomGraceTicks: 750\n")
        self.assertEqual(expected(self.rows[GRACE], self.rows, block), (500, 2500))

    def test_invalid_or_duplicate_shift_cannot_fall_back_to_zero(self):
        row = self.rows[GRACE].deep_copy()
        row.child("shift").value = "resolved " + WINDOW
        with self.assertRaises(ValueError):
            expected(row, self.rows, self.blocks)
        row.children.append(miniyaml.Node("shift", "prior of " + WINDOW))
        with self.assertRaises(ValueError):
            expected(row, self.rows, self.blocks)
        with self.assertRaises(ValueError):
            endpoints(0, 3000, 0, 0)

    def test_unshifted_half_up_control(self):
        self.assertEqual(endpoints(1, 6, 3, 0), (499, 1834))

    def test_a_fixed_shift_lets_a_prior_of_zero_move(self):
        row = self.rows["target.power_weight_permille"]
        self.assertEqual(field(row, "shift"), "1000")
        self.assertEqual(native(row), (0, 4000, 0))
        self.assertEqual(expected(row, self.rows, self.blocks), (1000, 5000))
        self.assertEqual(endpoints(0, 4000, 0, 1000), (1000, 5000))


if __name__ == "__main__":
    unittest.main()
