"""Identity-only weapon migration: resolved payloads and every owner trait stay fixed."""
import copy
import json
import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools/audit'))
sys.path.insert(0, str(ROOT / 'tools/rename'))
import miniyaml
from dump_resolved import node_to_obj
from safe_rename import load_map
from owned_weapon_history import restore_chained_identity_fields
from reviewed_weapon_history import OwnedCheckpointView, restore_owned_checkpoint_actor
from unified_balance_view import WithoutUnifiedBalance

MAP = ROOT / 'tools/rename/rename_map_ra1_soviets_owned_weapons_20260910.yaml'
FIXTURE = ROOT / 'tools/tests/fixtures/soviet_owned_weapons_baseline_20260910.json'


class OwnedWeaponNames(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.names, assets = load_map(MAP)
        if assets:
            raise AssertionError('This migration must not rename assets')
        cls.before = json.loads(FIXTURE.read_text(encoding='utf-8'))
        cls.rules = WithoutUnifiedBalance(ROOT)

    def test_inventory_is_exact_and_destinations_do_not_collide(self):
        self.assertEqual(len(self.names), 13)
        self.assertEqual(set(self.names), set(self.before['weapons']))
        self.assertEqual(len({x.casefold() for x in self.names.values()}), 13)
        before_keys = json.loads((FIXTURE.parent /
            'soviet_owned_weapons_keys_20260910.json').read_text(encoding='utf-8'))
        self.assertEqual(len(before_keys), 2899)
        self.assertFalse({x.casefold() for x in before_keys} &
                         {x.casefold() for x in self.names.values()})
        for old, new in self.names.items():
            self.assertNotIn(old, self.rules.weapons)
            self.assertIn(new, self.rules.weapons)

    def test_all_resolved_weapon_payloads_are_identical(self):
        history = OwnedCheckpointView(self, self.rules, 'soviet')
        for old, new in self.names.items():
            with self.subTest(weapon=new):
                self.assertEqual(restore_chained_identity_fields(node_to_obj(history.resolve_weapon(new))),
                                 self.before['weapons'][old])

    def test_all_owner_traits_change_only_exact_armament_references(self):
        for actor, snapshot in self.before['actors'].items():
            expected = copy.deepcopy(snapshot)
            for key, trait in expected.items():
                if key.split('@')[0] == 'Armament' and isinstance(trait, dict):
                    weapon = trait.get('Weapon')
                    if weapon in self.names:
                        replacement = self.names[weapon]
                        self.assertTrue(replacement.startswith(actor + '_'))
                        trait['Weapon'] = replacement
            with self.subTest(actor=actor):
                rules = self.rules
                if actor == 'ra1_soviets_monstertank':
                    # bc9b3899f removes three dead consumers and corrects
                    # the stat-panel list. Validate each current value, then
                    # reverse only those exact changes before the unchanged
                    # checkpoint helper checks its complete historical hash.
                    obj = node_to_obj(self.rules.resolve(actor))
                    self.assertNotIn('FirepowerMultiplier@ThermobaricRockets', obj)
                    obj['FirepowerMultiplier@ThermobaricRockets'] = {
                        'RequiresCondition': 'ra1_soviets_upgrade_thermobaricrockets', 'Modifier': '110'}
                    self.assertNotIn('Armament@TeslaSECONDARY', obj)
                    obj['Armament@TeslaSECONDARY'] = {
                        'Weapon': 'ra1_soviets_monstertank_missile_tesla', 'Recoil': '50',
                        'RecoilRecovery': '25', 'LocalOffset': '-400,-500,300, -400,500,300',
                        'LocalYaw': '60, -60', 'PauseOnCondition': 'ammo < 8',
                        'RequiresCondition': 'ra1_soviets_upgrade_teslarockets'}
                    secondary = obj['Armament@SECONDARY']
                    self.assertEqual(secondary['RequiresCondition'], '!ra1_soviets_upgrade_thermonuclearrockets')
                    secondary['RequiresCondition'] = '!ra1_soviets_upgrade_teslarockets && !ra1_soviets_upgrade_thermonuclearrockets'
                    stats = obj['ActorStatValues']
                    self.assertEqual(stats['Upgrades'], 'ra1_soviets_doctrine_nuclearwar, ra1_soviets_doctrine_inferno, ra1_soviets_upgrade_scorchedearth, ra1_soviets_upgrade_nucleartankshells, ra1_soviets_upgrade_unstableisotopes, ra1_soviets_upgrade_thermonuclearrockets')
                    stats['Upgrades'] = 'ra1_soviets_doctrine_heavyarmor, ra1_soviets_doctrine_nuclearwar, ra1_soviets_doctrine_inferno, ra1_soviets_doctrine_teslaandexperimentaltech, ra1_soviets_upgrade_autoloaders, ra1_soviets_upgrade_stalinium, ra1_soviets_upgrade_unstableisotopes, ra1_soviets_upgrade_nucleartankshells, ra1_soviets_upgrade_teslarockets, ra1_soviets_upgrade_thermonuclearrockets'
                    # The checkpoint source b4ffe8133 predates dc47b6a97:
                    # restore its exact removed doctrine/upgrade traits and prerequisite in this copy.
                    buildable = obj['Buildable']
                    self.assertEqual(buildable['Prerequisites'],
                                     '~ra1_soviets_warfactory, ra1_soviets_techcenter, ~ra1_soviets_doctrine_nuclearwar')
                    buildable['Prerequisites'] = '~ra1_soviets_warfactory, ra1_soviets_techcenter, ~ra1_soviets_promotion_monstertank'
                    removed_traits = {
                        'DamageMultiplier@ra1_soviets_doctrine_heavyarmor':
                            {'RequiresCondition': 'ra1_soviets_doctrine_heavyarmor', 'Modifier': '90'},
                        'GrantConditionOnPrerequisite@ra1_soviets_doctrine_heavyarmor':
                            {'Condition': 'ra1_soviets_doctrine_heavyarmor', 'Prerequisites': 'ra1_soviets_doctrine_heavyarmor'},
                        'GrantConditionOnPrerequisite@ra1_soviets_doctrine_teslaandexperimentaltech':
                            {'Condition': 'ra1_soviets_doctrine_teslaandexperimentaltech', 'Prerequisites': 'ra1_soviets_doctrine_teslaandexperimentaltech'},
                        'ReloadDelayMultiplier@ra1_soviets_upgrade_autoloaders':
                            {'RequiresCondition': 'ra1_soviets_upgrade_autoloaders', 'Modifier': '60'},
                        'ReloadAmmoDelayMultiplier@ra1_soviets_upgrade_autoloaders':
                            {'RequiresCondition': 'ra1_soviets_upgrade_autoloaders', 'Modifier': '60'},
                        'GrantConditionOnPrerequisite@ra1_soviets_upgrade_autoloaders':
                            {'Condition': 'ra1_soviets_upgrade_autoloaders', 'Prerequisites': 'ra1_soviets_upgrade_autoloaders'},
                        'GrantConditionOnPrerequisite@ra1_soviets_upgrade_thermobaricrockets':
                            {'Condition': 'ra1_soviets_upgrade_thermobaricrockets', 'Prerequisites': 'ra1_soviets_upgrade_thermobaricrockets'},
                        'GrantConditionOnPrerequisite@ra1_soviets_upgrade_teslarockets':
                            {'Condition': 'ra1_soviets_upgrade_teslarockets', 'Prerequisites': 'ra1_soviets_upgrade_teslarockets'},
                        'DamageMultiplier@ra1_soviets_upgrade_stalinium':
                            {'RequiresCondition': 'ra1_soviets_upgrade_stalinium', 'Modifier': '80'},
                        'GrantConditionOnPrerequisite@ra1_soviets_upgrade_stalinium':
                            {'Condition': 'ra1_soviets_upgrade_stalinium', 'Prerequisites': 'ra1_soviets_upgrade_stalinium'},
                    }
                    for trait, value in removed_traits.items():
                        self.assertNotIn(trait, obj)
                        obj[trait] = value
                    def from_obj(key, value):
                        if not isinstance(value, dict):
                            return miniyaml.Node(key, value)
                        return miniyaml.Node(key, value.get('__value', ''), [
                            from_obj(k, v) for k, v in value.items() if k != '__value'])
                    node = from_obj(actor, obj)
                    class MonsterCheckpoint:
                        def resolve(self, name):
                            if name != actor:
                                raise AssertionError(name)
                            return node
                    rules = MonsterCheckpoint()
                self.assertEqual(restore_owned_checkpoint_actor(self, rules, 'soviet', actor),
                                 expected)

    def test_aa_sibling_suffix_is_retained(self):
        for old in ('BTRMachineGun_AA', 'BTRTeslaMachineGun_AA',
                    'BTRTeslaMachineGunArc_AA', 'FLAK-23-AA'):
            self.assertTrue(self.names[old].endswith('_AA'))


if __name__ == '__main__':
    unittest.main()
