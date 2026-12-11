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


if __name__ == "__main__":
    unittest.main()
