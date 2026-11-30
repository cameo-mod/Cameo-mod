"""Unit tests for tools/audit/audit_fog_honesty.py — the CP11 §19.5 fog contract (scoped, no name exemptions).

Fixtures are built in memory with miniyaml.Node (key AND value are both required: Node(name, "") — the
CHATGPT_03_VERIFY_01 P1 fix of the proposal's Node(name) helper). Nothing reads the live mods/cameo tree.
"""

from __future__ import annotations

import unittest

import _bootstrap  # noqa: F401  (puts tools/audit on sys.path)
from audit_fog_honesty import fog_contract_failures, may_be_active
from miniyaml import Node

KNOWN = {"genericbot", "classicbot", "hardbot"}
GENERIC = {"genericbot", "hardbot"}
CLASSIC = {"classicbot", "hardbot"}


def module(name: str, **fields) -> Node:
    n = Node(name, "")
    n.children = [Node(k, str(v).lower() if isinstance(v, bool) else str(v)) for k, v in fields.items()]
    return n


def engineer(**over) -> Node:
    f = dict(RequiresCondition="genericbot", FogEngCrate=True, FogRemember=True,
             CheckCaptureTargetsForVisibility=False, CheckRepairTargetsForVisibility=False)
    f.update(over)
    return module("EngineerBotModule", **f)


class MayBeActive(unittest.TestCase):
    def test_empty_scope_is_active(self):
        self.assertTrue(may_be_active("", GENERIC, KNOWN))

    def test_known_names_follow_the_grant(self):
        self.assertTrue(may_be_active("genericbot", GENERIC, KNOWN))
        self.assertFalse(may_be_active("classicbot", GENERIC, KNOWN))

    def test_unknown_name_under_negation_is_reachable(self):
        # the old rule (unknown = true) made `!personality` look unreachable
        self.assertTrue(may_be_active("genericbot && !personality_rush", GENERIC, KNOWN))
        self.assertTrue(may_be_active("genericbot && personality_rush", GENERIC, KNOWN))

    def test_literals_are_constants(self):
        self.assertFalse(may_be_active("false", GENERIC, KNOWN))
        self.assertTrue(may_be_active("true && genericbot", GENERIC, KNOWN))

    def test_numeric_and_comparison_scopes_fail_closed(self):
        # Sol FIX on c30fc6b8: condition counts are integers; a presence-only evaluator must not guess them
        for expr in ("genericbot && stacked > 1", "genericbot != 0", "genericbot == 1", "stacked >= 2", "stacked < 3",
                     "stacked <= 3", "stacked + 1", "-stacked", "1", "genericbot && 2", "a1b && 3c"):
            with self.assertRaises(ValueError, msg=expr):
                may_be_active(expr, GENERIC, KNOWN)

    def test_malformed_scopes_fail_closed(self):
        for expr in ("genericbot &&", "|| genericbot", "(genericbot", "genericbot)", "genericbot genericbot", "!",
                     "()", "genericbot & classicbot", "genericbot | classicbot", "bad-", "x#y"):
            with self.assertRaises(ValueError, msg=expr):
                may_be_active(expr, GENERIC, KNOWN)

    def test_presence_grammar_and_precedence(self):
        self.assertTrue(may_be_active("genericbot || classicbot && false", GENERIC, KNOWN))   # && binds tighter than ||
        self.assertFalse(may_be_active("(classicbot || genericbot) && classicbot", GENERIC, KNOWN))
        self.assertFalse(may_be_active("!!classicbot", GENERIC, KNOWN))
        self.assertTrue(may_be_active("ai-personality.rush@x && genericbot", GENERIC, KNOWN))   # engine mixed chars

    def test_too_many_unknowns_fail_closed(self):
        expr = " || ".join(f"u{i}" for i in range(13))
        with self.assertRaises(ValueError):
            may_be_active(expr, GENERIC, KNOWN)


