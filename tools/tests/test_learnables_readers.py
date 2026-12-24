"""Static contract between the learnables registry and production readers."""
from __future__ import annotations

import re
import unittest
from collections import defaultdict

from test_learnables_states import ROOT, registry_entries, state_of


UPGRADE_WEIGHT_KEYS = (
    "ub.upg_role_infantry", "ub.upg_role_vehicle", "ub.upg_role_air",
    "ub.upg_role_naval", "ub.upg_role_defence", "ub.upg_role_harvester",
    "ub.upg_role_building", "ub.upg_effect_firepower", "ub.upg_effect_armour",
    "ub.upg_effect_range", "ub.upg_effect_speed", "ub.upg_effect_reload",
    "ub.upg_effect_cost", "ub.upg_effect_time", "ub.upg_effect_ability",
    "ub.upg_effect_unlock",
)

BUNKER_KEYS = (
    "bunker.crew_share_pct", "bunker.rear_release_ticks", "bunker.hero_path_cells",
)


# These providers consume an artifact, build keys dynamically or translate from an enum.
# Each exception to literal resolver discovery pins its actual read site.
INDIRECT = (
    (UPGRADE_WEIGHT_KEYS,
     tuple(("UnitBuilderBotModuleCA.UpgradeValue.cs", f'"{key}",') for key in UPGRADE_WEIGHT_KEYS)
     + (("UnitBuilderBotModuleCA.UpgradeValue.cs", "RefineryLearn.Resolve(upgradeGateKnobs, UpgradeWeightKeys[i],"),)),
    (BUNKER_KEYS,
     tuple(("GarrisonDefenseBotModule.BunkerManned01.cs", f'BunkerKnob("{key}",') for key in BUNKER_KEYS)
     + (("GarrisonDefenseBotModule.BunkerManned01.cs", "RefineryLearn.Resolve(bunkerKnobs, key, prior, min, max)"),)),
    (("predictor_calibration",), (("EngagementPriorsBotModule.cs", "priors.FactorPermille(delivery, target.Armor)"),)),
    (("effective_unit_value",), (("BotLearnedPriors.cs", "priors.TradePercent("),)),
    (("engage_retreat_threshold",), (("FightThresholdsBotModule.cs", "thresholds.TryRetreatMultPct("),)),
    (("unit_mix",), (("LearnAllBotModule.cs", "table.Find(personality, LearnAllKnobs.WaveRole(role))"),)),
    (("opening_build",), (("BuildOrderKnobsBotModule.cs", 'LoadNested(yaml, "OpeningWeights"'),)),
    (("refinery.target_t1", "refinery.target_t2", "refinery.target_t3"),
     (("ExpansionPlannerBotModule.RefDemand.cs", '$"refinery.target_t{tier}"'),)),
    (("ub.roll.floor",), (("UnitBuilderBotModuleCA.cs", "ResolveRollKnob(UnitRollTable.FloorKey,"),
                          ("UnitRollTable.cs", 'FloorKey = "floor"'))),
    (("ub.roll.fraction",), (("UnitBuilderBotModuleCA.cs", "UnitRollTable.FractionKey(unit.Key)"),
                             ("UnitBuilderBotModuleCA.cs", "ResolveRollKnob(key, knob, prior, 0,"),
                             ("UnitBuilderBotModuleCA.cs", "rollKnobs.TryResolvePermille(knob,"),
                             ("UnitRollTable.cs", '"fraction." + unit'))),
    (("ub.roll.bias",), (("UnitBuilderBotModuleCA.cs", 'ResolveRollKnob("bias." + bias.Key,'),
                         ("UnitBuilderBotModuleCA.cs", 'ResolveRollKnob("biaslate." + bias.Key,'))),
    (("ub.roll.strength",), (("UnitBuilderBotModuleCA.cs", "ResolveRollKnob(UnitRollTable.StrengthKey("),
                             ("UnitRollTable.cs", '"strength." + profile'))),
    (("unit_effect.type",), (("UnitEffectKnobCentre.cs", '"unit_effect." + unitType'),
                             ("UnitEffectKnobCentre.cs", "knobs.TryResolvePermille(Knob(unitType)"))),
    (("bb.prod_headroom_grace_ticks",), (("RefineryLearn.cs", "provider.TryResolvePermille(Key,"),
                                        ("RefineryLearn.cs", "Key = EconStateCA.HeadroomGraceKnob"),
                                        ("EconStateCA.cs", '"bb.prod_headroom_grace_ticks"'),
                                        ("BaseBuilderQueueManagerCA.EconState01.cs", "RefineryLearn.ResolveHeadroomGrace("))),
    (("target.power_weight_permille",), (("PowerTargetCA.cs", 'WeightKnob = "target.power_weight_permille"'),
                                        ("SquadManagerBotModuleCA.PowerTarget.cs",
                                         "RefineryLearn.ResolveShifted(powerTargetKnobs, PowerTargetCA.WeightKnob,"),
                                        ("RefineryLearn.cs", "var scaled = Scale(prior + shift, factor) - shift;"))),
    (("tactics.cycling.withdraw_hp_permille",), (
        ("SquadManagerBotModuleCA.Cycling.cs", 'CyclingKey = "tactics.cycling.withdraw_hp_permille"'),
        ("SquadManagerBotModuleCA.TargetPrio.cs", "TpKnob(CyclingKey,"))),
    (("learn.map.rate", "learn.map.eps"),
     (("learn_council_r.py", "rate_pm=RATE_PM_PRIOR, eps=EPS_PRIOR"),)),
    (("learn.c.h", "learn.c.delta_f", "learn.c.delta_s", "learn.c.delta_e"),
     (("learn_council_bc.py", '"h": C_H_PM, "delta_f": C_DELTA_F, "delta_s": C_DELTA_S, "delta_e": C_DELTA_E'),)),
    (("build_role.eco", "build_role.production", "build_role.tech", "build_role.defence", "build_role.superweapon"),
     (("BuildRoleWeights.cs", '=> "build_role.eco",'), ("BuildRoleWeights.cs", '=> "build_role.production",'),
      ("BuildRoleWeights.cs", '=> "build_role.tech",'), ("BuildRoleWeights.cs", '=> "build_role.defence",'),
      ("BuildRoleWeights.cs", '=> "build_role.superweapon",'), ("BuildRoleWeights.cs", "reader.TryResolvePermille(key,"))),
    (("har.fight_ratio_pct", "har.return_ratio_pct", "har.lead_ticks", "har.contact_horizon_ticks",
      "har.wait_ticks", "har.repair_health_pct", "har.map_age_ticks", "har.max_strikes"),
     (("SquadManagerBotModuleCA.HitAndRun.cs", "RefineryLearn.Resolve(pressureKnobs, key, prior, min, max)"),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.fight_ratio_pct",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.return_ratio_pct",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.lead_ticks",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.contact_horizon_ticks",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.wait_ticks",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.repair_health_pct",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.map_age_ticks",'),
      ("SquadManagerBotModuleCA.HitAndRun.cs", 'ReadHar("har.max_strikes",'))),
    (("busy.min_share_permille", "busy.min_value", "busy.max_age_ticks", "busy.contact_share_pct",
      "busy.hold_ticks", "busy.contact_cells"),
     (("ArmyBusySnapshot.cs", "RefineryLearn.Resolve(knobs, key, prior, min, max)"),
      ("ArmyBusySnapshot.cs", 'Read("busy.min_share_permille",'),
      ("ArmyBusySnapshot.cs", 'Read("busy.min_value",'),
      ("ArmyBusySnapshot.cs", 'Read("busy.max_age_ticks",'),
      ("ArmyBusySnapshot.cs", 'Read("busy.contact_share_pct",'),
      ("ArmyBusySnapshot.cs", 'Read("busy.hold_ticks",'),
      ("ArmyBusySnapshot.cs", 'Read("busy.contact_cells",'))),
)

