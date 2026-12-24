"""Non-count checks split out of test_increment_restraint_budget_def_lane_02.py.

RestraintBudgetTests::test_reviewed_catalogue_covers_every_group keeps the count pin and stays deselected
by node ID. The checks below are the same statements in the same order, minus the count line, and run here.
"""
import pathlib
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/ai"))
import apply_increment_switches as switches


class RestraintBudgetSplitTests(unittest.TestCase):
    def test_catalogue_non_count_checks_hold(self):
        _, groups, _ = switches.load_spec(switches.SPEC)
        classes = switches.load_effect_classes(switches.SPEC, groups)
        self.assertEqual(classes["def_lane_local_01"], "restraint")
        self.assertEqual(classes["power_target_guard"], "restraint")
        self.assertEqual(classes["ref_learn"], "restraint")
        self.assertEqual(classes["TF4_turtle_fallback_expiry"], "restraint")
        self.assertEqual(classes["BP_squad_desire"], "restraint")
        self.assertEqual(classes["AE_army_first"], "restraint")
        self.assertEqual(classes["BT_expansion_prebuild"], "restraint")
        self.assertEqual(classes["BV_m13_liveness"], "restraint")
        self.assertEqual(classes["CB_frontier_observe"], "neutral")
        self.assertEqual(classes["BR_learn_fight"], "restraint")
        self.assertEqual(classes["CD_stalemate_breaker"], "restraint")
        self.assertEqual(classes["CF_agg_core"], "restraint")
        _, _, needs = switches.load_spec(switches.SPEC)
        self.assertEqual(needs["CF_agg_core"], ["CD_stalemate_breaker"])
        self.assertEqual(groups["CF_agg_core"], {"SquadManagerBotModuleCA": {"AggressionEnabled": "true"}})
        self.assertEqual(classes["CE_botpassive_diagnostics"], "neutral")
        self.assertEqual(classes["CG_agg_team"], "capability")
        self.assertEqual(classes["CH_retreat_rally"], "restraint")
        self.assertEqual(needs["CH_retreat_rally"], ["CG_agg_team", "CF_agg_core"])
        self.assertEqual(groups["CH_retreat_rally"], {"SquadManagerBotModuleCA": {"RetreatRallyEnabled": "true"}})
        self.assertEqual(classes["CI_refinery_stall_fix"], "capability")
        self.assertEqual(needs.get("CI_refinery_stall_fix", []), [])
        self.assertEqual(groups["CI_refinery_stall_fix"], {"ExpansionPlannerBotModule": {"RefineryFallbackForceAfterTicks": "1500"}})
        self.assertEqual(classes["R2X_mobile_static_ratio"], "restraint")
        self.assertEqual(needs.get("R2X_mobile_static_ratio", []), [])
        self.assertEqual(groups["R2X_mobile_static_ratio"], {"BaseBuilderBotModuleCA": {"MobileStaticRatioEnabled": "true"}})
