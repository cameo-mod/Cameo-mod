"""Check Scrin target selection and support contracts in active, inherited rules.

These are routing and asset checks. Combat outcomes require the actor arena.
"""
from pathlib import Path
import struct
import sys
import unittest
import zlib

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "audit"))
from miniyaml import Ruleset


def tokens(text):
    return {value.strip() for value in (text or "").split(",") if value.strip()}


def accepts(node, targets):
    return (not targets.intersection(tokens(node.get("InvalidTargets")))
            and bool(targets.intersection(tokens(node.get("ValidTargets")))))


def damage_heads(weapon):
    return [node for node in weapon.children_named("Warhead") if node.get("Damage")]


class ScrinRoleTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)

    def weapon(self, actor, armament="Armament"):
        arm = self.rules.resolve("scrin_" + actor).child(armament)
        self.assertIsNotNone(arm, actor)
        gun = self.rules.resolve_weapon(arm.get("Weapon"))
        self.assertIsNotNone(gun, (actor, arm.value))
        return gun

    def assert_routes(self, gun, samples):
        for tags, expected in samples.items():
            with self.subTest(weapon=gun.key, targets=tags):
                actual = [h.key for h in damage_heads(gun) if accepts(h, set(tags.split()))]
                self.assertEqual(actual, [] if expected is None else ["Warhead@" + expected])

    def test_vehicle_specialists_split_their_hits_once(self):
        for kind in ("seeker", "shock_trooper_blink_pack", "annihilator_tripod",
                     "reaper_tripod", "photon_cannon"):
            gun = self.weapon(kind)
            for hit in damage_heads(gun):
                with self.subTest(actor=kind, warhead=hit.key):
                    self.assertEqual(tokens(hit.get("ValidRelationships")), {"Enemy", "Neutral"})
            self.assert_routes(gun, {
                "Ground Vehicle": "Vehicles",
                "Ground Vehicle Tank": "Vehicles",
                "Ground Infantry": "1Dam",
                "Ground Building Structure": "1Dam",
                "Water Ship": "1Dam",
                "Air": "1Dam" if kind in ("seeker", "shock_trooper_blink_pack") else None,
            })

    def test_ground_pilot_damage_splits_exclude_allies(self):
        for kind in ("ravager", "shock_trooper", "gun_walker", "devourer_tank",
                     "devastator_warship", "shard_walker"):
            gun = self.weapon(kind)
            with self.subTest(actor=kind):
                self.assert_routes(gun, {"Ground Vehicle Tank": "Vehicles"})
                for hit in damage_heads(gun):
                    self.assertEqual(tokens(hit.get("ValidRelationships")), {"Enemy", "Neutral"})

    def test_tripods_only_widen_their_beams_against_enemy_or_neutral_vehicles(self):
        def ranges(hit):
            # SpreadDamage uses Range instead of Spread when both are present.
            values = []
            for step in hit.get("Range").split(","):
                cells, sep, offset = step.strip().partition("c")
                values.append(int(cells) * 1024 + int(offset) if sep else int(cells))
            self.assertEqual(len(values), len(hit.get("Falloff").split(",")))
            self.assertEqual(values, sorted(values))
            return values

        for kind in ("annihilator_tripod", "reaper_tripod"):
            with self.subTest(tripod=kind):
                gun = self.weapon(kind)
                self.assertEqual(tokens(gun.get("ValidTargets")), {"Ground", "Water"})
                original = gun.child("Warhead@1Dam")
                vehicles = gun.child("Warhead@Vehicles")
                self.assertEqual(original.get("Damage"), vehicles.get("Damage"))
                self.assertGreater(ranges(vehicles)[-1], ranges(original)[-1])

    def test_hexapod_can_use_one_volley_across_target_classes(self):
        epic = self.rules.resolve("scrin_eradicator_hexapod")
        self.assertEqual(epic.get("Buildable", "BuildLimit"), "1")
        self.assertEqual(epic.get("Targetable@Epic", "TargetTypes"), "Epic")
        self.assertEqual(epic.get("Targetable@MC", "TargetTypes"), "MCImmune")
        self.assertEqual(epic.get("Targetable@DRIVERKILL", "TargetTypes"), "DriverKillImmune")
        gun = self.weapon("eradicator_hexapod")
        self.assertEqual(gun.get("Burst"), "7")
        self.assertEqual(gun.get("Projectile", "Image"), "scrin_fx_plasma_disc_large")
        for tags in ("Ground Infantry", "Ground Vehicle Tank", "Ground Structure",
                     "Water Ship", "Air", "Air Vehicle"):
            with self.subTest(targets=tags):
                group = set(tags.split())
                self.assertTrue(accepts(gun, group))
                hits = [node for node in damage_heads(gun) if accepts(node, group)]
                self.assertEqual(len(hits), 1)
                self.assertEqual(tokens(hits[0].get("ValidRelationships")), {"Enemy", "Neutral"})

    def test_hexapod_only_raises_the_none_modifier_on_its_infantry_hit(self):
        gun = self.weapon("eradicator_hexapod")
        ordinary = gun.child("Warhead@1Dam")
        infantry = gun.child("Warhead@Infantry")
        self.assert_routes(gun, {
            "Ground Infantry": "Infantry",
            "Ground Infantry Vehicle": "Infantry",
            "Ground Vehicle Tank": "1Dam",
            "Ground Structure": "1Dam",
            "Water Ship Submarine": "1Dam",
            "Air Vehicle": "1Dam",
            "Air Infantry": "Infantry",
        })
        self.assertEqual(tokens(infantry.get("ValidTargets")), {"Infantry"})
        self.assertEqual(tokens(ordinary.get("InvalidTargets")), {"Infantry"})
        for field in ("Spread", "Damage", "DamageTypes", "ValidRelationships"):
            self.assertEqual(ordinary.get(field), infantry.get(field), field)

        def versus(hit):
            return {n.key: int(n.value) for n in hit.child("Versus").children}

        base, foot = versus(ordinary), versus(infantry)
        self.assertGreater(foot.pop("None"), base.pop("None"))
        self.assertEqual(foot, base)

    def test_power_shortage_disables_high_tier_defense(self):
        for defense in ("storm_column", "plasma_missile_battery"):
            with self.subTest(defense=defense):
                site = self.rules.resolve("scrin_" + defense)
                low = site.child("GrantConditionOnPowerState@LOWPOWER")
                self.assertEqual(low.get("Condition"), "lowpower")
                self.assertEqual(tokens(low.get("ValidPowerStates")), {"Low", "Critical"})
                self.assertIn("lowpower", site.get("GrantCondition@disable", "RequiresCondition").split())
                self.assertLess(int(site.get("Power", "Amount")), 0)

    def test_seeker_is_a_light_vehicle_with_an_anti_scout_weapon(self):
        seeker = self.rules.resolve("scrin_seeker")
        self.assertEqual(seeker.get("Armor", "Type"), "Light")
        self.assertTrue(any("Vehicle" in tokens(n.get("TargetTypes"))
                            for n in seeker.children_named("Targetable")))
        self.assertIn("GroundCloak", tokens(seeker.get("DetectCloaked", "DetectionTypes")))
        hit = self.weapon("seeker").child("Warhead@Vehicles")
        for armor in ("Medium", "Heavy", "Superheavy"):
            self.assertGreater(int(hit.get("Versus", "Scout")), int(hit.get("Versus", armor)))

    def test_blink_and_conversion_descriptions_match_their_abilities(self):
        blink = self.rules.resolve("scrin_shock_trooper_blink_pack")
        cells = blink.get("RA2PortableChrono", "MaxTeleportDistance")
        self.assertGreater(int(cells), 0)
        self.assertIn(f"{cells} cells", blink.get("Buildable", "Description"))
        tank = self.rules.resolve("scrin_devourer_tank")
        field = tank.child("GrantConditionOnTerrain@conversion")
        boost = tank.child("FirepowerMultiplier@conversion")
        self.assertEqual(field.get("Condition"), boost.get("RequiresCondition"))
        self.assertEqual(tokens(field.get("TerrainTypes")), {"Tiberium", "BlueTiberium"})
        bonus = int(boost.get("Modifier")) - 100
        self.assertGreater(bonus, 0)
        self.assertIn(f"{bonus}%", tank.get("Buildable", "Description"))

    def test_mothership_uses_one_siege_hit_and_preserves_shield_damage(self):
        gun = self.weapon("mothership")
        self.assert_routes(gun, {
            "Ground Building Structure": "Structures",
            "Ground Defense Structure": "Structures",
            "Ground Vehicle": "1Dam",
            "Ground Infantry": "1Dam",
            "Air": "1Dam",
        })
        ordinary = gun.child("Warhead@1Dam")
        siege = gun.child("Warhead@Structures")
        for hit in (ordinary, siege):
            self.assertEqual(tokens(hit.get("ValidRelationships")), {"Enemy", "Neutral"})
        self.assertGreater(int(siege.get("Damage")), int(ordinary.get("Damage")))
        self.assertEqual(int(siege.get("Damage")) * int(siege.get("Versus", "Shield")),
                         int(ordinary.get("Damage")) * int(ordinary.get("Versus", "Shield") or 100))

    def test_hive_excludes_tank_tags_and_friendly_escorts(self):
        gun = self.weapon("tiberium_hive")
        self.assertNotEqual(gun.key, self.weapon("corrupter").key)
        self.assertEqual(len(damage_heads(gun)), 1)
        for node in (gun, *damage_heads(gun)):
            self.assertEqual(tokens(node.get("ValidRelationships")), {"Enemy"})
            self.assertTrue(accepts(node, {"Ground", "Vehicle"}))
            for forbidden in ("Tank", "Infantry", "Air", "Ship", "Building", "Structure"):
                self.assertFalse(accepts(node, {"Vehicle", forbidden}), forbidden)

    def test_corrupter_repair_sprays_from_its_mouth_and_never_attacks_allies(self):
        actor = self.rules.resolve("scrin_corrupter")
        attack = actor.child("Armament")
        repair = actor.child("Armament@REPAIR")
        self.assertTrue(attack.get("LocalOffset"))
        self.assertEqual(attack.get("LocalOffset"), repair.get("LocalOffset"))
        self.assertNotIn("Ally", tokens(attack.get("ForceTargetRelationships")))
        for field in ("TargetRelationships", "ForceTargetRelationships"):
            self.assertEqual(tokens(repair.get(field)), {"Ally"})
        spray = self.weapon("corrupter", "Armament@REPAIR")
        beam = self.weapon("repair_drone", "Armament@REPAIR")
        self.assertEqual(spray.get("Projectile"), "Bullet")
        self.assertEqual(spray.get("Projectile", "Image"), "scrin_fx_tiberium_spew")
        self.assertEqual(beam.get("Projectile"), "LaserZap")
        self.assertLess(int(spray.get("Burst")), int(beam.get("Burst")))
        self.assertTrue(damage_heads(spray))
        for hit in spray.children_named("Warhead"):
            self.assertEqual(tokens(hit.get("ValidRelationships")), {"Ally"})
            if hit.get("Damage"):
                self.assertLess(int(hit.get("Damage")), 0)
        for hit in damage_heads(self.weapon("corrupter")):
            self.assertNotIn("Ally", tokens(hit.get("ValidRelationships")))

    def test_buzzer_sequences_have_their_sprite_and_icon(self):
        buzzer = self.rules.sequence_image("scrin_buzzers")
        self.assertIsNotNone(buzzer)
        assets = ROOT / "mods/cameo/ContentPacks/TiberiumWars/Scrin/files/sprites"
        for phase in ("stand", "run", "icon"):
            ref = buzzer.get(phase, "Filename")
            package, leaf = ref.split("|")
            self.assertEqual(package, "scrin_sprites")
            self.assertEqual(Path(leaf).name, leaf)
            metadata = {}
            compressed = bytearray()
            with (assets / leaf).open("rb") as sprite:
                self.assertEqual(sprite.read(8), b"\x89PNG\r\n\x1a\n")
                while True:
                    size, tag = struct.unpack(">I4s", sprite.read(8))
                    data = sprite.read(size)
                    self.assertEqual(len(data), size)
                    self.assertEqual(struct.unpack(">I", sprite.read(4))[0], zlib.crc32(tag + data))
                    if tag == b"IHDR":
                        width, height = struct.unpack(">II", data[:8])
                    elif tag == b"tEXt":
                        key, value = data.split(b"\0", 1)
                        metadata[key] = value
                    elif tag == b"IDAT":
                        compressed.extend(data)
                    elif tag == b"IEND":
                        break
            self.assertTrue(zlib.decompress(compressed))
            if phase != "icon":
                # A valid PNG can still expose only the first frame to OpenRA.
                w, h = map(int, metadata[b"FrameSize"].split(b","))
                frames = int(metadata[b"FrameAmount"])
                self.assertGreaterEqual(frames, int(buzzer.get(phase, "Length")))
                self.assertLessEqual(frames, (width // w) * (height // h))


if __name__ == "__main__":
    unittest.main()
