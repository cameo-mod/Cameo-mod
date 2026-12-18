"""PROD-TRANSFER-01: the catalogue flags unmapped disable/replace pairs for every faction.

Checks (see tools/ai/prod_swap_catalogue.py): every UNMAPPED row is allow-listed with a reason,
no allow-list entry is stale, declared replacements exist and share the queue, declared pairs are
mutually exclusive (or listed), the row count does not drop, and the RA1 Soviet declarations match
pending/PROD_TRANSFER_01_DESIGN_FABLE_01.md section 4 (with the upgrade-token tesla rule).
PROD-TRANSFER-02 (fix-forward): the role-template tiebreak (USER content list 01 item 1), the
Naxis and high-elven declarations, token gaps, and the buildable_together staleness check.
"""
from __future__ import annotations

import pathlib
import sys
import unittest

import _bootstrap  # noqa: F401 — sys.path side effect (tools/audit)

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "ai"))

import miniyaml  # noqa: E402
import prod_swap_catalogue as cat  # noqa: E402

SOVIET_DECLARED = {
    "ra1_soviets_rifleinfantry": ["ra1_soviets_ak47conscript"],
    "ra1_soviets_grenadier": ["ra1_soviets_ak47conscript"],
    "ra1_soviets_rocketsoldier": ["ra1_soviets_dragunovantimaterialsniper", "ra1_soviets_firerocketsoldier"],
    "ra1_soviets_mammothtank": ["ra1_soviets_siegemammothtank"],
    "ra1_soviets_katyusha": ["ra1_soviets_grad"],
    "ra1_soviets_v2rocketlauncher": ["ra1_soviets_nuclearv2launcher"],
    "ra1_soviets_oretruck": ["ra1_soviets_heavyindustrialminer"],
    "ra1_soviets_teslatank": ["ra1_soviets_heatraytank"],
    "ra1_soviets_warfactory": ["ra1_soviets_largefactory"],
    "ra1_soviets_airfield": ["ra1_soviets_largesovietairfield"],
}

NAXIS_DECLARED = {
    "naxis_grille": ["naxis_brummbar"],        # artillery template (ArtilleryTemplate)
    "naxis_hetzer": ["naxis_jagdpanzer"],      # tank destroyer template (TankDestroyerTemplate)
    "naxis_tiger": ["naxis_kingtigerheavytank"],  # battle tank template (MainBattleTankTemplate)
}


class CatalogueTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.allow = cat.load_allow()
        cls.rs = miniyaml.Ruleset(ROOT)
        cls.info = cat._info(cls.rs)
        cls.rows, cls.problems = cat.analyse(cls.rs, cls.info)
        cls.by_actor = {r["actor"]: r for r in cls.rows}

    def test_every_unmapped_row_is_allow_listed_with_a_reason(self):
        unmapped = {r["actor"] for r in self.rows if r["result"] == "UNMAPPED"}
        listed = set(self.allow["unmapped"])
        self.assertEqual(sorted(unmapped - listed), [], "UNMAPPED rows not allow-listed")
        for name in listed:
            self.assertTrue(self.allow["unmapped"][name].strip(), name)

    def test_no_stale_allow_list_entries(self):
        unmapped = {r["actor"] for r in self.rows if r["result"] == "UNMAPPED"}
        self.assertEqual(sorted(set(self.allow["unmapped"]) - unmapped), [], "allow-list entries that are no longer UNMAPPED")

    def test_every_role_unique_row_is_declared(self):
        """A row the tiebreak answers must be declared, so the engine does not have to guess."""
        self.assertEqual([r["actor"] for r in self.rows if r["result"] == "role-unique"], [])

    def test_declared_replacements_exist_and_share_the_queue(self):
        self.assertEqual([p for p in self.problems if p[0].startswith("declared-")], [])

    def test_declared_pairs_are_mutually_exclusive_or_listed(self):
        allowed = {frozenset((a, b)) for a, b, _ in self.allow["exclusive_pairs"]}
        allowed |= {frozenset(e["pair"]) for e in self.allow.get("buildable_together", [])}
        bad = [p for p in cat.analyse_pairs(self.rs, self.info) if frozenset((p[1], p[2])) not in allowed]
        self.assertEqual(bad, [], "declared replacements that can be buildable together")

    def test_buildable_together_entries_are_live(self):
        """An entry must name a declaring owner whose declared list holds the pair, and the pair must
        still be unseparated; otherwise the entry is stale (Fable N4)."""
        live = {(owner, frozenset((a, b))) for owner, a, b in cat.analyse_pairs(self.rs, self.info)}
        for e in self.allow.get("buildable_together", []):
            owner, pair = e["owner"], frozenset(e["pair"])
            self.assertIn(owner, self.info, f"buildable_together owner {owner} does not exist")
            self.assertTrue(pair <= set(self.info[owner].declared), f"{owner} does not declare {sorted(pair)}")
            self.assertIn((owner, pair), live, f"stale buildable_together entry {owner} {sorted(pair)}")

    def test_row_count_does_not_drop(self):
        self.assertGreaterEqual(len(self.rows), self.allow["min_rows"])

    def test_soviet_declarations_match_the_design(self):
        for actor, expected in SOVIET_DECLARED.items():
            self.assertIn(actor, self.by_actor, actor)
            self.assertEqual(self.by_actor[actor]["declared"], expected, actor)
            self.assertEqual(self.by_actor[actor]["result"], "declared", actor)

    def test_naxis_tank_declarations_follow_the_role_template(self):
        for actor, expected in NAXIS_DECLARED.items():
            self.assertEqual(self.by_actor[actor]["declared"], expected, actor)
            self.assertEqual(self.by_actor[actor]["result"], "declared", actor)

    def test_naxis_assault_is_dead_content(self):
        """~disabled never resolves: the assault tank can never be built, so it never replaces anything."""
        self.assertIn(cat.DEAD_TOKEN, self.info["naxis_assault"].enables)

    def test_high_elven_archer_is_declared_with_the_ranger(self):
        self.assertEqual(self.by_actor["wc2_humans_elvenarcher"]["declared"],
                         ["wc2_humans_elvenranger", "wc2_humans_highelvenarcher"])

    def test_token_gaps_are_resolved_or_allow_listed(self):
        gaps = cat.token_gaps(self.info)
        listed = {(g["actor"], g["token"]) for g in self.allow.get("token_gaps", [])}
        open_gaps = {(g["actor"], g["token"]) for g in gaps if g["resolved"] is None}
        self.assertEqual(sorted(open_gaps - listed), [], "token gaps with no answer, not allow-listed")
        self.assertEqual(sorted(listed - open_gaps), [], "allow-listed token gaps that are no longer open")

    def test_tkm_rifleman_titan_gap_stays_the_open_question(self):
        gap = [g for g in cat.token_gaps(self.info)
               if g["actor"] == "tkm_rifleman" and g["token"] == "tkm_upgrade_titanarsenalupgrade"]
        self.assertEqual(len(gap), 1)
        self.assertIsNone(gap[0]["resolved"])

    def test_tesla_tank_is_disabled_by_the_heat_ray_upgrade(self):
        self.assertEqual(self.by_actor["ra1_soviets_teslatank"]["disables"], ["ra1_soviets_upgrade_heatraytank"])