class FogContract(unittest.TestCase):
    def test_generic_engineer_needs_both_fog_switches(self):
        self.assertEqual(fog_contract_failures(engineer(), "hard", GENERIC, KNOWN), [])
        for k in ("FogEngCrate", "FogRemember"):
            n = engineer()
            n.children_named(k)[0].value = "false"
            self.assertTrue(fog_contract_failures(n, "hard", GENERIC, KNOWN), k)
            n.children_named(k)[0].value = "true"
            self.assertEqual(fog_contract_failures(n, "hard", GENERIC, KNOWN), [])

    def test_generic_engineer_may_not_drop_other_switches(self):
        n = engineer(UseFoggedObservation=False)
        self.assertEqual(fog_contract_failures(n, "hard", GENERIC, KNOWN), ["UseFoggedObservation: false reaches this bot"])

    def test_capture_manager_has_no_name_exemption(self):
        classic = module("CaptureManagerBotModuleCA", RequiresCondition="classicbot", CheckCaptureTargetsForVisibility=False)
        self.assertEqual(fog_contract_failures(classic, "classic", CLASSIC, KNOWN), [])
        self.assertEqual(fog_contract_failures(classic, "hard", GENERIC, KNOWN), [])   # out of generic scope
        classic.children_named("RequiresCondition")[0].value = "classicbot || genericbot"
        self.assertTrue(fog_contract_failures(classic, "hard", GENERIC, KNOWN))

    def test_crate_switch_must_hold_for_every_assignment(self):
        n = module("CratePickupBotModule", RequiresCondition="classicbot || genericbot", SwitchCondition="genericbot",
                   FogEngCrate=True, CheckTargetsForVisibility=False)
        self.assertEqual(fog_contract_failures(n, "hard", GENERIC, KNOWN), [])
        n.children_named("SwitchCondition")[0].value = "genericbot && unknown"
        self.assertTrue(fog_contract_failures(n, "hard", GENERIC, KNOWN))
        n.children_named("SwitchCondition")[0].value = "genericbot"
        n.children_named("FogEngCrate")[0].value = "false"
        self.assertTrue(fog_contract_failures(n, "hard", GENERIC, KNOWN))

    def test_unrelated_module_with_a_false_switch_fails_for_generic(self):
        n = module("SquadManagerBotModuleCA", RequiresCondition="genericbot", CheckTargetsForVisibility=False)
        self.assertEqual(fog_contract_failures(n, "hard", GENERIC, KNOWN), ["CheckTargetsForVisibility: false reaches this bot"])

    def test_classic_reference_is_not_checked(self):
        n = module("SquadManagerBotModuleCA", RequiresCondition="classicbot", CheckTargetsForVisibility=False)
        self.assertEqual(fog_contract_failures(n, "classic", CLASSIC, KNOWN), [])

    def test_complex_scope_fails_closed_only_on_switch_bearing_nodes(self):
        expr = " || ".join(f"u{i}" for i in range(13))
        plain = module("HarvesterBotModuleCA", RequiresCondition=expr)
        self.assertEqual(fog_contract_failures(plain, "hard", GENERIC, KNOWN), [])
        bearing = module("HarvesterBotModuleCA", RequiresCondition=expr, CheckTargetsForVisibility=False)
        self.assertTrue(fog_contract_failures(bearing, "hard", GENERIC, KNOWN)[0].startswith("unresolved visibility scope"))

    def test_numeric_scope_on_a_switch_bearing_node_cannot_silently_pass(self):
        # the Sol regression: `genericbot && stacked > 1` used to be skipped as unreachable
        n = module("SquadManagerBotModuleCA", RequiresCondition="genericbot && stacked > 1", CheckTargetsForVisibility=False)
        f = fog_contract_failures(n, "hard", GENERIC, KNOWN)
        self.assertEqual(len(f), 1)
        self.assertTrue(f[0].startswith("unresolved visibility scope"), f)
        crate = module("CratePickupBotModule", RequiresCondition="genericbot", SwitchCondition="genericbot && stacked > 1",
                       FogEngCrate=True, CheckTargetsForVisibility=False)
        f = fog_contract_failures(crate, "hard", GENERIC, KNOWN)
        self.assertEqual(len(f), 1)
        self.assertTrue(f[0].startswith("unresolved crate SwitchCondition scope"), f)

    def test_removal_node_is_ignored(self):
        n = module("-SquadManagerBotModuleCA", CheckTargetsForVisibility=False)
        self.assertEqual(fog_contract_failures(n, "hard", GENERIC, KNOWN), [])


if __name__ == "__main__":
    unittest.main()
