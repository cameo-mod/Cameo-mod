#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// TECH-CONTEST-01 S1 and S4 amend (DESIGN_03): every branch of the pure decisions, world-free.
	[TestFixture]
	public sealed class TechContest01Test
	{
		[Test]
		public void TechSiteIsAPrePlacedCapturableBuildingNoPlayerCanBuild()
		{
			Assert.That(TechContestRules.IsTechSite(true, true, false), Is.True, "pre-placed capturable building, not buildable (oil derrick class)");
			Assert.That(TechContestRules.IsTechSite(true, true, true), Is.False, "buildable (Tier 3 class, e.g. Tech Center) is not a tech site");
			Assert.That(TechContestRules.IsTechSite(true, false, false), Is.False, "not capturable");
			Assert.That(TechContestRules.IsTechSite(false, true, false), Is.False, "not a building");
		}

		[Test]
		public void TechCandidateNeedsTechSiteNotOwnAndCapturableOnly()
		{
			Assert.That(TechContestRules.IsTechCandidate(true, false, true), Is.True);
			Assert.That(TechContestRules.IsTechCandidate(false, false, true), Is.False, "not a tech site");
			Assert.That(TechContestRules.IsTechCandidate(true, true, true), Is.False, "own building");
			Assert.That(TechContestRules.IsTechCandidate(true, false, false), Is.False, "owner not capturable by relationship");
		}

		[Test]
		public void TechSitesAreCandidatesWithoutSight()
		{
			// USER 12-09: tech-site locations are visible to every player. There is no sight input at all, so an
			// unseen tech site is a candidate from tick 0; only the owner read (frozen actor when fogged) gates it.
			Assert.That(TechContestRules.IsTechCandidate(true, false, true), Is.True, "no sight gate");
		}

		[Test]
		public void EngineerDemandFollowsOpenCountTimesLearnedWeightAndRoundsUp()
		{
			Assert.That(TechContestRules.TechEngineerDemand(0, 1000), Is.EqualTo(0));
			Assert.That(TechContestRules.TechEngineerDemand(5, 0), Is.EqualTo(0), "zero learned weight demands nothing");
			Assert.That(TechContestRules.TechEngineerDemand(3, 1000), Is.EqualTo(3));
			Assert.That(TechContestRules.TechEngineerDemand(3, 500), Is.EqualTo(2), "1.5 rounds up");
			Assert.That(TechContestRules.TechEngineerDemand(1, 1), Is.EqualTo(1), "any open candidate with weight demands one");
		}

		[Test]
		public void EngineerDemandHasNoCountCap()
		{
			Assert.That(TechContestRules.TechEngineerDemand(1_000_000, 1000), Is.EqualTo(1_000_000));
			Assert.That(TechContestRules.TechEngineerDemand(int.MaxValue, 1000), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void FastAntiInfantryNeedsTheRoleAndTheLearnedSpeedBand()
		{
			Assert.That(TechContestRules.IsFastAntiInfantry(true, 10, 8, 12), Is.True);
			Assert.That(TechContestRules.IsFastAntiInfantry(true, 8, 8, 12), Is.True, "lower band edge is inside");
			Assert.That(TechContestRules.IsFastAntiInfantry(true, 12, 8, 12), Is.True, "upper band edge is inside");
			Assert.That(TechContestRules.IsFastAntiInfantry(true, 7, 8, 12), Is.False, "too slow");
			Assert.That(TechContestRules.IsFastAntiInfantry(true, 13, 8, 12), Is.False, "above the band");
			Assert.That(TechContestRules.IsFastAntiInfantry(false, 10, 8, 12), Is.False, "not anti-infantry");
		}

		[Test]
		public void CampsOnlyGoToNeutralOrContestedSitesNearTheEnemy()
		{
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.Neutral, true, true), Is.True);
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.Contested, true, true), Is.True);
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.EnemyHeld, true, true), Is.False, "enemy-held takes the attack and engineer plan");
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.Own, true, true), Is.False, "own sites are never camped");
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.Neutral, false, true), Is.False, "not near the enemy");
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.Neutral, true, false), Is.False, "no fast anti-infantry unit free");
		}

		[Test]
		public void OneCampPerSite()
		{
			Assert.That(TechContestRules.CampSlotFree(0), Is.True);
			Assert.That(TechContestRules.CampSlotFree(1), Is.False);
		}

		[Test]
		public void CampsOnlyShootVisibleEnemyEngineers()
		{
			Assert.That(TechContestRules.IsEnemyEngineerTarget(true, true, true), Is.True);
			Assert.That(TechContestRules.IsEnemyEngineerTarget(false, true, true), Is.False, "fog-honest: an unseen unit is not a target");
			Assert.That(TechContestRules.IsEnemyEngineerTarget(true, false, true), Is.False, "no capture trait");
			Assert.That(TechContestRules.IsEnemyEngineerTarget(true, true, false), Is.False, "own unit");
		}

		[Test]
		public void EnemyHeldSitesGetAnAttackAndAnEngineerTogether()
		{
			var plan = TechContestRules.PlanEnemyHeld(TechContestRules.TechSiteState.EnemyHeld, true);
			Assert.That(plan.Attack, Is.True, "the attack runs at once");
			Assert.That(plan.SendEngineer, Is.True, "the engineer goes at the same time");
		}

		[Test]
		public void AnUnreachableEnemyHeldSiteStillGetsTheAttack()
		{
			var plan = TechContestRules.PlanEnemyHeld(TechContestRules.TechSiteState.EnemyHeld, false);
			Assert.That(plan.Attack, Is.True, "a refused route does not stop the attack");
			Assert.That(plan.SendEngineer, Is.False, "the engineer waits for a route");
		}

		[Test]
		public void OnlyEnemyHeldSitesGetTheEnemyHeldPlan()
		{
			var states = new[]
			{
				TechContestRules.TechSiteState.Neutral,
				TechContestRules.TechSiteState.Contested,
				TechContestRules.TechSiteState.Own,
			};

			foreach (var state in states)
			{
				var plan = TechContestRules.PlanEnemyHeld(state, true);
				Assert.That(plan.Attack, Is.False, state.ToString());
				Assert.That(plan.SendEngineer, Is.False, state.ToString());
			}
		}

		[Test]
		public void TechSiteIsAnyPlacedCapturableBuildingExceptDecor()
		{
			Assert.That(TechContestRules.IsTechSitePlaced(true, true, true, false, false), Is.True, "placed capturable building: oil derrick, communications center, forward command, hospital");
			Assert.That(TechContestRules.IsTechSitePlaced(true, true, true, false, true), Is.False, "the engine decor marker (Categories: Decoration) excludes it");
			Assert.That(TechContestRules.IsTechSitePlaced(true, true, true, true, false), Is.False, "buildable by anyone is placed-not-built: not a site");
			Assert.That(TechContestRules.IsTechSitePlaced(true, true, false, false, false), Is.False, "not capturable");
			Assert.That(TechContestRules.IsTechSitePlaced(true, false, true, false, false), Is.False, "not a building");
				Assert.That(TechContestRules.IsTechSitePlaced(false, true, true, false, false), Is.False, "no family marker: junk husks and defences (TECHBCANNON) are not tech sites");
		}

		[Test]
		public void SovietsEscortIsTheFastDogAndTheBreakerIsARiflemanThatDamagesBuildings()
		{
			var units = new[]
			{
				new TechContestRules.ContestUnit("ra1_soviets_dog", 200, 100, false, true, false),
				new TechContestRules.ContestUnit("ra1_soviets_rifleinfantry", 110, 55, false, true, true),
			};
			var group = TechContestRules.PickContestGroup(units, 100);
			Assert.That(group.HasValue, Is.True, "a dog escort and a rifle breaker form a group");
			Assert.That(group.Value.Escort, Is.EqualTo("ra1_soviets_dog"));
			Assert.That(group.Value.Breaker, Is.EqualTo("ra1_soviets_rifleinfantry"));
		}

		[Test]
		public void ZergEscortIsGroundInfantryNeverAnAircraft()
		{
			var units = new[]
			{
				new TechContestRules.ContestUnit("zerg_zergling", 200, 110, false, true, false),
				new TechContestRules.ContestUnit("zerg_infestedterranbomber", 400, 90, true, true, true),
				new TechContestRules.ContestUnit("synthetic_ground_breaker", 100, 76, false, true, true),
			};
			var group = TechContestRules.PickContestGroup(units, 100);
			Assert.That(group.HasValue, Is.True);
			Assert.That(group.Value.Escort, Is.EqualTo("zerg_zergling"), "the bomber is aircraft and never the escort");
			Assert.That(group.Value.Breaker, Is.EqualTo("synthetic_ground_breaker"), "the bomber is aircraft and never the breaker");
		}

		[Test]
		public void NoBreakerMeansNoGroup()
		{
			var units = new[]
			{
				new TechContestRules.ContestUnit("ra1_soviets_dog", 200, 100, false, true, false),
			};
			Assert.That(TechContestRules.PickContestGroup(units, 100).HasValue, Is.False, "a dog alone cannot destroy a derrick");
		}

		[Test]
		public void EscortOnlyIsNeverAGroup()
		{
			var lone = new[]
			{
				new TechContestRules.ContestUnit("ra1_soviets_dog", 200, 100, false, true, true),
			};
			Assert.That(TechContestRules.PickContestGroup(lone, 100).HasValue, Is.False, "an escort that also damages buildings still needs a different breaker");

			var aircraftOnly = new[]
			{
				new TechContestRules.ContestUnit("ra1_soviets_dog", 200, 100, false, true, false),
				new TechContestRules.ContestUnit("synthetic_aircraft_breaker", 300, 90, true, false, true),
			};
			Assert.That(TechContestRules.PickContestGroup(aircraftOnly, 100).HasValue, Is.False, "aircraft never breaks a site");
		}

		[Test]
		public void FloorAboveEveryUnitMeansNoEscortAndNoGroup()
		{
			var units = new[]
			{
				new TechContestRules.ContestUnit("ra1_soviets_dog", 200, 100, false, true, false),
				new TechContestRules.ContestUnit("ra1_soviets_rifleinfantry", 110, 55, false, true, true),
			};
			Assert.That(TechContestRules.PickContestGroup(units, 200).HasValue, Is.False, "the learned floor is an input: no unit meets it");
		}

		[Test]
		public void EscortFloorKnobIsTheRegistryRowWithPriorOneHundred()
		{
			Assert.That(TechContestRules.EscortSpeedFloorKnob, Is.EqualTo("tech_contest.escort_speed_floor"));
			Assert.That(TechContestRules.EscortSpeedFloorPrior, Is.EqualTo(100), "the dog qualifies on RA1 and RA2 Soviets");
		}

		[Test]
		public void EscortFloorClampsToTheRegistryBounds()
		{
			Assert.That(TechContestRules.ClampEscortSpeedFloor(-5), Is.EqualTo(0));
			Assert.That(TechContestRules.ClampEscortSpeedFloor(250), Is.EqualTo(200));
			Assert.That(TechContestRules.ClampEscortSpeedFloor(100), Is.EqualTo(100));
		}

		[Test]
		public void LearnAllKnobNameIsTheEscortFloorRow()
		{
			Assert.That(LearnAllKnobs.TechEscortSpeedFloor, Is.EqualTo("tech_contest.escort_speed_floor"));
		}
	}
}
