"""Layer 3 Soviet rename successor with exact Dune and RepairRally changes."""
import test_soviet_rename_repair_20261222 as baseline_test


TRANSITIONS = (
    ('ra1_soviets_sovietconstructionyard', 'ra1_soviets_constructionyard', ('TransformsIntoRepairable', 'RepairActors'), 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_alliedservicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage', 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_servicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, atreides_repairpad, corrino_repairpad, harkonnen_repairpad, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage'),
    ('ra1_soviets_sovietheavyindustrialminer', 'ra1_soviets_heavyindustrialminer', ('Repairable', 'RepairActors'), 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_alliedservicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage', 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_servicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, atreides_repairpad, corrino_repairpad, harkonnen_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage'),
    ('ra1_soviets_sovietheavytank', 'ra1_soviets_heavytank', ('Repairable', 'RepairActors'), 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_alliedservicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage', 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_servicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, atreides_repairpad, corrino_repairpad, harkonnen_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage'),
    ('ra1_soviets_sovietmammothtank', 'ra1_soviets_mammothtank', ('Repairable', 'RepairActors'), 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_alliedservicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage', 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_servicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, atreides_repairpad, corrino_repairpad, harkonnen_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage'),
    ('ra1_soviets_sovietmobileconstructionvehicle', 'ra1_soviets_mobileconstructionvehicle', ('Repairable', 'RepairActors'), 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_alliedservicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage', 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_servicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, atreides_repairpad, corrino_repairpad, harkonnen_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage'),
    ('ra1_soviets_sovietoretruck', 'ra1_soviets_oretruck', ('Repairable', 'RepairActors'), 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_alliedservicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage', 'td_gdi_repairfacility, td_nod_repairfacility, ra1_allies_servicedepot, ra1_soviets_sovietservicedepot, japan_japaneseservicedepot, ra2_soviets_servicedepot, ra2_allies_servicedepot, asianalliance_servicedepot, latinsyndicate_syndicateservicedepot, ixian_repairpad, ordos_repairpad, atreides_repairpad, corrino_repairpad, harkonnen_repairpad, ra2_ctoutp, ts_gdi_servicedepot, ts_nod_servicedepot, forgotten_servicedepot, cabal_servicedepot, plymouth_garage, eden_garage'),
    ('ra1_soviets_sovietwarfactory', 'ra1_soviets_warfactory', ('RepairRally',), '<missing>', ''),
    ('ra1_soviets_sovietlargefactory', 'ra1_soviets_largefactory', ('RepairRally',), '<missing>', ''),
    # WALL-TYPE-01 (reviewed, build 4): ^PrioritizeBuilding excludes walls; the three renamed units that inherit it.
    ('ra1_soviets_sovietgrenadier', 'ra1_soviets_grenadier', ('AutoTargetPriority@BUILDING', 'InvalidTargets'), '<missing>', 'wall'),
    ('ra1_soviets_sovietmortarsoldier', 'ra1_soviets_mortarsoldier', ('AutoTargetPriority@BUILDING', 'InvalidTargets'), '<missing>', 'wall'),
    ('ra1_soviets_sovietflamethrower', 'ra1_soviets_flamethrower', ('AutoTargetPriority@BUILDING', 'InvalidTargets'), '<missing>', 'wall'),
    # AIR_PLAN_COOLDOWN_01 (build 5): ^AIDifficulties gains AirPlanCooldown@generic; the renamed construction yard inherits it.
    ('ra1_soviets_sovietconstructionyard', 'ra1_soviets_constructionyard', ('AirPlanCooldown@generic',), '<missing>', {'RememberFailures': 'true', 'RequiresCondition': 'genericbot'}),
)
# PR 801 (af075ac07): ^BasicUnit's Asian Diplomacy discount waited for a name nothing provides; it now waits for the upgrade
# asianalliance_upgrade_asiandiplomacy. Exactly these twelve renamed units inherit it.
ASIAN_DIPLOMACY = (('ProductionCostMultiplier@AsianDiplomacy', 'Prerequisites'),
                   'asian_upgrade_diplomacy', 'asianalliance_upgrade_asiandiplomacy')
ASIAN_DIPLOMACY_UNITS = (
    ('ra1_soviets_actordogname', 'ra1_soviets_dog'),
    ('ra1_soviets_sovietgrenadier', 'ra1_soviets_grenadier'),
    ('ra1_soviets_sovietmortarsoldier', 'ra1_soviets_mortarsoldier'),
    ('ra1_soviets_sovietrocketsoldier', 'ra1_soviets_rocketsoldier'),
    ('ra1_soviets_sovietflamethrower', 'ra1_soviets_flamethrower'),
    ('ra1_soviets_sovietheavyindustrialminer', 'ra1_soviets_heavyindustrialminer'),
    ('ra1_soviets_sovietheavytank', 'ra1_soviets_heavytank'),
    ('ra1_soviets_sovietmammothtank', 'ra1_soviets_mammothtank'),
    ('ra1_soviets_sovietoretruck', 'ra1_soviets_oretruck'),
    ('ra1_soviets_sovietmobileconstructionvehicle', 'ra1_soviets_mobileconstructionvehicle'),
    ('ra2_allies_attackdog', 'ra2_allies_dog'),
    ('ra2_soviets_attackdog', 'ra2_soviets_dog'),
)
TRANSITIONS += tuple(unit + ASIAN_DIPLOMACY for unit in ASIAN_DIPLOMACY_UNITS)


class SovietRenameRepairTests(baseline_test.SovietRenameRepairTests):
    def _authorize(self, diffs, old, new):
        remaining = super()._authorize(diffs, old, new)
        return [row for row in remaining if (old, new, *row) not in TRANSITIONS]

    def test_layer3_repair_transitions_are_exact(self):
        for old, new, path, before, after in TRANSITIONS:
            source = baseline_test.canonical(self.baseline[old])
            target = baseline_test.canonical(self.node_to_obj(self.rules.resolve(new)))
            self.assertIn((path, before, after), self._collect(source, target), new)
