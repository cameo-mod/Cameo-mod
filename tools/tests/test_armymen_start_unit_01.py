# ARMYMEN_BOT_BASICS_01: the Army Men start unit is a dozer that deploys into the yard. The bot deploys only actors named
# in McvTypes, and only the MCV manager may order one: the crate module and the squads must leave it alone, as they
# leave every other MCV. Reads text only; imports nothing from the mod.
import pathlib
import re
import unittest

AI = pathlib.Path(__file__).resolve().parents[2] / "mods" / "cameo" / "ai" / "ai.yaml"

PERSONALITIES = ("rush", "turtle", "tech", "expansion", "steamroller", "guerrilla")


def listed(module, key):
    text = AI.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    block = re.search(r"^\t" + re.escape(module) + r":\n((?:(?:\t\t.*)?\n)+)", text, re.M)
    assert block is not None, module
    line = re.search(r"^\t\t" + key + r": (.*)$", block.group(1), re.M)
    assert line is not None, module + " " + key
    return [name.strip() for name in line.group(1).split(",")]


class ArmyMenStartUnit(unittest.TestCase):
    def test_the_dozer_is_in_both_mcv_lists(self):
        for key in ("McvTypes", "ConstructionMcvTypes"):
            self.assertIn("army_dozer", listed("McvExpansionManagerBotModule", key), key)

    def test_the_crate_module_leaves_the_dozer_alone(self):
        self.assertIn("army_dozer", listed("CratePickupBotModule", "ExcludedUnitTypes"))

    def test_no_personality_squad_takes_the_dozer(self):
        for name in PERSONALITIES:
            self.assertIn("army_dozer", listed("SquadManagerBotModuleCA@" + name, "ExcludeFromSquadsTypes"), name)


if __name__ == "__main__":
    unittest.main()
