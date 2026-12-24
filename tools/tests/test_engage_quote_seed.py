"""S11 ENGAGE-QUOTE commit 1: the one-time, per-scope, idempotent seed of army.engage_line_permille from the superseded tl.engage_line_permille.

Design pending/S11_ENGAGE_QUOTE_DESIGN_01.md (164e6f17); Fable R_S11_ENGAGE_QUOTE_DESIGN_01_164E6F17_01: C1 (every scope, idempotent, old entries untouched),
C2 (commit 1 renames only the F1d key), O1 (seed, no aliases). Run: python tools/tests/test_engage_quote_seed.py
"""
import json
import os
import re
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import fit_learn_all as f  # noqa: E402
import sys as _sys
_sys.path.insert(0, __import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fitter_receipt import receipt_for  # noqa: E402

REGISTRY = os.path.join(HERE, "..", "ai", "learnables.yaml")
NEW, OLD, CRAWL = "army.engage_line_permille", "tl.engage_line_permille", "crawl.contest_line_permille"


READER_RENAMES = {
    "bb.crawl_minimum_gain": ("CrawlMinimumGain",),
    "bb.crawl_loss_memory": ("CrawlLossMemory",),
    "bb.crawl_loss_radius": ("CrawlLossRadius",),
    "bb.crawl_rank_visits": ("CrawlRankVisits",),
    "bb.place_anywhere_cells_per_tick": ("PlaceAnywhereCellsPerTick",),
    "ref.siteless_hold_ticks": ("RefinerySitelessHoldTicks",),
}


def axes(global_, own=None, enemy=None, style=None):
    a = f.Axes()
    a.global_ = global_
    a.own, a.enemy, a.style = dict(own or {}), dict(enemy or {}), dict(style or {})
    return a


def registry_rows():
    text = open(REGISTRY, encoding="utf-8-sig").read().replace("\r\n", "\n")
    rows = {}
    for m in re.finditer(r"(?m)^    ([A-Za-z0-9_.]+):\n((?:        .*\n)+)", text):
        rows[m.group(1)] = m.group(2)
    return rows


class Seed(unittest.TestCase):
    def old_table(self):
        t = f.Table()
        t.personalities["any"] = {OLD: axes(1180, {"gdi": 1240, "nod": 990}, {"allies": 1300}, {"boom": 1050}), "k": axes(900)}
        t.personalities["rush"] = {OLD: axes(1300, {"soviet": 1400})}
        t.personalities["turtle"] = {"k": axes(1100)}
        t.applied = {"g1|any|" + OLD, "g1|rush|" + OLD}
        return t

    def test_every_scope_of_every_personality_is_copied_and_the_old_entries_are_untouched(self):
        t = self.old_table()
        before = f.write_text(t)
        copied = f.seed_superseded(t)
        new_any, new_rush = t.personalities["any"][NEW], t.personalities["rush"][NEW]
        self.assertEqual((new_any.global_, new_any.own, new_any.enemy, new_any.style), (1180, {"gdi": 1240, "nod": 990}, {"allies": 1300}, {"boom": 1050}),
                         "global, each own faction, each enemy faction and each observed style")
        self.assertEqual((new_rush.global_, new_rush.own), (1300, {"soviet": 1400}), "each own personality keeps its own table")
        self.assertNotIn(NEW, t.personalities["turtle"], "a personality without the old key gets nothing (it starts from the prior, as before)")
        self.assertEqual(copied, 5 + 2)
        self.assertIsNot(new_any, t.personalities["any"][OLD], "a copy, never an alias: the two keys never share one object")
        new_any.own["gdi"] = 1
        self.assertEqual(t.personalities["any"][OLD].own["gdi"], 1240, "the old entry is untouched by later steps of the new key")
        new_any.own["gdi"] = 1240
        after = f.write_text(t)
        for line in before.splitlines():
            self.assertIn(line, after.splitlines(), "every old line is still in the snapshot")

    def test_the_seed_is_idempotent(self):
        t = self.old_table()
        f.seed_superseded(t)
        once = f.write_text(t)
        self.assertEqual(f.seed_superseded(t), 0)
        self.assertEqual(f.write_text(t), once)

    def test_the_evidence_keys_stay_with_the_old_key(self):
        t = self.old_table()
        f.seed_superseded(t)
        self.assertEqual(t.applied, {"g1|any|" + OLD, "g1|rush|" + OLD}, "no Applied key is invented for the new knob: a closed game still replays exactly")

    def test_a_stepped_new_key_keeps_its_values_and_only_gains_the_scopes_it_lacks(self):
        t = f.Table()
        t.personalities["any"] = {OLD: axes(1180, {"gdi": 900, "nod": 800}, {"allies": 1300}, {"boom": 1050}), NEW: axes(1100, {"gdi": 1200})}
        self.assertEqual(f.seed_superseded(t), 3)
        new = t.personalities["any"][NEW]
        self.assertEqual(new.global_, 1100, "its own learned global is kept")
        self.assertEqual(new.own, {"gdi": 1200, "nod": 800}, "its own faction value is kept, the missing one is seeded")
        self.assertEqual((new.enemy, new.style), ({"allies": 1300}, {"boom": 1050}))

    def test_the_first_old_key_wins_and_the_later_ones_fill_only_the_gaps(self):
        # Commit 2 (Frontrunner) puts the crawl key in front; pinned here with an explicit map so commit 1 does not depend on it.
        order = {NEW: (CRAWL, OLD)}
        t = f.Table()
        t.personalities["any"] = {CRAWL: axes(1250, {"gdi": 1260}), OLD: axes(1180, {"gdi": 900, "nod": 800}, None, {"boom": 1050})}
        f.seed_superseded(t, order)
        new = t.personalities["any"][NEW]
        self.assertEqual(new.global_, 1250)
        self.assertEqual(new.own, {"gdi": 1260, "nod": 800})
        self.assertEqual(new.style, {"boom": 1050})
        self.assertEqual(f.seed_superseded(t, order), 0)

    def test_reader_renames_preserve_old_only_axes_and_existing_canonical_values(self):
        for canonical, (legacy,) in READER_RENAMES.items():
            with self.subTest(key=canonical):
                table = f.Table()
                original = axes(1400, {"gdi": 1450}, {"nod": 1600}, {"boom": 1500})
                table.personalities["any"] = {legacy: original}
                table.personalities["rush"] = {legacy: original.clone(), canonical: axes(1250, {"gdi": 1260})}
                f.seed_superseded(table)
                seeded = table.personalities["any"][canonical]
                self.assertEqual((seeded.global_, seeded.own, seeded.enemy, seeded.style),
                                 (1400, {"gdi": 1450}, {"nod": 1600}, {"boom": 1500}))
                kept = table.personalities["rush"][canonical]
                self.assertEqual((kept.global_, kept.own, kept.enemy, kept.style),
                                 (1250, {"gdi": 1260}, {"nod": 1600}, {"boom": 1500}))
                self.assertIs(table.personalities["any"][legacy], original)
                self.assertEqual(original.own, {"gdi": 1450})

    def test_nothing_to_seed_from_changes_nothing(self):
        t = f.Table()
        t.personalities["any"] = {"k": axes(900)}
        self.assertEqual(f.seed_superseded(t), 0)
        self.assertEqual(f.seed_superseded(f.Table()), 0)
        self.assertEqual(list(t.personalities["any"]), ["k"])


class Registry(unittest.TestCase):
    def test_the_seed_map_matches_the_registry_and_reviewed_renames(self):
        rows = registry_rows()
        declared = {}
        for key, body in rows.items():
            m = re.search(r"\n?        seed_from: (.+)\n", "\n" + body)
            if m:
                declared[key] = tuple(x.strip() for x in m.group(1).split(","))
        self.assertEqual(declared, {k: v for k, v in f.SEED_FROM.items()})
        self.assertEqual(f.SEED_FROM, {NEW: (OLD,), **READER_RENAMES})
        # Rank 600 is new. It cannot inherit an unrelated power setting.
        self.assertIn("bb.power_relief_retry_ticks", rows)
        self.assertNotIn("bb.power_relief_retry_ticks", f.SEED_FROM)

    def test_the_new_row_and_the_superseded_rows(self):
        rows = registry_rows()
        new = rows[NEW]
        self.assertIn("        rank: 101\n", new)
        self.assertIn("        bounds: min=1000,max=3000,safety_floor=1000,unit=permille\n", new)
        self.assertIn("        prior: 1220\n", new)
        self.assertIn("        method: learn_all_v1_four_value_geometric_mean\n", new)
        self.assertIn("        state: superseded_by " + NEW + "\n", rows[OLD], "the old row is kept, not deleted")
        self.assertIn("        rank: 99\n", rows[OLD], "rank 99 stays with its row (never reused)")
        self.assertIn("        state: wired_inert_without_provider\n", rows[CRAWL], "C2: the crawl row is still read until commit 2")
        self.assertIn("        rank: 89\n", rows[CRAWL])
        ranks = [re.search(r"        rank: (\d+)\n", b).group(1) for b in rows.values() if re.search(r"        rank: (\d+)\n", b)]
        self.assertEqual(ranks.count("101"), 1)


class Pipeline(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.snap = os.path.join(self.dir.name, "learn_all.yaml")
        open(self.snap, "w", encoding="utf-8", newline="\n").write(
            "BotLearnAll:\n\tVersion: 1\n\tKnob@any__" + OLD + ":\n\t\tGlobal: 1180\n\t\tOwn@gdi: 1240\n\t\tEnemy@nod: 990\n\t\tStyle@boom: 1050\n")

    def tearDown(self):
        self.dir.cleanup()

    def test_the_post_game_step_writes_the_seeded_new_key_beside_the_old_one(self):
        record = {"game_id": "g1", "seq": 1, "seat": "s1", "personality": "rush", "own_faction": "gdi", "main_target": "nod", "main_target_style": "boom",
                  "enemies": [{"faction": "nod", "weight": 1}], "knobs": [{"knob": "wave_role.frontline", "signal": 1.0}]}
        path = os.path.join(self.dir.name, "exp.jsonl")
        open(path, "w", encoding="utf-8").write(json.dumps(record) + "\n")
        self.assertEqual(f.main(["--exposures", path, "--snapshot", self.snap, "--receipt", receipt_for([path])],
                                test_unregistered_knobs=("wave_role.frontline",)), 0)
        t = f.parse_text(open(self.snap, encoding="utf-8").read())
        old, new = t.personalities["any"][OLD], t.personalities["any"][NEW]
        self.assertEqual((new.global_, new.own, new.enemy, new.style), (1180, {"gdi": 1240}, {"nod": 990}, {"boom": 1050}))
        self.assertEqual((old.global_, old.own, old.enemy, old.style), (1180, {"gdi": 1240}, {"nod": 990}, {"boom": 1050}), "the old key is kept as it was")


if __name__ == "__main__":
    unittest.main()
