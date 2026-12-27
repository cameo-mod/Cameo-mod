"""Regression tests for main plating coverage in the active weapon templates."""
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "audit"))
import audit_armor_upgrade_harm as audit


class PlatingCoverageTest(unittest.TestCase):
    def test_hand_tuned_and_unsuffixed_tables(self):
        data = (ROOT / "mods/cameo/weapons/weapons.yaml").read_text(encoding="utf-8")
        rows = dict(audit.templates(data))
        for name in ("^Warhead_Sniper_Light", "^Warhead_Nuclear_Super", "^Warhead_Bullet"):
            with self.subTest(name=name):
                self.assertEqual(set(rows[name]), set(audit.PLATINGS))
        self.assertEqual(rows["^Warhead_Sniper_Light"], dict(audit._gen.plating_rows("Sniper")))
        nuclear = dict(audit._gen.plating_rows("Nuclear"))
        nuclear["HAZMAT"] = 50  # Existing hand-tuned superweapon resistance.
        self.assertEqual(rows["^Warhead_Nuclear_Super"], nuclear)

    def test_auxiliary_and_next_weapon_cannot_fill_main_gaps(self):
        data = ("^Warhead_Test:\n"
                "\tWarhead@Main: AreaDamage\n\t\tVersus:\n\t\t\tNone: 30\n"
                "\tWarhead@Twin: AreaDamagePercentage\n\t\tVersus:\n\t\t\tARMOR: 70\n"
                "^Warhead_Laser_ExtraDamage:\n"
                "\tWarhead@LaserExtraDamage_Auxiliary: SpreadDamage\n\t\tVersus:\n\t\t\tREFLECTOR: 50\n"
                "OtherWeapon:\n\tWarhead@Other: AreaDamage\n\t\tVersus:\n\t\t\tARMOR: 70\n")
        self.assertEqual(audit.templates(data), [("^Warhead_Test", {})])

    def test_missing_whole_table_fails_except_known_flat_slices(self):
        data = ("^Warhead_Test:\n\tWarhead@Main: AreaDamage\n\t\tDamage: 42\n"
                "^Warhead_CabalLaser_GroundSlice:\n\tWarhead@CabalLaserGround: AreaDamage\n")
        self.assertEqual(audit.templates(data), [("^Warhead_Test", {})])

    def test_duplicate_plate_is_an_error(self):
        with self.assertRaisesRegex(ValueError, "repeats ARMOR"):
            audit.templates("^Warhead_Example:\n\tWarhead@Main: AreaDamage\n\t\tVersus:\n"
                            "\t\t\tARMOR: 70\n\t\t\tARMOR: 90\n")


if __name__ == "__main__":
    unittest.main()
