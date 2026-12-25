"""GENERALS-BOT-REFINERY-01: the tags behind the refinery rule say what the rules say.

A yard tagged noplantyard belongs to a faction that has no power plant at all, the Generals reactors count as power,
and the five fake buildings carry the fake area. These checks read the merged rules; they do not run the game.
"""

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset  # noqa: E402

# The yard of each faction without a power plant, and the name prefix of everything that faction builds.
NO_PLANT_YARDS = {"gla_commandcenter": "gla_", "army_hq": "army_"}
REACTORS = ("usa_coldfusionreactor", "china_nuclearreactor", "china_coldfusionreactor", "china_advancednuclearplant")
FAKES = (
    "gla_fakeglacommandcenter",
    "gla_fakeglabarracks",
    "gla_fakeglasupplystash",
    "gla_fakeglaarmsdealer",
    "gla_fakeglablackmarket",
)


def csv(value):
    return [x.strip() for x in (value or "").split(",") if x.strip()]


class GeneralsBotRefineryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)

    def roles(self, name):
        node = self.rules.resolve(name).child("BotRoles")
        return csv(node.get("Roles")) if node else []

    def test_the_tagged_yards_are_yards(self):
        for name in NO_PLANT_YARDS:
            self.assertIn("noplantyard", self.roles(name), name)
            self.assertIsNotNone(self.rules.resolve(name).child("BaseBuilding"), name)

    def test_no_other_actor_is_tagged(self):
        tagged = set()
        for name, node in self.rules.actors.items():
            if "noplantyard" in "".join((c.get("Roles") or "") for c in node.children if c.key == "BotRoles"):
                tagged.add(name)
        self.assertEqual(tagged, set(NO_PLANT_YARDS))

    def test_a_tagged_faction_has_no_building_that_gives_power(self):
        for yard, prefix in NO_PLANT_YARDS.items():
            for name in self.rules.actors:
                if name == yard or not name.startswith(prefix):
                    continue
                actor = self.rules.resolve(name)
                if actor.child("Buildable") is None:
                    continue
                for power in actor.children_named("Power"):
                    self.assertLessEqual(int(power.get("Amount") or 0), 0, name)

    def test_the_reactors_count_as_power(self):
        for name in REACTORS:
            self.assertIn("power", self.roles(name), name)

    def test_the_fakes_carry_the_fake_area_and_keep_the_building_area(self):
        for name in FAKES:
            areas = csv(self.rules.resolve(name).get("GivesBuildableArea", "AreaTypes"))
            self.assertEqual(areas, ["building", "fake"], name)


if __name__ == "__main__":
    unittest.main()
