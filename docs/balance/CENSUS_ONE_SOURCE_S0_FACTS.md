# CENSUS-ONE-SOURCE S0: facts (no code)

- Task: S0 of CENSUS_ONE_SOURCE_01_DESIGN_01 (fleet pending/CENSUS_ONE_SOURCE_01_DESIGN_01.md, sha f1c5b3f6), under CONSOLIDATION_MASTER_PLAN_01 (ad812088). Owner: Code Monkey. Reviewer: Fable (a different model).
- Base: master acb5b78e7. Read-only greps and reads; nothing built or run.
- Scope: facts only. Design decisions (Q1 to Q3) stay with the Orchestrator and Fable.

## 1. Members of BotTargetModel

File: OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BotTargetModel.cs (505 lines).

- Constants: ABlob, ASelf, BlobUptime, ReferenceHp.
- Static tables: Armors, ArmorMacro, Density, Engagement, PseudoArmorRows, DamageWarheadTypes.
- Census members (the file would replace them, design section 3):
  - ArmorCensus: Scan (:109), lazy scanLazy (:93).
  - ArmorWeights: ComputeArmorWeights (:156), armorWeightsLazy (:94).
  - ShieldDamageShare: ComputeShieldDamageShare (:205), shieldDamageShareLazy (:95).
  - HpByMacro: from scanLazy (:96).
  - MedianWeaponRange: ComputeMedianWeaponRange (:482), medianWeaponRangeLazy (:98).
  - ShieldVersusMean: PseudoArmorMean("Shield") (:406), cached in pseudoArmorMeans (:88).
- Helpers (instance or static): PseudoArmorMean (:353), EffectiveHp (:419), WeightedVersus (:426), EffectiveDensity (:439), FootprintTargets (:459), NonClassTemplates (:332), DamageInertTemplates (:341), IsDamageInert (:285), IsSupplementaryTemplate (:307), IsClassBearing (:326), WarmUp (:473).
- WarmUp (:473-479) forces five lazies: scanLazy, armorWeightsLazy, shieldDamageShareLazy, hpByMacroLazy, medianWeaponRangeLazy. It does not force ShieldVersusMean.

## 2. Readers of each member (master, all *.cs)

| member | readers |
|---|---|
| Engagement | BotWeaponModel.cs:216, :218 |
| ReferenceHp | BotWeaponModel.cs:378 |
| Armors | BotWeaponModel.cs:460 |
| FootprintTargets | BotWeaponModel.cs:264, :314, :325, :356 |
| WeightedVersus | BotWeaponModel.cs:288, :343, :349, :363 (default weights = ArmorWeights, :428) |
| EffectiveDensity | BotWeaponModel.cs:289, :350, :364 (default weights = ArmorWeights, :441) |
| MedianWeaponRange | BotWeaponModelTable.cs:138; tests LagRca02Test.cs:82, WeaponModelParityTest.cs:156 |
| WarmUp | BotWeaponModelTable.cs:162-171 (calls Target.WarmUp()); SquadManagerBotModuleCA.TargetPrio.cs:233 (table.WarmUp(weapons)) |
| ArmorCensus | LagRca02Test.cs:78; WeaponModelParityTest.cs:139-140 |
| ShieldVersusMean | WeaponModelParityTest.cs:150 |
| ArmorWeights (member) | in-class only (:428, :441); no test or other reader |
| ShieldDamageShare, HpByMacro | in-class only (no readers outside BotTargetModel.cs and the census tests) |
| NonClassTemplates, DamageInertTemplates | **no readers anywhere in the repo, tests included** (definitions only) |
| IsDamageInert, IsSupplementaryTemplate, IsClassBearing | in-class only (:328, :335, :344, :362) |

- Name collision, not a reader: OpenRA.Mods.Cameo/Widgets/Logic/VersusSummary.cs:175 has its own `ArmorWeights(Ruleset)`, a different method.
- The rest of the bot reads BotWeaponModelTable, not the members directly. Consumers of the table: BotCombatPredictor.cs:282, :474 (WeaponProfile :423); SquadManagerBotModuleCA.TargetPrio.cs:219, :545; SquadManagerBotModuleCA.TargetPrioLedger.cs:117.

## 3. Synced state