RAID = {
    "raid.lost_recon": "LostRecon",
    "raid.move_refresh": "MoveRefresh",
    "raid.req_margin": "ReqMargin",
    "raid.recon_radius": "ReconRadius",
    "raid.incident_loss": "IncidentLoss",
    "raid.incident_window": "IncidentWindow",
    "raid.incident_decay": "IncidentDecay",
    "raid.waypoint_spacing": "WaypointSpacing",
    "raid.defence_radius": "DefenceRadius",
}

# Frozen declarations with no learned-key reader in this tree.
NO_READER = {
    "arb.cover_floor_milli", "arb.cover_decay_ticks", "arb.exit_share_milli",
    "arb.bar_decay_ticks", "arb.bar_floor_milli", "attack_openings.endpoint_unknown_loss_permille",
    # These only expose a named declaration or use a fixed trait value.
    "tech_contest.escort_speed_floor", "prot.engage_min_milli", "prot.min_commit_units",
    "prot.keep_milli", "clear_plan.wait_ticks",
}

KEY_FIXES = {
    "bb.crawl_minimum_gain", "bb.crawl_loss_memory", "bb.crawl_loss_radius", "bb.crawl_rank_visits",
    "bb.place_anywhere_cells_per_tick", "ref.siteless_hold_ticks",
}

