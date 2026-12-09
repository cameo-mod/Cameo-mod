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
	// TECH-CONTEST-01 S1 and S4a (DESIGN_02): every branch of the pure decisions, world-free.
	[TestFixture]
	public sealed class TechContest01Test
	{
		[Test]
		public void TechCandidateNeedsTechTypeNotOwnAndCapturableOnly()
		{
			Assert.That(TechContestRules.IsTechCandidate(true, false, true), Is.True);
			Assert.That(TechContestRules.IsTechCandidate(false, false, true), Is.False, "not a tech type");
			Assert.That(TechContestRules.IsTechCandidate(true, true, true), Is.False, "own building");
			Assert.That(TechContestRules.IsTechCandidate(true, false, false), Is.False, "owner not capturable by relationship");
		}

		[Test]
		public void TechBuildingsAreCandidatesWithoutSight()
		{
			// USER 12-09: tech-building locations are visible to every player. There is no sight input at all, so an
			// unseen tech building is a candidate from tick 0; only the owner read (frozen actor when fogged) gates it.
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
			Assert.That(TechContestRules.CampEligible(TechContestRules.TechSiteState.EnemyHeld, true, true), Is.False, "enemy-held takes the recapture or destroy path");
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
		public void EnemyHeldSitesCaptureFirstWhenReachableAndNotBlocked()
		{
			var held = TechContestRules.TechSiteState.EnemyHeld;
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, false, 0, 1), Is.EqualTo(TechContestRules.EnemyHeldAction.RecaptureWithEngineer));
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, false, 0, 3), Is.EqualTo(TechContestRules.EnemyHeldAction.RecaptureWithEngineer), "capture is tried before any destroy");
		}

		[Test]
		public void ARouteRefusalWaitsAndNeverDestroysOnItsOwn()
		{
			var held = TechContestRules.TechSiteState.EnemyHeld;
			Assert.That(TechContestRules.DecideEnemyHeld(held, false, false, 0, 1), Is.EqualTo(TechContestRules.EnemyHeldAction.WaitForRoute));
			Assert.That(TechContestRules.DecideEnemyHeld(held, false, false, 5, 6), Is.EqualTo(TechContestRules.EnemyHeldAction.WaitForRoute), "fewer failures than the threshold");
		}

		[Test]
		public void ABlockedCaptureDestroysAtOnce()
		{
			var held = TechContestRules.TechSiteState.EnemyHeld;
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, true, 0, 3), Is.EqualTo(TechContestRules.EnemyHeldAction.AttackToDestroy), "garrisoned or denied: capture is blocked");
			Assert.That(TechContestRules.DecideEnemyHeld(held, false, true, 0, 3), Is.EqualTo(TechContestRules.EnemyHeldAction.AttackToDestroy), "blocked even when unreachable");
		}

		[Test]
		public void FailedCapturesReachTheLearnedThresholdThenDestroy()
		{
			var held = TechContestRules.TechSiteState.EnemyHeld;
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, false, 1, 2), Is.EqualTo(TechContestRules.EnemyHeldAction.RecaptureWithEngineer), "one failure, below threshold 2");
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, false, 2, 2), Is.EqualTo(TechContestRules.EnemyHeldAction.AttackToDestroy), "threshold reached");
		}

		[Test]
		public void ThresholdBelowOneStillTriesCaptureOnce()
		{
			var held = TechContestRules.TechSiteState.EnemyHeld;
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, false, 0, 0), Is.EqualTo(TechContestRules.EnemyHeldAction.RecaptureWithEngineer), "threshold clamps to one attempt");
			Assert.That(TechContestRules.DecideEnemyHeld(held, true, false, 1, 0), Is.EqualTo(TechContestRules.EnemyHeldAction.AttackToDestroy), "one failure after the clamp");
		}

		[Test]
		public void OnlyEnemyHeldSitesGetAnEnemyHeldAction()
		{
			var states = new[]
			{
				TechContestRules.TechSiteState.Neutral,
				TechContestRules.TechSiteState.Contested,
				TechContestRules.TechSiteState.Own,
			};

			foreach (var state in states)
				Assert.That(TechContestRules.DecideEnemyHeld(state, false, true, 9, 0), Is.EqualTo(TechContestRules.EnemyHeldAction.None), state.ToString());
		}
	}
}
