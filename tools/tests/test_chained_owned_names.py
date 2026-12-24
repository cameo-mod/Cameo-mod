"""All-trait, descendant and fragment ownership closures retain all payloads."""
import copy
import json
import unittest
from test_closed_remaining_names import ROOT, Ruleset, digest, node_to_obj, ordered, restore
from reviewed_weapon_history import restore_asian_diplomacy_token
from weapon_name_map_checks import assert_no_old_weapon_names, assert_owned_weapon_consumers, assert_owned_dependency_consumers
from owned_weapon_history import restore_reviewed_wall_exclusion
from unified_balance_view import WithoutUnifiedBalance

# MAD-DEFENSE-01 (USER 2026-12-22: the M.A.D. Tank hits all buildings and walls) is a reviewed change to one pinned weapon. The pin keeps the old
# values: each of the four changed ValidTargets must hold exactly the new value and is set back before hashing. Everything else stays pinned.
MAD_WARHEAD_TARGETS = ('MADTank, Structure, Building, Defense, wall', 'MADTank, Building')
MAD_REVIEWED_TARGETS = {
    None: ('Structure, Building, Defense, wall', 'Building'),
    'Warhead@Damage': MAD_WARHEAD_TARGETS,
    'Warhead@Nuclear_Super': MAD_WARHEAD_TARGETS,
    'Warhead@Nuclear_Super_Percentage': MAD_WARHEAD_TARGETS,
}


class ChainedOwnedNamesTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.before = json.loads((ROOT / 'tools/tests/fixtures/chained_owned_names_20260910_build2_l3.json').read_text())
        cls.rules = WithoutUnifiedBalance(ROOT)
        cls.mapping = {old: new for route in cls.before['routes'].values() for old, new in route.items()}
        cls.reverse = {new: old for old, new in cls.mapping.items()}

    def as_pinned(self, old, payload):
        """The resolved dict or ordered list of one weapon with the reviewed values set back."""
        if old != 'MADTankDetonate':
            return payload
        payload = copy.deepcopy(payload)
        for warhead, (now, pinned) in MAD_REVIEWED_TARGETS.items():
            if isinstance(payload, dict):
                node = payload if warhead is None else payload[warhead]
                self.assertEqual(node['ValidTargets'], now, warhead)
                node['ValidTargets'] = pinned
            else:
                nodes = payload if warhead is None else next(n for n in payload if n[0] == warhead)[2]
                targets = [n for n in nodes if n[0] == 'ValidTargets']
                self.assertEqual([n[1] for n in targets], [now], warhead)
                targets[0][1] = pinned
        return payload

    def test_ninety_raw_resolved_and_ordered_payloads_are_exact(self):
        self.assertEqual(len(self.mapping), 90)
        self.assertEqual(len(self.reverse), 90)
        for old, new in self.mapping.items():
            self.assertNotIn(old, self.rules.weapons)
            resolved = self.rules.resolve_weapon(new)
            payload = self.as_pinned(old, restore(node_to_obj(resolved), self.reverse))
            self.assertEqual(digest(payload), self.before['all_weapon_hashes'][old], new)
            for key, node in [('raw_ordered_hashes', self.rules.weapon(new)), ('resolved_ordered_hashes', resolved)]:
                payload = self.as_pinned(old, restore([ordered(c) for c in node.children], self.reverse))
                self.assertEqual(digest(payload), self.before[key][old], new)

    def test_complete_actors_and_all_consumer_routes_are_exact(self):
        for actor, expected in self.before['all_actor_hashes'].items():
            self.assertEqual(digest(restore(restore_asian_diplomacy_token(self, restore_reviewed_wall_exclusion(self, node_to_obj(self.rules.resolve(actor)))), self.reverse)), expected, actor)
        assert_owned_weapon_consumers(self, self.rules, self.before['routes'])
        assert_owned_dependency_consumers(self, self.rules, self.before['routes'])

    def test_map_closure(self):
        assert_no_old_weapon_names(self, ROOT, self.mapping)


if __name__ == '__main__':
    unittest.main()
