"""Current lookup migrations retain historical fixtures and exact payloads."""
import json
import unittest
from test_closed_remaining_names import ROOT, Ruleset, digest, node_to_obj, ordered, restore
from weapon_name_map_checks import assert_no_old_weapon_names, assert_owned_weapon_consumers
from owned_weapon_history import restore_reviewed_katyusha_name, restore_reviewed_wall_exclusion
from reviewed_weapon_history import restore_asian_diplomacy_token
from unified_balance_view import WithoutUnifiedBalance


OLD_ACTOR = 'ra1_soviets_v1rockettruck'
LIVE_ACTOR = 'ra1_soviets_katyusha'
OLD_WEAPON = 'ra1_soviets_v1rockettruck_v1rocketsthermobaric'
LIVE_WEAPON = 'ra1_soviets_katyusha_v1rocketsthermobaric'


class LookupOwnedNamesTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.before = json.loads((ROOT / 'tools/tests/fixtures/test_lookup_owned_names_20260910_build2_l3.json').read_text())
        cls.rules = WithoutUnifiedBalance(ROOT)
        cls.mapping = {old: new for route in cls.before['routes'].values() for old, new in route.items()}
        cls.reverse = {new: old for old, new in cls.mapping.items()}
        cls.reverse[LIVE_WEAPON] = cls.reverse.pop(OLD_WEAPON)
        later = json.loads((ROOT / 'tools/tests/fixtures/converter_owned_names_20260910.json').read_text())
        cls.later_reverse = {new: old for route in later['routes'].values() for old, new in route.items()}

    def test_twenty_nine_raw_resolved_and_ordered_payloads_are_exact(self):
        self.assertEqual(len(self.mapping), 29)
        self.assertEqual(len(self.reverse), 29)
        self.assertNotIn(OLD_WEAPON, self.rules.weapons)
        for old, introduced in self.mapping.items():
            new = LIVE_WEAPON if introduced == OLD_WEAPON else introduced
            self.assertNotIn(old, self.rules.weapons)
            resolved = self.rules.resolve_weapon(new)
            self.assertIsNotNone(resolved, new)
            self.assertEqual(digest(restore(node_to_obj(resolved), self.reverse)), self.before['all_weapon_hashes'][old], new)
            for key, node in [('raw_ordered_hashes', self.rules.weapon(new)), ('resolved_ordered_hashes', resolved)]:
                self.assertEqual(digest(restore(restore([ordered(c) for c in node.children], self.later_reverse), self.reverse)), self.before[key][old], new)

    def test_complete_actors_and_all_consumer_routes_are_exact(self):
        self.assertNotIn(OLD_ACTOR, self.rules.actors)
        for actor, expected in self.before['all_actor_hashes'].items():
            current = LIVE_ACTOR if actor == OLD_ACTOR else actor
            node = self.rules.resolve(current)
            self.assertIsNotNone(node, current)
            obj = restore_reviewed_katyusha_name(self, current, restore_asian_diplomacy_token(self, node_to_obj(node)))
            if current == LIVE_ACTOR:
                self.assertEqual(obj.pop('ReplacedInQueue'), {'Actors': 'ra1_soviets_grad'})
            obj = restore_reviewed_wall_exclusion(self, obj)
            self.assertEqual(digest(restore(restore(obj, self.later_reverse), self.reverse)), expected, current)

        current_routes = dict(self.before['routes'])
        self.assertEqual(current_routes.pop(OLD_ACTOR), {'v1rocketsThermobaric': OLD_WEAPON})
        current_routes[LIVE_ACTOR] = {'v1rocketsThermobaric': LIVE_WEAPON}
        assert_owned_weapon_consumers(self, self.rules, current_routes)
        assert_no_old_weapon_names(self, ROOT, (OLD_WEAPON,))

    def test_map_closure_and_synthetic_namespace_preservation(self):
        assert_no_old_weapon_names(self, ROOT, self.mapping)
        # This fixture is a synthetic parser test, not a live weapon lookup.
        self.assertIn('GDIPredatorBlueLaser:', (ROOT / 'tools/tests/test_audit_recent_changes.py').read_text())


if __name__ == '__main__':
    unittest.main()
