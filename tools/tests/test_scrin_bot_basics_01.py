"""SCRIN-BOT-BASICS-01: the generic bot can deploy, build and fight as Scrin.

The Scrin bot built nothing: its flying MCV (scrin_drone_ship) was in no bot list. These checks read the
merged rules; they do not run the game.
"""

import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/audit"))
from miniyaml import Ruleset, load  # noqa: E402

PACK = ROOT / "mods/cameo/ContentPacks/TiberiumWars/Scrin/yaml"
PACK_FILES = ("buildings.yaml", "infantry.yaml", "vehicles.yaml", "aircraft.yaml", "upgrades.yaml")


def csv(value):
    return [x.strip() for x in (value or "").split(",") if x.strip()]


class ScrinBotBasicsTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)
        cls.player = cls.rules.resolve("Player")
        cls.names = [n.key for f in PACK_FILES for n in load(PACK / f) if not n.key.startswith("^")]

    def module(self, key):
        return next(c for c in self.player.children if c.key == key)

    def listed(self, module, key):
        return csv(self.module(module).get(key))

    def queues_of(self, name):
        buildable = self.rules.resolve(name).child("Buildable")
        return csv(buildable.get("Queue")) if buildable is not None else []

    def role(self, name):
        return csv(self.rules.resolve(name).get("BotRoles", "Roles"))

    def test_the_flying_mcv_is_deployed_and_rebuilt(self):
        for key in ("McvTypes", "ConstructionMcvTypes"):
            self.assertIn("scrin_drone_ship", self.listed("McvExpansionManagerBotModule", key))
        ship = self.rules.resolve("scrin_drone_ship")
        self.assertIsNotNone(ship.child("Aircraft"))
        self.assertEqual(ship.get("Transforms", "IntoActor"), "scrin_drone_platform")

    def test_the_core_buildings_carry_their_roles(self):
        self.assertIn("conyard", self.role("scrin_drone_platform"))
        self.assertIn("barracks", self.role("scrin_portal"))
        self.assertIn("warfactory", self.role("scrin_warp_gate"))

    def test_power_is_a_reactor_never_the_platform(self):
        power = self.listed("BaseBuilderBotModuleCA@generic", "PowerTypes")
        self.assertIn("scrin_reactor", power)
        self.assertNotIn("scrin_drone_platform", power)

    def test_every_scrin_unit_queue_is_bought_from(self):
        buildings = {"building", "rabuilding", "defence", "radefence"}
        used = {q for name in self.names for q in self.queues_of(name) if q.lower() not in buildings}
        self.assertIn("ScrinInfantry", used)
        self.assertEqual(used - set(self.listed("UnitBuilderBotModuleCA@generic", "UnitQueues")), set())

    def test_every_scrin_defence_is_listed(self):
        defences = {name for name in self.names if "Defence" in self.queues_of(name)}
        self.assertGreater(len(defences), 3)
        self.assertEqual(defences - set(self.listed("BaseBuilderBotModuleCA@generic", "DefenseTypes")), set())

    def test_pack_weights_name_buildable_scrin_actors(self):
        for module, key in (("BaseBuilderBotModuleCA@generic", "BuildingFractions"),
                            ("UnitBuilderBotModuleCA@generic", "UnitsToBuild")):
            rows = [c.key for c in self.module(module).child(key).children if c.key.startswith("scrin_")]
            self.assertGreater(len(rows), 10, key)
            self.assertEqual([r for r in rows if not self.queues_of(r)], [], key)

    def test_every_scrin_army_unit_has_a_weight(self):
        rows = {c.key for c in self.module("UnitBuilderBotModuleCA@generic").child("UnitsToBuild").children}
        units = {name for name in self.names
                 if any(q.startswith("Scrin") for q in self.queues_of(name))}
        # The explorer deploys into a tech outpost; the drone ship is requested by the MCV module.
        self.assertEqual(units - rows, {"scrin_explorer", "scrin_drone_ship"})

    def test_classic_lists_are_untouched(self):
        for module in ("BaseBuilderBotModuleCA@classic", "UnitBuilderBotModuleCA@classic",
                       "SquadManagerBotModuleCA@classic"):
            for entry in self.module(module).children:
                self.assertNotIn("scrin_", entry.value or "", f"{module} {entry.key}")


if __name__ == "__main__":
    unittest.main()
