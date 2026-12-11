"""MIC-DEPS-01: every resolved actor has the trait dependencies its traits require.

AutoTargetPriority* requires AutoTarget, and RenderRangeCircle requires an Attack* trait.
An actor that breaks this fails at ActorInfo.TraitsInConstructOrder when the game builds it
(the Mobile Iron Curtain: unarmed, inheriting ^EpicVehicleTemplate, whose ^PrioritizeEpic
adds AutoTargetPriority@EPIC and whose RenderRangeCircle needs AttackBaseInfo).
"""

from __future__ import annotations

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tools/audit")]

from miniyaml import Ruleset, load_text


def _base(key: str) -> str:
    return key.split("@", 1)[0]


def missing_dependencies(node) -> list[str]:
    """The unmet trait dependencies of one resolved actor node (empty when none)."""
    bases = {_base(child.key) for child in node.children}
    problems = []
    if any(base.startswith("AutoTargetPriority") for base in bases) and "AutoTarget" not in bases:
        problems.append("AutoTargetPriority* without AutoTarget")
    if "RenderRangeCircle" in bases and not any(base.startswith("Attack") for base in bases):
        problems.append("RenderRangeCircle without an Attack* trait")
    return problems


class TraitDependencyDetectorTests(unittest.TestCase):
    def test_detector_flags_the_mic_failure_shape(self):
        # Self-check: the detector must catch the exact shape that crashed the game.
        nodes = load_text(
            "broken:\n"
            "\tAutoTargetPriority@EPIC:\n"
            "\t\tPriority: 100\n"
            "\tRenderRangeCircle:\n"
            "\tRenderSprites:\n",
            "<self-check>",
        )
        problems = missing_dependencies(nodes[0])
        self.assertEqual(2, len(problems), problems)

    def test_detector_accepts_a_satisfied_actor(self):
        nodes = load_text(
            "fine:\n"
            "\tAutoTarget:\n"
            "\tAutoTargetPriority@EPIC:\n"
            "\t\tPriority: 100\n"
            "\tAttackBase:\n"
            "\tRenderRangeCircle:\n",
            "<self-check>",
        )
        self.assertEqual([], missing_dependencies(nodes[0]))


class ResolvedActorDependencyTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)

    def test_every_resolved_actor_has_its_trait_dependencies(self):
        failures = []
        for name in sorted(self.rules.actors):
            if name.startswith(("^", "$", "-")) or "." in name:
                continue
            node = self.rules.resolve(name)
            if node is None:
                continue
            for problem in missing_dependencies(node):
                failures.append(f"{name}: {problem}")
        self.assertEqual([], failures, "\n".join(failures))


MIC_STOP_ACTORS = ("ra1_soviets_mobileironcurtain", "ra1_soviets_stalinfist")


class StopMarkerTests(unittest.TestCase):
    """MIC-DEPS-01 (USER): unarmed epic units use the medic/mechanic pattern. Attack-move halts once an enemy
    is in the zero-damage dummy's range, so the unit never drives into enemies or defences."""

    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)

    def test_unarmed_epic_units_halt_attack_move_with_a_zero_damage_dummy(self):
        for name in MIC_STOP_ACTORS:
            node = self.rules.resolve(name)
            self.assertIsNotNone(node, name)
            bases = {_base(child.key) for child in node.children}
            keys = {child.key for child in node.children}
            for trait in ("AttackMove", "AutoTarget", "AttackFrontal"):
                self.assertIn(trait, bases, f"{name} lacks {trait}")
            self.assertNotIn("AutoTargetPriority@EPIC", keys, f"{name}: the epic priority must stay removed")
            self.assertNotIn("RenderRangeCircle", keys, f"{name}: RenderRangeCircle must stay removed")

            armament = node.child("Armament@PRIMARY")
            self.assertIsNotNone(armament, name)
            weapon_name = armament.get("Weapon")
            self.assertIsNotNone(weapon_name, name)
            weapon = self.rules.resolve_weapon(weapon_name)
            self.assertIsNotNone(weapon, f"{name}: dummy weapon {weapon_name} does not resolve")

            targets = {t.strip() for t in (weapon.get("ValidTargets") or "").split(",")}
            for required in ("Infantry", "Vehicle", "Structure", "Defense"):
                self.assertIn(required, targets, f"{name}: dummy must target enemy {required}")

            warheads = [child for child in weapon.children if child.key.startswith("Warhead")]
            self.assertTrue(warheads, f"{name}: dummy has no warhead")
            for warhead in warheads:
                self.assertEqual("0", warhead.get("Damage") or "0", f"{name}: {warhead.key} deals damage")

            # Fable B1: Defend, so a bot's unit stops at its dummy target instead of chasing it (engine default AttackAnything allows movement).
            self.assertEqual("Defend", node.child("AutoTarget").get("InitialStanceAI"), f"{name}: InitialStanceAI must be Defend")
            # Fable R1: a 0-damage hit must not run the damage notifiers every tick.
            # USER: one shared dummy at 10 cells (SupportDummyTargeting); the Orchestrator chose it over a 5c0 private weapon.
            self.assertEqual("50", weapon.get("ReloadDelay"), f"{name}: dummy ReloadDelay must be 50")
            self.assertEqual("10c0", weapon.get("Range"), f"{name}: dummy Range must be 10c0")
            self.assertEqual("SupportDummyTargeting", armament.get("Weapon"), f"{name}: must use the shared dummy")

    def test_mic_shows_its_red_iron_curtain_range_only_when_ready(self):
        node = self.rules.resolve("ra1_soviets_mobileironcurtain")
        circle = node.child("WithRangeCircle@MIC")
        self.assertIsNotNone(circle)
        self.assertEqual("mic-ready", circle.get("RequiresCondition"))
        self.assertEqual("6c0", circle.get("Range"))
        self.assertEqual("FF000080", circle.get("Color"))


if __name__ == "__main__":
    unittest.main()
