"""BOT-LISTS-GENERIC-01: names added to the bot building lists are in the generic bot's lists only.

BaseBuilderBotModuleCA@generic and @classic hold almost the same list lines, so a text hunk can land in the wrong
block without an error. These checks read the merged rules; they do not run the game.
"""

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset  # noqa: E402

ADDED = {
    "ProductionTypes": ("army_airfield",),
    "SiloTypes": ("ixian_storagesilo",),
    "AntiAirTypes": (
        "army_aa_turret",
        "ts_gdi_samtower",
        "ts_nod_samsite",
        "cabal_obeliskofdarkness",
        "forgotten_juggerflakwall",
    ),
    "DefenseTypes": (
        "army_gun_tower",
        "army_pillbox",
        "ts_gdi_vulcantower",
        "ts_gdi_rpgtower",
        "ts_gdi_samtower",
        "ts_nod_laserturret",
        "ts_nod_samsite",
        "ts_nod_obeliskoflight",
        "forgotten_machineguntower",
        "forgotten_brokenrattytankturret",
        "forgotten_brokenscoopertankturret",
        "forgotten_brokenwarriortankturret",
        "forgotten_juggerflakwall",
        "cabal_pillbox",
        "cabal_plasmaturret",
        "cabal_heavycabalobelisk",
        "cabal_obeliskofdarkness",
        "atreides_machinegun_tower",
    ),
}
ZERG_HEADQUARTERS = ("zerg_hatchery", "zerg_lair", "zerg_hive")


def csv(value):
    return [x.strip() for x in (value or "").split(",") if x.strip()]


class BotListsGenericTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.player = Ruleset(ROOT).resolve("Player")

    def module(self, instance):
        return next(c for c in self.player.children if c.key == "BaseBuilderBotModuleCA@" + instance)

    def listed(self, instance, key):
        return csv(self.module(instance).get(key))

    def test_the_generic_lists_hold_every_added_name(self):
        for key, names in ADDED.items():
            listed = self.listed("generic", key)
            for name in names:
                self.assertIn(name, listed, key)

    def test_no_classic_list_holds_an_added_name(self):
        added = {name for names in ADDED.values() for name in names}
        for child in self.module("classic").children:
            if child.key.endswith("Types"):
                self.assertEqual(sorted(added.intersection(csv(child.value))), [], child.key)

    def test_the_zerg_opening_names_stay_out(self):
        for key in ("BarracksTypes", "VehiclesFactoryTypes"):
            for name in ZERG_HEADQUARTERS + ("zerg_spawningpool",):
                self.assertNotIn(name, self.listed("generic", key), key)
        producers = self.listed("generic", "ProductionTypes")
        for name in ("zerg_lair", "zerg_hive", "zerg_spawningpool"):
            self.assertNotIn(name, producers)


if __name__ == "__main__":
    unittest.main()
