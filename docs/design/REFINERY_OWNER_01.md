# REFINERY_OWNER_01: one refinery owner (static design, no code)

Status: DESIGN ONLY. No code until Leader GO. Base: master 19f945129. Owner: Code Monkey (Phase 1b, user-approved module consolidation).

## Why
Two layers place refineries, and each keeps its own site search and its own demand view:

- **Where/what (planner):** `ExpansionPlannerBotModule` with `RefineryDemand` (zones, verdicts, reach, spacing tiers), its claim path, and `ExpansionPlannerBotModule.RefinerySearch.cs` (site scan and fallback). It sees fields, reach and allied build area.
- **When/queue (BaseBuilder):** `BaseBuilderQueueManagerCA` refinery pick and its gates (`RefineryEconomyHolds`, `RefineryWant`, Ref2First, RefTier, the interval ladder), plus `BotModuleLogic/RefinerySiteSearch.cs` and `RefinerySiteSearchLogic.cs`, a second site search over the same spacing rules.

Two site searches over one rule set diverge (RCA S3, and the playtest 12-04 field-access evidence: a field with construction access got no refinery for over a minute, or never). Each divergence is a bug surface.

## Target
- **Planner = the only owner of WHERE** (every refinery site, main base included, from one `RefineryDemand` view and one site search).
- **BaseBuilder queue = the only owner of WHEN** (the economy gate and the queue slot). It asks the planner for a site and does not search for one.
- **One spacing rule set** (`RefineryDemand.SpacingTier`, `PickSpaced`), used by one search.

## Retirements (one line each, proposed)
- `OpenRA.Mods.CA/.../BotModuleLogic/RefinerySiteSearch.cs`: second site search; field and main-base sites move to the planner's `RefinerySearch.cs`.
- `OpenRA.Mods.CA/.../BotModuleLogic/RefinerySiteSearchLogic.cs`: its spacing helpers duplicate `RefineryDemand`; retire with the search.
- `BaseBuilderQueueManagerCA.RefineryWant.cs` and the refinery-pick branch of `BaseBuilderQueueManagerCA.cs`: the second demand view; reduce to "is a site offered" (`RefineryWantObserved` stays for the log).
- `BaseBuilderQueueManagerCA.RefTier.cs` and `Ref2First.cs`: refinery-count lifts duplicate `EcoFloorLift` in the planner; fold into the planner's cap.

Not retired: `RefineryEconomyHolds` / `RefineryFieldGateCA` (the WHEN gate), `RefineryDemand.cs` (the single rule set), `ExpansionPlannerBotModule.RefDemand.cs` (the law).

## Phases (each with its own switch, ablation row and yaml arm, per the UBA rules)
1. **RO-1 (site authority):** the queue asks the planner for the site; `RefinerySiteSearch` runs behind switch `RefineryOwnerSite` (off in code). Ablation row `refinery_owner_site`. Compare the decision-log `refinery_site` records.
2. **RO-2 (demand view):** the queue's want reads the planner's verdict only (`RefineryWant` reduced). Switch `RefineryOwnerDemand`, row `refinery_owner_demand`.
3. **RO-3 (retire):** delete the retired files once RO-1 and RO-2 are armed on generic for a full bot game with zero desync and no call over 5 ms after tick 10.

## Gates
- Build, focused tests, reviewer PASS by a different model (Sonnet or Sol), one bot game switch OFF vs ON, Leader GO naming the exact SHA.
- The REF-REACH-01 switches (RefDemand ally frontier, allied operational, reached-field exemption) land first on this branch, so RO-1 starts from their behaviour.

## Open questions (for the Leader)
- Main base first refinery: keep it in BaseBuilder (proposed) or move it to the planner in RO-1?
- Does the decision log need a `refinery_site` record before RO-1 starts (proposed: yes, record only, no behaviour change)?
