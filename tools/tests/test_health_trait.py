#!/usr/bin/env python3
"""Generals actors carry HP on GeneralsHealth, a HealthInfo subclass."""
from __future__ import annotations

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tools" / "audit"), str(ROOT / "tools" / "balance")]

from extract_stats import stat  # noqa: E402
from health_trait import health_trait  # noqa: E402
from miniyaml import load_text  # noqa: E402


class HealthTraitTests(unittest.TestCase):
    def test_plain_health(self) -> None:
        node = load_text("unit:\n\tHealth:\n\t\tHP: 100\n")[0]
        self.assertEqual("Health", health_trait(node))

    def test_generals_health_keeps_its_own_source_anchor(self) -> None:
        node = load_text("unit:\n\tGeneralsHealth:\n\t\tHP: 57600\n", str(ROOT / "x.yaml"))[0]
        self.assertEqual("GeneralsHealth", health_trait(node))
        self.assertEqual({"v": "57600", "src": "x.yaml#GeneralsHealth.HP"},
                         stat(node, node, health_trait(node), "HP"))

    def test_no_health_falls_back(self) -> None:
        node = load_text("unit:\n\tValued:\n\t\tCost: 1\n")[0]
        self.assertEqual("Health", health_trait(node))
        self.assertIsNone(stat(node, node, health_trait(node), "HP"))


if __name__ == "__main__":
    unittest.main()
