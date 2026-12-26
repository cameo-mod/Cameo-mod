"""Check the Scrin starting actor, deployed yard and standard bot production routes."""
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "audit"))
from miniyaml import Ruleset


def items(value):
    return {s.strip() for s in (value or "").split(",") if s.strip()}


class ScrinBotTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)
        cls.player = cls.rules.resolve("Player")
        cls.builder = cls.player.child("BaseBuilderBotModuleCA@generic")
        cls.units = cls.player.child("UnitBuilderBotModuleCA@generic")

    def test_deployed_yard_is_recognized(self):
        ship = self.rules.resolve("World").get("StartingUnits@lightscrin", "BaseActor")
        manager = self.player.child("McvExpansionManagerBotModule")
        for key in ("McvTypes", "ConstructionMcvTypes"):
            self.assertIn(ship, items(manager.get(key)))
        yard = self.rules.resolve(ship).get("Transforms", "IntoActor")
        platform = self.rules.resolve(yard)
        self.assertEqual(platform.get("Transforms", "IntoActor"), ship)
        # DeriveOnlyBuildable skips the platform. An explicit role registers it with both modules.
        self.assertIn("conyard", items(platform.get("BotRoles", "Roles")))
        self.assertIn("conyard", items(self.player.get("BotRoleSets", "Apply")))

    def test_extractor_can_be_defended_and_losses_are_counted(self):
        extractor = self.rules.resolve("scrin_extractor")
        self.assertIsNotNone(extractor.child("DockHost"))
        self.assertIsNotNone(extractor.child("RefineryConstructionState"))
        self.assertEqual(extractor.get("WithMakeAnimation", "Condition"), "build-incomplete")
        for key in ("Type", "LossType", "UpdateOn"):
            self.assertEqual(extractor.get("UpdatesCount@EconomyDamage", key),
                             self.rules.resolve("^Refinery").get("UpdatesCount@EconomyDamage", key))

    def test_opening_and_unit_production(self):
        self.assertIn("scrin_reactor", items(self.builder.get("PowerTypes")))
        self.assertIn("scrin_portal", items(self.builder.get("BarracksTypes")))
        self.assertIn("scrin_warp_gate", items(self.builder.get("VehiclesFactoryTypes")))
        self.assertTrue({"scrin_buzzers", "scrin_disintegrator"} <=
                        items(self.units.get("OpeningDefenseUnitTypes")))
        buildings = {n.key for n in self.builder.child("BuildingFractions").children
                     if n.key.startswith("scrin_") and int(n.value) > 0}
        self.assertTrue({"scrin_portal", "scrin_extractor", "scrin_warp_gate"} <= buildings)
        queues = set()
        for building in buildings:
            producer = self.rules.resolve(building)
            self.assertIsNotNone(producer, building)
            for queue in producer.children_named("ProductionQueue"):
                queues.update(items(queue.get("Type")))
        queues.intersection_update(items(self.units.get("UnitQueues")))
        units = {n.key for n in self.units.child("UnitsToBuild").children
                 if n.key.startswith("scrin_") and int(n.value) > 0}
        self.assertTrue({"scrin_buzzers", "scrin_disintegrator", "scrin_harvester",
                         "scrin_stormrider", "scrin_shock_trooper_blink_pack"} <= units)
        for unit in units:
            self.assertTrue(queues & items(self.rules.resolve(unit).get("Buildable", "Queue")), unit)

    def test_counter_roles_survive_inheritance(self):
        for unit, targets in {
            "buzzers": {"Infantry"}, "buzzer_hive": {"Infantry"},
            "photon_cannon": {"Ground", "Water"}, "plasma_missile_battery": {"Air"},
            "disintegrator": {"Ground", "Water"}, "shock_trooper": {"Ground", "Water"},
            "shock_trooper_blink_pack": {"Ground", "Water", "Air"},
            "gun_walker": {"Ground", "Water", "Air"}, "shard_walker": {"Ground", "Water", "Air"},
            "seeker": {"Ground", "Water", "Air"}, "devastator_warship": {"Ground", "Water"},
            "reaper_tripod": {"Ground", "Water"}, "eradicator_hexapod": {"Ground", "Water", "Air"},
        }.items():
            with self.subTest(unit=unit):
                actor = self.rules.resolve("scrin_" + unit)
                weapon = self.rules.resolve_weapon(actor.get("Armament", "Weapon"))
                self.assertEqual(items(weapon.get("ValidTargets")), targets)
                self.assertEqual(items(weapon.get("Warhead@1Dam", "ValidTargets")), targets)

    def test_specialists_choose_their_intended_targets_and_can_rank_up(self):
        for unit, priority in (("buzzers", "INFANTRY"), ("gun_walker", "INFANTRY"),
                               ("disintegrator", "TANK"), ("seeker", "VEHICLE"),
                               ("devourer_tank", "TANK"), ("stormrider", "AIR"),
                               ("devastator_warship", "DEFENCE")):
            actor = self.rules.resolve("scrin_" + unit)
            self.assertIsNotNone(actor.child("AutoTargetPriority@" + priority), unit)
            ranks = actor.child("GainsExperience").child("Conditions")
            self.assertEqual([n.key for n in ranks.children], ["200", "400", "600", "800"], unit)

    def test_detection_and_infantry_tech(self):
        cloak = self.rules.resolve("scrin_assimilator").child("Cloak@stationary")
        self.assertIn("Move", items(cloak.get("UncloakOn")))
        seeker = self.rules.resolve("scrin_seeker")
        self.assertTrue(items(cloak.get("DetectionTypes")) <= items(seeker.get("DetectCloaked", "DetectionTypes")))
        self.assertIn("scrin_stasis_chamber", items(self.builder.get("TechChainTypes")))
        chamber = self.rules.resolve("scrin_stasis_chamber")
        self.assertIn("scrin_nerve_center", items(chamber.get("Buildable", "Prerequisites")))
        for name in ("shock_trooper", "shock_trooper_blink_pack", "ravager", "mastermind", "prodigy"):
            actor = self.rules.resolve("scrin_" + name)
            self.assertIn("scrin_stasis_chamber", items(actor.get("Buildable", "Prerequisites")), name)
            if name.startswith("shock"):
                self.assertIsNone(actor.child("Crushable"))

    def test_tech_opening_reaches_the_anti_armor_unit(self):
        self.assertIn("scrin", items(self.builder.get("OpeningTechBeforeDuplicatesFactions")))
        self.assertIn("scrin_nerve_center", items(self.builder.get("TechChainTypes")))
        self.assertIn("scrin_nerve_center", items(
            self.rules.resolve("scrin_devourer_tank").get("Buildable", "Prerequisites")))
        self.assertGreater(int(self.units.get("UnitsToBuild", "scrin_devourer_tank")), 0)

    def test_scrin_opening_is_faster_than_the_engine_defaults(self):
        for name in ("reactor", "extractor", "portal", "warp_gate", "gravity_stabilizer"):
            with self.subTest(name=name):
                build = self.rules.resolve("scrin_" + name).child("Buildable")
                self.assertLess(int(build.get("BuildDurationModifier") or 60), 60)
        harvester = self.rules.resolve("scrin_harvester")
        self.assertLess(int(harvester.get("Harvester", "BaleUnloadDelay") or 4), 4)


if __name__ == "__main__":
    unittest.main()
