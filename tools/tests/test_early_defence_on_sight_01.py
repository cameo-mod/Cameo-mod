"""EARLY_DEFENCE_ON_SIGHT_01: before the first enemy sight only what a defence queue builds is held.

Armed production buildings (a barracks, two airfields, a bureau) must not be in a defence queue, or the bot would not build them
until it saw an enemy. These checks read the merged rules; they do not run the game.
"""

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset  # noqa: E402

ARMED_PRODUCTION = (
    "latinsyndicate_combatbarracks",
    "latinsyndicate_defensebureau",
    "naxis_airfield",
    "schwarzermond_airfield",
)


def csv(value):
    return [x.strip() for x in (value or "").split(",") if x.strip()]


class EarlyDefenceOnSightTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)
        player = cls.rules.resolve("Player")
        builder = next(c for c in player.children if c.key == "BaseBuilderBotModuleCA@generic")
        cls.defence_queues = set(csv(builder.get("DefenseQueues")))

    def queues(self, name):
        buildable = self.rules.resolve(name).child("Buildable")
        return set(csv(buildable.get("Queue"))) if buildable is not None else set()

    def test_armed_production_buildings_are_not_in_a_defence_queue(self):
        for name in ARMED_PRODUCTION:
            queues = self.queues(name)
            self.assertTrue(queues, name)
            self.assertFalse(queues & self.defence_queues, name)

    def test_a_turret_is(self):
        self.assertTrue(self.queues("td_gdi_guardtower") & self.defence_queues)


if __name__ == "__main__":
    unittest.main()
