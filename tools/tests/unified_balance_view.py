"""The rules without mods/cameo/rules/unified_balance.yaml, for the whole-unit comparisons.

Those tests check that renames and ownership changes altered nothing else, by comparing complete resolved units with fingerprints taken before them.
The unified balance changes prices, health, shields and healing on purpose, so they look at the units without it, as reviewed_weapon_history.py looks past
reviewed changes. No stored fingerprint is rewritten. The new numbers themselves are pinned by the tests that name single values.
"""
from miniyaml import Ruleset


class WithoutUnifiedBalance(Ruleset):
    @staticmethod
    def _merge_files(paths):
        return Ruleset._merge_files([path for path in paths if path.name != 'unified_balance.yaml'])
