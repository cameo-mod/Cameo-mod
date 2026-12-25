"""A ``-Key`` line in a second definition must remove what the first one inherits (MiniYaml.cs MergePartial, ResolveInherits)."""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "audit"))
from miniyaml import Ruleset  # noqa: E402

A = """^Base:
	Health:
		HP: 100
	Warhead@Extra: AreaDamage
		Damage: 4000
	Warhead@Main: SpreadDamage
		Damage: 600

unit:
	Inherits: ^Base
	Health:
		HP: 200
"""
B = """unit:
	-Warhead@Extra:
	Warhead@Main:
		Damage: 700

again:
	Inherits: ^Base
	-Health:
	Health:
		HP: 5
"""


def ruleset(*texts):
    rs = Ruleset.__new__(Ruleset)
    with tempfile.TemporaryDirectory() as d:
        paths = []
        for i, t in enumerate(texts):
            p = pathlib.Path(d) / f"{i}.yaml"
            p.write_text(t, encoding="utf-8")
            paths.append(p)
        rs.actors = Ruleset._merge_files(paths)
    rs.weapons, rs._actor_ci, rs._weapon_ci, rs._resolve_cache = {}, {k.lower(): k for k in rs.actors}, {}, {}
    return rs


class Removals(unittest.TestCase):
    def test_removal_in_second_definition(self):
        keys = {c.key: c for c in ruleset(A, B).resolve("unit").children}
        self.assertNotIn("Warhead@Extra", keys)
        self.assertEqual(keys["Warhead@Main"].get("Damage"), "700")
        self.assertEqual(keys["Warhead@Main"].value, "SpreadDamage")
        self.assertEqual(keys["Health"].get("HP"), "200")

    def test_remove_then_add(self):
        again = ruleset(A, B).resolve("again")
        self.assertEqual([c.get("HP") for c in again.children if c.key == "Health"], ["5"])

    def test_parent_is_untouched(self):
        self.assertIn("Warhead@Extra", [c.key for c in ruleset(A, B).resolve("^Base").children])


if __name__ == "__main__":
    unittest.main()
