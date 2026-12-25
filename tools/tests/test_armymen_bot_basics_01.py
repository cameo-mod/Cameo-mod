"""ARMYMEN-BOT-BASICS-01: the generic bot can build barracks, garage, turrets and units as Army Men.

Static checks on the text of the mod files; the game is not run. Army Men was missing from the bot lists:
no BotRoles on army_barracks / army_garage, no army turret in the generic defence lists, no UnitsToBuild rows.
"""

import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
AI = ROOT / "mods/cameo/ai/ai.yaml"
PACK = ROOT / "mods/cameo/ContentPacks/ArmyMen/yaml"
MODULE_HEADER = re.compile(r"^\t[A-Za-z][^\n]*:\n", re.M)


def module_block(text, header):
    """Text of one bot module (its header line up to the next module header)."""
    start = text.index(header)
    nxt = MODULE_HEADER.search(text, start + len(header))
    return text[start:nxt.start() if nxt else len(text)]


def actor_block(text, name):
    m = re.search(rf"^{re.escape(name)}:\n(.*?)(?=^\S|\Z)", text, re.S | re.M)
    if not m:
        raise AssertionError(f"actor {name} not found")
    return m.group(1)


def csv_value(text, key):
    m = re.search(rf"^\t\t{key}: (.*)$", text, re.M)
    if not m:
        raise AssertionError(f"{key} not found")
    return [x.strip() for x in m.group(1).split(",") if x.strip()]


class ArmyMenBotBasics01(unittest.TestCase):
    def setUp(self):
        self.ai = AI.read_text(encoding="utf-8")
        self.buildings = (PACK / "buildings.yaml").read_text(encoding="utf-8")
        self.pack_ai = (PACK / "ai.yaml").read_text(encoding="utf-8")
        self.generic = module_block(self.ai, "\tBaseBuilderBotModuleCA@generic:")
        self.classic = module_block(self.ai, "\tBaseBuilderBotModuleCA@classic:")

    def test_barracks_and_garage_declare_roles(self):
        self.assertIn("\t\tRoles: barracks", actor_block(self.buildings, "army_barracks"))
        self.assertIn("\t\tRoles: warfactory", actor_block(self.buildings, "army_garage"))

    def test_army_turrets_in_generic_lists(self):
        self.assertIn("army_aa_turret", csv_value(self.generic, "AntiAirTypes"))
        defences = csv_value(self.generic, "DefenseTypes")
        self.assertIn("army_gun_tower", defences)
        self.assertIn("army_pillbox", defences)

    def test_classic_untouched(self):
        self.assertNotIn("army_", self.classic)

    def test_units_to_build_are_buildable(self):
        rows = re.findall(r"^\t\t\t(army_[a-z_]+): \d+$", self.pack_ai, re.M)
        self.assertTrue(rows)
        unit_text = "".join((PACK / f).read_text(encoding="utf-8")
                            for f in ("infantry.yaml", "vehicles.yaml", "aircraft.yaml"))
        for name in rows:
            queue = re.search(rf"^{name}:\n(?:\t.*\n)*?\t\tQueue: .*$", unit_text, re.M)
            self.assertIsNotNone(queue, f"{name} has no production Queue")


if __name__ == "__main__":
    unittest.main()