COMMENT = re.compile(r"/\*.*?\*/|//[^\r\n]*", re.S)
TYPE = re.compile(r"^\t *(?:(?:public|internal|static|abstract|sealed|partial|readonly|record)\s+)*"
                  r"(?:class|struct)\s+(\w+)", re.M)
CONSTANT = re.compile(r'\bconst\s+string\s+(\w+)\s*=\s*"([\w.]+)"\s*;')
READER = re.compile(
    r"(?:\b(?:TryResolvePermille|EstimateKnob|AllKnob|FlankKnob|Knob|TeamLeadRaiderKnob|"
    r"ResolveBomberKnob|RaidGateKnob|PressureEarlyKnob|FireKnob|TeamPushSyncKnob|TpKnob|"
    r"ResolveTacticalJumpKnob|Weight)\(\s*|\bRefineryLearn\.Resolve\([^,;{}]+,\s*)"
    r'(?:"([\w.]+)"|((?:\w+\.)?\w+))(?=\s*[,)])'
)


def owner_at(types, index):
    return next((name for offset, name in reversed(types) if offset < index), None)


class LearnableReaderSourceTest(unittest.TestCase):
    def test_non_planned_rows_have_a_reader_or_named_frozen_exception(self):
        codes = {}
        for module in ("OpenRA.Mods.CA", "OpenRA.Mods.Cameo", "OpenRA.Mods.Fransbot"):
            for path in (ROOT / module / "Traits").rglob("*.cs"):
                codes[path] = COMMENT.sub("", path.read_text(encoding="utf-8-sig"))
        by_name = {path.name: code for path, code in codes.items()}
        for name in ("learn_council_r.py", "learn_council_bc.py"):
            by_name[name] = (ROOT / "tools" / "ai" / name).read_text(encoding="utf-8")

        types = {path: [(m.start(), m[1]) for m in TYPE.finditer(code)] for path, code in codes.items()}
        constants = defaultdict(set)
        for path, code in codes.items():
            for match in CONSTANT.finditer(code):
                symbol, value = match.groups()
                constants[path, symbol].add(value)
                constants[owner_at(types[path], match.start()), symbol].add(value)

        direct = set()
        for path, code in codes.items():
            for match in READER.finditer(code):
                literal, symbol = match.groups()
                if literal is not None:
                    direct.add(literal)
                    continue
                owner, dot, member = symbol.partition(".")
                if dot:
                    values = constants[owner, member]
                else:
                    values = constants[path, symbol] or constants[owner_at(types[path], match.start()), symbol]
                if len(values) == 1:
                    direct.update(values)

        indirect = set()
        for keys, witnesses in INDIRECT:
            for file_name, fragment in witnesses:
                self.assertIn(fragment, by_name[file_name], keys)
            indirect.update(keys)
        for key, enum in RAID.items():
            self.assertIn(f'new RaidKeySpec(RaidKey.{enum}, "{key}"', by_name["RaidHarvKeys.cs"])
            self.assertTrue(any(f"RaidValue(RaidKey.{enum})" in by_name[name]
                                for name in ("SquadManagerBotModuleCA.RaidHarv.cs",
                                             "SquadManagerBotModuleCA.RaidHarvRun.cs")),
                            key)
            indirect.add(key)

        states = {row.key: state_of(row) for row in registry_entries()}
        applicable = {key for key, state in states.items()
                      if not state.startswith(("planned", "superseded_by "))}
        self.assertLessEqual(NO_READER, applicable)
        self.assertTrue(all(states[key] in ("frozen_until_training_gate", "wired_inert_without_provider")
                            for key in NO_READER))
        self.assertEqual(NO_READER & direct, set(), "remove exceptions once their direct readers land")
        self.assertLessEqual(KEY_FIXES, direct)
        self.assertTrue(all(states.get(key) == "frozen_until_training_gate" for key in KEY_FIXES))
        self.assertEqual(applicable - direct - indirect - NO_READER, set())
