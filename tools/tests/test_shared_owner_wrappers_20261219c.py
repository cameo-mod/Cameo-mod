"""Transparent owner identities preserve shared roots and outside consumers."""
import copy
import hashlib
import json
import sys
import unittest
from test_closed_remaining_names import ROOT, Ruleset, node_to_obj, ordered, restore
sys.path.insert(0, str(ROOT / 'tools/balance'))
import extract_stats
from weapon_name_map_checks import REVIEWED_ARMYMEN_CONSUMERS
from owned_weapon_history import restore_reviewed_wall_exclusion
from owned_weapon_wrappers import IDENTITY_WRAPPERS, is_reviewed_owner_wrapper
from unified_balance_view import WithoutUnifiedBalance
from reviewed_weapon_history import restore_asian_diplomacy_token


def digest(obj):
    return hashlib.sha256(json.dumps(obj, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


class SharedOwnerWrapperTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.before = json.loads((ROOT / 'tools/tests/fixtures/shared_owner_wrappers_20260910_build2_l3.json').read_text())
        cls.rules = WithoutUnifiedBalance(ROOT)
        cls.reverse = {new: old for route in cls.before['routes'].values() for old, new in route.items()}

    def test_fifty_seven_wrappers_pin_shared_roots_and_materialized_bodies(self):
        self.assertEqual(len(self.reverse), 57)
        self.assertEqual(self.reverse, IDENTITY_WRAPPERS)
        aliases = [new for new in self.reverse if is_reviewed_owner_wrapper(self.rules, new)]
        # Two of the four original pure Inherits-only wrappers (td_gdi_apc_apcgun and
        # ra1_soviets_gorynychtank_bigflamer) were later given reviewed local bodies by the
        # balance waves; they are pinned by the materialized-body branch below instead.
        self.assertEqual(sorted(aliases), ['ra1_soviets_mammothtank_mammothtuskthermobaric',
                                           'ra1_soviets_mammothtank_ra120mm'])
        for new, old in self.reverse.items():
            self.assertIn(old, self.rules.weapons)
            raw = self.rules.weapon(new)
            if is_reviewed_owner_wrapper(self.rules, new):
                self.assertEqual([(c.key, c.value, c.children) for c in raw.children], [('Inherits', old, [])])
                targets = [(old, self.before['all_weapon_hashes'][old]),
                           (new, self.before['all_weapon_hashes'][old])]
            else:
                targets = [(old, self.before['all_weapon_hashes'][old]),
                           (new, self.before['materialized_wrappers'][new]['resolved'])]
            for name, expected in targets:
                resolved = self.rules.resolve_weapon(name)
                payload = node_to_obj(resolved)
                if name == 'ra1_soviets_dragunovantimaterialsniper_dragunovsniper':
                    # 1a8d is the fixture's pre-USER resolved wrapper state;
                    # reverse only the six exact ffe728669 Damage changes.
                    prior = copy.deepcopy(payload)
                    for warhead, current, previous in (
                            ('Warhead@CannonAP_Heavy', '40000', '207030'),
                            ('Warhead@TankDestroyerCannonPercentage', '20', '103'),
                            ('Warhead@RailgunWeaponPercentage', '20', '103'),
                            ('Warhead@LightMissilePercentage', '20', '103'),
                            ('Warhead@HeavyCannonPercentage', '20', '103'),
                            ('Warhead@FlakWeaponPercentage', '20', '103')):
                        self.assertEqual(prior[warhead]['Damage'], current, warhead)
                        prior[warhead]['Damage'] = previous
                    self.assertEqual(expected, '1a8d8354030ac0d1d1c1f64eb1c9da4f489de96e526d4d1fbd94b7ca633bc707')
                    self.assertEqual(digest(prior), expected, name)
                    expected = '62ee9bf6e3355d00ffce6790a72c8c252be31fa50908fedcd83f1b413aada329'
                self.assertEqual(digest(payload), expected, name)
                if name == old:
                    self.assertEqual(digest([ordered(c) for c in resolved.children]),
                                     self.before['resolved_ordered_hashes'][old], name)
                    entry = extract_stats.weapon_entry(self.rules, name)
                    self.assertEqual([entry['design_weapon_class'], entry['weapon_class_source']],
                                     self.before['class_contracts'][old], name)

    def test_historical_closure_exception_is_exact_and_fail_closed(self):
        from miniyaml import Node
        from types import SimpleNamespace
        name = 'td_gdi_apc_apcgun'
        original = Node(name, '', [Node('Inherits', 'APCGun')])
        self.assertTrue(is_reviewed_owner_wrapper(SimpleNamespace(weapons={name: original}), name))
        for changed in (
            Node(name, '', [Node('Inherits', 'OtherWeapon')]),
            Node(name, '', [Node('Inherits', 'APCGun'), Node('ReloadDelay', '1')]),
            Node(name, '', [Node('Inherits', 'APCGun', [Node('Damage', '1')])]),
            Node(name, 'Unexpected', [Node('Inherits', 'APCGun')]),
        ):
            self.assertFalse(is_reviewed_owner_wrapper(SimpleNamespace(weapons={name: changed}), name))
        self.assertFalse(is_reviewed_owner_wrapper(SimpleNamespace(weapons={'unlisted': original}), 'unlisted'))

    def test_complete_owners_change_only_declared_identity_values(self):
        replacements = {
            'ra1_soviets_rocketsoldier': 'ra1_soviets_dragunovantimaterialsniper, ra1_soviets_firerocketsoldier',
            'ra1_soviets_v2rocketlauncher': 'ra1_soviets_nuclearv2launcher',
            'ra1_soviets_mammothtank': 'ra1_soviets_siegemammothtank',
            'ra1_soviets_teslatank': 'ra1_soviets_heatraytank',
        }
        for actor, route in self.before['routes'].items():
            with self.subTest(actor=actor):
                node = self.rules.resolve(actor)
                weapons = {c.get('Weapon') for c in node.children}
                self.assertTrue(set(route.values()) <= weapons, actor)
                self.assertFalse(set(route) & weapons, actor)
                payload = restore_reviewed_wall_exclusion(self, restore_asian_diplomacy_token(self, node_to_obj(node)))
                if actor in replacements:
                    # fd6ea6b7b: reverse the exact declared successor, never an arbitrary value.
                    self.assertEqual(payload.pop('ReplacedInQueue'), {'Actors': replacements[actor]})
                if actor == 'ra1_soviets_teslatank':
                    # fd6ea6b7b and c1eae1287: restore only the pre-transfer prerequisite.
                    buildable = payload['Buildable']
                    self.assertEqual(buildable['Prerequisites'],
                                     '~ra1_soviets_warfactory, ra1_soviets_radardome, ~!ra1_soviets_upgrade_heatraytank')
                    buildable['Prerequisites'] = '~ra1_soviets_warfactory, ra1_soviets_radardome'
                self.assertEqual(digest(restore(payload, self.reverse)), self.before['all_actor_hashes'][actor], actor)

    def test_legacy_map_alias_is_exactly_unchanged(self):
        self.assertEqual(digest(restore_asian_diplomacy_token(self, node_to_obj(self.rules.resolve('E3')))),
                         '2cdff8a0db848f0242eaf51c34b456399f3d54d0d728bb338c75f7a9346d0993')
        weapons = {c.get('Weapon') for c in self.rules.resolve('E3').children_named('Armament')}
        self.assertEqual(weapons, {'Rockets', 'RocketsAMT'})

    def test_only_canonical_owner_uses_wrapper(self):
        owners = {new: actor for actor, route in self.before['routes'].items() for new in route.values()}
        seen = set()
        for actor in self.rules.actors:
            if actor.startswith('^'):
                continue
            for trait in self.rules.resolve(actor).children:
                weapon = trait.get('Weapon')
                if weapon in owners and (actor, weapon) in REVIEWED_ARMYMEN_CONSUMERS:
                    continue
                if weapon in owners:
                    self.assertIn(actor, {owners[weapon]}, weapon)
                    seen.add(weapon)
        self.assertEqual(seen, set(owners))


if __name__ == '__main__':
    unittest.main()
