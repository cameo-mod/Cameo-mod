# PROD-FIX-02 design note 01: superweapon hosts on the Defence queue are never offered

Author: Workhorse (Opus 5.5), 2026-12-14. Read-only analysis; nothing built, run or committed. Requested by the Claude Leader as a bounded task while PROD-FIX-01 is in review.
Base: branch `workhorse/prod-fix-01-f2`, tip f07e63b4 (master 4feedd7e7 + M8-CASHGATE 4c22cfa9 + PROD-FIX-01). Gate: 9 (Orchestrator), after the PROD-FIX-01 review closes.
Evidence: PT1213_PROD_AUDIT_01 (a9f42804) section 4; logs in `Cameo-mod-fleet/pending/playtest_20261213/logs_snapshot/`; read-only scripts in `C:\cameo-wt\workhorse\gg_tools\pf02\` and `gg_tools\pt1213\`.
`L/` = `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/`.

## 1. Symptom (ID 6v6, master 4feedd7e7)

- `bb_skip` rows with stage None, reason `not_offered`, detail `no_pick`, meaning no stage offered the host on a sweep that picked nothing:
  - `ra1_allies_chronosphere` 101
  - `ra1_soviets_ironcurtain` 93
  - `ra1_soviets_missilesilo` 92
  - `japan_japaneseshrine` 71
  - `ixian_supercomputer` 57
- Superweapon picks from the Defence queue all game: one `ra1_soviets_missilesilo` via S10. NW 1v1: none.
- The GDI and Nod hosts (`td_gdi_advancedcommunicationscenter`, `td_nod_templeofnod`) were built. Both sit on the Building queue.

## 2. Root cause

The hosts are not unlisted. Each faction's `ContentPacks/<game>/<faction>/yaml/ai.yaml` lists the host in `BuildingFractions` (weight 1), `BuildingLimits` (1) and `BuildingDelays` (9000 ticks); for example `RedAlert/Allies/yaml/ai.yaml:68,77,88`. The gap is the queue they sit on.

1. **19 of the 23 `SemanticSuperweaponTypes` hosts use `Buildable Queue: Defence, RADefence`.**
   - Census: `gg_tools/pf02/sw_queues.py`.
   - Only `cabal_core`, `ordos_palace` and the two TD hosts are on the Building queue.
   - `japan_japaneseshrine` (`^PrimarySuperweapon`, `RedAlert/Japan/yaml/defenses.yaml:1-4`) is also on the Defence queue. It is missing from the fixed `SemanticSuperweaponTypes` list (see section 6).
2. **A split Defence queue walks only S4, S9 and S10** (`L/QueueStageSplit.cs:45-51`).
   - S5 ("every listed building once") is never walked there.
   - `CoreOnceCandidates` returns nothing on a Defence queue (`L/BaseBuildPlanCA.cs:492`).
   - `PipelineCoreOnceStage` returns empty (`L/BaseBuilderQueueManagerCA.Pipeline01Stages.cs:117`).
3. **S4 and S9 offer armed defences only**, so a host can come only from the S10 fraction roll.
   - S9 is `PipelineExtraDefenceAdmits`, which requires `IsArmedDefenceInfo`.
4. **S10 is the most-closed stage of the walk:**
   - the c6 tier cut (`BaseBuildTiersCA.Open`: `lowCashCut && below`);
   - SUSTAINED suppression (`cycleOffered`);
   - the S8 cash hold;
   - since PROD-FIX-01, the economy state (`EconHolds`: S10 only in Surplus, one growth token per bot, shared with the Building queue).

   On the 4feedd7e7 playtest build the tier cut was still live: `LowCashCut = EssentialsOn && !PaygoDefenceQueueOn`, and M8-CASHGATE was not on master. Which closure fired on each sweep is not in the `bb_skip` rows. The arbiter's closed rows in the next DEV playtest will show it.
5. **The other build-once paths skip Defence queues by design:**
   - the QUEUE-BUSY rescue (`QueueBusyOn`: `!DefenseQueues.Contains(Category)`);
   - the legacy unlisted-once pick (`ChooseFirstCopyOnce`, `BaseBuilderQueueManagerCA.cs:2893`), which is not on the pipeline path anyway.

So a listed non-defence building on a Defence queue reaches only the S10 roll. With the PROD-FIX-01 state machine, that is at most one growth token, shared with the Building queue's S8/S10. The first copy is effectively never built. This contradicts the S5 rule "every listed building once" and the USER 12-13/12-14 words "everything buildable must actually get built" and "zero upgrades and superweapons".

## 3. Who else is affected

`gg_tools/pf02/defq_firstcopy.py` lists every buildable non-armed building whose queue is Defence/RADefence (approximate trait resolution).

- 81 types; 16 of them are on the `SemanticSuperweaponTypes` list.
- Also affected:
  - `japan_japaneseshrine`, `atreides_palace`, `harkonnen_palace`, `schwarzermond_gravitycore`, `asianalliance_advancedcommunicationcenter`;
  - stealth and gap generators;
  - several silos;
  - the novelty-faction buildings (CITY*, WIN98_*, W*).
- Only the listed ones (fraction weight above 0, of a loaded faction) would be offered by the fix below. The unlisted ones stay unlisted, as BUILD-ALL-B ruled (S5 = listed entries only).

## 4. Proposed fix (Option A, recommended): S5 on the Defence queue for listed non-defence first copies

The split Defence queue also walks S5. There it offers only the listed first copies that are not armed defences; S4 and S9 keep the armed defences. There is no depth fallback and no new picker. The existing S5 machinery does the rest.

| # | Change | Where | Size |
|---|---|---|---|
| 1 | `QueueStageSplit.Allowed(stage, split, defenceQueue, defenceFirstCopies)`: the Defence queue also walks S5 when `defenceFirstCopies`. Old callers keep `false` (default). | `L/QueueStageSplit.cs` | ~4 lines |
| 2 | `CoreOnceCandidates`: on a Defence queue with `s.DefenceFirstCopies`, yield the S5 roll's first copies (`RollCandidates(s, rng, S5CoreOnce)`, weight > 0 and count 0) filtered by `s.DefenceQueueFirstCopyKind(name)`; else yield nothing (today). | `L/BaseBuildPlanCA.cs:488-514` | ~10 lines |
| 3 | Snapshot: `public bool DefenceFirstCopies;` and `public Func<string, bool> DefenceQueueFirstCopyKind;`. Set in the pipeline snapshot from the new row and a per-name cached kind test (rules-derived, below). | `L/BaseBuildPlanCA.cs` snapshot, `L/BaseBuilderQueueManagerCA.Pipeline01.cs:186-212` | ~8 lines |
| 4 | Kind test, cached per name. True when the type is a building and not an armed defence (`IsArmedDefenceInfo` false), not a wall or fake, and not a yard, refinery, power or silo. Traits and existing type lists only, so no new type list (USER 12-13 "no fixed type lists"). | `L/BaseBuilderQueueManagerCA.Pipeline01Defence.cs` | ~12 lines |
| 5 | Switch `DefenceQueueFirstCopies` (off in code, armed in `@generic`), ablation id `defence_queue_first_copies_01`, spec row with class **capability** (it adds starts). Class-count pin +1 capability, recounted on the stack. | `BaseBuilderBotModuleCA.cs`, `AblationIds.*.cs`, `mods/cameo/ai/ai.yaml`, `tools/ai/increment_switches.yaml`, `tools/tests/test_increment_restraint_budget.py:21` | ~15 lines |
| 6 | Tests: the `Allowed` table with the flag on and off; the Defence-queue S5 roll yields listed non-defence first copies, never an armed defence, nothing when off, nothing for count 1; source pins on the snapshot line and the arm line. | new `OpenRA.Mods.Cameo.Test/DefenceQueueFirstCopies01Test.cs` | ~90 lines |

Code: about 45-55 lines; tests about 90. That is inside the 40-80 estimate for code.

What already works without changes:
- **Admission:** `PipelineStageAdmits` S5 checks buildable and not a yard or refinery (`Pipeline01Defence.cs:164-172`). A1-A4 apply: `BuildingLimits` 1, `BuildingDelays` 9000, the no-space ban, water.
- **Cash:** S5 is in the B5 paygo set. The BUILD-ALL-B waiver lets an S5 start ride with any bank above 0 while no other listed first copy is in flight. `ListedFirstCopiesInFlight` counts per queue (`queue.AllQueued()`, `Pipeline01.cs:503`), so the Defence queue gets its own one-at-a-time lane and never blocks the Building queue's first copies. No reserve and no full-cost test (USER pay-as-you-go).
- **Economy state:** S5 is open in every state (Orchestrator ruling 12-14), so the hosts do not compete for the Surplus token. The 9000-tick `BuildingDelays` still keeps them out of the opening.
- **Placement:** unchanged. The superweapon is `BotFragile`, so it goes to the protected rear like other fragile buildings (USER 12-10 crawl rule).

Risks:
- More starts on the Defence queue, one per listed type per bot, each at most once (limit 1). In a 6v6 that is about one superweapon plus a gap or stealth generator per bot. This is not spam, but it is more buildings in the lag-sensitive ID 6v6. Watch it in the next DEV playtest.
- A Shared queue (defences on the Building queue) has no split and already walks S5, so nothing changes there.
- The power rule: a superweapon needs power. A5 swaps in a power plant when the start would leave power short, as for any S5 start.

## 5. Options not recommended

- **B: open S10 on the Defence queue for count-0 entries** past the tier, sustained, S8-hold and economy closures. This touches four gates and the PROD-FIX-01 state machine, and it duplicates S5's meaning in S10.
- **C: move the hosts to the Building queue in yaml.** This changes the human UI and production tabs for 19 factions. A rules change for a bot problem.
- **D: a superweapon-only path.** It needs a superweapon classifier, adds a second picker, and leaves the other listed non-defence types (gap and stealth generators) stuck.

## 6. Side finding (not part of PROD-FIX-02)

`SemanticSuperweaponTypes` (`mods/cameo/ai/ai.yaml:6821`) is a fixed type list.

- It misses at least `japan_japaneseshrine`, `atreides_palace`, `harkonnen_palace`, `schwarzermond_gravitycore`, `asianalliance_advancedcommunicationcenter`, `mslo.camea` and `PDOX.camea`.
- Readers include `SemanticTechTier.cs:24` (the strategic tier). Target tags come from `BotTargetTags` (player-level support-power prerequisites).
- USER 12-13 "no fixed type lists" asks for a rules-derived set at load. A possible marker is the `^Superweapon` template: `BotFragile` + `SupportPowerChargeBar` + a building-level support power. `SupportPowerChargeBar` alone is not enough, because radar domes and airfields carry it too.
- Proposed as its own row after the reset, not in gate 9.

## 7. Open questions (for the Orchestrator and the reviewer)

1. Filter: "not an armed defence" (proposed; it also builds the gap and stealth generators once) or the narrower `FirstCopyKind`, which excludes everything in `DefenseTypes`, so the gap generator stays S10-only.
2. Switch class: capability (proposed). The pin then moves +1 capability and is recounted on the stack.
3. Keep the 9000-tick `BuildingDelays` on the hosts? Proposed yes: they are per-faction design delays, and the USER "everything learnable" rule makes them priors.
4. Reviewer: a model other than Opus. Sonnet reviewed PROD-FIX-01; Fable or Haiku would be independent.

No compile, test or run was done for this note.
