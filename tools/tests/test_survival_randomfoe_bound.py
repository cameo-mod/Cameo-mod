"""CP121: survival.oramap RandomFoe must be able to pick the last available foe.

Utils.RandomInteger(low, high) is upper-exclusive (engine UtilsGlobal.cs: low <= x < high; it returns low
when high <= low), so a draw over `n` candidates needs `#available + 1` as its high bound.
Only the RandomFoe site is covered. Other skip-last sites are post-playtest.
"""

from __future__ import annotations

import pathlib
import re
import unittest
import zipfile

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
SURVIVAL = REPO_ROOT / "mods" / "cameo" / "maps" / "survival.oramap"


def random_foe_body() -> str:
    script = zipfile.ZipFile(SURVIVAL).read("script.lua").decode("utf-8")
    match = re.search(r"^RandomFoe = function\(\)\n(.*?)^end$", script, re.S | re.M)
    assert match, "RandomFoe definition not found in survival.oramap script.lua"
    return match.group(1)


def engine_random_integer_values(low: int, high: int) -> set[int]:
    """Every value UtilsGlobal.RandomInteger(low, high) can return: low <= x < high, or low when high <= low."""
    return {low} if high <= low else set(range(low, high))


class SurvivalRandomFoeBoundTest(unittest.TestCase):
    def test_draw_uses_an_exclusive_upper_bound_of_count_plus_one(self) -> None:
        body = random_foe_body()
        self.assertIn("return available[Utils.RandomInteger(1, #available + 1)]", body)
        self.assertNotIn("Utils.RandomInteger(1, #available)]", body)

    def test_empty_guard_is_kept(self) -> None:
        self.assertIn("if #available == 0 then return nil end", random_foe_body())

    def test_every_candidate_is_reachable_for_every_count(self) -> None:
        # Model of the bound the script passes: high = n + 1. The pre-fix bound (high = n) misses index n for n >= 2.
        for n in range(1, 9):
            self.assertEqual(set(range(1, n + 1)), engine_random_integer_values(1, n + 1))
        self.assertNotIn(2, engine_random_integer_values(1, 2))  # documents the old bug for n = 2


if __name__ == "__main__":
    unittest.main()
