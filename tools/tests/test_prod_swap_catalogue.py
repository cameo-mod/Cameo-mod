"""PROD-TRANSFER-01: the catalogue flags unmapped disable/replace pairs for every faction.

Checks (see tools/ai/prod_swap_catalogue.py): every UNMAPPED row is allow-listed with a reason,
no allow-list entry is stale, declared replacements exist and share the queue, declared pairs are
mutually exclusive (or listed), the row count does not drop, and the RA1 Soviet declarations match
pending/PROD_TRANSFER_01_DESIGN_FABLE_01.md section 4 (with the upgrade-token tesla rule).
"""
from __future__ import annotations

import pathlib
import sys
import unittest

import _bootstrap  # noqa: F401 — sys.path side effect (tools/audit)

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "ai"))

import miniyaml  # noqa: E402
import prod_swap_catalogue as cat  # noqa: E402

SOVIET_DECLARED = {
    "ra1_soviets_rifleinfantry": ["ra1_soviets_ak47conscript"],
    "ra1_soviets_grenadier": ["ra1_soviets_ak47conscript"],
    "ra1_soviets_rocketsoldier": ["ra1_soviets_dragunovantimaterialsniper", "ra1_soviets_firerocketsoldier"],
    "ra1_soviets_mammothtank": ["ra1_soviets_siegemammothtank"],
    "ra1_soviets_katyusha": ["ra1_soviets_grad"],
    "ra1_soviets_v2rocketlauncher": ["ra1_soviets_nuclearv2launcher"],
    "ra1_soviets_oretruck": ["ra1_soviets_heavyindustrialminer"],
    "ra1_soviets_teslatank": ["ra1_soviets_heatraytank"],
    "ra1_soviets_warfactory": ["ra1_soviets_largefactory"],
    "ra1_soviets_airfield": ["ra1_soviets_largesovietairfield"],
}


class CatalogueTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.allow = cat.load_allow()
        cls.rs = miniyaml.Ruleset(ROOT)
        cls.rows, cls.problems = cat.analyse(cls.rs)
        cls.by_actor = {r["actor"]: r for r in cls.rows}

    def test_every_unmapped_row_is_allow_listed_with_a_reason(self):
        unmapped = {r["actor"] for r in self.rows if r["result"] == "UNMAPPED"}
        listed = set(self.allow["unmapped"])
        self.assertEqual(sorted(unmapped - listed), [], "UNMAPPED rows not allow-listed")
        for name in listed:
            self.assertTrue(self.allow["unmapped"][name].strip(), name)

    def test_no_stale_allow_list_entries(self):
        unmapped = {r["actor"] for r in self.rows if r["result"] == "UNMAPPED"}
        self.assertEqual(sorted(set(self.allow["unmapped"]) - unmapped), [], "allow-list entries that are no longer UNMAPPED")

    def test_declared_replacements_exist_and_share_the_queue(self):
        self.assertEqual([p for p in self.problems if p[0].startswith("declared-")], [])

    def test_declared_pairs_are_mutually_exclusive_or_listed(self):
        allowed = {frozenset((a, b)) for a, b, _ in self.allow["exclusive_pairs"]}
        allowed |= {frozenset(e["pair"]) for e in self.allow.get("buildable_together", [])}
        bad = [p for p in cat.analyse_pairs(self.rs) if frozenset((p[1], p[2])) not in allowed]
        self.assertEqual(bad, [], "declared replacements that can be buildable together")

    def test_row_count_does_not_drop(self):
        self.assertGreaterEqual(len(self.rows), self.allow["min_rows"])

    def test_soviet_declarations_match_the_design(self):
        for actor, expected in SOVIET_DECLARED.items():
            self.assertIn(actor, self.by_actor, actor)
            self.assertEqual(self.by_actor[actor]["declared"], expected, actor)
            self.assertEqual(self.by_actor[actor]["result"], "declared", actor)

    def test_tesla_tank_is_disabled_by_the_heat_ray_upgrade(self):
        self.assertEqual(self.by_actor["ra1_soviets_teslatank"]["disables"], ["ra1_soviets_upgrade_heatraytank"])


if __name__ == "__main__":
    unittest.main()
