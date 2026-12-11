"""CENSUS-ONE-SOURCE-01 S1: the generated bot census file.

Serializer checks run in milliseconds. The freshness check recomputes the census
from mods/cameo (a full resolved-tree scan) and must equal the committed file,
byte for byte. A missing file is a failure, not a skip: in DEV the bot must not
load without its census (design section 4).
"""

from __future__ import annotations

import hashlib
import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/balance"))

import census_document as cd  # noqa: E402


def _sample() -> dict:
    return {
        "ArmorCensus": {"Flak": 52, "None": 333},
        "ArmorWeights": {"Flak": 0.1, "None": 0.30000000000000004},
        "ShieldDamageShare": 0.0,
        "ShieldVersusMean": 1.0,
        "HpByMacro": {"Infantry": 100},
        "MedianWeaponRange": 6000.0,
    }


class SerializerTest(unittest.TestCase):
    def test_floats_round_trip_exactly(self):
        for value in (0.1, 0.30000000000000004, 1e-17, 6000.0, 2.5e-300):
            text = cd.to_text(dict(_sample(), ShieldDamageShare=value))
            line = next(l for l in text.splitlines() if l.startswith("ShieldDamageShare:"))
            self.assertEqual(float(line.split(": ", 1)[1]), value)

    def test_output_is_deterministic(self):
        self.assertEqual(cd.to_text(_sample()), cd.to_text(_sample()))

    def test_keys_are_sorted_and_tab_indented(self):
        text = cd.to_text(_sample())
        self.assertLess(text.index("\tFlak:"), text.index("\tNone:"))
        self.assertIn("\tNone: 333\n", text)
        self.assertNotIn("    ", text)

    def test_line_endings_are_lf(self):
        self.assertNotIn("\r", cd.to_text(_sample()))

    def test_digest_is_sha256_of_the_body(self):
        text = cd.to_text(_sample())
        body, _, tail = text.rpartition("GeneratedFrom: ")
        self.assertEqual(tail.strip(), hashlib.sha256(body.encode("utf-8")).hexdigest())

    def test_missing_section_is_rejected(self):
        doc = _sample()
        del doc["HpByMacro"]
        with self.assertRaises(ValueError):
            cd.to_text(doc)

    def test_unsafe_key_is_rejected(self):
        doc = _sample()
        doc["ArmorCensus"] = {"Bad:Key": 1}
        with self.assertRaises(ValueError):
            cd.to_text(doc)


class FreshnessTest(unittest.TestCase):
    def test_committed_file_matches_a_fresh_computation(self):
        self.assertTrue(cd.CENSUS_YAML.exists(),
                        f"missing {cd.CENSUS_YAML.relative_to(ROOT).as_posix()}: run extract_stats.py")
        committed = cd.CENSUS_YAML.read_text(encoding="utf-8")
        fresh = cd.to_text(cd.census_document())
        self.assertEqual(committed, fresh,
                         "the bot census is stale: re-run extract_stats.py and commit the file")


if __name__ == "__main__":
    unittest.main()
