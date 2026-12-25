"""CENSUS-DUMMY-FILTER-01 (design 03): the warhead-type rule K1 and its Python mirror.

Rule cases run on synthetic nodes (milliseconds). The loaded-rules checks build the
full Ruleset once, so they cover what the census actually reads. Parity checks
read the C# table (BotWarheadClass.cs) and the Python table (WARHEAD_FAMILY) and
must agree pair for pair.
"""

from __future__ import annotations

import pathlib
import re
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
sys.path.insert(0, str(ROOT / "tools/balance"))

from miniyaml import Node, Ruleset  # noqa: E402
import weapon_efficiency as we  # noqa: E402

CS_TABLE = ROOT / "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BotWarheadClass.cs"

EXPECTED_EXCLUDED = [
    "dummytargeting",
    "MADTankTargeting",
    "SupportDummyTargeting",
    "deploytargeting_5c0",
    "deploytargeting_10c0",
    "aadeploytargeting_8c0_AA",
]


def _warhead(warhead_type: str, *fields: Node) -> Node:
    return Node(key="Warhead@1Dam", value=warhead_type, children=list(fields))


def _field(key: str, value: str) -> Node:
    return Node(key=key, value=value)


def _weapon(*warheads: Node) -> Node:
    return Node(key="TestWeapon", value="", children=list(warheads))


class WarheadCountsRuleTest(unittest.TestCase):
    def test_damage_warhead_with_positive_damage_counts(self):
        self.assertTrue(we.warhead_counts(_weapon(_warhead("SpreadDamage", _field("Damage", "100")))))

    def test_damage_warhead_without_damage_does_not_count(self):
        # MADTankTargeting shape: TargetDamage with no Damage key is 0.
        self.assertFalse(we.warhead_counts(_weapon(_warhead("TargetDamage"))))

    def test_damage_warhead_with_zero_damage_does_not_count(self):
        # SupportDummyTargeting shape: TargetDamage with Damage 0.
        self.assertFalse(we.warhead_counts(_weapon(_warhead("TargetDamage", _field("Damage", "0")))))

    def test_heal_with_negative_damage_does_not_count(self):
        self.assertFalse(we.warhead_counts(_weapon(_warhead("SpreadDamage", _field("Damage", "-50")))))

    def test_health_percentage_damage_counts_on_its_percentage(self):
        # HealthPercentageDamageWarhead keeps its percentage in Damage.
        self.assertTrue(we.warhead_counts(_weapon(_warhead("HealthPercentageDamage", _field("Damage", "5")))))

    def test_effect_with_default_relations_counts(self):
        # The engine default is Ally | Neutral | Enemy (Warhead.cs:36).
        self.assertTrue(we.warhead_counts(_weapon(_warhead("FireShrapnel"))))

    def test_effect_with_enemy_in_relations_counts(self):
        self.assertTrue(
            we.warhead_counts(_weapon(_warhead("GrantExternalCondition", _field("ValidRelationships", "Neutral, Enemy"))))
        )

    def test_ally_only_effect_does_not_count(self):
        self.assertFalse(
            we.warhead_counts(_weapon(_warhead("GrantExternalCondition", _field("ValidRelationships", "Ally"))))
        )

    def test_visual_and_dummy_warheads_never_count(self):
        self.assertFalse(
            we.warhead_counts(_weapon(_warhead("CreateEffect"), _warhead("LeaveSmudge"), _warhead("Dummy")))
        )

    def test_unknown_type_never_counts(self):
        self.assertFalse(we.warhead_counts(_weapon(_warhead("NotAWarheadType", _field("Damage", "100")))))

    def test_weapon_with_no_warhead_does_not_count(self):
        self.assertFalse(we.warhead_counts(_weapon()))

    def test_plain_warhead_key_is_read_like_tagged_key(self):
        bare = Node(key="Warhead", value="SpreadDamage", children=[_field("Damage", "10")])
        self.assertTrue(we.warhead_counts(_weapon(bare)))


class WarheadFamilyParityTest(unittest.TestCase):
    def test_csharp_table_equals_python_mirror(self):
        cs = CS_TABLE.read_text(encoding="utf-8").replace("\r\n", "\n")
        cs_pairs = re.findall(r'\{ "(\w+)", BotWarheadFamily\.(\w+) \}', cs)
        py_block = re.search(r"WARHEAD_FAMILY = \{\n(.*?)\n\}", (ROOT / "tools/balance/weapon_efficiency.py").read_text(encoding="utf-8"), re.S).group(1)
        py_pairs = re.findall(r'"(\w+)": "(\w+)"', py_block)

        self.assertEqual(len(cs_pairs), 49, "C# table should list the 49 warhead types of the loaded rules")
        self.assertEqual(len({t for t, _ in cs_pairs}), len(cs_pairs), "duplicate type in the C# table")
        self.assertEqual(len({t for t, _ in py_pairs}), len(py_pairs), "duplicate type in the Python mirror")
        self.assertEqual(dict(cs_pairs), dict(py_pairs))

    def test_python_families_are_the_four_known_families(self):
        self.assertEqual(set(we.WARHEAD_FAMILY.values()), {"Damage", "Effect", "Visual", "Dummy"})


class LoadedRulesTest(unittest.TestCase):
    _rs: Ruleset | None = None

    @classmethod
    def setUpClass(cls):
        cls._rs = Ruleset(ROOT)

    def test_every_loaded_warhead_type_is_classified(self):
        unknown = set()
        # Resolved weapons, not raw nodes: value-less overrides such as "Warhead@Bullet_Light:"
        # inherit their TYPE from a ^template, so only the resolved tree carries it.
        for name in self._rs.weapons:
            if name.startswith("^"):
                continue
            resolved = self._rs.resolve_weapon(name)
            if resolved is None:
                continue
            for child in resolved.children:
                if child.key != "Warhead" and not child.key.startswith("Warhead@"):
                    continue
                if child.value not in we.WARHEAD_FAMILY:
                    unknown.add(child.value)
        self.assertEqual(unknown, set(), "warhead TYPE(s) in the loaded rules that WARHEAD_FAMILY does not classify")

    def test_expected_dummy_weapons_are_excluded_from_the_median(self):
        for name in EXPECTED_EXCLUDED:
            resolved = self._rs.resolve_weapon(name)
            self.assertIsNotNone(resolved, f"{name} is not a loaded weapon")
            self.assertFalse(we.warhead_counts(resolved), f"{name} should not count toward the combat median")

    def test_some_loaded_combat_weapon_counts(self):
        self.assertTrue(any(
            we.warhead_counts(resolved)
            for name in self._rs.weapons
            if (resolved := self._rs.resolve_weapon(name)) is not None
        ))


if __name__ == "__main__":
    unittest.main()