class TiebreakTest(unittest.TestCase):
    """The tiebreak on synthetic facts: no rule yaml needed."""

    @staticmethod
    def fact(palette, templates=(), enables=(), disables=()):
        f = cat.Facts({"Vehicle"}, set(enables), set(disables), [], palette)
        f.templates = frozenset(templates)
        return f

    def test_dead_candidate_is_never_the_answer(self):
        info = {
            "tank": self.fact("60", ["MBT"], disables=["gen2"]),
            "dead": self.fact("60", ["MBT"], enables=["gen2", cat.DEAD_TOKEN]),
            "live": self.fact("60", ["MBT"], enables=["gen2"]),
        }
        self.assertEqual(cat.tiebreak(info, "tank", ["dead", "live"]), "live")

    def test_one_same_palette_candidate_is_the_answer(self):
        info = {"tank": self.fact("60"), "a": self.fact("60", enables=["t"]), "b": self.fact("1", enables=["t"])}
        self.assertEqual(cat.tiebreak(info, "tank", ["a", "b"]), "a")

    def test_no_same_palette_candidate_gives_no_answer(self):
        info = {"rifle": self.fact("10", ["Scout"]), "a": self.fact("120", ["Melee"]), "b": self.fact("1", ["SF"])}
        self.assertIsNone(cat.tiebreak(info, "rifle", ["a", "b"]))

    def test_template_breaks_a_palette_tie(self):
        info = {
            "grille": self.fact("60", ["Artillery"]),
            "a": self.fact("60", ["MBT"], enables=["t"]),
            "b": self.fact("60", ["Artillery"], enables=["t"]),
            "c": self.fact("60", ["TankDestroyer"], enables=["t"]),
        }
        self.assertEqual(cat.tiebreak(info, "grille", ["a", "b", "c"]), "b")

    def test_two_same_template_candidates_give_no_answer(self):
        info = {
            "tiger": self.fact("60", ["MBT"]),
            "a": self.fact("60", ["MBT"], enables=["t"]),
            "b": self.fact("60", ["MBT"], enables=["t"]),
        }
        self.assertIsNone(cat.tiebreak(info, "tiger", ["a", "b"]))

    def test_actor_without_palette_gets_no_answer(self):
        info = {"x": self.fact(None, ["MBT"]), "a": self.fact(None, ["MBT"], enables=["t"])}
        self.assertIsNone(cat.tiebreak(info, "x", ["a"]))


if __name__ == "__main__":
    unittest.main()