- No `[Sync]` attribute in OpenRA.Mods.CA/Traits/BotModules/* or OpenRA.Mods.Cameo/Traits/BotModules/* on master.
- The members are derived from static rules. Their values reach the game only through the bot's decisions (BotCombatPredictor, TargetPrio, TargetPrioLedger). Those decisions run in lockstep on every client, so the census must be identical on every client. The scan is deterministic today; a generated file with identical bytes keeps that.
- Verdict: no BotTargetModel member is synced state. The lockstep requirement (identical value on every client) is the real constraint, and the file meets it. The order path (decisions reach game state only through orders) is the engine's standard lockstep rule, not re-verified in S0.

## 4. What MiniYamlMirrorRuleset is still needed for

Constructed by BotWeaponModelTable (:36, :46, :59, :93) and stored by BotTargetModel (:82, :90).

- **Still needed after S3 (the scan is gone):**
  - BotWeaponModelTable: keeps the mirror (rs) for the per-weapon table; Get and BuildForCurrentMod build it from the repo.
  - BotWeaponModel.Compute(rs, ...) (:508) and Analyse (:374), the per-weapon model. This is S4's scope, not S3's.
- **Used only by the census path (ends with S3 if ShieldVersusMean moves to the file):**
  - BotTargetModel.rules, read by Scan (:113, :117), ComputeShieldDamageShare (:209, :213), ComputeMedianWeaponRange (:485, :487), and PseudoArmorMean (:360, via rules.Weapons).
  - NonClassTemplates and DamageInertTemplates read rules.Weapons (:334, :343), but nothing calls them (see section 2): candidates for deletion.
- Conclusion: S3 cannot delete the mirror class. It removes BotTargetModel's dependency on it, and the mirror stays for the per-weapon model until S4.

## 5. Tests that S3 must update

- LagRca02Test.cs:112-115 pins the source text: `_ = scanLazy.Value;` and `_ = medianWeaponRangeLazy.Value;` in BotTargetModel.cs. S3 removes both lazies.
- LagRca02Test.cs:78-82: cold versus warm ArmorCensus keys and MedianWeaponRange. The semantics survive if the file loader returns the same values.
- WeaponModelParityTest.cs:126-156: the census block. The design says this shrinks to "the loader returns the file".

## 6. Q3 answered (map rule overrides)

- BuildForCurrentMod (BotWeaponModelTable.cs, :74-99) builds the mirror from `FindRepoRoot(modId)` (:90) and `MiniYamlMirrorRuleset.FromRepo(root, modId)` (:93). It reads the mod's repo files only. Map rule overrides are not read.
- Q3 answer: the census is mod-level only. The design's proposal (keep it mod-level) matches the code today.

## 7. Facts relevant to Q2 (release fallback)

- If FindRepoRoot cannot find the repo, BuildForCurrentMod returns Unavailable (:91-92), and the flag-on consumers "fall back to classic numbers" (the comment on Get, :65-66).
- So today, a machine without the repo gets Unavailable, not a census. The file design should state what Unavailable becomes. This is for the Orchestrator and Fable (Q2).

## 8. Open items for S1 (not decided here)

- ShieldVersusMean is in the file under the design, which leaves PseudoArmorMean with no census caller. Confirm in S1 whether PseudoArmorMean stays for any other reader (none found in this pass).
- The two unused helpers (NonClassTemplates, DamageInertTemplates) can be deleted in S1 or S3. Their deletion is not part of the design; flag only.
- LearnAll-style and per-map cases are not in this pass.

## 9. Verification of this S0 pass

- Read-only: git grep on master (acb5b78e7) for every member and helper name, excluding BotTargetModel.cs for the reader list.
- No build, no test run, no yaml or C# edit.

## 10. Errata after review (Fable 1d68b85e2 = PASS, dc67d0f3; N1)

- **N1, test reader missed in section 5.** WeaponModelParityTest.cs:153 reads `ShieldHpFactor` and :159 reads `ReferenceHpMeasured`. Both belong in the S3 test list next to :126-156.
- **Members missed in section 1.**
  - `ReferenceHpMeasured` (:271): sum of Engagement times HpByMacro over the density keys. It survives S3 if HpByMacro comes from the file.
  - `ShieldHpFactor` (:391): `100 / PseudoArmorMean("Shield")`, or 1.0 when the mean is not positive. After S3 it must be re-derived from the file's `ShieldVersusMean` with the same formula. The value is identical, so the parity test (:153, against `_model.json` `shield_hp_factor`) still holds.
  - `EffectiveHp` (:419) reads `ShieldHpFactor` (:404). No readers outside the file.
- **After S3:** `PseudoArmorMean` has callers only from `ShieldVersusMean` and `ShieldHpFactor`, and both move to the file. It becomes a delete candidate for S3 or M7.
- **Dead-helper deletion (S1, this branch):** NonClassTemplates and DamageInertTemplates were deleted in b1c029f9d (18 lines). That leaves IsClassBearing (:326) and IsSupplementaryTemplate (:307) with no callers, listed for M7.
