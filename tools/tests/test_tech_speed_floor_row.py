"""Pinned: the tech-contest escort speed floor row (TECH-CONTEST-01 S4c, Leader ruling 12-09).

Read-only checks on tools/ai/learnables.yaml. The floor is a learned knob with prior 100, so the dog
qualifies on RA1 and RA2 Soviets. Unbuilt: this test only reads the registry text."""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
REGISTRY = ROOT / 'tools' / 'ai' / 'learnables.yaml'
KEY = 'tech_contest.escort_speed_floor'
ALLOWED_SCOPES = {
    'faction', 'matchup', 'doctrine', 'temperament', 'map_feature_vector', 'squad_type', 'unit_role',
    'enemy_role', 'range_band', 'phase', 'threat_role', 'target_class', 'power_type', 'starting_temperament',
    'distance_band',
}


def registry_text():
    return REGISTRY.read_text(encoding='utf-8')


def row_fields(text, key):
    match = re.search(r'(?m)^    ' + re.escape(key) + r':\n((?:        .*\n)+)', text)
    if match is None:
        return None
    fields = {}
    for line in match.group(1).splitlines():
        name, _, value = line.strip().partition(':')
        fields[name] = value.strip()
    return fields


class TechSpeedFloorRowTest(unittest.TestCase):
    def setUp(self):
        self.text = registry_text()
        self.row = row_fields(self.text, KEY)

    def test_row_exists_with_the_learned_knob(self):
        self.assertIsNotNone(self.row, f'{KEY} is not registered')
        self.assertEqual(self.row['knob'], 'TechEscortSpeedFloor')

    def test_seed_is_100_and_inside_bounds(self):
        self.assertEqual(self.row['prior'], '100', 'the seed must be 100 so the dog qualifies on RA1 and RA2 Soviets')
        bounds = dict(part.split('=', 1) for part in self.row['bounds'].split(',') if '=' in part)
        low, high, floor = int(bounds['min']), int(bounds['max']), int(bounds['safety_floor'])
        self.assertLessEqual(low, floor)
        self.assertLessEqual(floor, 100)
        self.assertLessEqual(100, high)
        self.assertEqual(bounds['unit'], 'speed_units')

    def test_rank_77_is_used_once_and_is_this_row(self):
        ranks = re.findall(r'(?m)^        rank: (\d+)$', self.text)
        self.assertEqual(ranks.count('77'), 1, 'rank 77 must belong to exactly one row')
        self.assertEqual(self.row['rank'], '77')

    def test_scopes_switch_and_state_follow_the_registry_rules(self):
        scopes = set(self.row['scope_keys'].split(','))
        self.assertLessEqual(scopes, ALLOWED_SCOPES)
        self.assertEqual(self.row['switch'], 'unscheduled', 'the row is not wired to a switch yet')
        self.assertEqual(self.row['state'], 'wired_inert_without_provider')

    def test_header_no_longer_claims_values_are_frozen_at_match_start(self):
        header = chr(10).join(line for line in self.text.splitlines()[:6] if line.startswith('#'))
        self.assertNotIn('frozen at match start', header, 'the runtime learner adjusts rows game by game (DESIGNER RULE)')
        self.assertIn('LearnAllBotModule', header)

    def test_owner_points_at_the_pure_selection(self):
        self.assertRegex(self.row['owner'], r'\.cs:[A-Za-z_]')
        self.assertIn('TechContestRules', self.row['owner'])


if __name__ == '__main__':
    unittest.main()
