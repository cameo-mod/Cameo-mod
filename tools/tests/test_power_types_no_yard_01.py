"""OPENING-YARD-NOT-PLANT-01: the generic bot's PowerTypes holds dedicated power plants only.

A construction yard gives a little power itself. When it is listed, the bot counts it as the first power plant, skips the
power step and refuses the real plant, so the whole faction builds nothing (build 5 smoke B, Atreides, 2026-12-24).
The yards are found in the resolved rules (a building that produces on a building queue), so a new faction is covered too.
"""
import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset  # noqa: E402

BUILDING_QUEUES = {"building", "rabuilding"}


def csv(value):
    return [x.strip() for x in (value or "").split(",") if x.strip()]


def is_yard(actor):
    return any(queue.lower() in BUILDING_QUEUES
               for trait in actor.children if trait.key.split("@", 1)[0] == "Production"
               for queue in csv(trait.get("Produces")))


class PowerTypesNoYardTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)
        module = next(c for c in cls.rules.resolve("Player").children if c.key == "BaseBuilderBotModuleCA@generic")
        cls.power_types = csv(module.get("PowerTypes"))

    def test_the_yard_check_finds_a_yard_and_passes_a_plant(self):
        self.assertTrue(is_yard(self.rules.resolve("^Conyard")))
        self.assertFalse(is_yard(self.rules.resolve("^PowerPlant")))

    def test_no_power_type_is_a_construction_yard(self):
        known = [name for name in self.power_types if self.rules.actor(name) is not None]
        self.assertGreater(len(known), 20, "PowerTypes was not read")
        yards = [name for name in known if is_yard(self.rules.resolve(name))]
        self.assertEqual(yards, [], "a construction yard counts as the first power plant")


if __name__ == "__main__":
    unittest.main()
