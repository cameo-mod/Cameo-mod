#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TARGET-PRIO stage 2, slice S1 (design TARGET_PRIO_06 section 4, 07 F1/F2, rulings R2): the pure exact-kill allocator
	// and the eDPS kernel. Test numbers are the design's.
	[TestFixture]
	public sealed class TargetPrio02Test
	{
		static TargetPrioAllocator New(int shooters, int targets, int interval = 10, int horizon = 40)
		{
			var a = new TargetPrioAllocator();
			a.Reset(shooters, targets);
			a.Interval = interval;
			a.Horizon = horizon;
			for (var i = 0; i < shooters; i++)
				a.ShooterId[i] = (uint)(100 + i);

			for (var j = 0; j < targets; j++)
			{
				a.TargetId[j] = (uint)(1 + j);
				a.Strength[j] = 1000;
			}

			return a;
		}

		static void Shot(TargetPrioAllocator a, int i, int j, long volley, int impact = 0)
		{
			a.Volley[TargetPrioAllocator.Pair(i, j)] = volley;
			a.Impact[TargetPrioAllocator.Pair(i, j)] = impact;
		}

		static void AllShoot(TargetPrioAllocator a, long volley, int impact = 0)
		{
			for (var i = 0; i < a.ShooterCount; i++)
				for (var j = 0; j < a.TargetCount; j++)
					Shot(a, i, j, volley, impact);
		}

		static int On(TargetPrioAllocator a, int j) => Enumerable.Range(0, a.ShooterCount).Count(i => a.Assigned[i] == j);

		[Test]
		public void T34_ExactlyFiveTanksKillA500Target_TheRestGoOn()
		{
			var a = New(8, 2);
			a.Need[0] = 500;
			a.Need[1] = 300;
			a.Strength[0] = 2000;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(5));
			Assert.That(On(a, 1), Is.EqualTo(3));
			Assert.That(a.State[0], Is.EqualTo(TargetPrioTargetState.Covered));
		}

		[Test]
		public void T35_TwoTargetsOf500_FiveAndThree_NeverFourAndFour()
		{
			var a = New(8, 2);
			a.Need[0] = 500;
			a.Need[1] = 500;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(new[] { On(a, 0), On(a, 1) }, Is.EquivalentTo(new[] { 5, 3 }));
			Assert.That(a.State.Take(2), Is.EquivalentTo(new[] { TargetPrioTargetState.Covered, TargetPrioTargetState.Partial }));
		}

		[Test]
		public void T36_TheWoundedTargetIsTakenFirst_ByOneShooter()
		{
			var a = New(3, 2);
			a.Need[0] = 500;
			a.Need[1] = 80;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(On(a, 1), Is.EqualTo(1));
			Assert.That(On(a, 0), Is.EqualTo(2), "the rest is a partial set on the full target");
			var first = Enumerable.Range(0, 3).Single(i => a.Assigned[i] == 1);
			Assert.That(a.Reason[first], Is.EqualTo(TargetPrioAssignReason.Finisher));
		}

		[Test]
		public void T37_FinisherSwap_TheLightGunFinishes()
		{
			// 07 F2 replaces 37: heavy a = 2, light a = 3, both reach the need, I >= 1.
			var a = New(2, 1, interval: 1);
			a.Need[0] = 25;
			Shot(a, 0, 0, 300, 2);
			Shot(a, 1, 0, 30, 3);
			a.Plan();
			Assert.That(a.Assigned[1], Is.EqualTo(0));
			Assert.That(a.Assigned[0], Is.EqualTo(-1), "the heavy gun stays free");
		}

		[Test]
		public void T60_NoSwapWhenTheLightGunLandsAfterTheSlack()
		{
			var a = New(2, 1, interval: 1);
			a.Need[0] = 25;
			Shot(a, 0, 0, 300, 2);
			Shot(a, 1, 0, 30, 4);
			a.Plan();
			Assert.That(a.Assigned[0], Is.EqualTo(0));
			Assert.That(a.Assigned[1], Is.EqualTo(-1));
		}

		[Test]
		public void T61_EightLightAndOneHeavy_TheSetIsFiveLight()
		{
			var a = New(9, 1);
			a.Need[0] = 500;
			for (var i = 0; i < 8; i++)
				Shot(a, i, 0, 100, 0);

			Shot(a, 8, 0, 500, 1);
			a.Plan();
			Assert.That(Enumerable.Range(0, 8).Count(i => a.Assigned[i] == 0), Is.EqualTo(5));
			Assert.That(a.Assigned[8], Is.EqualTo(-1));
		}

		[Test]
		public void T40_AShooterThatCannotHitIsNeverPlaced()
		{
			var a = New(2, 1);
			a.Need[0] = 100;
			Shot(a, 0, 0, 0);
			Shot(a, 1, 0, 100);
			a.Plan();
			Assert.That(a.Assigned[0], Is.EqualTo(-1));
			Assert.That(a.Assigned[1], Is.EqualTo(0));
		}

		[Test]
		public void T41_Armour_FiveShotsOnHeavyTwoOnLight()
		{
			var a = New(10, 2);
			a.Need[0] = 500;
			a.Need[1] = 500;
			for (var i = 0; i < 10; i++)
			{
				Shot(a, i, 0, 100);
				Shot(a, i, 1, 250);
			}

			a.Plan();
			Assert.That(On(a, 1), Is.EqualTo(2));
			Assert.That(On(a, 0), Is.EqualTo(5));
		}

		[Test]
		public void T46_BeyondTheHorizonIsNotEligible_InsideIsLater()
		{
			var a = New(2, 1, horizon: 40);
			a.Need[0] = 100;
			Shot(a, 0, 0, 100, 41);
			Shot(a, 1, 0, 100, 40);
			a.Plan();
			Assert.That(a.Assigned[0], Is.EqualTo(-1));
			Assert.That(a.Assigned[1], Is.EqualTo(0));
		}

		[Test]
		public void T50_SamePlanForTheSameInputInAnyOrder()
		{
			var a = New(6, 3);
			var b = New(6, 3);
			long[] need = [300, 450, 120];
			for (var j = 0; j < 3; j++)
			{
				a.Need[j] = need[j];
				b.Need[2 - j] = need[j];
				b.TargetId[2 - j] = a.TargetId[j];
			}

			for (var i = 0; i < 6; i++)
			{
				b.ShooterId[5 - i] = a.ShooterId[i];
				for (var j = 0; j < 3; j++)
				{
					Shot(a, i, j, 60 + (10 * i), i % 3);
					Shot(b, 5 - i, 2 - j, 60 + (10 * i), i % 3);
				}
			}

			a.Plan();
			b.Plan();
			for (var i = 0; i < 6; i++)
			{
				var ta = a.Assigned[i] < 0 ? 0u : a.TargetId[a.Assigned[i]];
				var tb = b.Assigned[5 - i] < 0 ? 0u : b.TargetId[b.Assigned[5 - i]];
				Assert.That(tb, Is.EqualTo(ta), $"shooter {a.ShooterId[i]}");
			}

			var first = a.Assigned.Take(6).ToArray();
			a.Plan();
			Assert.That(a.Assigned.Take(6).ToArray(), Is.EqualTo(first), "the same input twice gives the same plan");
		}

		[Test]
		public void T51_FortyByTwentyFour_PairBoundAndNoAllocation()
		{
			var a = New(TargetPrioAllocator.MaxShooters, TargetPrioAllocator.MaxTargets);
			for (var j = 0; j < a.TargetCount; j++)
				a.Need[j] = 150 + (j * 37);

			for (var i = 0; i < a.ShooterCount; i++)
				for (var j = 0; j < a.TargetCount; j++)
					Shot(a, i, j, 40 + ((i * 7 + j * 3) % 90), (i + j) % 30);

			a.Plan();
			Assert.That(a.Pairs, Is.EqualTo(960));
			var before = GC.GetAllocatedBytesForCurrentThread();
			a.Plan();
			Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));
		}

		[Test]
		public void T54_MoreShootersThanNeeds_EveryTargetCoveredOnce_RestFree()
		{
			var a = New(12, 2);
			a.Need[0] = 300;
			a.Need[1] = 200;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(3));
			Assert.That(On(a, 1), Is.EqualTo(2));
			Assert.That(Enumerable.Range(0, 12).Count(i => a.Assigned[i] < 0), Is.EqualTo(7));
			Assert.That(a.State.Take(2), Is.All.EqualTo(TargetPrioTargetState.Covered));
		}

		[Test]
		public void CoveredTargetTakesNobody()
		{
			var a = New(3, 1);
			a.Need[0] = 0;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(0));
			Assert.That(a.State[0], Is.EqualTo(TargetPrioTargetState.Covered));
		}

		[Test]
		public void TheMarginCommitsMore()
		{
			var a = New(8, 1);
			a.Need[0] = 500;
			a.MarginPermille = 1200;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(6));
		}

		[Test]
		public void T58_ReadyInstantWeapons_TheStrongerTargetFirst()
		{
			// 07 F1: a = 0 for all, so t = I for both; the order is by v alone.
			var a = New(5, 2);
			a.Need[0] = 500;
			a.Need[1] = 500;
			a.Strength[0] = 1000;
			a.Strength[1] = 3000;
			AllShoot(a, 100);
			a.Plan();
			Assert.That(On(a, 1), Is.EqualTo(5));
			Assert.That(On(a, 0), Is.EqualTo(0));
		}

		[Test]
		public void T59_EqualStrength_TheEarlierImpactFirst()
		{
			var a = New(5, 2, interval: 10);
			a.Need[0] = 500;
			a.Need[1] = 500;
			for (var i = 0; i < 5; i++)
			{
				Shot(a, i, 0, 100, 20);
				Shot(a, i, 1, 100, 0);
			}

			a.Plan();
			Assert.That(On(a, 1), Is.EqualTo(5));
		}

		[Test]
		public void PreviousTargetIsTheSortKey_NoFlap()
		{
			var a = New(3, 1);
			a.Need[0] = 100;
			AllShoot(a, 100);
			a.PreviousTargetId[2] = a.TargetId[0];
			a.Plan();
			Assert.That(a.Assigned[2], Is.EqualTo(0));
			Assert.That(a.Assigned[0], Is.EqualTo(-1));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Module = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TargetPrio.cs";
		const string ModuleInfo = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TargetPrio.cs";
		const string Ground = "mods/CA/Traits/BotModules/Squads/States/GroundStatesCA.cs";
		const string StateBase = "mods/CA/Traits/BotModules/Squads/States/StateBaseCA.cs";
		const string Protection = "mods/CA/Traits/BotModules/Squads/States/ProtectionStatesCA.cs";
		const string Stealth = "mods/CA/Traits/BotModules/Squads/States/StealthStatesCA.cs";
		const string Raid = "mods/CA/Traits/BotModules/Squads/States/RaidHarvState.cs";
		const string RaidRun = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.RaidHarvRun.cs";

		[Test]
		public void NominalPerShotIsTheEffectiveValueWithoutTheContextFactors()
		{
			var model = new BotWeaponModel
			{
				IsModelled = true,
				DamageTotal = 100,
				EffectivePerShot = 50,
				KByArmor = new Dictionary<string, double> { ["Heavy"] = 0.4 },
				PctByArmor = new Dictionary<string, double> { ["Heavy"] = 3 },
				FoldedByArmor = new Dictionary<string, double> { ["Heavy"] = 2 }
			};
			Assert.That(model.NominalPerShotAgainst("Heavy"), Is.EqualTo(45).Within(1e-9));
			Assert.That(model.NominalPerShotAgainst("Heavy"), Is.EqualTo(model.EffectivePerShotAgainst("Heavy")).Within(1e-9), "equal when the context factors are 1");
			model.FactorTargets = 0.5;
			Assert.That(model.NominalPerShotAgainst("Heavy"), Is.EqualTo(45).Within(1e-9), "the context factors are left out");
			Assert.That(model.NominalPerShotAgainst("Light"), Is.Null, "an unknown armour is no kill count");
			Assert.That(model.NominalPerShotAgainst(null), Is.Null);
		}

		[Test]
		public void TheSwitchesAreOffInCodeAndArmedInTheSixGenericBlocks()
		{
			var info = Source(ModuleInfo);
			foreach (var name in new[] { "TargetPrioCombatFirst", "TargetPrioEdpsKernel", "TargetPrioFocusAllSquads", "TargetPrioAllocator",
				"TargetPrioFocusGuerrilla", "TargetPrioFocusHarass", "TargetPrioFocusStealth", "TargetPrioFocusProtection" })
			{
				Assert.That(info, Does.Contain("public readonly bool " + name + " = false;"), name + " is off in code");
				Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\t" + name + @": true\n").Count, Is.EqualTo(6), name + " is armed in the six generic blocks, not in classic");
			}
		}

		[Test]
		public void EachSwitchHasItsRowAndTheAllocatorNeedsCombatFirst()
		{
			var src = Source(Module);
			Assert.That(src, Does.Contain("AblationIds.TargetPrioCombatFirst"));
			Assert.That(src, Does.Contain("AblationIds.TargetPrioEdpsKernel"));
			Assert.That(src, Does.Contain("AblationIds.TargetPrioFocusAllSquads"));
			Assert.That(src, Does.Contain("internal bool TpAllocOn => Info.TargetPrioAllocator && TpCombatFirstOn && !ablateTpAlloc.Off(Player, AblationIds.TargetPrioAllocator);"));
		}

		[Test]
		public void TheAttackStateRunsThePlanAndSkipsPlannedMembers()
		{
			var src = Source(Ground);
			Assert.That(src, Does.Contain("owner.SquadManager.TargetPrioFocusApplies(owner)"));
			Assert.That(src, Does.Contain("TargetPrioPurposes.Of(owner.Type), null, \"AttackMove\", Target.FromActor(owner.TargetActor),"));
			Assert.That(src, Does.Contain("if (micro && planned == null)"), "the old one-target pick does not run under the plan");
			Assert.That(src, Does.Contain("micro ? (member, target) => TryIssueMicroOrder(owner, member, target, null) : null"), "pull-back and kite stay, against the planned target");
			Assert.That(src, Does.Contain("if (planned != null && planned.Contains(a.Actor))"));
			var issue = Source(StateBase);
			Assert.That(issue, Does.Contain("[TargetPrioAssignReason.Finisher, TargetPrioAssignReason.KillSet, TargetPrioAssignReason.Partial, TargetPrioAssignReason.Secondary]"), "finishers first under the budget");
			Assert.That(issue, Does.Contain("if (!manager.TryConsumeMicroActions())"), "every Attack order spends the action budget");
			Assert.That(issue, Does.Contain("owner.OrderMemory.Remove(member);"), "a planned or freed member gets the state's next group order (no stale dedup)");
		}

		[Test]
		public void S1b_EverySquadTypeHasItsRow_AirAndNavalWaitForS4()
		{
			var src = Source(Module);
			Assert.That(src, Does.Contain("SquadCAType.Rush => true,"));
			Assert.That(src, Does.Contain("SquadCAType.Guerrilla => TpFocusGuerrillaOn,"));
			Assert.That(src, Does.Contain("SquadCAType.Harass => TpFocusHarassOn,"));
			Assert.That(src, Does.Contain("SquadCAType.Stealth => TpFocusStealthOn,"));
			Assert.That(src, Does.Contain("SquadCAType.Protection => TpFocusProtectionOn,"));
			Assert.That(src, Does.Contain("SquadCAType.Air or SquadCAType.Fighter or SquadCAType.Gunship or SquadCAType.Bomber or SquadCAType.Naval => false,"));
			Assert.That(src, Does.Contain("_ => TpFocusAllOn"));
			foreach (var id in new[] { "TargetPrioFocusGuerrilla", "TargetPrioFocusHarass", "TargetPrioFocusStealth", "TargetPrioFocusProtection" })
				Assert.That(src, Does.Contain("AblationIds." + id + ")"), id + " has its own row");
		}

		[Test]
		public void S1b_EachStateKeepsItsOwnTargetSetAndPurpose()
		{
			Assert.That(Source(Ground), Does.Contain("var planned = TargetPrioIssue(owner, owner.TargetActor.CenterPosition, attackScanRadius, attackingUnits, TargetPrioPurposes.Of(owner.Type), null,"),
				"guerrilla: only the members that can attack, around its target");
			Assert.That(Source(Protection), Does.Contain("var ground = attackingUnits.Where(a => !a.Info.HasTraitInfo<AircraftInfo>()).ToList();"), "protection: ground members only (air is S4)");
			Assert.That(Source(Protection), Does.Contain("TargetPrioIssue(owner, leader.CenterPosition, protectionScanRadius, ground,"));
			var stealth = Source(Stealth);
			Assert.That(stealth, Does.Contain("(firstRevealTick > 0 || closeToStrike) && strike != null && owner.SquadManager.IsPreferredObservedEnemyUnit(strike)"),
				"stealth: only in the strike and only while the strike target is seen; the covert run-in is unchanged");
			Assert.That(stealth, Does.Contain("if (u.Actor.IsIdle && (planned == null || !planned.Contains(u.Actor)))"));
			Assert.That(Source(Raid), Does.Contain("manager.TargetPrioRaidStrikeApplies(owner)"));
			Assert.That(Source(RaidRun), Does.Contain("RaidIssueMoves(squad, new[] { actor.Location }, true, planned);"), "the raid's planned members leave the strike attack-move");
			var module = Source(Module);
			Assert.That(module, Does.Contain("tags.Contains(BotTargetTags.Harvester) || tags.Overlaps(owner.PriorityTags)"), "harass: harvesters and the squad's own tags first");
			Assert.That(module, Does.Contain("info.HasTraitInfo<AttackBaseInfo>() && !info.HasTraitInfo<BuildingInfo>() && !info.HasTraitInfo<HuskInfo>()"), "defence: the armed-attacker rule");
		}

		[Test]
		public void S1b_PurposeGroups()
		{
			Assert.That(TargetPrioPurposes.Of(OpenRA.Mods.CA.Traits.BotModules.Squads.SquadCAType.Guerrilla), Is.EqualTo(TargetPrioPurpose.Harass));
			Assert.That(TargetPrioPurposes.Of(OpenRA.Mods.CA.Traits.BotModules.Squads.SquadCAType.Harass), Is.EqualTo(TargetPrioPurpose.Harass));
			Assert.That(TargetPrioPurposes.Of(OpenRA.Mods.CA.Traits.BotModules.Squads.SquadCAType.Protection), Is.EqualTo(TargetPrioPurpose.Defence));
			Assert.That(TargetPrioPurposes.Of(OpenRA.Mods.CA.Traits.BotModules.Squads.SquadCAType.Stealth), Is.EqualTo(TargetPrioPurpose.Strike));
			Assert.That(TargetPrioPurposes.Of(OpenRA.Mods.CA.Traits.BotModules.Squads.SquadCAType.Rush), Is.EqualTo(TargetPrioPurpose.Main));
			Assert.That(TargetPrioPurposes.GroupCount(TargetPrioPurpose.Main, 4), Is.EqualTo(4));
			Assert.That(TargetPrioPurposes.GroupCount(TargetPrioPurpose.Harass, 4), Is.EqualTo(2), "no combat-first filter");
			Assert.That(TargetPrioPurposes.GroupOf(TargetPrioPurpose.Main, 2, true), Is.EqualTo(2), "Main keeps its Line group");
			Assert.That(TargetPrioPurposes.GroupOf(TargetPrioPurpose.Harass, 3, true), Is.EqualTo(0));
			Assert.That(TargetPrioPurposes.GroupOf(TargetPrioPurpose.Defence, 0, false), Is.EqualTo(1));
			Assert.That(TargetPrioPurposes.Preferred(TargetPrioPurpose.Harass, true, false, false), Is.True);
			Assert.That(TargetPrioPurposes.Preferred(TargetPrioPurpose.Harass, false, true, true), Is.False, "a raid prefers harvesters, not armed units");
			Assert.That(TargetPrioPurposes.Preferred(TargetPrioPurpose.Defence, false, true, false), Is.True);
			Assert.That(TargetPrioPurposes.Preferred(TargetPrioPurpose.Strike, false, false, true), Is.True);
			Assert.That(TargetPrioPurposes.Preferred(TargetPrioPurpose.Main, true, true, true), Is.False);
		}

		[Test]
		public void FableF1_EachTargetIsSortedOncePerPlan_InsideTheWorkBound()
		{
			// Worst case for insertion sort: 40 shooters x 24 targets, every shooter eligible, volleys rising with the index.
			var a = New(40, 24);
			for (var i = 0; i < 40; i++)
				for (var j = 0; j < 24; j++)
					Shot(a, i, j, 10 + i, 0);

			for (var j = 0; j < 24; j++)
				a.Need[j] = 1000000;

			a.Plan();
			Assert.That(a.SortSteps, Is.LessThanOrEqualTo(24 * 40 * 39 / 2), "one insertion sort per target per plan");
			Assert.That(a.SortSteps, Is.LessThanOrEqualTo(23040), "06 section 7 work bound");
			Assert.That(Source(Module), Does.Contain("var cost = st.Shooters.Count * st.Targets.Count;"), "the quota charges every group of the visit");
		}

		[Test]
		public void FogHonest_OnlyActorsSeenNow_NoFrozenOrHiddenState()
		{
			var src = Source(Module);
			Assert.That(src, Does.Contain("IsNotHiddenUnit(t) && t.TraitOrDefault<IHealth>() is { HP: > 0 }"), "a target is an actor this seat sees now with its shown health");
			Assert.That(src, Does.Not.Contain("FrozenActorLayer"), "a frozen or remembered actor is never a focus target (06 3.1)");
			Assert.That(src, Does.Not.Contain("ActorsWithTrait"), "no world scan beyond the state's circle scan");
		}

		[Test]
		public void TheWorkIsBoundedByTheBlockAndThePairQuota()
		{
			var src = Source(Module);
			Assert.That(src, Does.Contain("st.Shooters.Count < TargetPrioAllocator.MaxShooters"), "at most 40 members per plan");
			Assert.That(src, Does.Contain("TargetPrioFilter.Cap(kept);"), "at most 24 targets per group");
			Assert.That(src, Does.Contain("tpPairsUsed + cost > Math.Max(1, Info.TargetPrioPairQuota)"), "the per-tick pair quota");
			Assert.That(src, Does.Contain("KeepLastPlan(st);"), "over the quota the squad keeps its last plan");
		}

		[Test]
		public void TheTwoKnobsAreRegisteredAndReadWithTheirClamps()
		{
			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    tp.alloc_margin:\n        rank: 60\n"));
			Assert.That(registry, Does.Contain("\n    tp.alloc_horizon_ticks:\n        rank: 61\n"));
			var src = Source(Module);
			Assert.That(src, Does.Contain("TpKnob(\"tp.alloc_horizon_ticks\", Info.TargetPrioAllocHorizonTicks, 10, 150)"));
			Assert.That(src, Does.Contain("TpKnob(\"tp.alloc_margin\", Info.TargetPrioAllocMarginPermille, 1000, 1500)"));
		}

		[Test]
		public void Kernel_HighestEdpsThenLeastOverkillThenNearestThenId()
		{
			Assert.That(TargetPrioKernel.Pick(3, new long[] { 5, 9, 9 }, new long[] { 0, 50, 10 }, new long[] { 1, 1, 1 }, new uint[] { 1, 2, 3 }), Is.EqualTo(2));
			Assert.That(TargetPrioKernel.Pick(2, new long[] { 9, 9 }, new long[] { 0, 0 }, new long[] { 9, 4 }, new uint[] { 1, 2 }), Is.EqualTo(1));
			Assert.That(TargetPrioKernel.Pick(2, new long[] { 9, 9 }, new long[] { 0, 0 }, new long[] { 4, 4 }, new uint[] { 7, 3 }), Is.EqualTo(1));
			Assert.That(TargetPrioKernel.Pick(2, new long[] { 0, -1 }, new long[] { 0, 0 }, new long[] { 4, 4 }, new uint[] { 7, 3 }), Is.EqualTo(-1));
		}
	}
}
