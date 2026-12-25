"""ZERG-OPENING-ROLES-01: the Zerg opening finds its spawning pool and first army building by role.

The hatchery (the start yard) and the lair and hive plugs were listed as barracks and war factory, so both opening
steps were satisfied at the first tick. These checks read the merged rules; they do not run the game.
"""

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset  # noqa: E402

HEADQUARTERS = ("zerg_hatchery", "zerg_lair", "zerg_hive")


def csv(value):
    return [x.strip() for x in (value or "").split(",") if x.strip()]


class ZergOpeningRolesTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)
        cls.player = cls.rules.resolve("Player")

    def listed(self, instance, key):
        module = next(c for c in self.player.children if c.key == "BaseBuilderBotModuleCA@" + instance)
        return csv(module.get(key))

    def role(self, name):
        return csv(self.rules.resolve(name).get("BotRoles", "Roles"))

    def test_the_pool_is_the_barracks_and_the_den_is_the_factory(self):
        self.assertEqual(self.role("zerg_spawningpool"), ["barracks"])
        self.assertEqual(self.role("zerg_hydraliskden"), ["warfactory"])

    def test_no_headquarters_satisfies_a_production_step(self):
        for key in ("BarracksTypes", "VehiclesFactoryTypes"):
            for name in HEADQUARTERS:
                self.assertNotIn(name, self.listed("generic", key), key)

    def test_the_hatchery_stays_a_producer_and_the_plugs_do_not(self):
        producers = self.listed("generic", "ProductionTypes")
        self.assertIn("zerg_hatchery", producers)
        for name in ("zerg_lair", "zerg_hive", "zerg_spawningpool"):
            self.assertNotIn(name, producers)

    def test_the_opening_buildings_can_be_built_in_order(self):
        def needs(name):
            return csv(self.rules.resolve(name).get("Buildable", "Prerequisites"))

        self.assertEqual(needs("zerg_spawningpool"), ["~zerg_hatchery"])
        self.assertIn("zerg_spawningpool", needs("zerg_hydraliskden"))

    def test_classic_keeps_its_lists(self):
        for key in ("BarracksTypes", "VehiclesFactoryTypes", "ProductionTypes"):
            for name in HEADQUARTERS:
                self.assertIn(name, self.listed("classic", key), key)


if __name__ == "__main__":
    unittest.main()
