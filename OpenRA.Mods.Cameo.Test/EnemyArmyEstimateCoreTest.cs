#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT_ARMY_ESTIMATE_AND_CONTEST_RAMP_DESIGN_02 slice E0 (shadow): the pure core, tests 1 and 2 of design section 8 (states, decay, death evidence, the latent pool).
	// The host wiring (BotFogMemory hooks, the death-tick hook, the DEV row) is E0-b; these tests need no world.
	[TestFixture]
	public sealed class EnemyArmyEstimateCoreTest
	{
		static EnemyArmyEstimateCore.Inputs NoProduction() => new(0, 0, 0, 0, 0, 0, false, 0, 0, 0, 0);

		static EnemyArmyEstimateCore.Inputs Production(int buildings, long ownRatePerBuildingMilli = 1000, bool coreStale = false, int ownBuildings = 0,
			int refineries = 0, long incomePerRefineryMilli = 0, int share = 0, int harvesters = 0, long incomePerHarvesterMilli = 0, int ownRefineries = 0, int ownHarvesters = 0) =>
			new(buildings, refineries, harvesters, ownBuildings, ownRefineries, ownHarvesters, coreStale, ownRatePerBuildingMilli, incomePerRefineryMilli, incomePerHarvesterMilli, share);

		[Test]
		public void AUnitWhoseCellWasSeenEmptyKeepsItsValueAsUnlocated()
		{
			var core = new EnemyArmyEstimateCore();
			core.LeftSightInView(7, 800, lastSeenTick: 1000, deathEvidence: false);

			Assert.That(core.IsUnlocated(7), Is.True);
			Assert.That(core.UnlocatedValue(1000), Is.EqualTo(800));
			Assert.That(core.EnemyArmy(locatedValue: 300, tick: 1000), Is.EqualTo(1100), "Located + Unlocated + the (empty) pool");
		}

		[Test]
		public void ASeenDyingUnitIsRemovedNotKept()
		{
			var core = new EnemyArmyEstimateCore();
			core.LeftSightInView(7, 800, 1000, deathEvidence: true);

			Assert.That(core.IsUnlocated(7), Is.False);
			Assert.That(core.RemovedBySeenDying, Is.EqualTo(1));
			Assert.That(core.UnlocatedValue(1000), Is.EqualTo(0));
		}

		[Test]
		public void AKillCreditRemovesAnUnlocatedUnit()
		{
			var core = new EnemyArmyEstimateCore();
			core.LeftSightInView(7, 800, 1000, false);
			core.Removed(7, EnemyArmyEstimateCore.RemovalKind.Kill);

			Assert.That(core.IsUnlocated(7), Is.False);
			Assert.That(core.RemovedByKill, Is.EqualTo(1));
		}

		[Test]
		public void AUnitSeenAgainIsLocatedAndCountedOnce()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(100, 100, Production(2, 1000));
			core.LeftSightInView(7, 800, 100, false);
			var poolBefore = core.Unseen;

			core.Sighted(7, 800, knownToTable: false);

			Assert.That(core.IsUnlocated(7), Is.False);
			Assert.That(core.Relocated, Is.EqualTo(1));
			Assert.That(core.Unseen, Is.EqualTo(poolBefore), "a unit the bot already knew takes nothing out of the pool");
			Assert.That(core.EnemyArmy(locatedValue: 800, tick: 150), Is.EqualTo(800 + poolBefore), "the unit is counted once, in the Located sum");
		}

		[Test]
		public void TheDecayIsFullToHoldThenLinearThenZero()
		{
			Assert.That(EnemyArmyEstimateCore.WeightPermille(0, 3000, 12000), Is.EqualTo(1000));
			Assert.That(EnemyArmyEstimateCore.WeightPermille(3000, 3000, 12000), Is.EqualTo(1000));
			Assert.That(EnemyArmyEstimateCore.WeightPermille(7500, 3000, 12000), Is.EqualTo(500), "half way");
			Assert.That(EnemyArmyEstimateCore.WeightPermille(11999, 3000, 12000), Is.EqualTo(0));
			Assert.That(EnemyArmyEstimateCore.WeightPermille(12000, 3000, 12000), Is.EqualTo(0));
			Assert.That(EnemyArmyEstimateCore.WeightPermille(99999, 3000, 12000), Is.EqualTo(0));

			var core = new EnemyArmyEstimateCore();
			core.LeftSightInView(1, 1000, 0, false);
			Assert.That(core.UnlocatedValue(3000), Is.EqualTo(1000));
			Assert.That(core.UnlocatedValue(7500), Is.EqualTo(500));
		}

		[Test]
		public void AnUnlocatedUnitPastTheMemoryTimeIsRemovedByAgeAndCountsAsNewIfSeenAgain()
		{
			var core = new EnemyArmyEstimateCore();
			core.LeftSightInView(7, 800, 0, false);

			core.Advance(12000, 150, NoProduction());

			Assert.That(core.IsUnlocated(7), Is.False);
			Assert.That(core.RemovedByAge, Is.EqualTo(1));

			// Age removal does not enter the removed-id filter: a later sighting is a first sight (errs toward more enemy, the safe side), so it would be taken out of the pool.
			core.Advance(12150, 4500, Production(1, 1000));
			var pool = core.Unseen;
			Assert.That(pool, Is.GreaterThan(800));
			core.Sighted(7, 800, knownToTable: false);
			Assert.That(core.Unseen, Is.EqualTo(pool - 800));
		}

		[Test]
		public void ADeadUnitIsNeverTakenOutOfThePoolAgainWhenItsIdIsSeenAgain()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(1000, 4500, Production(2, 1000));
			var pool = core.Unseen;
			core.Removed(9, EnemyArmyEstimateCore.RemovalKind.Kill);

			core.Sighted(9, 500, knownToTable: false);

			Assert.That(core.Unseen, Is.EqualTo(pool), "an id in the removed filter is not a first sight");
		}

		[Test]
		public void ThePoolGrowsByTheLargerOfTheBuildingAndTheEconomyRate()
		{
			// 3 buildings x 2.000 credits/tick = 6.000/tick; economy 4 refineries x 1.500 x share 600/1000 = 3.600/tick.
			var core = new EnemyArmyEstimateCore();
			var snap = core.Advance(100, 1000, Production(3, 2000, refineries: 4, incomePerRefineryMilli: 1500, share: 600));
			Assert.That(snap.BuildingRateMilli, Is.EqualTo(6000));
			Assert.That(snap.EconRateMilli, Is.EqualTo(3600));
			Assert.That(core.Unseen, Is.EqualTo(6000), "6 credits per tick x 1000 ticks");
		}

		[Test]
		public void AStarvedOwnBuildingRateDoesNotLowerTheEconomyTerm()
		{
			// The bot is cash-starved: its own per-building rate is 0, so the building mirror is 0. The economy term (public rules, share floor 500) still grows the pool.
			var core = new EnemyArmyEstimateCore();
			var snap = core.Advance(100, 1000, Production(3, ownRatePerBuildingMilli: 0, refineries: 2, incomePerRefineryMilli: 2000, share: 100));
			Assert.That(snap.BuildingRateMilli, Is.EqualTo(0));
			Assert.That(snap.EconRateMilli, Is.EqualTo(2 * 2000 * 500 / 1000), "the army share is floored at 500 per mille");
			Assert.That(core.Unseen, Is.GreaterThan(0));
		}

		[Test]
		public void TheUnscoutedAssumptionTakesTheLargerOfRememberedAndOwnOnlyWhileTheCoreIsStale()
		{
			var stale = new EnemyArmyEstimateCore().Advance(100, 1000, Production(1, 1000, coreStale: true, ownBuildings: 4));
			Assert.That(stale.ProductionBuildings, Is.EqualTo(4));
			Assert.That(stale.CoreStale, Is.True);

			var scouted = new EnemyArmyEstimateCore().Advance(100, 1000, Production(1, 1000, coreStale: false, ownBuildings: 4));
			Assert.That(scouted.ProductionBuildings, Is.EqualTo(1), "scouting the core replaces the assumption, in both directions");

			var moreRemembered = new EnemyArmyEstimateCore().Advance(100, 1000, Production(6, 1000, coreStale: true, ownBuildings: 4));
			Assert.That(moreRemembered.ProductionBuildings, Is.EqualTo(6));
		}

		[Test]
		public void TheEconomyTermUsesRefineriesOrHarvestersWhicheverGivesMoreIncome()
		{
			var core = new EnemyArmyEstimateCore();
			var snap = core.Advance(100, 100, Production(0, 0, refineries: 1, incomePerRefineryMilli: 1000, harvesters: 5, incomePerHarvesterMilli: 600, share: 1000));
			Assert.That(snap.EconRateMilli, Is.EqualTo(3000), "5 harvesters x 600 beats 1 refinery x 1000");
		}

		[Test]
		public void TheMirrorScalesTheRateWithinItsBounds()
		{
			var settings = new EnemyArmyEstimateCore.Settings { EnemyProdMirrorPermille = 2000 };
			var core = new EnemyArmyEstimateCore(settings);
			core.Advance(100, 1000, Production(1, 1000));
			Assert.That(core.Unseen, Is.EqualTo(2000), "1 building x 1.000/tick x 1000 ticks x 2.0");

			settings.EnemyProdMirrorPermille = 99999;
			var capped = new EnemyArmyEstimateCore(settings);
			capped.Advance(100, 1000, Production(1, 1000));
			Assert.That(capped.Unseen, Is.EqualTo(3000), "the mirror is clamped at 3000 per mille");
		}

		[Test]
		public void ThePoolIsCappedAtTheRateTimesTheCapTicks()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(100, 1000000, Production(2, 1000));
			Assert.That(core.Unseen, Is.EqualTo(2 * 1 * 4500), "rate 2.000/tick x 4500 cap ticks");
		}

		[Test]
		public void AFirstSightingTakesItsValueOutOfThePoolWithAFloorAndLogsTheRest()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(100, 1000, Production(1, 1000));
			Assert.That(core.Unseen, Is.EqualTo(1000));

			core.Sighted(1, 400, knownToTable: false);
			Assert.That(core.Unseen, Is.EqualTo(600));

			core.Sighted(2, 900, knownToTable: false);
			Assert.That(core.Unseen, Is.EqualTo(0), "floor 0");
			Assert.That(core.UnseenSubtractedBeyondPool, Is.EqualTo(300), "the 300 the pool did not hold");
		}

		[Test]
		public void AnUpdateOfAKnownUnitTakesNothingOutOfThePool()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(100, 1000, Production(1, 1000));
			core.Sighted(1, 400, knownToTable: true);
			Assert.That(core.Unseen, Is.EqualTo(1000));
		}

		[Test]
		public void TheRemovedIdFilterIsBounded()
		{
			var core = new EnemyArmyEstimateCore(new EnemyArmyEstimateCore.Settings { RemovedFilterCapacity = 3 });
			core.Advance(100, 100000, Production(1, 1000));
			for (uint id = 1; id <= 4; id++)
				core.Removed(id, EnemyArmyEstimateCore.RemovalKind.Kill);

			var pool = core.Unseen;
			core.Sighted(1, 100, knownToTable: false);
			Assert.That(core.Unseen, Is.EqualTo(pool - 100), "id 1 fell out of the 3-entry filter, so it counts as new again");

			var before = core.Unseen;
			core.Sighted(4, 100, knownToTable: false);
			Assert.That(core.Unseen, Is.EqualTo(before), "id 4 is still in the filter");
		}

		[Test]
		public void TheCoreIsDeterministic()
		{
			EnemyArmyEstimateCore Run()
			{
				var core = new EnemyArmyEstimateCore();
				for (var tick = 150; tick <= 3000; tick += 150)
				{
					core.Advance(tick, 150, Production(3, 1500, refineries: 2, incomePerRefineryMilli: 700, share: 400));
					if (tick % 450 == 0)
						core.LeftSightInView((uint)tick, 100 + tick % 7, tick - 100, false);
					if (tick % 600 == 0)
						core.Sighted((uint)(tick - 150), 120, false);
				}

				return core;
			}

			var a = Run();
			var b = Run();
			Assert.That(b.Unseen, Is.EqualTo(a.Unseen));
			Assert.That(b.UnlocatedValue(3000), Is.EqualTo(a.UnlocatedValue(3000)));
			Assert.That(b.UnseenSubtractedBeyondPool, Is.EqualTo(a.UnseenSubtractedBeyondPool));
		}

		// E1 N4: a record the host dropped by its unit timeout out of view is counted, and it is not death evidence (the unit counts as new if it is seen again).
		[Test]
		public void ATimeoutDropIsCountedAndIsNotDeathEvidence()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(100, 1000, Production(1, 1000));
			core.Removed(7, EnemyArmyEstimateCore.RemovalKind.Timeout);

			Assert.That(core.RemovedByTimeout, Is.EqualTo(1));
			Assert.That(core.RemovedByAge, Is.EqualTo(0));
			Assert.That(core.RemovedByKill + core.RemovedBySeenDying, Is.EqualTo(0));

			core.Sighted(7, 400, knownToTable: false);
			Assert.That(core.Unseen, Is.EqualTo(600), "seen again = a first sight: no death-filter entry");
		}

		// E1 F3: an owner change takes the id out of the Unlocated set with no removal count, no death-filter entry and the pool untouched.
		[Test]
		public void AnOwnerChangeLeavesTheUnlocatedSetWithNoRemovalCountAndThePoolUntouched()
		{
			var core = new EnemyArmyEstimateCore();
			core.Advance(100, 1000, Production(1, 1000));
			core.LeftSightInView(7, 800, 100, deathEvidence: false);
			Assert.That(core.UnlocatedValue(100), Is.EqualTo(800));

			core.OwnerChanged(7);

			Assert.That(core.IsUnlocated(7), Is.False);
			Assert.That(core.UnlocatedValue(100), Is.EqualTo(0));
			Assert.That(core.OwnerChanges, Is.EqualTo(1));
			Assert.That(core.RemovedByKill + core.RemovedBySeenDying + core.RemovedByAge + core.RemovedByTimeout, Is.EqualTo(0), "not a removal");
			Assert.That(core.Unseen, Is.EqualTo(1000), "the latent pool is not touched");

			// The new owner's core: the host reports the sighting as known (the unit was already counted as seen), so nothing leaves that pool either.
			var next = new EnemyArmyEstimateCore();
			next.Advance(100, 1000, Production(1, 1000));
			next.Sighted(7, 800, knownToTable: true);
			Assert.That(next.Unseen, Is.EqualTo(1000));

			// An owner change of an id the core does not hold as Unlocated (the host's table held it) only counts.
			core.OwnerChanged(9);
			Assert.That(core.OwnerChanges, Is.EqualTo(2));
		}

		// E1 F2: the kill note in the core.
		[Test]
		public void AFullKillRemovesTheUnlocatedValueOnceAndABlindKillKeepsTheUntrustedShare()
		{
			var core = new EnemyArmyEstimateCore();
			core.LeftSightInView(1, 1000, 0, false);
			core.LeftSightInView(2, 1000, 0, false);
			core.LeftSightInView(3, 1000, 0, false);

			// Full trust: the plain kill removal, counted once; a second note of the same id finds nothing to remove.
			core.KillNoted(1, 1000);
			Assert.That(core.IsUnlocated(1), Is.False);
			Assert.That(core.RemovedByKill, Is.EqualTo(1));
			Assert.That(core.KillBlind, Is.EqualTo(0));

			// A blind kill at 400 per mille: 600 of 1000 stays, the unit is still Unlocated, no kill removal is counted.
			core.KillNoted(2, 400);
			Assert.That(core.IsUnlocated(2), Is.True);
			Assert.That(core.RemovedByKill, Is.EqualTo(1));
			Assert.That(core.KillBlind, Is.EqualTo(1));

			// Trust 0 leaves the value in.
			core.KillNoted(3, 0);
			Assert.That(core.IsUnlocated(3), Is.True);
			Assert.That(core.KillBlind, Is.EqualTo(2));

			var snapshot = core.Advance(1, 1, NoProduction());
			Assert.That(snapshot.Unlocated, Is.EqualTo(1600), "600 of the blind kill and the whole of the untrusted one");

			// A kill of an id the core does not hold changes only the counter (addendum 02 N5): the pool is untouched.
			var pool = snapshot.Unseen;
			core.KillNoted(99, 1000);
			Assert.That(core.RemovedByKill, Is.EqualTo(2));
			Assert.That(core.Advance(1, 0, NoProduction()).Unseen, Is.EqualTo(pool));
		}
	}
}
