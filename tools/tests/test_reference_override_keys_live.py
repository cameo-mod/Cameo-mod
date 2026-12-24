"""REF-ASSIGN-REGEN-01: actor renames must reach the reference assigner's hand tables.

The #484 rename (ra1_allies: strip the redundant 'allied') renamed the committed
`reference_assignment.json` by text substitution but left five keys of
`assign_references.REFERENCE_OVERRIDES` on the old ids. A regeneration then wrote phantom rows
for actors that no longer exist (`ra1_allies_alliedaagun`, ...) and the renamed real actors lost
their maintainer-ruled references. These pins catch the next rename that misses either side.
"""

from __future__ import annotations

import json
import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "balance"))
import assign_references as ar  # noqa: E402


class ReferenceOverrideKeysLiveTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.ledger = ar.ledger()

    def test_every_override_names_a_live_actor(self):
        stale = sorted({actor for actor, _source in ar.REFERENCE_OVERRIDES if actor not in self.ledger})
        self.assertEqual(stale, [], f"REFERENCE_OVERRIDES keys that are not ledger actors (a missed rename?): {stale}")

    def test_the_committed_assignment_names_only_live_actors(self):
        doc = json.loads((ROOT / "docs" / "balance" / "derived" / "reference_assignment.json").read_text(encoding="utf-8"))
        for section in ("assignment", "chassis_only"):
            stale = sorted(actor for actor in doc[section] if actor not in self.ledger)
            self.assertEqual(stale, [], f"{section} rows for actors that are not ledger actors: {stale}")


if __name__ == "__main__":
    unittest.main()
